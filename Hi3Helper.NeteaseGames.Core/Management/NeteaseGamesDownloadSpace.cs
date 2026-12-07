using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Hi3Helper.NeteaseGames.Core.Localization;

namespace Hi3Helper.NeteaseGames.Core.Management;

/// <summary>Thrown when another operation holds the install directory lock or a game process is running.</summary>
public sealed class NeteaseGamesBusyException(string message, Exception? innerException = null)
    : IOException(message, innerException);

/// <summary>
///     Disk-space pre-flight planner and cross-process directory lock for install, update, uninstall, and repair tasks.
/// </summary>
public static class NeteaseGamesDownloadSpace
{
    /// <summary>Always keep at least 512 MiB of headroom on the destination drive.</summary>
    public const long ReserveBytes = 512L * 1024 * 1024;

    /// <summary>
    ///     Computes the minimum free bytes required on the destination drive to complete <paramref name="plan"/>
    ///     against <paramref name="gamePath"/> without exhausting disk space (including <paramref name="reserve"/>).
    /// </summary>
    public static long CalculateRequiredFreeBytes(
        NeteaseGamesDownloadPlan plan,
        string gamePath,
        int parallelism = NeteaseGamesDownloader.DefaultParallelism,
        long reserve = ReserveBytes)
    {
        ArgumentNullException.ThrowIfNull(plan);

        string patchDirectory = string.IsNullOrWhiteSpace(gamePath)
            ? string.Empty
            : Path.Combine(gamePath, NeteaseGamesPaths.PatchDirectoryRelativePath);

        long remainingBytes = 0;
        long chunkStagingOverhead = 0;
        int workers = Math.Clamp(parallelism, 1, NeteaseGamesGameSettingsStore.MaxParallelism);

        if (plan.BaseAssembly is { Steps.Count: > 0 } baseAssembly)
        {
            remainingBytes += ComputeRemainingAssemblyBytes(
                baseAssembly, patchDirectory, NeteaseGamesBaseLayoutPlanner.GetShardFileName);
            chunkStagingOverhead = Math.Max(chunkStagingOverhead,
                ComputeMaxChunkStagingBytes(baseAssembly, workers));
        }

        if (plan.ShaderAssembly is { Steps.Count: > 0 } shaderAssembly)
        {
            remainingBytes += ComputeRemainingAssemblyBytes(
                shaderAssembly, patchDirectory, NeteaseGamesBaseLayoutPlanner.GetShaderShardFileName);
            chunkStagingOverhead = Math.Max(chunkStagingOverhead,
                ComputeMaxChunkStagingBytes(shaderAssembly, workers));
        }

        if (plan.BaseIncrementalPatch is { HasChanges: true } baseInc)
        {
            remainingBytes += baseInc.AppendedPayloadSize;
            chunkStagingOverhead += baseInc.DownloadSize;
        }

        if (plan.ShaderIncrementalPatch is { HasChanges: true } shaderInc)
        {
            remainingBytes += shaderInc.AppendedPayloadSize;
            chunkStagingOverhead += shaderInc.DownloadSize;
        }

        foreach (NeteaseGamesDownloadItem item in plan.Items)
        {
            if (item.ExpectedSize <= 0)
            {
                continue;
            }

            long alreadyStaged = GetFileLengthSafe(item.StagedPath);
            if (alreadyStaged > item.ExpectedSize)
            {
                alreadyStaged = 0;
            }

            remainingBytes += Math.Max(0, item.ExpectedSize - alreadyStaged);
        }

        long payloadNeed = remainingBytes + chunkStagingOverhead;
        return payloadNeed <= 0 ? 0 : checked(payloadNeed + Math.Max(0, reserve));
    }

    /// <summary>
    ///     Verifies that the drive hosting <paramref name="installPath"/> has enough available free space for
    ///     <paramref name="plan"/> plus <see cref="ReserveBytes"/>. Throws a localized <see cref="IOException"/> up
    ///     front instead of failing partway through a multi-GB download.
    /// </summary>
    public static void EnsureSufficientDiskSpace(
        string installPath,
        NeteaseGamesDownloadPlan plan,
        int parallelism = NeteaseGamesDownloader.DefaultParallelism,
        long reserve = ReserveBytes)
    {
        long required = CalculateRequiredFreeBytes(plan, installPath, parallelism, reserve);
        EnsureSufficientDiskSpace(installPath, required, reserve);
    }

