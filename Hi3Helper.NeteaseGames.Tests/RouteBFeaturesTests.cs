using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Hi3Helper.NeteaseGames.Core;
using Hi3Helper.NeteaseGames.Core.Localization;
using Hi3Helper.NeteaseGames.Core.Management;
using Hi3Helper.NeteaseGames.Core.Management.Api;
using Hi3Helper.Plugin.Core.UI.Settings;
using Xunit;

namespace Hi3Helper.NeteaseGames.Tests;

public class RouteBFeaturesTests
{
    private static string CreateTempDir(string prefix)
    {
        string dir = Path.Combine(Path.GetTempPath(), $"sor_routeb_{prefix}_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Theory]
    [InlineData("zh-CN", NeteaseGamesLang.ZhCn)]
    [InlineData("zh_cn", NeteaseGamesLang.ZhCn)]
    [InlineData("zh-TW", NeteaseGamesLang.ZhTw)]
    [InlineData("zh-HK", NeteaseGamesLang.ZhTw)]
    [InlineData("zh-Hant", NeteaseGamesLang.ZhTw)]
    [InlineData("en-US", NeteaseGamesLang.EnUs)]
    [InlineData("ja-JP", NeteaseGamesLang.JaJp)]
    [InlineData("ko-KR", NeteaseGamesLang.KoKr)]
    [InlineData("fr-FR", NeteaseGamesLang.EnUs)]
    public void Localization_ResolvesFiveLanguagesAndReturnsTranslatedStrings(string locale, NeteaseGamesLang expected)
    {
        Assert.Equal(expected, NeteaseGamesLocalization.ResolveLanguage(locale));

        foreach (string key in new[]
                 {
                     "SoR.PluginName",
                     "SoR.PluginDesc",
                     "SoR.ZoneFullName.CN",
                     "SoR.ZoneDesc",
                     "Settings.PageTitle",
                     "Settings.AppearanceSection",
                     "Error.InsufficientDiskSpaceFmt"
                 })
        {
            string value = NeteaseGamesLocalization.Get(key, locale);
            Assert.NotEqual(key, value);
            Assert.False(string.IsNullOrWhiteSpace(value));
        }
    }

    [Theory]
    [InlineData("zh-CN", "zh_CN")]
    [InlineData("zh-TW", "zh_TW")]
    [InlineData("en-US", "en_US")]
    [InlineData("ja-JP", "ja_JP")]
    [InlineData("ko-KR", "ko_KR")]
    [InlineData("de-DE", "de_DE")]
    [InlineData("xx-YY", "zh_CN")]
    public void Localization_ResolvesNoticeLanguageCode(string locale, string expected)
    {
        Assert.Equal(expected, NeteaseGamesLocalization.ResolveNoticeLanguageCode(locale));
    }

    [Fact]
    public void GameSettingsStore_PersistsClampsAndBuildsLaunchArguments()
    {
        string root = CreateTempDir("settings");
        try
        {
            string path = Path.Combine(root, "settings.json");
            NeteaseGamesGameSettingsStore store = NeteaseGamesGameSettingsStore.CreateForPath(path);

            NeteaseGamesSettingsSnapshot defaults = store.GetSnapshot();
            Assert.Equal(NeteaseGamesGameSettingsStore.GraphicsApiDx12, defaults.GraphicsApi);
            Assert.True(defaults.PsoPrecache);
            Assert.True(defaults.UseStoredSession);
            Assert.Equal(NeteaseGamesDownloader.DefaultParallelism, defaults.DownloadParallelism);
            Assert.Equal(string.Empty, defaults.CustomBackground);

            Assert.Equal(
                NeteaseGamesGameLauncher.DefaultGameArguments,
                NeteaseGamesGameSettingsStore.BuildLaunchArguments(null, defaults));

            store.SetValue(NeteaseGamesGameSettingsStore.KeyGraphicsApi, "dx11");
            store.SetValue(NeteaseGamesGameSettingsStore.KeyPsoPrecache, "false");
            store.SetValue(NeteaseGamesGameSettingsStore.KeyUseStoredSession, "0");
            store.SetValue(NeteaseGamesGameSettingsStore.KeyParallelism, "99");
            store.SetValue(NeteaseGamesGameSettingsStore.KeyCustomBackground, "https://example.com/bg.jpg");
            store.Apply();

            NeteaseGamesGameSettingsStore reloaded = NeteaseGamesGameSettingsStore.CreateForPath(path);
            NeteaseGamesSettingsSnapshot saved = reloaded.GetSnapshot();
            Assert.Equal("dx11", saved.GraphicsApi);
            Assert.False(saved.PsoPrecache);
            Assert.False(saved.UseStoredSession);
            Assert.Equal(NeteaseGamesGameSettingsStore.MaxParallelism, saved.DownloadParallelism);
            Assert.Equal("https://example.com/bg.jpg", saved.CustomBackground);

            string args = NeteaseGamesGameSettingsStore.BuildLaunchArguments(null, saved);
            Assert.Contains("--use-pso-precache=0", args, StringComparison.Ordinal);
            Assert.Contains("--dx11", args, StringComparison.Ordinal);
            Assert.DoesNotContain("--dx12", args, StringComparison.Ordinal);

            // Explicit user override takes precedence.
            string overridden = NeteaseGamesGameSettingsStore.BuildLaunchArguments("--dx12 --use-pso-precache=1", saved);
            Assert.DoesNotContain("--dx11", overridden, StringComparison.Ordinal);
            Assert.DoesNotContain("--use-pso-precache=0", overridden, StringComparison.Ordinal);
            Assert.Contains("--dx12", overridden, StringComparison.Ordinal);
            Assert.Contains("--use-pso-precache=1", overridden, StringComparison.Ordinal);

            GameSettingsPage page = reloaded.BuildSettingsPage();
            Assert.Equal(3, page.Sections.Count);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void PerFileProgressTracker_PinsSingleFocusAndPromotesFifoWithoutOscillation()
    {
        long tick = 1000;
        List<(long Done, long Total)> emitted = [];
        NeteaseGamesPerFileProgressTracker tracker = new(
            emitter: (done, total) => emitted.Add((done, total)),
            clock: () => tick,
            throttleMs: 100);

        NeteaseGamesPerFileProgressTracker.TransferScope first = tracker.Begin(1000);
        NeteaseGamesPerFileProgressTracker.TransferScope second = tracker.Begin(500);

        first.Update(100);
        // Throttled update within 100ms is dropped unless forced.
        tick += 50;
        first.Update(200);
        Assert.Single(emitted);

        // Second concurrent file updates must NOT overwrite the pinned first file even after throttle elapses.
        tick += 150;
        second.Update(250);
        second.Update(400);
        Assert.Single(emitted);
        Assert.Equal((100, 1000), emitted[0]);

        tick += 60;
        first.Update(500);
        Assert.Equal(2, emitted.Count);
        Assert.Equal((500, 1000), emitted[1]);

        // Completing the pinned transfer emits 100% and promotes transfer #2 as focus.
        first.MarkCompleted();
        first.Dispose();
        Assert.Equal(3, emitted.Count);
        Assert.Equal((1000, 1000), emitted[2]);

        tick += 150;
        second.Update(450);
        Assert.Equal(4, emitted.Count);
        Assert.Equal((450, 500), emitted[3]);

        second.MarkCompleted();
        second.Dispose();
        Assert.Equal(5, emitted.Count);
        Assert.Equal((500, 500), emitted[4]);
    }

    [Fact]
    public void DownloadSpace_DirectoryLockIsExclusiveAndSpacePrecheckRejectsImpossibleSize()
    {
        string root = CreateTempDir("lock");
        try
        {
            using (FileStream first = NeteaseGamesDownloadSpace.AcquireDirectoryLock(root))
            {
                Assert.Throws<NeteaseGamesBusyException>(() =>
                    NeteaseGamesDownloadSpace.AcquireDirectoryLock(root.ToUpperInvariant() + Path.DirectorySeparatorChar));
            }

            // Lock can be re-acquired cleanly once disposed.
            using FileStream second = NeteaseGamesDownloadSpace.AcquireDirectoryLock(root);
            Assert.NotNull(second);

            // Impossible disk requirement throws localized IOException before starting download.
            Assert.Throws<IOException>(() =>
                NeteaseGamesDownloadSpace.EnsureSufficientDiskSpace(root, long.MaxValue / 2));

            NeteaseGamesDownloadPlan plan = new();
            plan.Items.Add(new NeteaseGamesDownloadItem
            {
                RelativePath = "a",
                TargetRelativePath = "a",
                ExpectedSize = 1024,
                StagedPath = Path.Combine(root, "staged_a")
            });

            long required = NeteaseGamesDownloadSpace.CalculateRequiredFreeBytes(plan, root);
            Assert.Equal(1024 + NeteaseGamesDownloadSpace.ReserveBytes, required);

            // Partially staged bytes reduce remaining required free space.
            File.WriteAllBytes(Path.Combine(root, "staged_a"), new byte[400]);
            long requiredAfterResume = NeteaseGamesDownloadSpace.CalculateRequiredFreeBytes(plan, root);
            Assert.Equal(624 + NeteaseGamesDownloadSpace.ReserveBytes, requiredAfterResume);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private sealed class Bad206ThenFullHandler(byte[] fullBody) : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            if (request.Headers.Range is not null)
            {
                // Return bogus 206 whose Content-Range starts at 0 instead of the requested offset.
                HttpResponseMessage bad = new(HttpStatusCode.PartialContent)
                {
                    Content = new ByteArrayContent(fullBody)
                };
                bad.Content.Headers.ContentRange = new ContentRangeHeaderValue(0, fullBody.Length - 1, fullBody.Length);
                return Task.FromResult(bad);
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(fullBody)
            });
        }
    }

    [Fact]
    public async Task Downloader_RejectsMismatchedHttp206ContentRangeAndRestartsCleanly()
    {
        string root = CreateTempDir("bad206");
        try
        {
            byte[] payload = Encoding.UTF8.GetBytes("0123456789ABCDEF");
            string staged = Path.Combine(root, "file.bin");
            await File.WriteAllBytesAsync(staged, payload[..6], TestContext.Current.CancellationToken);

            Bad206ThenFullHandler handler = new(payload);
            using HttpClient http = new(handler);
            NeteaseGamesDownloader downloader = new(http, ["https://mock.local/"]);

            NeteaseGamesDownloadItem item = new()
            {
                RelativePath = "file.bin",
                TargetRelativePath = "file.bin",
                ExpectedSize = payload.Length,
                ExpectedMd5 = Convert.ToHexStringLower(MD5.HashData(payload)),
                StagedPath = staged
            };

            bool ok = await downloader.DownloadAsync(item, null, TestContext.Current.CancellationToken);
            Assert.True(ok);
            Assert.Equal(2, handler.Calls);
            Assert.Equal(payload, await File.ReadAllBytesAsync(staged, TestContext.Current.CancellationToken));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void GameIntegrity_NullArgumentsReturnOneAndLocalChecksDetectCorruption()
    {
        Assert.Equal(NeteaseGamesGameIntegrity.ExitInvalidArguments,
            NeteaseGamesGameIntegrity.RunCheck(null, null));
        Assert.Equal(NeteaseGamesGameIntegrity.ExitInvalidArguments,
            NeteaseGamesGameIntegrity.RunRepair(string.Empty, null));

        string root = CreateTempDir("integrity");
        try
        {
            string exeDir = Path.Combine(root, "Engine", "Binaries", "Win64Release");
            string patchDir = Path.Combine(root, "LocalData", "Patch");
            Directory.CreateDirectory(exeDir);
            Directory.CreateDirectory(patchDir);
            File.WriteAllBytes(Path.Combine(exeDir, "ywzh.exe"), [1, 2, 3]);

            // Write all required files including a valid binary v4 ResourceExA.mpkinfo.
            File.WriteAllText(Path.Combine(patchDir, NeteaseGamesPaths.PatchMd5FileName), "20261205\n1\n2\n6929327\n");
            File.WriteAllText(Path.Combine(patchDir, NeteaseGamesPaths.PatchListFileName), "list");
            byte[] shaderListBytes = Encoding.UTF8.GetBytes("shader-cache-list");
            File.WriteAllBytes(Path.Combine(patchDir, NeteaseGamesContentEndpoints.ShaderCacheListFileName), shaderListBytes);
            string expectedMd5 = Convert.ToHexStringLower(MD5.HashData(shaderListBytes));
            File.WriteAllText(Path.Combine(patchDir, NeteaseGamesPaths.PackageVersionFileName), "6894654");
            File.WriteAllText(Path.Combine(patchDir, NeteaseGamesPaths.GameVersionFileName), "261120211740_e1149906e_s2-release_r0000_00000000");
            File.WriteAllText(Path.Combine(patchDir, NeteaseGamesPaths.PackageCheckFileName), "2109467858989182231");
            File.WriteAllText(Path.Combine(patchDir, NeteaseGamesPaths.LatestEngineVersionFileName), "202612011105");
            File.WriteAllBytes(Path.Combine(patchDir, NeteaseGamesBaseIndex.FileName), [0x53, 0x51, 0x4C, 0x69]);
            File.WriteAllBytes(Path.Combine(patchDir, NeteaseGamesGameInstaller.ShaderIndexFileName), [0x53, 0x51, 0x4C, 0x69]);
            using (FileStream fs = File.Create(Path.Combine(patchDir, NeteaseGamesPaths.ShaderBinaryIndexFileName)))
            {
                NeteaseGamesBinaryMpkInfo.Write(
                    fs,
                    [new NeteaseGamesBinaryMpkInfo.Entry("Shader/a.bin", 0, 16, 0)]);
            }
            File.WriteAllText(Path.Combine(patchDir, NeteaseGamesPaths.FenbaoModeFileName), "0");
            File.WriteAllText(Path.Combine(patchDir, NeteaseGamesPaths.PatchInfoFileName), "HEX_00");
            File.WriteAllText(Path.Combine(patchDir, NeteaseGamesPaths.DxModeFileName), "dx12");
            File.WriteAllText(Path.Combine(patchDir, NeteaseGamesPaths.CurDriverFileName), "dx12");

            List<NeteaseGamesIntegrityIssue> clean = NeteaseGamesGameIntegrity.VerifyLocalState(
                root, expectedPatchVersion: 6929327, expectedShaderListMd5: expectedMd5);
            Assert.Empty(clean);

            // Corrupt binary v4 ResourceExA.mpkinfo + create non-empty WAL -> both detected.
            string binPath = Path.Combine(patchDir, NeteaseGamesPaths.ShaderBinaryIndexFileName);
            byte[] raw = File.ReadAllBytes(binPath);
            raw[^1] ^= 0xFF;
            File.WriteAllBytes(binPath, raw);
            File.WriteAllBytes(Path.Combine(patchDir, NeteaseGamesBaseIndex.FileName + "-wal"), new byte[32]);

            List<NeteaseGamesIntegrityIssue> broken = NeteaseGamesGameIntegrity.VerifyLocalState(
                root, expectedPatchVersion: 6929327, expectedShaderListMd5: expectedMd5);
            Assert.Contains(broken, static i => i.Status == "corrupt_index");
            Assert.Contains(broken, static i => i.Status == "uncheckpointed_wal");

            string reportPath = Path.Combine(root, "reports", "integrity.json");
            NeteaseGamesGameIntegrity.WriteReportIfRequested(new NeteaseGamesIntegrityReport
            {
                Project = NeteaseGamesEndpoints.Project,
                Profile = "SeaOfRemnants",
                PatchVersion = 6929327,
                InstallPath = root,
                TotalFiles = 14,
                VerifiedFiles = 12,
                CorruptedFiles = broken.Count,
                Issues = broken
            }, reportPath);

            Assert.True(File.Exists(reportPath));
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(reportPath));
            Assert.Equal("h74", doc.RootElement.GetProperty("Project").GetString());
            Assert.Equal(2, doc.RootElement.GetProperty("Issues").GetArrayLength());
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void LoginState_ZeroReflectionJsonRoundTripsCleanly()
    {
        NeteaseGamesLoginState original = new()
        {
            AccessToken = "atk_123",
            RefreshToken = "rtk_456",
            IdToken = "jwt_789",
            UserName = "captain",
            SdkUid = "42"
        };

        string json = original.BuildLoginJson();
        NeteaseGamesLoginState? parsed = NeteaseGamesLoginState.TryParse(json);
        Assert.NotNull(parsed);
        Assert.Equal("atk_123", parsed!.AccessToken);
        Assert.Equal("rtk_456", parsed.RefreshToken);
        Assert.Equal("jwt_789", parsed.IdToken);
        Assert.Equal("captain", parsed.UserName);
        Assert.Equal("42", parsed.SdkUid);
    }

    [Fact]
    public void NoticeManifest_RespectsPreferredLanguageWithZhCnFallback()
    {
        const string xml = """
            <root>
              <AnnounceInfo>
                <AnnounceItem title="one:1">
                  <url title="zh_CN">https://h74.update.netease.com/game_notice/a_zh_CN</url>
                  <url title="en_US">https://h74.update.netease.com/game_notice/a_en_US</url>
                </AnnounceItem>
                <AnnounceItem title="one:2">
                  <url title="zh_CN">https://h74.update.netease.com/game_notice/b_zh_CN</url>
                </AnnounceItem>
              </AnnounceInfo>
            </root>
            """;

        List<NeteaseGamesLauncherApiNews.NoticeEntry> enEntries =
            NeteaseGamesLauncherApiNews.ParseManifest(xml, "en_US");
        Assert.Equal(2, enEntries.Count);
        Assert.Equal("https://h74.update.netease.com/game_notice/a_en_US", enEntries[0].Url);
        Assert.Equal("https://h74.update.netease.com/game_notice/b_zh_CN", enEntries[1].Url);
    }
}
