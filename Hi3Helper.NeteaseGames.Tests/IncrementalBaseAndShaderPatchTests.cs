using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Hi3Helper.NeteaseGames.Core;
using Hi3Helper.NeteaseGames.Core.Management;
using Xunit;

namespace Hi3Helper.NeteaseGames.Tests;

/// <summary>
///     Regression tests for v1.2.0 native incremental base-tier (<c>Patch*.mpk</c> + <c>Patch.mpkinfo</c>) and
///     shader-tier (<c>ResourceExA*.mpk</c> + <c>ResourceExA.patchinfo</c> + <c>ResourceExA.mpkinfo</c>) patching.
/// </summary>
public class IncrementalBaseAndShaderPatchTests
{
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
    public void ReadRows_RoundTripsAllFileRowsSkipsDirsAndRejectsActiveWal()
    {
        string dir = CreateScratchDir("readrows");
        try
        {
            string dbPath = Path.Combine(dir, NeteaseGamesBaseIndex.FileName);
            List<NeteaseGamesBaseIndexWriter.Row> input =
            [
                new("Char/player/base.skeleton", 2048, 3, 4096, 111111111111UL),
                new("essential", 512, 0, 0, 222222222222UL),
                new("Char/player", 0, 0, 0, 0, IsDirectory: true)
            ];

            using (FileStream fs = File.Create(dbPath))
            {
                NeteaseGamesBaseIndexWriter.Write(fs, NeteaseGamesBaseIndex.TableName, input,
                    [new KeyValuePair<string, string>("max_index", "3")]);
            }

            Dictionary<string, NeteaseGamesBaseIndexWriter.Row>? read =
                NeteaseGamesBaseIndex.ReadRows(dbPath, NeteaseGamesBaseIndex.TableName);

            Assert.NotNull(read);
            Assert.Equal(2, read!.Count);
            Assert.Equal(new NeteaseGamesBaseIndexWriter.Row("Char/player/base.skeleton", 2048, 3, 4096, 111111111111UL),
                read["Char/player/base.skeleton"]);
            Assert.Equal(new NeteaseGamesBaseIndexWriter.Row("essential", 512, 0, 0, 222222222222UL),
                read["essential"]);
            Assert.False(read.ContainsKey("Char/player"));

            // Uncheckpointed non-empty WAL must fail closed (return null).
            File.WriteAllBytes(dbPath + "-wal", new byte[64]);
            Assert.Null(NeteaseGamesBaseIndex.ReadRows(dbPath, NeteaseGamesBaseIndex.TableName));
        }
        finally
        {
            Cleanup(dir);
        }
    }

    [Fact]
    public void ChunkProviderMap_HandlesSameSizeHashChangeAndUnchangedBaseChunk()
    {
        NeteaseGamesBigPatchList baseList = new();
        baseList.Add(new NeteaseGamesBigChunk("big_common", "essential_1", 41833, ["essential"], 8525811440163283825UL));
        baseList.Add(new NeteaseGamesBigChunk("big_common", "unchanged_0", 1000, ["a/b"], 999999UL));

        NeteaseGamesBigPatchList line0 = new();
        // Same size and path, different hash (live 6936907 behavior for essential_1): must pick contentVersion!
        line0.Add(new NeteaseGamesBigChunk("big_common", "essential_1", 41833, ["essential"], 16867593809212544113UL));
        line0.Add(new NeteaseGamesBigChunk("big_common", "unchanged_0", 1000, ["a/b"], 999999UL));
        line0.Add(new NeteaseGamesBigChunk("big_common", "Char_739", 62750, ["Char/new"], 2554237556986535936UL));

        Dictionary<(string Section, string Name), string> provider =
            NeteaseGamesIncrementalPatcher.BuildChunkProviderMap(
                line0, baseList, contentVersion: "20261207201956842", baseVersion: "20261201054339348",
                normalizeToBigShader: false);

        Assert.Equal("20261207201956842", provider[("big_common", "essential_1")]);
        Assert.Equal("20261201054339348", provider[("big_common", "unchanged_0")]);
        Assert.Equal("20261207201956842", provider[("big_common", "Char_739")]);
    }