    /// <summary>
    ///     Verifies that the drive hosting <paramref name="installPath"/> has at least
    ///     <paramref name="requiredBytes"/> of available free space.
    /// </summary>
    public static void EnsureSufficientDiskSpace(string installPath, long requiredBytes, long reserve = ReserveBytes)
    {
        if (requiredBytes <= 0 || string.IsNullOrWhiteSpace(installPath))
        {
            return;
        }

        string fullRoot = Path.GetFullPath(installPath);
        string? driveRoot = Path.GetPathRoot(fullRoot);
        if (string.IsNullOrEmpty(driveRoot))
        {
            return;
        }

        DriveInfo drive = new(driveRoot);
        long available = drive.AvailableFreeSpace;
        if (available < requiredBytes)
        {
            throw new IOException(NeteaseGamesLocalization.Format(
                "Error.InsufficientDiskSpaceFmt",
                driveRoot,
                requiredBytes / (1024.0 * 1024.0 * 1024.0),
                reserve / (1024.0 * 1024.0),
                available / (1024.0 * 1024.0 * 1024.0)));
        }
    }

    /// <summary>
    ///     Acquires an exclusive per-directory lock file under <c>%TEMP%\CollapseNeteasePlugin\Locks\</c> so
    ///     concurrent install, update, uninstall, or integrity operations cannot mutate the same installation
    ///     simultaneously.
    /// </summary>
    public static FileStream AcquireDirectoryLock(string installPath)
    {
        string normalized = Path.GetFullPath(installPath)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            .ToUpperInvariant();
        string key = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)));
        string lockDir = Path.Combine(Path.GetTempPath(), "CollapseNeteasePlugin", "Locks");
        Directory.CreateDirectory(lockDir);

        string lockPath = Path.Combine(lockDir, key + ".lock");
        try
        {
            return new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None,
                1, FileOptions.DeleteOnClose);
        }
        catch (IOException ex)
        {
            throw new NeteaseGamesBusyException(
                NeteaseGamesLocalization.Format("Error.DirectoryBusyFmt", installPath), ex);
        }
    }

    private static long ComputeRemainingAssemblyBytes(
        NeteaseGamesBaseAssemblyPlan assembly,
        string patchDirectory,
        Func<int, string> shardFileName)
    {
        long remaining = 0;
        foreach (List<NeteaseGamesBaseAssembler.Step> shardSteps in NeteaseGamesBaseAssembler.GroupByShard(assembly.Steps))
        {
            if (shardSteps.Count == 0)
            {
                continue;
            }

            long shardTotal = 0;
            foreach (NeteaseGamesBaseAssembler.Step step in shardSteps)
            {
                shardTotal += step.Chunk.Size;
            }

            long existing = 0;
            if (!string.IsNullOrEmpty(patchDirectory))
            {
                string shardPath = Path.Combine(patchDirectory, shardFileName(shardSteps[0].ShardIndex));
                long length = GetFileLengthSafe(shardPath);
                foreach (NeteaseGamesBaseAssembler.Step step in shardSteps)
                {
                    long end = step.Offset + step.Chunk.Size;
                    if (end <= length)
                    {
                        existing = end;
                    }
                    else
                    {
                        break;
                    }
                }
            }

            remaining += Math.Max(0, shardTotal - existing);
        }

        return remaining;
    }

    private static long ComputeMaxChunkStagingBytes(NeteaseGamesBaseAssemblyPlan assembly, int workers)
    {
        long sum = 0;
        foreach (long size in assembly.Steps.Select(static s => s.Chunk.Size).OrderByDescending(static s => s).Take(workers))
        {
            sum += size;
        }

        return sum;
    }

    private static long GetFileLengthSafe(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return 0;
        }

        try
        {
            return File.Exists(path) ? new FileInfo(path).Length : 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }
}
