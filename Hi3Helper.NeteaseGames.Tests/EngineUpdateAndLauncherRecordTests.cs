using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Hi3Helper.NeteaseGames.Core;
using Hi3Helper.NeteaseGames.Core.Management;
using Xunit;

namespace Hi3Helper.NeteaseGames.Tests;

/// <summary>
///     Regression tests for v1.1.2 fixes:
///     <list type="number">
///         <item><c>patchmd5_windows64_normal.txt</c> must preserve the blank 5th line (<c>\n\n{</c>) and quoted JSON version fields.</item>
///         <item><see cref="NeteaseGamesGameManager.HasUpdate"/> must report <c>true</c> for engine-only mini-pack updates.</item>
///         <item><see cref="NeteaseGamesGameInstaller"/> must diff engine files by local <c>Engine\md5_engine.txt</c> hash (catching same-size changed files) and <see cref="NeteaseGamesUpdateApplier"/> must refresh engine bookkeeping.</item>
///     </list>
/// </summary>
public class EngineUpdateAndLauncherRecordTests
{
    private const string LiveS2PatchMd5 =
        "20261206185233634\n" +
        "17673179667891668989\n" +
        "0\n" +
        "6929939\n" +
        "\n" +
        "{\"@metadata@\":{\"@base_version@\":\"20261124193524148\",\"@bigpatchmd5@\":123456789,\"@bigpatchopen@\":true,\"@private_patch_version@\":\"6929939\",\"@private_res_version@\":\"6929939\",\"@private_script_version@\":\"6929939\",\"@shadercachelistmd5@\":{\"shadercachelist_dx12.txt\":987654321}},\"normal\":{\"latest_pkgversion\":5282637}}";