    [Fact]
    public void VerifyBaseTierCompletable_AllowsCompleteIncrementalPatchAndRejectsIncomplete()
    {
        NeteaseGamesPatchManifest manifest = new()
        {
            ContentVersion = "20261207201956842",
            PatchVersion = 6936907,
            BaseVersion = "20261201054339348",
            IsBigPatchOpen = true,
            BigPatchMd5 = "7951432060263885821"
        };
        NeteaseGamesLocalState local = new()
        {
            PatchVersion = 6929939,
            BigPatchMd5 = "342327029675528235"
        };

        NeteaseGamesDownloadPlan completePlan = new()
        {
            BaseIncrementalPatch = new NeteaseGamesIncrementalTierPlan
            {
                IsComplete = true,
                RemovedPaths = ["old/file"]
            }
        };
        // Should NOT throw when a complete incremental base patch is planned.
        NeteaseGamesGameInstaller.VerifyBaseTierCompletable(manifest, completePlan, local);

        NeteaseGamesDownloadPlan incompletePlan = new()
        {
            BaseIncrementalPatch = new NeteaseGamesIncrementalTierPlan
            {
                IsComplete = false,
                MissingResourceCount = 1,
                RemovedPaths = ["old/file"]
            }
        };
        Assert.Throws<NotSupportedException>(() =>
            NeteaseGamesGameInstaller.VerifyBaseTierCompletable(manifest, incompletePlan, local));
    }

