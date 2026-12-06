using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Hi3Helper.NeteaseGames.Core.Localization;
using Hi3Helper.Plugin.Core;
using Microsoft.Extensions.Logging;

namespace Hi3Helper.NeteaseGames.Core.Management;

/// <summary>
///     Full installation integrity verification and targeted repair service shared by NetEase plugins (exposed via
///     unmanaged <c>CheckGameIntegrity</c> / <c>RepairGame</c> exports).
/// </summary>
public static class NeteaseGamesGameIntegrity
{
    public const int ExitOk                = 0;
    public const int ExitInvalidArguments  = 1;
    public const int ExitIssuesFound       = 2;
    public const int ExitBusyOrRunning     = 3;
    public const int ExitNetworkOrManifest = 4;
    public const int ExitInternalError     = -1;

    /// <summary>
    ///     Runs an end-to-end integrity check on <paramref name="installPath"/> against the live NetEase manifests
    ///     (engine files, delta shards &amp; indexes, base tier shards, shader binary v4 &amp; SQLite indexes, and
    ///     vendor bookkeeping) and atomically writes an optional JSON report.
    /// </summary>
    public static int RunCheck(string? installPath, string? reportPath, string? profileKey = null)
    {
        if (string.IsNullOrWhiteSpace(installPath) || !Directory.Exists(installPath))
        {
            return ExitInvalidArguments;
        }

        try
        {
            return RunCheckAsync(installPath, reportPath, profileKey, CancellationToken.None)
                .GetAwaiter().GetResult();
        }
        catch (NeteaseGamesBusyException ex)
        {
            SharedStatic.InstanceLogger?.LogWarning("[NeteaseGamesIntegrity] Busy/running: {Msg}", ex.Message);
            return ExitBusyOrRunning;
        }
        catch (IOException ex)
        {
            SharedStatic.InstanceLogger?.LogError("[NeteaseGamesIntegrity] Check I/O failure: {Msg}", ex.Message);
            return ExitNetworkOrManifest;
        }
        catch (Exception ex)
        {
            SharedStatic.InstanceLogger?.LogError("[NeteaseGamesIntegrity] Check failed: {Ex}", ex);
            return ExitInternalError;
        }
    }

    /// <summary>
    ///     Checks <paramref name="installPath"/> and repairs missing or corrupted engine/delta/side files using the
    ///     installer's repair pipeline, then re-verifies and writes an optional JSON report.
    /// </summary>
    public static int RunRepair(string? installPath, string? reportPath, string? profileKey = null)
    {
        if (string.IsNullOrWhiteSpace(installPath) || !Directory.Exists(installPath))
        {
            return ExitInvalidArguments;
        }

        try
        {
            return RunRepairAsync(installPath, reportPath, profileKey, CancellationToken.None)
                .GetAwaiter().GetResult();
        }
        catch (NeteaseGamesBusyException ex)
        {
            SharedStatic.InstanceLogger?.LogWarning("[NeteaseGamesIntegrity] Busy/running: {Msg}", ex.Message);
            return ExitBusyOrRunning;
        }
        catch (IOException ex)
        {
            SharedStatic.InstanceLogger?.LogError("[NeteaseGamesIntegrity] Repair I/O failure: {Msg}", ex.Message);
            return ExitNetworkOrManifest;
        }
        catch (Exception ex)
        {
            SharedStatic.InstanceLogger?.LogError("[NeteaseGamesIntegrity] Repair failed: {Ex}", ex);
            return ExitInternalError;
        }
    }