    private static string CreateScratchDir(string prefix)
    {
        string dir = Path.Combine(AppContext.BaseDirectory, "scratch", $"{prefix}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void Cleanup(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (IOException)
        {
            // Best effort scratch cleanup.
        }
    }

    [Fact]
    public void BuildLauncherRecord_PreservesBlankLineBeforeJsonBodyVerbatim()
    {
        string record = NeteaseGamesLocalState.BuildLauncherRecord(LiveS2PatchMd5, 6929939);

        // Must match official OB_patchmd5_windows64_normal.txt byte-for-byte (including the empty line 4).
        Assert.Equal(LiveS2PatchMd5, record);

        string[] lines = record.Split('\n');
        Assert.Equal(6, lines.Length);
        Assert.Equal("20261206185233634", lines[0]);
        Assert.Equal("17673179667891668989", lines[1]);
        Assert.Equal("0", lines[2]);
        Assert.Equal("6929939", lines[3]);
        Assert.Equal(string.Empty, lines[4]);
        Assert.StartsWith("{", lines[5], StringComparison.Ordinal);
    }

    [Fact]
    public void BuildLauncherRecord_InsertsBlankLineEvenWhenInputOmittedIt()
    {
        const string compactManifest =
            "20261206185233634\n" +
            "17673179667891668989\n" +
            "0\n" +
            "6929939\n" +
            "{\"@metadata@\":{\"@private_res_version@\":\"6929939\"}}";

        string record = NeteaseGamesLocalState.BuildLauncherRecord(compactManifest, 6929939);
        Assert.Contains("\n6929939\n\n{", record, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildLauncherRecord_PreservesDistinctScriptVersionWhenVersionMatches()
    {
        // Observed on live Nov-28 round: @private_res_version@ = "6867062", @private_script_version@ = "6867089".
        const string splitManifest =
            "20261128120000000\n" +
            "999999999999999999\n" +
            "0\n" +
            "6867062\n" +
            "\n" +
            "{\"@metadata@\":{\"@private_res_version@\":\"6867062\",\"@private_patch_version@\":\"6867062\",\"@private_script_version@\":\"6867089\"}}";

        string record = NeteaseGamesLocalState.BuildLauncherRecord(splitManifest, 6867062);

        Assert.Equal(splitManifest, record);
        Assert.Contains("\"@private_script_version@\":\"6867089\"", record, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildLauncherRecord_RewritesQuotedVersionFieldsWhenOverridden()
    {
        string record = NeteaseGamesLocalState.BuildLauncherRecord(LiveS2PatchMd5, 7000123);

        Assert.Contains("\n7000123\n\n{", record, StringComparison.Ordinal);
        Assert.Contains("\"@private_res_version@\":\"7000123\"", record, StringComparison.Ordinal);
        Assert.Contains("\"@private_patch_version@\":\"7000123\"", record, StringComparison.Ordinal);
        Assert.Contains("\"@private_script_version@\":\"7000123\"", record, StringComparison.Ordinal);
        Assert.Equal(7000123, NeteaseGamesLocalState.ReadPatchMd5Version(record));
    }

    [Fact]
    public void NeedsEngineFileDownload_DetectsSameSizeHashChangesAndMissingManifest()
    {
        string dir = CreateScratchDir("eng-diff");
        try
        {
            string builtPath = Path.Combine(dir, "Built.version");
            File.WriteAllBytes(builtPath, new byte[33]);

            const string targetRel = "Engine/Config/Built.version";
            NeteaseGamesEngineFile localOld = new(@"Config\Built.version.1", 1688325835023588346UL, 33);
            NeteaseGamesEngineFile remoteNew = new(@"Config\Built.version.1", 633997653883739926UL, 33);
            NeteaseGamesEngineFile remoteSame = new(@"Config\Built.version.1", 1688325835023588346UL, 33);

            Dictionary<string, NeteaseGamesEngineFile> localMap = new(StringComparer.OrdinalIgnoreCase)
            {
                [targetRel] = localOld
            };

            // Same size + different hash during engine update => MUST download.
            Assert.True(NeteaseGamesGameInstaller.NeedsEngineFileDownload(
                builtPath, targetRel, remoteNew, engineMissing: false, isEngineUpdate: true, verifyOnDisk: false, localMap));

            // Same size + same hash during engine update => skip.
            Assert.False(NeteaseGamesGameInstaller.NeedsEngineFileDownload(
                builtPath, targetRel, remoteSame, engineMissing: false, isEngineUpdate: true, verifyOnDisk: false, localMap));

            // Missing local md5_engine.txt => conservatively download.
            Assert.True(NeteaseGamesGameInstaller.NeedsEngineFileDownload(
                builtPath, targetRel, remoteSame, engineMissing: false, isEngineUpdate: true, verifyOnDisk: false,
                localEngineManifest: new Dictionary<string, NeteaseGamesEngineFile>(StringComparer.OrdinalIgnoreCase)));

            // Non-update (e.g. fresh install resume) with matching disk size => skip.
            Assert.False(NeteaseGamesGameInstaller.NeedsEngineFileDownload(
                builtPath, targetRel, remoteNew, engineMissing: false, isEngineUpdate: false, verifyOnDisk: false,
                localEngineManifest: null));
        }
        finally
        {
            Cleanup(dir);
        }
    }

    [Fact]
    public async Task EngineOnlyUpdate_EndToEnd_DetectsPlansAppliesAndRefreshesBookkeeping()
    {
        string root = CreateScratchDir("eng-e2e");
        try
        {
            const string oldEngineVer = "261120211740_e1149906e_s2-release";
            const string newEngineVer = "261204152013_254cc9fd3_s2-release";
            const string oldDumpConfig = """{"Conditions":{"package_version":"6894654"}}""";
            const string newDumpConfig = """{"Conditions":{"package_version":"6921544"}}""";
            Assert.Equal(oldEngineVer.Length, newEngineVer.Length);
            Assert.Equal(oldDumpConfig.Length, newDumpConfig.Length);

            byte[] unchangedBytes = Encoding.UTF8.GetBytes("unchanged-binary-payload-v1");
            byte[] oldExeBytes = Encoding.UTF8.GetBytes("old-ywzh-exe");
            byte[] newExeBytes = Encoding.UTF8.GetBytes("new-ywzh-exe-longer-build");
            byte[] oldPkgResBytes = Encoding.UTF8.GetBytes("old-pkg-res-12904");
            byte[] newPkgResBytes = Encoding.UTF8.GetBytes("new-pkg-res-1290");

            string oldMd5Engine = string.Join('\n',
                $@"Binaries\Win64Release\unchanged.dll.1 111111111111111111 {unchangedBytes.Length}",
                $@"Binaries\Win64Release\ywzh.exe.1 222222222222222222 {oldExeBytes.Length}",
                $@"Config\Built.version.1 1688325835023588346 {oldEngineVer.Length}",
                $@"Binaries\Win64Release\dump.config.1 6166442417065667294 {oldDumpConfig.Length}",
                $@"used_del_dir\mpk_res\package_resource.info.1 2109467858989182231 {oldPkgResBytes.Length}");

            string newMd5Engine = string.Join('\n',
                $@"Binaries\Win64Release\unchanged.dll.1 111111111111111111 {unchangedBytes.Length}",
                $@"Binaries\Win64Release\ywzh.exe.1 333333333333333333 {newExeBytes.Length}",
                $@"Config\Built.version.1 633997653883739926 {newEngineVer.Length}",
                $@"Binaries\Win64Release\dump.config.1 9454789881457081718 {newDumpConfig.Length}",
                $@"used_del_dir\mpk_res\package_resource.info.1 15650780691801505076 {newPkgResBytes.Length}");

            // Populate existing installed game on disk at mini_pack_202612011105 + patch 6929939.
            string binDir = Path.Combine(root, "Engine", "Binaries", "Win64Release");
            string cfgDir = Path.Combine(root, "Engine", "Config");
            string patchDir = Path.Combine(root, NeteaseGamesPaths.PatchDirectoryRelativePath);
            string docsDir = Path.Combine(root, NeteaseGamesPaths.DocumentsRelativePath);
            Directory.CreateDirectory(binDir);
            Directory.CreateDirectory(cfgDir);
            Directory.CreateDirectory(patchDir);
            Directory.CreateDirectory(docsDir);

            File.WriteAllBytes(Path.Combine(binDir, "unchanged.dll"), unchangedBytes);
            File.WriteAllBytes(Path.Combine(binDir, "ywzh.exe"), oldExeBytes);
            File.WriteAllText(Path.Combine(cfgDir, "Built.version"), oldEngineVer);
            File.WriteAllText(Path.Combine(binDir, "dump.config"), oldDumpConfig);
            File.WriteAllBytes(Path.Combine(root, "package_resource.info"), oldPkgResBytes);
            File.WriteAllText(Path.Combine(root, NeteaseGamesPaths.EngineMd5RelativePath), oldMd5Engine);

            // Delta shard & side files already up-to-date at 6929939.
            File.WriteAllBytes(Path.Combine(patchDir, "Patch1000.mpk"), new byte[128]);
            File.WriteAllText(Path.Combine(patchDir, NeteaseGamesContentEndpoints.ShaderCacheListFileName), "shader-list");
            File.WriteAllText(Path.Combine(patchDir, NeteaseGamesPaths.PackageVersionFileName), "6894654");
            File.WriteAllText(Path.Combine(patchDir, NeteaseGamesPaths.PackageCheckFileName), "2109467858989182231");
            File.WriteAllText(Path.Combine(patchDir, NeteaseGamesPaths.LatestEngineVersionFileName), "202612011105");
            File.WriteAllText(Path.Combine(patchDir, NeteaseGamesPaths.GameVersionFileName),
                "CN_windows_e1149906e_6894654_6929939");
            File.WriteAllText(Path.Combine(patchDir, NeteaseGamesPaths.VersionDataFileName),
                """{"package_version": 6894654, "patch_version": "6929939"}""");
            File.WriteAllText(Path.Combine(docsDir, NeteaseGamesPaths.VersionDataFileName),
                """{"package_version": 6894654, "patch_version": "6929939", "shader_version": "keep-me"}""");
            NeteaseGamesLocalState.WriteLauncherRecord(patchDir, 6929939, LiveS2PatchMd5, root);

            const string miniPackJson = """
                {
                  "current_version": "202612041623",
                  "engine_version": "261204152013_254cc9fd3_s2-release",
                  "loose_file_parent_dir": "loose_file/mini_pack_202612041623",
                  "parent_dir": "mini_pack_202612041623",
                  "data_name": "mini_pack",
                  "download_info": []
                }
                """;
            const string remotePatchListJson = """
                {
                  "mpk_medium": { "Patch1000.mpk": [42, 128] },
                  "file_sections": ["mpk_medium"]
                }
                """;

            byte[] encryptedPatchMd5 = NeteaseGamesCrypto.EncryptHexEnvelope(Encoding.UTF8.GetBytes(LiveS2PatchMd5));
            Dictionary<string, byte[]> responses = new(StringComparer.OrdinalIgnoreCase)
            {
                ["/pl/" + NeteaseGamesEndpoints.MiniPackListName] = Encoding.UTF8.GetBytes(miniPackJson),
                ["/pl/" + NeteaseGamesEndpoints.PatchMd5ListName] = encryptedPatchMd5,
                ["/20261206185233634/patchlist_windows64_normal_mpk.txt"] = Encoding.UTF8.GetBytes(remotePatchListJson),
                ["/loose_file/mini_pack_202612041623/md5_engine.txt"] = Encoding.UTF8.GetBytes(newMd5Engine),
                ["/loose_file/mini_pack_202612041623/Binaries/Win64Release/ywzh.exe.1"] = newExeBytes,
                ["/loose_file/mini_pack_202612041623/Config/Built.version.1"] = Encoding.UTF8.GetBytes(newEngineVer),
                ["/loose_file/mini_pack_202612041623/Binaries/Win64Release/dump.config.1"] = Encoding.UTF8.GetBytes(newDumpConfig),
                ["/loose_file/mini_pack_202612041623/used_del_dir/mpk_res/package_resource.info.1"] = newPkgResBytes
            };

            using FakePathHttpHandler handler = new(responses);
            using HttpClient httpClient = new(handler);
            NeteaseGamesGameManager manager = new(httpClient, "SoR-Test");
            NeteaseGamesGameInstaller installer = new(manager);
            try
            {
            manager.SetGamePath(root);
            await manager.ProbeRemoteVersionAsync(CancellationToken.None);

            // 1. Engine-only update must flip HasUpdate = true even when patch versions match (6929939 == 6929939).
            Assert.True(manager.HasEngineUpdate);
            manager.IsGameHasUpdate(out bool hasUpdateBefore);
            Assert.True(hasUpdateBefore);

            // 2. BuildPlanAsync must queue ONLY the 4 changed files (including same-size Built.version & dump.config)
            //    plus Engine\md5_engine.txt, and skip unchanged.dll.
            NeteaseGamesDownloadPlan plan = await installer.BuildPlanAsync(
                root, NeteaseGamesPlanMode.Update, CancellationToken.None);

            Assert.True(plan.HasEngineUpdate);
            Assert.Equal("202612041623", plan.LatestEngineVersion);
            Assert.Equal(newEngineVer, plan.EngineVersion);
            Assert.Equal("15650780691801505076", plan.PackageCheck);

            string[] plannedTargets = plan.Items
                .Select(static i => i.TargetRelativePath.Replace('\\', '/'))
                .OrderBy(static p => p, StringComparer.OrdinalIgnoreCase)
                .ToArray();

            Assert.Equal(
                [
                    "Engine/Binaries/Win64Release/dump.config",
                    "Engine/Binaries/Win64Release/ywzh.exe",
                    "Engine/Config/Built.version",
                    "Engine/md5_engine.txt",
                    "package_resource.info"
                ],
                plannedTargets);

            // 3. ApplyAsync downloads, replaces files, and updates all engine-derived bookkeeping.
            NeteaseGamesDownloader downloader = new(httpClient);
            NeteaseGamesApplyResult result = await NeteaseGamesUpdateApplier.ApplyAsync(
                httpClient, root, plan, downloader, progress: null, CancellationToken.None);
            Assert.True(result.IsSuccess, $"ApplyAsync failed at: {result.FailedPath}");

            Assert.Equal(unchangedBytes, File.ReadAllBytes(Path.Combine(binDir, "unchanged.dll")));
            Assert.Equal(newExeBytes, File.ReadAllBytes(Path.Combine(binDir, "ywzh.exe")));
            Assert.Equal(newEngineVer, File.ReadAllText(Path.Combine(cfgDir, "Built.version")));
            Assert.Equal(newDumpConfig, File.ReadAllText(Path.Combine(binDir, "dump.config")));
            Assert.Equal(newPkgResBytes, File.ReadAllBytes(Path.Combine(root, "package_resource.info")));
            Assert.Equal(newMd5Engine, File.ReadAllText(Path.Combine(root, NeteaseGamesPaths.EngineMd5RelativePath)));

            Assert.Equal("202612041623",
                File.ReadAllText(Path.Combine(patchDir, NeteaseGamesPaths.LatestEngineVersionFileName)).Trim());
            Assert.Equal("6921544",
                File.ReadAllText(Path.Combine(patchDir, NeteaseGamesPaths.PackageVersionFileName)).Trim());
            Assert.Equal("15650780691801505076",
                File.ReadAllText(Path.Combine(patchDir, NeteaseGamesPaths.PackageCheckFileName)).Trim());
            Assert.Equal("CN_windows_254cc9fd3_6921544_6929939",
                File.ReadAllText(Path.Combine(patchDir, NeteaseGamesPaths.GameVersionFileName)).Trim());

            using (JsonDocument patchVerDoc = JsonDocument.Parse(
                       File.ReadAllText(Path.Combine(patchDir, NeteaseGamesPaths.VersionDataFileName))))
            {
                Assert.Equal(6921544, patchVerDoc.RootElement.GetProperty("package_version").GetInt64());
                Assert.Equal("6929939", patchVerDoc.RootElement.GetProperty("patch_version").GetString());
            }

            using (JsonDocument docsVerDoc = JsonDocument.Parse(
                       File.ReadAllText(Path.Combine(docsDir, NeteaseGamesPaths.VersionDataFileName))))
            {
                Assert.Equal(6921544, docsVerDoc.RootElement.GetProperty("package_version").GetInt64());
                Assert.Equal("6929939", docsVerDoc.RootElement.GetProperty("patch_version").GetString());
                Assert.Equal("keep-me", docsVerDoc.RootElement.GetProperty("shader_version").GetString());
            }

            // patchmd5_windows64_normal.txt must retain its blank line 4 verbatim.
            byte[] writtenPatchMd5 = File.ReadAllBytes(Path.Combine(patchDir, NeteaseGamesPaths.PatchMd5FileName));
            string decryptedPatchMd5 = Encoding.UTF8.GetString(NeteaseGamesCrypto.DecryptHexEnvelope(writtenPatchMd5));
            Assert.Equal(LiveS2PatchMd5, decryptedPatchMd5);

            // 4. Re-probing local state after apply clears HasEngineUpdate and HasUpdate.
            manager.SetGamePath(root);
            manager.EnsureLocalVersionProbed();
            Assert.False(manager.HasEngineUpdate);
            manager.IsGameHasUpdate(out bool hasUpdateAfter);
            Assert.False(hasUpdateAfter);
            }
            finally
            {
                installer.Dispose();
                manager.Dispose();
            }
        }
        finally
        {
            Cleanup(root);
        }
    }

    private sealed class FakePathHttpHandler(Dictionary<string, byte[]> responses) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string path = request.RequestUri?.AbsolutePath ?? string.Empty;
            if (responses.TryGetValue(path, out byte[]? payload))
            {
                HttpResponseMessage response = new(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(payload)
                };
                response.Content.Headers.ContentLength = payload.Length;
                return Task.FromResult(response);
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }
}