    [Fact]
    public async Task IncrementalBaseAndShaderUpdate_EndToEnd_SlicesAppendsAndRebuildsIndexesCleanly()
    {
        string root = CreateScratchDir("inc-e2e");
        try
        {
            const string baseVer = "20261201054339348";
            const string oldCv = "20261206185233634";
            const string newCv = "20261207201956842";

            string binDir = Path.Combine(root, "Engine", "Binaries", "Win64Release");
            string cfgDir = Path.Combine(root, "Engine", "Config");
            string patchDir = Path.Combine(root, NeteaseGamesPaths.PatchDirectoryRelativePath);
            string docsDir = Path.Combine(root, NeteaseGamesPaths.DocumentsRelativePath);
            Directory.CreateDirectory(binDir);
            Directory.CreateDirectory(cfgDir);
            Directory.CreateDirectory(patchDir);
            Directory.CreateDirectory(docsDir);

            File.WriteAllBytes(Path.Combine(binDir, "ywzh.exe"), "exe"u8.ToArray());
            File.WriteAllText(Path.Combine(cfgDir, "Built.version"), "261204152013_254cc9fd3_s2-release");

            // Existing base shard (Patch.mpk) holds two files: unchanged + old essential.
            byte[] keepBaseBytes = Encoding.UTF8.GetBytes("KEEP_BASE_PAYLOAD_0001");
            byte[] oldEssentialBytes = Encoding.UTF8.GetBytes("OLD_ESSENTIAL_DATA");
            byte[] initialPatchShard = [.. keepBaseBytes, .. oldEssentialBytes];
            File.WriteAllBytes(Path.Combine(patchDir, "Patch.mpk"), initialPatchShard);

            using (FileStream fs = File.Create(Path.Combine(patchDir, NeteaseGamesBaseIndex.FileName)))
            {
                NeteaseGamesBaseIndexWriter.Write(fs, NeteaseGamesBaseIndex.TableName,
                [
                    new NeteaseGamesBaseIndexWriter.Row("Char/keep.bin", (uint)keepBaseBytes.Length, 0, 0, 1001UL),
                    new NeteaseGamesBaseIndexWriter.Row("essential", (uint)oldEssentialBytes.Length, 0, (uint)keepBaseBytes.Length, 2001UL),
                    new NeteaseGamesBaseIndexWriter.Row("Char", 0, 0, 0, 0, IsDirectory: true)
                ],
                [
                    new KeyValuePair<string, string>("max_index", "0"),
                    new KeyValuePair<string, string>("extra_mpkinfo_families", "[\"Patch1000.mpk\"]")
                ]);
            }

            // Existing shader shard (ResourceExA.mpk) holds 3 shaders: keep, old_binx, obsolete_removed.
            byte[] keepShaderBytes = Encoding.UTF8.GetBytes("KEEP_SHADER_1");
            byte[] oldBinxBytes = Encoding.UTF8.GetBytes("OLD_BINX_SHADER_BYTES!");
            byte[] obsoleteShaderBytes = Encoding.UTF8.GetBytes("OBSOLETE_SHADER");
            byte[] initialShaderShard = [.. keepShaderBytes, .. oldBinxBytes, .. obsoleteShaderBytes];
            File.WriteAllBytes(Path.Combine(patchDir, "ResourceExA.mpk"), initialShaderShard);

            using (FileStream fs = File.Create(Path.Combine(patchDir, NeteaseGamesGameInstaller.ShaderIndexFileName)))
            {
                NeteaseGamesBaseIndexWriter.Write(fs, NeteaseGamesBaseIndex.ShaderTableName,
                [
                    new NeteaseGamesBaseIndexWriter.Row("Shader/dx12/keep.bin", (uint)keepShaderBytes.Length, 0, 0, 5001UL),
                    new NeteaseGamesBaseIndexWriter.Row("Shader/dx12.binx", (uint)oldBinxBytes.Length, 0, (uint)keepShaderBytes.Length, 5002UL),
                    new NeteaseGamesBaseIndexWriter.Row("Shader/dx12/obsolete.bin", (uint)obsoleteShaderBytes.Length, 0, (uint)(keepShaderBytes.Length + oldBinxBytes.Length), 5003UL),
                    new NeteaseGamesBaseIndexWriter.Row("Shader", 0, 0, 0, 0, IsDirectory: true),
                    new NeteaseGamesBaseIndexWriter.Row("Shader/dx12", 0, 0, 0, 0, IsDirectory: true)
                ],
                [new KeyValuePair<string, string>("max_index", "0")]);
            }

            // Delta shard & existing old launcher record (6929939, old bigpatchmd5 & shadercachelistmd5).
            File.WriteAllBytes(Path.Combine(patchDir, "Patch1000.mpk"), new byte[64]);
            File.WriteAllText(Path.Combine(patchDir, NeteaseGamesContentEndpoints.ShaderCacheListFileName), "old-sh-list");
            File.WriteAllText(Path.Combine(patchDir, NeteaseGamesPaths.PatchListFileName), "old-patchlist");

            string oldPatchMd5 =
                $"{oldCv}\n14782442601612305514\n0\n6929939\n\n" +
                "{\"@metadata@\":{\"@base_version@\":\"20261201054339348\",\"@bigpatchmd5@\":342327029675528235,\"@bigpatchopen@\":true,\"@private_res_version@\":\"6929939\",\"@shadercachelistmd5@\":{\"shadercachelist_dx12.txt\":15494689971059174942}}}";
            NeteaseGamesLocalState.WriteLauncherRecord(patchDir, 6929939, oldPatchMd5, root);

            // Target round 6936907 payloads:
            // Base: Char/keep.bin unchanged; essential updated (same size, new hash); Char/added.bin added inside multi-file chunk!
            byte[] newEssentialBytes = Encoding.UTF8.GetBytes("NEW_ESSENTIAL_DATA");
            Assert.Equal(oldEssentialBytes.Length, newEssentialBytes.Length);
            byte[] addedBaseBytes = Encoding.UTF8.GetBytes("ADDED_BASE_ASSET_999");
            byte[] multiBaseChunk = [.. keepBaseBytes, .. addedBaseBytes]; // contains keep + added; only added must be sliced!

            // Shader: keep unchanged; obsolete removed; dx12.binx updated from base_version chunk; dx12.mapping added from contentVersion chunk!
            byte[] newBinxBytes = Encoding.UTF8.GetBytes("NEW_BINX_FROM_BASE_VER");
            byte[] fillerShaderBytes = Encoding.UTF8.GetBytes("FILLER");
            byte[] baseShaderChunk = [.. fillerShaderBytes, .. newBinxBytes]; // served ONLY under big_{baseVer}!
            byte[] newMappingBytes = Encoding.UTF8.GetBytes("NEW_DX12_MAPPING_DATA");

            string newPatchMd5 =
                $"{newCv}\n7310101958425823811\n0\n6936907\n\n" +
                "{\"@metadata@\":{\"@base_version@\":\"20261201054339348\",\"@bigpatchmd5@\":7951432060263885821,\"@bigpatchopen@\":true,\"@private_patch_version@\":\"6936907\",\"@private_res_version@\":\"6936907\",\"@private_script_version@\":\"6934678\",\"@shadercachelistmd5@\":{\"shadercachelist_dx12.txt\":14414157891627927872}}}";

            string newPatchListJson = $$"""
                {
                  "common": {
                    "Char/keep.bin": [1001, {{keepBaseBytes.Length}}],
                    "essential": [2002, {{newEssentialBytes.Length}}],
                    "Char/added.bin": [3001, {{addedBaseBytes.Length}}]
                  },
                  "mpk_script": {
                    "Patch1000.mpk": [77, 64]
                  },
                  "file_sections": ["common", "mpk_script"]
                }
                """;

            string baseBigPatchListJson = $$"""
                {
                  "big_common": {
                    "essential_1": [{{oldEssentialBytes.Length}}, ["essential"], 2001]
                  },
                  "file_sections": ["big_common"]
                }
                """;

            string newBigPatchListJson = $$"""
                {
                  "big_common": {
                    "essential_1": [{{newEssentialBytes.Length}}, ["essential"], 2002],
                    "Char_738": [{{multiBaseChunk.Length}}, ["Char/keep.bin", "Char/added.bin"], 9999]
                  },
                  "file_sections": ["big_common"]
                }
                """;

            string newShaderListJson = $$"""
                {
                  "file_list": {
                    "Shader/dx12/keep.bin": [5001, {{keepShaderBytes.Length}}],
                    "Shader/dx12/filler.bin": [5009, {{fillerShaderBytes.Length}}],
                    "Shader/dx12.binx": [6002, {{newBinxBytes.Length}}],
                    "Shader/dx12.mapping": [6003, {{newMappingBytes.Length}}]
                  }
                }
                """;

            // Notice Shader/dx12/filler.bin is in baseShaderChunk so chunk size is consistent; let's also include keep.bin in local rows?
            // Actually filler.bin is not in local rows, so it will also be sliced cleanly from baseShaderChunk!
            string baseBigShaderListJson = $$"""
                {
                  "big_file_list": {
                    "dx12_394": [{{baseShaderChunk.Length}}, ["Shader/dx12/filler.bin", "Shader/dx12.binx"], 18332041153802817591]
                  },
                  "file_sections": ["big_file_list"]
                }
                """;

            string newBigShaderListJson = $$"""
                {
                  "big_file_list": {
                    "dx12_394": [{{baseShaderChunk.Length}}, ["Shader/dx12/filler.bin", "Shader/dx12.binx"], 18332041153802817591],
                    "dx12_1101": [{{newMappingBytes.Length}}, ["Shader/dx12.mapping"], 3628864316297949532]
                  },
                  "file_sections": ["big_file_list"]
                }
                """;

            const string miniPackJson = """
                {
                  "current_version": "202612041623",
                  "engine_version": "261204152013_254cc9fd3_s2-release",
                  "loose_file_parent_dir": "loose_file/mini_pack_202612041623",
                  "download_info": []
                }
                """;

            Dictionary<string, byte[]> responses = new(StringComparer.OrdinalIgnoreCase)
            {
                ["/pl/" + NeteaseGamesEndpoints.MiniPackListName] = Encoding.UTF8.GetBytes(miniPackJson),
                ["/pl/" + NeteaseGamesEndpoints.PatchMd5ListName] = NeteaseGamesCrypto.EncryptHexEnvelope(Encoding.UTF8.GetBytes(newPatchMd5)),
                [$"/{newCv}/patchlist_windows64_normal_mpk.txt"] = Encoding.UTF8.GetBytes(newPatchListJson),
                [$"/{newCv}/shadercachelist_dx12.txt"] = Encoding.UTF8.GetBytes(newShaderListJson),
                [$"/big_{baseVer}/bigpatchlist_windows64_normal.txt"] = Encoding.UTF8.GetBytes(baseBigPatchListJson),
                [$"/big_{newCv}/bigpatchlist_windows64_normal.txt"] = Encoding.UTF8.GetBytes(newBigPatchListJson),
                [$"/big_{baseVer}/bigshadercachelist_dx12.txt"] = Encoding.UTF8.GetBytes(baseBigShaderListJson),
                [$"/big_{newCv}/bigshadercachelist_dx12.txt"] = Encoding.UTF8.GetBytes(newBigShaderListJson),
                // Chunks: essential_1 & Char_738 ONLY under newCv; dx12_394 ONLY under baseVer; dx12_1101 ONLY under newCv!
                [$"/big_{newCv}/big_common/essential_1"] = newEssentialBytes,
                [$"/big_{newCv}/big_common/Char_738"] = multiBaseChunk,
                [$"/big_{baseVer}/big_shader/dx12_394"] = baseShaderChunk,
                [$"/big_{newCv}/big_shader/dx12_1101"] = newMappingBytes
            };

            using FakePathHttpHandler handler = new(responses);
            using HttpClient httpClient = new(handler);
            NeteaseGamesGameManager manager = new(httpClient, "SoR-IncTest");
            NeteaseGamesGameInstaller installer = new(manager);
            try
            {
                manager.SetGamePath(root);
                await manager.ProbeRemoteVersionAsync(CancellationToken.None);

                NeteaseGamesDownloadPlan plan = await installer.BuildPlanAsync(
                    root, NeteaseGamesPlanMode.Update, CancellationToken.None);

                // 1. Both incremental plans must be complete and VerifyBaseTierCompletable must ALLOW the update!
                Assert.NotNull(plan.BaseIncrementalPatch);
                Assert.True(plan.BaseIncrementalPatch!.IsComplete);
                Assert.Equal(2, plan.BaseIncrementalPatch.Chunks.Count);
                Assert.NotNull(plan.ShaderIncrementalPatch);
                Assert.True(plan.ShaderIncrementalPatch!.IsComplete);
                Assert.Equal(2, plan.ShaderIncrementalPatch.Chunks.Count);
                Assert.Single(plan.ShaderIncrementalPatch.RemovedPaths);
                Assert.Equal("Shader/dx12/obsolete.bin", plan.ShaderIncrementalPatch.RemovedPaths[0]);

                NeteaseGamesGameInstaller.VerifyBaseTierCompletable(
                    manager.RemotePatchManifest, plan, NeteaseGamesLocalState.Read(root));

                // 2. Apply incremental base and shader patches.
                NeteaseGamesDownloader downloader = new(httpClient);
                string baseStaging = Path.Combine(patchDir, NeteaseGamesGameInstaller.BaseStagingDirectoryName);

                string? baseErr = await NeteaseGamesIncrementalPatcher.ApplyAsync(
                    plan.BaseIncrementalPatch, patchDir, baseStaging, downloader,
                    "[\"Patch1000.mpk\"]", progress: null, CancellationToken.None);
                Assert.Null(baseErr);

                string? shaderErr = await NeteaseGamesIncrementalPatcher.ApplyAsync(
                    plan.ShaderIncrementalPatch, patchDir, baseStaging, downloader,
                    extraMpkinfoFamilies: null, progress: null, CancellationToken.None);
                Assert.Null(shaderErr);

                // 3. Verify Patch.mpk & Patch.mpkinfo: old bytes untouched, new slices readable at exact offsets!
                byte[] updatedPatchShard = File.ReadAllBytes(Path.Combine(patchDir, "Patch.mpk"));
                Assert.Equal(initialPatchShard, updatedPatchShard[..initialPatchShard.Length]);

                Dictionary<string, NeteaseGamesBaseIndexWriter.Row>? updatedBaseRows =
                    NeteaseGamesBaseIndex.ReadRows(Path.Combine(patchDir, NeteaseGamesBaseIndex.FileName));
                Assert.NotNull(updatedBaseRows);
                Assert.Equal(3, updatedBaseRows!.Count);

                Assert.Equal(keepBaseBytes, Slice(updatedPatchShard, updatedBaseRows["Char/keep.bin"]));
                Assert.Equal(newEssentialBytes, Slice(updatedPatchShard, updatedBaseRows["essential"]));
                Assert.Equal(addedBaseBytes, Slice(updatedPatchShard, updatedBaseRows["Char/added.bin"]));
                Assert.Equal(2002UL, updatedBaseRows["essential"].Hash);
                Assert.Equal(3001UL, updatedBaseRows["Char/added.bin"].Hash);

                // 4. Verify ResourceExA.mpk, ResourceExA.patchinfo, and binary v4 ResourceExA.mpkinfo (with MD5)!
                byte[] updatedShaderShard = File.ReadAllBytes(Path.Combine(patchDir, "ResourceExA.mpk"));
                Assert.Equal(initialShaderShard, updatedShaderShard[..initialShaderShard.Length]);

                Dictionary<string, NeteaseGamesBaseIndexWriter.Row>? updatedShaderRows =
                    NeteaseGamesBaseIndex.ReadRows(
                        Path.Combine(patchDir, NeteaseGamesGameInstaller.ShaderIndexFileName),
                        NeteaseGamesBaseIndex.ShaderTableName);
                Assert.NotNull(updatedShaderRows);
                Assert.Equal(4, updatedShaderRows!.Count);
                Assert.False(updatedShaderRows.ContainsKey("Shader/dx12/obsolete.bin"));
                Assert.Equal(keepShaderBytes, Slice(updatedShaderShard, updatedShaderRows["Shader/dx12/keep.bin"]));
                Assert.Equal(newBinxBytes, Slice(updatedShaderShard, updatedShaderRows["Shader/dx12.binx"]));
                Assert.Equal(newMappingBytes, Slice(updatedShaderShard, updatedShaderRows["Shader/dx12.mapping"]));

                string binMpkInfoPath = Path.Combine(patchDir, NeteaseGamesPaths.ShaderBinaryIndexFileName);
                Dictionary<ulong, NeteaseGamesBinaryMpkInfo.RawEntry>? parsedBin =
                    NeteaseGamesBinaryMpkInfo.Parse(File.ReadAllBytes(binMpkInfoPath));
                Assert.NotNull(parsedBin);
                Assert.Equal(4, parsedBin!.Values.Count(static e => !e.IsDirectory));

                Assert.True(NeteaseGamesBinaryMpkInfo.TryReadFileFromArchive(
                    binMpkInfoPath, patchDir, "ResourceExA", "Shader/dx12.binx", out byte[] readBinx));
                Assert.Equal(newBinxBytes, readBinx);

                Assert.True(NeteaseGamesBinaryMpkInfo.TryReadFileFromArchive(
                    binMpkInfoPath, patchDir, "ResourceExA", "Shader/dx12.mapping", out byte[] readMapping));
                Assert.Equal(newMappingBytes, readMapping);

                Assert.False(NeteaseGamesBinaryMpkInfo.TryReadFileFromArchive(
                    binMpkInfoPath, patchDir, "ResourceExA", "Shader/dx12/obsolete.bin", out _));

                // 5. Idempotency: re-running BuildPlanAsync before committing patchmd5 must see 0 changed chunks!
                NeteaseGamesDownloadPlan retryPlan = await installer.BuildPlanAsync(
                    root, NeteaseGamesPlanMode.Update, CancellationToken.None);
                Assert.NotNull(retryPlan.BaseIncrementalPatch);
                Assert.Empty(retryPlan.BaseIncrementalPatch!.Chunks);
                Assert.NotNull(retryPlan.ShaderIncrementalPatch);
                Assert.Empty(retryPlan.ShaderIncrementalPatch!.Chunks);
                Assert.Empty(retryPlan.ShaderIncrementalPatch.RemovedPaths);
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

    private static byte[] Slice(byte[] shard, NeteaseGamesBaseIndexWriter.Row row)
        => shard.AsSpan((int)row.Offset, (int)row.Size).ToArray();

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