    /// <summary>
    ///     Performs offline local-state integrity checks (base shard bounds, binary v4 <c>ResourceExA.mpkinfo</c>
    ///     MD5, SQLite WAL cleanliness, shader cache list MD5, and required vendor bookkeeping files).
    /// </summary>
    public static List<NeteaseGamesIntegrityIssue> VerifyLocalState(
        string installPath,
        long expectedPatchVersion = 0,
        string? expectedShaderListMd5 = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(installPath);

        List<NeteaseGamesIntegrityIssue> issues = [];
        string patchDirectory = Path.Combine(installPath, NeteaseGamesPaths.PatchDirectoryRelativePath);

        string exePath = Path.Combine(installPath, NeteaseGamesPaths.GameExecutableRelativePath);
        if (!File.Exists(exePath))
        {
            issues.Add(new NeteaseGamesIntegrityIssue
            {
                Category     = "engine",
                RelativePath = NeteaseGamesPaths.GameExecutableRelativePath.Replace('\\', '/'),
                Status       = "missing",
                ExpectedSize = -1,
                ActualSize   = -1
            });
        }

        string[] requiredPatchFiles =
        [
            NeteaseGamesPaths.PatchMd5FileName,
            NeteaseGamesPaths.PatchListFileName,
            NeteaseGamesContentEndpoints.ShaderCacheListFileName,
            NeteaseGamesPaths.PackageVersionFileName,
            NeteaseGamesPaths.GameVersionFileName,
            NeteaseGamesPaths.PackageCheckFileName,
            NeteaseGamesPaths.LatestEngineVersionFileName,
            NeteaseGamesBaseIndex.FileName,
            NeteaseGamesGameInstaller.ShaderIndexFileName,
            NeteaseGamesPaths.ShaderBinaryIndexFileName,
            NeteaseGamesPaths.FenbaoModeFileName,
            NeteaseGamesPaths.PatchInfoFileName,
            NeteaseGamesPaths.DxModeFileName,
            NeteaseGamesPaths.CurDriverFileName
        ];

        foreach (string name in requiredPatchFiles)
        {
            string full = Path.Combine(patchDirectory, name);
            if (!File.Exists(full))
            {
                issues.Add(new NeteaseGamesIntegrityIssue
                {
                    Category     = "state",
                    RelativePath = $"LocalData/Patch/{name}",
                    Status       = "missing",
                    ExpectedSize = -1,
                    ActualSize   = -1
                });
            }
        }

        // Validate binary v4 shader index header + 16-byte MD5 trailer.
        string shaderBinPath = Path.Combine(patchDirectory, NeteaseGamesPaths.ShaderBinaryIndexFileName);
        if (File.Exists(shaderBinPath))
        {
            try
            {
                byte[] bytes = File.ReadAllBytes(shaderBinPath);
                if (NeteaseGamesBinaryMpkInfo.Parse(bytes) is null)
                {
                    issues.Add(new NeteaseGamesIntegrityIssue
                    {
                        Category     = "shader",
                        RelativePath = $"LocalData/Patch/{NeteaseGamesPaths.ShaderBinaryIndexFileName}",
                        Status       = "corrupt_index",
                        ExpectedSize = -1,
                        ActualSize   = bytes.Length
                    });
                }
            }
            catch (IOException)
            {
                issues.Add(new NeteaseGamesIntegrityIssue
                {
                    Category     = "shader",
                    RelativePath = $"LocalData/Patch/{NeteaseGamesPaths.ShaderBinaryIndexFileName}",
                    Status       = "unreadable",
                    ExpectedSize = -1,
                    ActualSize   = -1
                });
            }
        }

        // Verify SQLite indexes have no uncheckpointed WAL files.
        foreach (string dbName in new[] { NeteaseGamesBaseIndex.FileName, NeteaseGamesGameInstaller.ShaderIndexFileName })
        {
            string walPath = Path.Combine(patchDirectory, dbName + "-wal");
            if (File.Exists(walPath))
            {
                long walLen = new FileInfo(walPath).Length;
                if (walLen > 0)
                {
                    issues.Add(new NeteaseGamesIntegrityIssue
                    {
                        Category     = "state",
                        RelativePath = $"LocalData/Patch/{dbName}-wal",
                        Status       = "uncheckpointed_wal",
                        ExpectedSize = 0,
                        ActualSize   = walLen
                    });
                }
            }
        }

        // Verify base tier shard files against Patch.mpkinfo payload bounds.
        foreach (string brokenShard in NeteaseGamesGameInstaller.FindTruncatedBaseShards(installPath))
        {
            string shardPath = Path.Combine(patchDirectory, brokenShard);
            bool exists = File.Exists(shardPath);
            issues.Add(new NeteaseGamesIntegrityIssue
            {
                Category     = "base",
                RelativePath = $"LocalData/Patch/{brokenShard}",
                Status       = exists ? "truncated" : "missing",
                ExpectedSize = -1,
                ActualSize   = exists ? new FileInfo(shardPath).Length : -1
            });
        }

        // Verify shadercachelist_dx12.txt MD5 when announced by the remote manifest.
        if (!string.IsNullOrWhiteSpace(expectedShaderListMd5))
        {
            string shaderListPath = Path.Combine(patchDirectory, NeteaseGamesContentEndpoints.ShaderCacheListFileName);
            if (File.Exists(shaderListPath))
            {
                string actualMd5 = ComputeMd5Hex(shaderListPath);
                if (!string.Equals(actualMd5, expectedShaderListMd5.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    issues.Add(new NeteaseGamesIntegrityIssue
                    {
                        Category     = "shader",
                        RelativePath = $"LocalData/Patch/{NeteaseGamesContentEndpoints.ShaderCacheListFileName}",
                        Status       = "md5_mismatch",
                        ExpectedSize = -1,
                        ActualSize   = new FileInfo(shaderListPath).Length,
                        ExpectedMd5  = expectedShaderListMd5.Trim(),
                        ActualMd5    = actualMd5
                    });
                }
            }
        }

        if (expectedPatchVersion > 0)
        {
            NeteaseGamesLocalState state = NeteaseGamesLocalState.Read(installPath);
            if (state.PatchVersion != expectedPatchVersion)
            {
                issues.Add(new NeteaseGamesIntegrityIssue
                {
                    Category     = "state",
                    RelativePath = $"LocalData/Patch/{NeteaseGamesPaths.PatchMd5FileName}",
                    Status       = "version_mismatch",
                    ExpectedSize = expectedPatchVersion,
                    ActualSize   = state.PatchVersion
                });
            }
        }

        return issues;
    }

    private static async Task<int> RunCheckAsync(
        string installPath,
        string? reportPath,
        string? profileKey,
        CancellationToken token)
    {
        using FileStream dirLock = NeteaseGamesDownloadSpace.AcquireDirectoryLock(installPath);
        NeteaseGamesGameManager manager = new(profileKey);
        manager.SetGamePath(installPath);
        try
        {
            NeteaseGamesIntegrityReport report = await VerifyAllAsync(manager, installPath, token)
                .ConfigureAwait(false);
            WriteReportIfRequested(report, reportPath);
            return report.Issues.Count == 0 ? ExitOk : ExitIssuesFound;
        }
        finally
        {
            manager.Dispose();
        }
    }

    private static async Task<int> RunRepairAsync(
        string installPath,
        string? reportPath,
        string? profileKey,
        CancellationToken token)
    {
        using FileStream dirLock = NeteaseGamesDownloadSpace.AcquireDirectoryLock(installPath);
        if (NeteaseGamesGameLauncher.IsRunning(installPath))
        {
            throw new NeteaseGamesBusyException(NeteaseGamesLocalization.Get("Error.GameRunning"));
        }

        NeteaseGamesGameManager manager = new(profileKey);
        manager.SetGamePath(installPath);
        NeteaseGamesGameInstaller installer = new(manager);
        try
        {
            NeteaseGamesIntegrityReport initial = await VerifyAllAsync(manager, installPath, token)
                .ConfigureAwait(false);
            if (initial.Issues.Count == 0)
            {
                WriteReportIfRequested(initial, reportPath);
                return ExitOk;
            }

            await installer.RunAsync(
                progressDelegate: null,
                progressStateDelegate: null,
                mode: NeteaseGamesPlanMode.Repair,
                token: token,
                lockHeld: true).ConfigureAwait(false);

            NeteaseGamesIntegrityReport final = await VerifyAllAsync(manager, installPath, token)
                .ConfigureAwait(false);
            final.RepairedAttempted = true;
            WriteReportIfRequested(final, reportPath);
            return final.Issues.Count == 0 ? ExitOk : ExitIssuesFound;
        }
        finally
        {
            installer.Dispose();
            manager.Dispose();
        }
    }

    internal static async Task<NeteaseGamesIntegrityReport> VerifyAllAsync(
        NeteaseGamesGameManager manager,
        string installPath,
        CancellationToken token)
    {
        await manager.ProbeRemoteVersionAsync(token).ConfigureAwait(false);
        NeteaseGamesPatchManifest? manifest = manager.RemotePatchManifest;
        if (manifest is null || string.IsNullOrEmpty(manifest.ContentVersion))
        {
            throw new IOException("Unable to fetch remote NetEase patch manifest for integrity verification.");
        }

        List<NeteaseGamesIntegrityIssue> issues = VerifyLocalState(
            installPath,
            expectedPatchVersion: 0,
            expectedShaderListMd5: manifest.ShaderCacheListMd5);

        int totalChecked = 14; // baseline local state + index checks
        int verifiedCount = Math.Max(0, totalChecked - issues.Count);

        // 1. Verify engine files against remote mini_pack file list.
        NeteaseGamesMiniPackManifest? miniPack = manager.RemoteManifest;
        if (miniPack is not null && !string.IsNullOrEmpty(miniPack.LooseFileParentDir))
        {
            IReadOnlyList<NeteaseGamesEngineFile> engineFiles = await manager
                .FetchEnginePayloadFileListAsync(miniPack.LooseFileParentDir, token)
                .ConfigureAwait(false);

            foreach (NeteaseGamesEngineFile file in engineFiles)
            {
                totalChecked++;
                string targetRel = NeteaseGamesEnginePatcher.ResolveTargetPath(file);
                string localPath = Path.Combine(installPath, targetRel.Replace('/', Path.DirectorySeparatorChar));
                if (!File.Exists(localPath))
                {
                    issues.Add(new NeteaseGamesIntegrityIssue
                    {
                        Category     = "engine",
                        RelativePath = targetRel.Replace('\\', '/'),
                        Status       = "missing",
                        ExpectedSize = file.Size,
                        ActualSize   = -1
                    });
                    continue;
                }

                long actualSize = new FileInfo(localPath).Length;
                if (file.Size > 0 && actualSize != file.Size)
                {
                    issues.Add(new NeteaseGamesIntegrityIssue
                    {
                        Category     = "engine",
                        RelativePath = targetRel.Replace('\\', '/'),
                        Status       = "size_mismatch",
                        ExpectedSize = file.Size,
                        ActualSize   = actualSize
                    });
                    continue;
                }

                verifiedCount++;
            }
        }

        // 2. Verify delta tier packages & indexes against remote patch list + local index layout bounds.
        NeteaseGamesPatchList remote = await manager
            .FetchRemotePatchListAsync(manifest.ContentVersion, token)
            .ConfigureAwait(false);

        if (remote.Packages.Count == 0)
        {
            throw new IOException("Remote patch list returned no packages for integrity verification.");
        }

        Dictionary<uint, long> shardLayouts = await NeteaseGamesGameInstaller
            .ReadLocalShardLayoutsAsync(installPath, remote, token)
            .ConfigureAwait(false);
        Dictionary<string, uint> shardMarkers = NeteaseGamesGameInstaller.BuildShardMarkerMap(remote);

        string patchDirectory = Path.Combine(installPath, NeteaseGamesPaths.PatchDirectoryRelativePath);
        foreach ((string name, NeteaseGamesPackageEntry entry) in remote.Packages)
        {
            totalChecked++;
            string localPath = Path.Combine(patchDirectory, name);
            string relPath = $"LocalData/Patch/{name}";
            bool isIndex = NeteaseGamesGameInstaller.IsPackageIndex(name);

            if (!File.Exists(localPath))
            {
                issues.Add(new NeteaseGamesIntegrityIssue
                {
                    Category     = isIndex ? "index" : "package",
                    RelativePath = relPath,
                    Status       = "missing",
                    ExpectedSize = entry.TotalSize,
                    ActualSize   = -1
                });
                continue;
            }

            long actualSize = new FileInfo(localPath).Length;
            if (entry.TotalSize > 0 && actualSize != entry.TotalSize)
            {
                issues.Add(new NeteaseGamesIntegrityIssue
                {
                    Category     = isIndex ? "index" : "package",
                    RelativePath = relPath,
                    Status       = "size_mismatch",
                    ExpectedSize = entry.TotalSize,
                    ActualSize   = actualSize
                });
                continue;
            }

            if (!isIndex && !NeteaseGamesGameInstaller.IsLayoutConsistent(localPath, name, shardMarkers, shardLayouts))
            {
                issues.Add(new NeteaseGamesIntegrityIssue
                {
                    Category     = "package",
                    RelativePath = relPath,
                    Status       = "layout_mismatch",
                    ExpectedSize = entry.TotalSize,
                    ActualSize   = actualSize
                });
                continue;
            }

            verifiedCount++;
        }

        List<NeteaseGamesIntegrityIssue> orderedIssues = issues
            .OrderBy(static i => i.Category, StringComparer.Ordinal)
            .ThenBy(static i => i.RelativePath, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new NeteaseGamesIntegrityReport
        {
            Project        = NeteaseGamesEndpoints.Project,
            Profile        = manager.ProfileKey,
            ContentVersion = manifest.ContentVersion,
            PatchVersion   = manifest.PatchVersion,
            InstallPath    = Path.GetFullPath(installPath),
            CheckedAtUtc   = DateTimeOffset.UtcNow.ToString("O"),
            TotalFiles     = totalChecked,
            VerifiedFiles  = verifiedCount,
            MissingFiles   = orderedIssues.Count(static i => i.Status == "missing"),
            CorruptedFiles = orderedIssues.Count(static i => i.Status != "missing"),
            Issues         = orderedIssues
        };
    }

    internal static void WriteReportIfRequested(NeteaseGamesIntegrityReport report, string? reportPath)
    {
        if (string.IsNullOrWhiteSpace(reportPath))
        {
            return;
        }

        string fullPath = Path.GetFullPath(reportPath);
        string? dir = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        string tempPath = fullPath + ".tmp";
        string json = JsonSerializer.Serialize(
            report, NeteaseGamesIntegrityJsonContext.Default.NeteaseGamesIntegrityReport);
        File.WriteAllText(tempPath, json);
        File.Move(tempPath, fullPath, overwrite: true);
    }

    private static string ComputeMd5Hex(string filePath)
    {
        using FileStream stream = File.OpenRead(filePath);
        return Convert.ToHexStringLower(MD5.HashData(stream));
    }
}

public sealed class NeteaseGamesIntegrityReport
{
    public string Project { get; set; } = string.Empty;
    public string Profile { get; set; } = string.Empty;
    public string ContentVersion { get; set; } = string.Empty;
    public long PatchVersion { get; set; }
    public string InstallPath { get; set; } = string.Empty;
    public string CheckedAtUtc { get; set; } = string.Empty;
    public bool RepairedAttempted { get; set; }
    public int TotalFiles { get; set; }
    public int VerifiedFiles { get; set; }
    public int MissingFiles { get; set; }
    public int CorruptedFiles { get; set; }
    public List<NeteaseGamesIntegrityIssue> Issues { get; set; } = [];
}

public sealed class NeteaseGamesIntegrityIssue
{
    public string Category { get; set; } = string.Empty;
    public string RelativePath { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public long ExpectedSize { get; set; }
    public long ActualSize { get; set; }
    public string ExpectedMd5 { get; set; } = string.Empty;
    public string? ActualMd5 { get; set; }
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(NeteaseGamesIntegrityReport))]
internal sealed partial class NeteaseGamesIntegrityJsonContext : JsonSerializerContext;
