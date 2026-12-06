using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Hi3Helper.NeteaseGames.Core;
using Hi3Helper.NeteaseGames.Core.Management;
using Xunit;

namespace Hi3Helper.NeteaseGames.Tests;

/// <summary>
///     Verifies the binary v4 <c>*.mpkinfo</c> format (<c>ResourceExA.mpkinfo</c> / <c>Resources.mpkinfo</c>),
///     SQLite <c>INFO_ISDIR</c> flag, shader index generation, and fresh-install vendor bookkeeping extraction.
/// </summary>
public class BinaryMpkInfoAndBookkeepingTests
{
    private static string ScratchDir(string prefix)
    {
        string dir = Path.Combine(AppContext.BaseDirectory, "scratch", prefix + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Theory]
    [InlineData("Shader", "06646572b2f890cf")]
    [InlineData("Shader/dx12", "0b7831320e856f34")]
    [InlineData("Shader/dx12/7252fcd32841b1c17f849a3e982ef2da.bin", "30326461d7d3fcde")]
    [InlineData("00", "020030302db6f78f")]
    [InlineData("5a/5a4ef497-5835-4598-9b06-322c5c1db2f4.6", "653461358cfd08c8")]
    public void WriteKey_MatchesMeasuredOfficialV4Keys(string path, string expectedHex)
    {
        byte[] actual = new byte[8];
        NeteaseGamesBinaryMpkInfo.WriteKey(path, actual);
        Assert.Equal(expectedHex, Convert.ToHexStringLower(actual));
    }

    [Fact]
    public void BinaryMpkInfo_WriteParseRoundTrip_AndRejectsCorruptMd5()
    {
        List<NeteaseGamesBinaryMpkInfo.Entry> entries =
        [
            new("Shader/dx12", 0, 0, 0, IsDirectory: true),
            new("Shader/dx12/7252fcd32841b1c17f849a3e982ef2da.bin", 0, 29018, 6),
            new("Shader/dx12/383834f7bb0ba527fafd55b644ff00dd.bin", 29018, 44811, 6),
            new("Shader", 0, 0, 0, IsDirectory: true),
            new("Shader/PSORecord.dx12", 1234, 567, 0)
        ];

        using MemoryStream ms = new();
        NeteaseGamesBinaryMpkInfo.Write(ms, entries);
        byte[] data = ms.ToArray();

        Assert.Equal(NeteaseGamesBinaryMpkInfo.HeaderSize + entries.Count * NeteaseGamesBinaryMpkInfo.EntrySize +
                     NeteaseGamesBinaryMpkInfo.TrailerSize, data.Length);

        Dictionary<ulong, NeteaseGamesBinaryMpkInfo.RawEntry>? parsed = NeteaseGamesBinaryMpkInfo.Parse(data);
        Assert.NotNull(parsed);
        Assert.Equal(entries.Count, parsed!.Count);

        NeteaseGamesBinaryMpkInfo.RawEntry dir = parsed[NeteaseGamesBinaryMpkInfo.MakeKeyUInt64("Shader/dx12")];
        Assert.True(dir.IsDirectory);
        Assert.Equal(1u, dir.Flag);

        NeteaseGamesBinaryMpkInfo.RawEntry file = parsed[NeteaseGamesBinaryMpkInfo.MakeKeyUInt64("Shader/dx12/7252fcd32841b1c17f849a3e982ef2da.bin")];
        Assert.False(file.IsDirectory);
        Assert.Equal(6, file.ShardIndex);
        Assert.Equal(12u, file.Flag);
        Assert.Equal(0u, file.Offset);
        Assert.Equal(29018u, file.Size);

        // Corrupt a single payload byte: MD5 check must reject it.
        data[12] ^= 0x01;
        Assert.Null(NeteaseGamesBinaryMpkInfo.Parse(data));
    }

    [Fact]
    public void BuildValue_SetsIsDirFlagAtByte18ForDirectoryRows()
    {
        byte[] dirVal = NeteaseGamesBaseIndexWriter.BuildValue(0, 0, 0, 0, isDirectory: true);
        Assert.Equal(1, dirVal[18]);
        Assert.Equal(0, dirVal[19]);

        byte[] fileVal = NeteaseGamesBaseIndexWriter.BuildValue(123, 4, 567, 890, isDirectory: false);
        Assert.Equal(0, fileVal[18]);
        Assert.Equal(0, fileVal[19]);
    }

    [Fact]
    public void WriteShaderIndex_WritesCleanPatchInfoAndValidBinaryMpkInfo()
    {
        string dir = ScratchDir("shader-idx-");
        try
        {
            NeteaseGamesBaseAssemblyPlan assembly = new() { ShardCount = 2 };
            assembly.Placements.Add(new NeteaseGamesBasePlacement("Shader/dx12/aaa.bin", 0, 0, 100, "big_shader", "dx12_0"));
            assembly.Placements.Add(new NeteaseGamesBasePlacement("Shader/dx12/bbb.bin", 1, 0, 200, "big_shader", "dx12_1"));
            assembly.Placements.Add(new NeteaseGamesBasePlacement("Shader/PSORecord.dx12", 1, 200, 50, "big_shader", "dx12_1"));

            NeteaseGamesShaderCacheList cacheList = NeteaseGamesShaderCacheList.Parse(Encoding.UTF8.GetBytes("""
                {
                    "file_list": {
                        "Shader/dx12/aaa.bin": [11, 100],
                        "Shader/dx12/bbb.bin": [22, 200],
                        "Shader/PSORecord.dx12": [33, 50]
                    }
                }
                """));

            NeteaseGamesGameInstaller.WriteShaderIndex(dir, assembly, cacheList);

            string patchInfoPath = Path.Combine(dir, NeteaseGamesGameInstaller.ShaderIndexFileName);
            string binInfoPath = Path.Combine(dir, NeteaseGamesPaths.ShaderBinaryIndexFileName);

            Assert.True(File.Exists(patchInfoPath));
            Assert.True(File.Exists(binInfoPath));

            // SQLite index must round-trip with 3 files + 2 directory rows = 5 rows.
            NeteaseGamesBaseIndex? sqliteIndex = NeteaseGamesBaseIndex.Read(patchInfoPath, NeteaseGamesBaseIndex.ShaderTableName);
            Assert.NotNull(sqliteIndex);
            Assert.Equal(5, sqliteIndex!.EntryCount);
            Assert.Equal(100, sqliteIndex.ShardEnds[0]);
            Assert.Equal(250, sqliteIndex.ShardEnds[1]);

            // SQLite meta must NOT carry the broken `status` key (obfuscated bytes must not appear in page 2).
            byte[] obfStatus = NeteaseGamesBaseIndexWriter.Obfuscate(Encoding.UTF8.GetBytes("status"));
            byte[] sqliteBytes = File.ReadAllBytes(patchInfoPath);
            Assert.Equal(-1, sqliteBytes.AsSpan().IndexOf(obfStatus));

            // Binary v4 ResourceExA.mpkinfo must validate its MD5 and contain all 5 entries.
            Dictionary<ulong, NeteaseGamesBinaryMpkInfo.RawEntry>? binIndex =
                NeteaseGamesBinaryMpkInfo.Parse(File.ReadAllBytes(binInfoPath));
            Assert.NotNull(binIndex);
            Assert.Equal(5, binIndex!.Count);
            Assert.True(binIndex[NeteaseGamesBinaryMpkInfo.MakeKeyUInt64("Shader/dx12")].IsDirectory);
            Assert.True(binIndex[NeteaseGamesBinaryMpkInfo.MakeKeyUInt64("Shader")].IsDirectory);
            Assert.Equal(200u, binIndex[NeteaseGamesBinaryMpkInfo.MakeKeyUInt64("Shader/PSORecord.dx12")].Offset);
            Assert.Equal(1, binIndex[NeteaseGamesBinaryMpkInfo.MakeKeyUInt64("Shader/PSORecord.dx12")].ShardIndex);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void FreshInstallBookkeeping_ExtractsFromResourcesMpkAndEngineMd5_AndPassesValidation()
    {
        string root = ScratchDir("bookkeeping-");
        try
        {
            string patchDir = Path.Combine(root, NeteaseGamesPaths.PatchDirectoryRelativePath);
            string engineBinDir = Path.Combine(root, @"Engine\Binaries\Win64Release");
            Directory.CreateDirectory(patchDir);
            Directory.CreateDirectory(engineBinDir);

            // Create a minimal Resources.mpkinfo + Resources2.mpk containing pkgversion = "6894654".
            byte[] pkgBytes = Encoding.UTF8.GetBytes("6894654");
            File.WriteAllBytes(Path.Combine(root, "Resources2.mpk"), pkgBytes);
            using (FileStream rs = File.Create(Path.Combine(root, NeteaseGamesPaths.ResourcesMpkInfoFileName)))
            {
                NeteaseGamesBinaryMpkInfo.Write(rs,
                    [new NeteaseGamesBinaryMpkInfo.Entry("pkgversion", 0, (uint)pkgBytes.Length, 2)]);
            }

            // Write dump.config as secondary fallback source too.
            File.WriteAllText(Path.Combine(engineBinDir, "dump.config"),
                """{"Conditions": {"package_version": "6894654"}}""");

            // Write Engine\md5_engine.txt carrying package_resource.info.1 hash.
            File.WriteAllText(Path.Combine(root, NeteaseGamesPaths.EngineMd5RelativePath),
                "used_del_dir\\mpk_res\\package_resource.info.1 2109467858989182231 12904\n");

            Assert.Equal(6894654, NeteaseGamesLocalState.ReadPackageVersionFromEnginePayload(root));
            Assert.Equal("2109467858989182231", NeteaseGamesLocalState.ReadPackageCheckFromEngineList(root));

            // Also verify fallback when Resources.mpkinfo is absent.
            File.Delete(Path.Combine(root, NeteaseGamesPaths.ResourcesMpkInfoFileName));
            Assert.Equal(6894654, NeteaseGamesLocalState.ReadPackageVersionFromEnginePayload(root));

            const string manifest = """
                20261205183237053
                16701115228811770460
                0
                6929327
                {"normal":{"mininum_pkgversion":0},"@metadata@":{"@private_res_version@":"6929327"}}
                """;

            NeteaseGamesLocalState.WriteFreshInstallBookkeeping(
                root,
                patchVersion: 6929327,
                manifest: manifest,
                latestEngineVersion: "202612011105",
                engineVersion: "261120211740_e1149906e_s2-release");

            // Add the two side manifests + valid binary shader index that installer writes before commit.
            File.WriteAllText(Path.Combine(patchDir, NeteaseGamesPaths.PatchListFileName), "{}");
            File.WriteAllText(Path.Combine(patchDir, NeteaseGamesContentEndpoints.ShaderCacheListFileName), "{}");
            using (FileStream bs = File.Create(Path.Combine(patchDir, NeteaseGamesPaths.ShaderBinaryIndexFileName)))
            {
                NeteaseGamesBinaryMpkInfo.Write(bs,
                    [new NeteaseGamesBinaryMpkInfo.Entry("Shader/dx12/a.bin", 0, 10, 0)]);
            }

            NeteaseGamesGameInstaller.ValidateInstalledState(root, 6929327);

            Assert.Equal("6894654", File.ReadAllText(Path.Combine(patchDir, NeteaseGamesPaths.PackageVersionFileName)));
            Assert.Equal("2109467858989182231", File.ReadAllText(Path.Combine(patchDir, NeteaseGamesPaths.PackageCheckFileName)));
            Assert.Equal("202612011105", File.ReadAllText(Path.Combine(patchDir, NeteaseGamesPaths.LatestEngineVersionFileName)));
            Assert.Equal("0", File.ReadAllText(Path.Combine(patchDir, NeteaseGamesPaths.FenbaoModeFileName)));
            Assert.Equal("dx12", File.ReadAllText(Path.Combine(patchDir, NeteaseGamesPaths.DxModeFileName)));
            Assert.Equal("dx12", File.ReadAllText(Path.Combine(patchDir, NeteaseGamesPaths.CurDriverFileName)));
            Assert.Equal("CN_windows_e1149906e_6894654_6929327",
                File.ReadAllText(Path.Combine(patchDir, NeteaseGamesPaths.GameVersionFileName)));

            byte[] patchInfoRaw = File.ReadAllBytes(Path.Combine(patchDir, NeteaseGamesPaths.PatchInfoFileName));
            string patchInfoJson = Encoding.UTF8.GetString(NeteaseGamesCrypto.DecryptHexEnvelope(patchInfoRaw));
            Assert.Equal("{\"base\": [0, 0], \"common\": [0, 0]}", patchInfoJson);

            string docVer = File.ReadAllText(Path.Combine(root, NeteaseGamesPaths.DocumentsRelativePath,
                NeteaseGamesPaths.VersionDataFileName));
            Assert.Equal("{\"package_version\": 6894654, \"patch_version\": \"6929327\"}", docVer);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void CanCommitFreshInstall_RequiresCompleteTiersAndEngineBookkeeping()
    {
        static NeteaseGamesBaseAssemblyPlan MakeAssembly(string section, string chunkName)
        {
            NeteaseGamesBaseAssemblyPlan a = new() { ShardCount = 1 };
            a.Steps.Add(new NeteaseGamesBaseAssembler.Step(
                new NeteaseGamesBigChunk(section, chunkName, 100, ["p"], 1), 0, 0, "v"));
            return a;
        }

        NeteaseGamesDownloadPlan complete = new()
        {
            IsFreshInstall = true,
            PatchVersion = 6929327,
            PackageCheck = "2109467858989182231",
            LatestEngineVersion = "202612011105",
            BaseAssembly = MakeAssembly("big_common", "c_0"),
            ShaderAssembly = MakeAssembly("big_shader", "dx12_0")
        };
        Assert.True(NeteaseGamesGameInstaller.CanCommitFreshInstall(complete));

        complete.PackageCheck = string.Empty;
        Assert.False(NeteaseGamesGameInstaller.CanCommitFreshInstall(complete));
        complete.PackageCheck = "2109467858989182231";

        complete.LatestEngineVersion = string.Empty;
        Assert.False(NeteaseGamesGameInstaller.CanCommitFreshInstall(complete));
        complete.LatestEngineVersion = "202612011105";

        complete.ShaderAssembly = null;
        Assert.False(NeteaseGamesGameInstaller.CanCommitFreshInstall(complete));
        complete.ShaderAssembly = MakeAssembly("big_shader", "dx12_0");

        complete.IsRemoteListUnavailable = true;
        Assert.False(NeteaseGamesGameInstaller.CanCommitFreshInstall(complete));
    }
}
