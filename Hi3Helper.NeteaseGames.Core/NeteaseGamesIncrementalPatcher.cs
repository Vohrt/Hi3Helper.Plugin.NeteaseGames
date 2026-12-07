using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Hi3Helper.NeteaseGames.Core.Management;
using Hi3Helper.Plugin.Core;
using Microsoft.Extensions.Logging;

namespace Hi3Helper.NeteaseGames.Core;

/// <summary>One changed or added resource to extract from a downloaded big-tier chunk.</summary>
/// <param name="Path">Virtual resource path (e.g. <c>essential</c> or <c>Shader/dx12.binx</c>).</param>
/// <param name="ChunkOffset">Byte offset of this resource inside its chunk.</param>
/// <param name="Size">Exact byte size of this resource.</param>
/// <param name="Hash">Authoritative 64-bit content hash announced by the patch/shader list.</param>
public readonly record struct NeteaseGamesChunkResourceSlice(
    string Path,
    long ChunkOffset,
    long Size,
    ulong Hash);

/// <summary>One chunk to download and the subset of changed resources to slice out of it.</summary>
/// <param name="Chunk">The chunk entry describing section, name, total size, and ordered paths.</param>
/// <param name="PrimarySourceVersion">First <c>big_</c> directory version to fetch from.</param>
/// <param name="FallbackSourceVersion">Optional secondary <c>big_</c> directory version if primary returns 404.</param>
/// <param name="Slices">The exact resource slices to extract from this chunk.</param>
public sealed record NeteaseGamesIncrementalChunkStep(
    NeteaseGamesBigChunk Chunk,
    string PrimarySourceVersion,
    string? FallbackSourceVersion,
    IReadOnlyList<NeteaseGamesChunkResourceSlice> Slices);

/// <summary>
///     Incremental update plan for either the base tier (<c>Patch*.mpk</c> + <c>Patch.mpkinfo</c>) or the
///     shader tier (<c>ResourceExA*.mpk</c> + <c>ResourceExA.patchinfo</c> + <c>ResourceExA.mpkinfo</c>).
/// </summary>
public sealed class NeteaseGamesIncrementalTierPlan
{
    /// <summary>Whether every changed or added resource in this tier was resolved to a downloadable chunk.</summary>
    public bool IsComplete { get; init; }

    /// <summary>Whether this plan targets the shader tier (<c>ResourceExA*</c>) rather than the base tier (<c>Patch*</c>).</summary>
    public bool IsShaderTier { get; init; }

    /// <summary>Existing non-directory resource rows read from the local SQLite index before the update.</summary>
    public IReadOnlyDictionary<string, NeteaseGamesBaseIndexWriter.Row> ExistingRows { get; init; }
        = new Dictionary<string, NeteaseGamesBaseIndexWriter.Row>(StringComparer.Ordinal);

    /// <summary>Virtual resource paths that were removed in the target round and should be dropped from the index.</summary>
    public IReadOnlyList<string> RemovedPaths { get; init; } = [];

    /// <summary>Minimal set of chunks required to supply every changed or added resource.</summary>
    public List<NeteaseGamesIncrementalChunkStep> Chunks { get; } = [];

    /// <summary>Standalone loose files (<c>mpkexclude</c>) whose content changed and must be re-downloaded.</summary>
    public List<NeteaseGamesBaseLooseChunk> LooseChunks { get; } = [];

    /// <summary>Number of changed resources that could not be located in any size-consistent chunk (0 when complete).</summary>
    public int MissingResourceCount { get; init; }

    /// <summary>Total bytes to download across all required chunks (excluding standalone loose chunks already added to plan.Items).</summary>
    public long DownloadSize
    {
        get
        {
            long total = 0;
            foreach (NeteaseGamesIncrementalChunkStep step in Chunks)
            {
                total += step.Chunk.Size;
            }

            return total;
        }
    }

    /// <summary>Total bytes of sliced resources that will be appended to shard files.</summary>
    public long AppendedPayloadSize
    {
        get
        {
            long total = 0;
            foreach (NeteaseGamesIncrementalChunkStep step in Chunks)
            {
                foreach (NeteaseGamesChunkResourceSlice slice in step.Slices)
                {
                    total += slice.Size;
                }
            }

            return total;
        }
    }

    /// <summary>Whether this tier requires any shard write, index update, or loose-file refresh.</summary>
    public bool HasChanges => Chunks.Count > 0 || RemovedPaths.Count > 0 || LooseChunks.Count > 0;
}

/// <summary>
///     Plans and applies native incremental updates to the base shard tier (<c>Patch*.mpk</c> + <c>Patch.mpkinfo</c>)
///     and the shader shard tier (<c>ResourceExA*.mpk</c> + <c>ResourceExA.patchinfo</c> + <c>ResourceExA.mpkinfo</c>).
///     <para>
///         Rather than rejecting rounds where <c>@bigpatchmd5@</c> or <c>@shadercachelistmd5@</c> advanced, this
///         patcher diffs the local SQLite index against the remote resource list, downloads only the minimal set of
///         <c>big_common</c> / <c>big_shader</c> chunks carrying the changed resources, slices out the changed
///         resources and appends them past the end of the active shard (rolling over at
///         <see cref="NeteaseGamesBaseLayoutPlanner.ShardCapacity"/>), and atomically rewrites the index file(s).
///         All previously committed shard ranges stay untouched until the atomic index swap succeeds.
///     </para>
/// </summary>
public static class NeteaseGamesIncrementalPatcher
{
    /// <summary>
    ///     Builds an incremental patch plan for the base tier (<c>Patch.mpkinfo</c>).
    /// </summary>
    public static NeteaseGamesIncrementalTierPlan BuildBasePlan(
        IReadOnlyDictionary<string, NeteaseGamesBaseIndexWriter.Row> existingRows,
        NeteaseGamesPatchList remotePatchList,
        NeteaseGamesPatchList? localPatchList,
        string patchDirectory,
        NeteaseGamesBigPatchList? line0,
        NeteaseGamesBigPatchList? older,
        string contentVersion,
        string? baseVersion)
    {
        ArgumentNullException.ThrowIfNull(existingRows);
        ArgumentNullException.ThrowIfNull(remotePatchList);

        HashSet<string> loosePaths = new(NeteaseGamesBaseLooseFiles.All, StringComparer.Ordinal);
        foreach (string excluded in remotePatchList.MpkExclude)
        {
            if (remotePatchList.LooseFiles.ContainsKey(excluded))
            {
                loosePaths.Add(excluded);
            }
        }

        Dictionary<string, (long Size, ulong Hash)> remoteResources = new(remotePatchList.LooseFiles.Count, StringComparer.Ordinal);
        foreach ((string path, NeteaseGamesFileEntry entry) in remotePatchList.LooseFiles)
        {
            remoteResources[path] = (entry.Size, entry.Hash);
        }

        return BuildTierPlan(
            existingRows,
            remoteResources,
            localLooseFiles: localPatchList?.LooseFiles,
            patchDirectory: patchDirectory,
            loosePaths: loosePaths,
            line0: line0,
            older: older,
            contentVersion: contentVersion,
            baseVersion: baseVersion,
            isShaderTier: false);
    }

    /// <summary>
    ///     Builds an incremental patch plan for the shader tier (<c>ResourceExA.patchinfo</c> + <c>ResourceExA.mpkinfo</c>).
    /// </summary>
    public static NeteaseGamesIncrementalTierPlan BuildShaderPlan(
        IReadOnlyDictionary<string, NeteaseGamesBaseIndexWriter.Row> existingRows,
        NeteaseGamesShaderCacheList remoteShaderList,
        NeteaseGamesBigPatchList? line0,
        NeteaseGamesBigPatchList? older,
        string contentVersion,
        string? baseVersion)
    {
        ArgumentNullException.ThrowIfNull(existingRows);
        ArgumentNullException.ThrowIfNull(remoteShaderList);

        Dictionary<string, (long Size, ulong Hash)> remoteResources = new(remoteShaderList.Resources.Count, StringComparer.Ordinal);
        foreach (NeteaseGamesShaderResource resource in remoteShaderList.Resources.Values)
        {
            remoteResources[resource.Path] = (resource.Size, resource.Hash);
        }

        return BuildTierPlan(
            existingRows,
            remoteResources,
            localLooseFiles: null,
            patchDirectory: null,
            loosePaths: null,
            line0: line0,
            older: older,
            contentVersion: contentVersion,
            baseVersion: baseVersion,
            isShaderTier: true);
    }

    private static NeteaseGamesIncrementalTierPlan BuildTierPlan(
        IReadOnlyDictionary<string, NeteaseGamesBaseIndexWriter.Row> existingRows,
        Dictionary<string, (long Size, ulong Hash)> remoteResources,
        IReadOnlyDictionary<string, NeteaseGamesFileEntry>? localLooseFiles,
        string? patchDirectory,
        HashSet<string>? loosePaths,
        NeteaseGamesBigPatchList? line0,
        NeteaseGamesBigPatchList? older,
        string contentVersion,
        string? baseVersion,
        bool isShaderTier)
    {
        Dictionary<string, (long Size, ulong Hash)> changed = new(StringComparer.Ordinal);
        Dictionary<string, long> allSizes = new(remoteResources.Count, StringComparer.Ordinal);

        foreach ((string path, (long size, ulong hash)) in remoteResources)
        {
            allSizes[path] = size;

            if (loosePaths is not null && loosePaths.Contains(path))
            {
                continue;
            }

            if (size <= 0)
            {
                continue;
            }

            if (!existingRows.TryGetValue(path, out NeteaseGamesBaseIndexWriter.Row local) ||
                local.Size != size ||
                local.Hash != hash)
            {
                changed[path] = (size, hash);
            }
        }

        List<string> removed = [];
        foreach (string path in existingRows.Keys)
        {
            if (!remoteResources.ContainsKey(path) || (loosePaths is not null && loosePaths.Contains(path)))
            {
                removed.Add(path);
            }
        }

        // Order chunks identically to fresh install: line-0 authoritative, base fallback only for names line-0 omits.
        List<NeteaseGamesBigChunk> ordered = [];
        HashSet<(string Section, string Name)> seen = [];
        foreach (NeteaseGamesBigPatchList? source in new[] { line0, older })
        {
            if (source is null)
            {
                continue;
            }

            foreach (NeteaseGamesBigChunk rawChunk in source.Chunks.Values)
            {
                NeteaseGamesBigChunk chunk = isShaderTier
                    ? rawChunk with { Section = NeteaseGamesContentEndpoints.BigShaderSection }
                    : rawChunk;
                if (seen.Add((chunk.Section, chunk.Name)))
                {
                    ordered.Add(chunk);
                }
            }
        }

        Dictionary<(string Section, string Name), string> provider = BuildChunkProviderMap(
            line0, older, contentVersion, baseVersion, isShaderTier);

        List<NeteaseGamesBaseLooseChunk> looseUpdates = [];
        if (!isShaderTier && loosePaths is { Count: > 0 } && !string.IsNullOrEmpty(patchDirectory))
        {
            foreach (NeteaseGamesBigChunk chunk in ordered)
            {
                if (chunk.Paths.Count != 1 || !loosePaths.Contains(chunk.Paths[0]))
                {
                    continue;
                }

                string path = chunk.Paths[0];
                if (!remoteResources.TryGetValue(path, out (long Size, ulong Hash) remoteEntry))
                {
                    continue;
                }

                string localPath = Path.Combine(patchDirectory, path.Replace('/', Path.DirectorySeparatorChar));
                bool diskMissingOrWrongSize = !File.Exists(localPath) || new FileInfo(localPath).Length != remoteEntry.Size;
                bool hashChanged = localLooseFiles is not null &&
                                   (!localLooseFiles.TryGetValue(path, out NeteaseGamesFileEntry localEntry) ||
                                    localEntry.Hash != remoteEntry.Hash ||
                                    localEntry.Size != remoteEntry.Size);

                if (diskMissingOrWrongSize || hashChanged)
                {
                    string primary = provider.TryGetValue((chunk.Section, chunk.Name), out string? version)
                        ? version
                        : contentVersion;
                    looseUpdates.Add(new NeteaseGamesBaseLooseChunk(chunk, primary));
                }
            }
        }

        if (changed.Count == 0)
        {
            NeteaseGamesIncrementalTierPlan noChunkPlan = new()
            {
                IsComplete = true,
                IsShaderTier = isShaderTier,
                ExistingRows = existingRows,
                RemovedPaths = removed,
                MissingResourceCount = 0
            };
            noChunkPlan.LooseChunks.AddRange(looseUpdates);
            return noChunkPlan;
        }

        if (ordered.Count == 0)
        {
            return new NeteaseGamesIncrementalTierPlan
            {
                IsComplete = false,
                IsShaderTier = isShaderTier,
                ExistingRows = existingRows,
                RemovedPaths = removed,
                MissingResourceCount = changed.Count
            };
        }

        HashSet<string> remaining = new(changed.Keys, StringComparer.Ordinal);
        List<NeteaseGamesIncrementalChunkStep> chunkSteps = [];

        foreach (NeteaseGamesBigChunk chunk in ordered)
        {
            if (remaining.Count == 0)
            {
                break;
            }

            if (!chunk.IsSizeConsistent(allSizes))
            {
                continue;
            }

            List<NeteaseGamesChunkResourceSlice>? slices = null;
            long cursor = 0;
            foreach (string path in chunk.Paths)
            {
                long size = allSizes[path];
                if (remaining.Contains(path))
                {
                    slices ??= [];
                    slices.Add(new NeteaseGamesChunkResourceSlice(path, cursor, size, changed[path].Hash));
                }

                cursor += size;
            }

            if (slices is null || slices.Count == 0)
            {
                continue;
            }

            foreach (NeteaseGamesChunkResourceSlice slice in slices)
            {
                remaining.Remove(slice.Path);
            }

            string primary = provider.TryGetValue((chunk.Section, chunk.Name), out string? version)
                ? version
                : contentVersion;

            string? fallback = null;
            if (!string.IsNullOrEmpty(baseVersion) &&
                !string.Equals(baseVersion, contentVersion, StringComparison.Ordinal))
            {
                fallback = string.Equals(primary, contentVersion, StringComparison.Ordinal)
                    ? baseVersion
                    : contentVersion;
            }

            chunkSteps.Add(new NeteaseGamesIncrementalChunkStep(chunk, primary, fallback, slices));
        }

        NeteaseGamesIncrementalTierPlan plan = new()
        {
            IsComplete = remaining.Count == 0,
            IsShaderTier = isShaderTier,
            ExistingRows = existingRows,
            RemovedPaths = removed,
            MissingResourceCount = remaining.Count
        };
        plan.Chunks.AddRange(chunkSteps);
        plan.LooseChunks.AddRange(looseUpdates);
        return plan;
    }

    /// <summary>
    ///     Resolves which <c>big_</c> directory (<paramref name="contentVersion"/> vs <paramref name="baseVersion"/>)
    ///     serves each chunk. A chunk whose size, hash, and path list all match <paramref name="older"/> is served
    ///     by <paramref name="baseVersion"/>; any added or modified chunk (including same-size hash-changed chunks
    ///     such as <c>essential_1</c>) is served by <paramref name="contentVersion"/>.
    /// </summary>
    internal static Dictionary<(string Section, string Name), string> BuildChunkProviderMap(
        NeteaseGamesBigPatchList? line0,
        NeteaseGamesBigPatchList? older,
        string contentVersion,
        string? baseVersion,
        bool normalizeToBigShader)
    {
        Dictionary<(string Section, string Name), string> provider = [];

        if (older is not null && !string.IsNullOrEmpty(baseVersion))
        {
            foreach (((string rawSection, string name), NeteaseGamesBigChunk chunk) in older.Chunks)
            {
                string section = normalizeToBigShader ? NeteaseGamesContentEndpoints.BigShaderSection : rawSection;
                bool unchanged = line0 is not null &&
                                 line0.Chunks.TryGetValue((rawSection, name), out NeteaseGamesBigChunk? current) &&
                                 current.Size == chunk.Size &&
                                 current.Hash == chunk.Hash &&
                                 current.Paths.SequenceEqual(chunk.Paths);

                provider[(section, name)] = unchanged ? baseVersion : contentVersion;
            }
        }

        if (line0 is not null)
        {
            foreach ((string rawSection, string name) in line0.Chunks.Keys)
            {
                string section = normalizeToBigShader ? NeteaseGamesContentEndpoints.BigShaderSection : rawSection;
                provider.TryAdd((section, name), contentVersion);
            }
        }

        return provider;
    }

    /// <summary>
    ///     Downloads all required chunks into <paramref name="stagingDirectory"/>, appends only the changed resource
    ///     slices onto the tail shard(s) in <paramref name="patchDirectory"/>, and atomically replaces the SQLite
    ///     index (and binary v4 <c>ResourceExA.mpkinfo</c> for the shader tier).
    /// </summary>
    /// <returns><c>null</c> on success, or the name of the failing chunk.</returns>
    public static async Task<string?> ApplyAsync(
        NeteaseGamesIncrementalTierPlan plan,
        string patchDirectory,
        string stagingDirectory,
        NeteaseGamesDownloader downloader,
        string? extraMpkinfoFamilies,
        Action<long, int>? progress,
        CancellationToken token,
        int parallelism = NeteaseGamesBaseAssembler.ShardParallelism,
        Action<long>? onBytes = null,
        NeteaseGamesPerFileProgressTracker? perFileTracker = null)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(downloader);
        ArgumentException.ThrowIfNullOrEmpty(patchDirectory);
        ArgumentException.ThrowIfNullOrEmpty(stagingDirectory);

        if (!plan.IsComplete)
        {
            throw new InvalidOperationException(
                $"Cannot apply an incomplete incremental patch ({plan.MissingResourceCount} unresolved resources).");
        }

        if (!plan.HasChanges)
        {
            return null;
        }

        Directory.CreateDirectory(patchDirectory);
        Directory.CreateDirectory(stagingDirectory);

        Func<int, string> shardFileName = plan.IsShaderTier
            ? NeteaseGamesBaseLayoutPlanner.GetShaderShardFileName
            : NeteaseGamesBaseLayoutPlanner.GetShardFileName;

        // 1. Download all required chunks into staging BEFORE mutating any shard or index on disk.
        string[] stagedPaths = new string[plan.Chunks.Count];
        if (plan.Chunks.Count > 0)
        {
            int workers = Math.Clamp(parallelism, 1, NeteaseGamesGameSettingsStore.MaxParallelism);
            using SemaphoreSlim gate = new(workers);
            Task<string?>[] tasks = new Task<string?>[plan.Chunks.Count];

            for (int i = 0; i < plan.Chunks.Count; i++)
            {
                int index = i;
                NeteaseGamesIncrementalChunkStep step = plan.Chunks[index];
                string staged = Path.Combine(stagingDirectory,
                    $"inc_{(plan.IsShaderTier ? "sh" : "bs")}_{index:D4}_{step.Chunk.Name}");
                stagedPaths[index] = staged;

                await gate.WaitAsync(token).ConfigureAwait(false);
                tasks[index] = Task.Run(async () =>
                {
                    try
                    {
                        return await DownloadChunkWithFallbackAsync(
                            step, staged, downloader, progress, onBytes, perFileTracker, token).ConfigureAwait(false);
                    }
                    finally
                    {
                        gate.Release();
                    }
                }, token);
            }

            string?[] results = await Task.WhenAll(tasks).ConfigureAwait(false);
            string? firstFailure = results.FirstOrDefault(static r => r is not null);
            if (firstFailure is not null)
            {
                return firstFailure;
            }
        }

        // 2. Compute safe append cursor from existing rows. Existing shard bytes [0 .. existingEnd) are never modified.
        Dictionary<int, long> existingShardEnds = [];
        int maxShardId = 0;
        foreach (NeteaseGamesBaseIndexWriter.Row row in plan.ExistingRows.Values)
        {
            if (row.ShardId > maxShardId)
            {
                maxShardId = row.ShardId;
            }

            long end = (long)row.Offset + row.Size;
            if (!existingShardEnds.TryGetValue(row.ShardId, out long prev) || end > prev)
            {
                existingShardEnds[row.ShardId] = end;
            }
        }

        int currentShard = maxShardId;
        long currentOffset = existingShardEnds.TryGetValue(currentShard, out long tailEnd) ? tailEnd : 0;
        string initialShardPath = Path.Combine(patchDirectory, shardFileName(currentShard));
        if (File.Exists(initialShardPath))
        {
            long diskLen = new FileInfo(initialShardPath).Length;
            if (diskLen < currentOffset || currentOffset >= NeteaseGamesBaseLayoutPlanner.ShardCapacity)
            {
                currentShard = maxShardId + 1;
                currentOffset = 0;
            }
        }
        else if (currentOffset > 0)
        {
            currentShard = maxShardId + 1;
            currentOffset = 0;
        }

        // 3. Slice only the changed resources from staged chunks and append to the tail shard(s).
        Dictionary<string, NeteaseGamesBaseIndexWriter.Row> merged = new(plan.ExistingRows, StringComparer.Ordinal);
        foreach (string removedPath in plan.RemovedPaths)
        {
            merged.Remove(removedPath);
        }

        byte[] copyBuffer = new byte[1 << 20];
        FileStream? activeShardStream = null;
        int activeShardIndex = -1;

        try
        {
            for (int i = 0; i < plan.Chunks.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                NeteaseGamesIncrementalChunkStep step = plan.Chunks[i];
                string staged = stagedPaths[i];

                using (FileStream chunkStream = new(staged, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    foreach (NeteaseGamesChunkResourceSlice slice in step.Slices)
                    {
                        if (currentOffset > 0 && currentOffset + slice.Size > NeteaseGamesBaseLayoutPlanner.ShardCapacity)
                        {
                            if (activeShardStream is not null)
                            {
                                await activeShardStream.FlushAsync(token).ConfigureAwait(false);
                                await activeShardStream.DisposeAsync().ConfigureAwait(false);
                                activeShardStream = null;
                            }

                            currentShard++;
                            currentOffset = 0;
                        }

                        if (activeShardStream is null || activeShardIndex != currentShard)
                        {
                            if (activeShardStream is not null)
                            {
                                await activeShardStream.FlushAsync(token).ConfigureAwait(false);
                                await activeShardStream.DisposeAsync().ConfigureAwait(false);
                            }

                            string targetShardPath = Path.Combine(patchDirectory, shardFileName(currentShard));
                            activeShardStream = new FileStream(targetShardPath, FileMode.OpenOrCreate,
                                FileAccess.Write, FileShare.None, 1 << 20);
                            activeShardIndex = currentShard;
                        }

                        long sliceDestOffset = currentOffset;
                        activeShardStream.Position = sliceDestOffset;
                        chunkStream.Position = slice.ChunkOffset;

                        long remainingBytes = slice.Size;
                        while (remainingBytes > 0)
                        {
                            int toRead = (int)Math.Min(copyBuffer.Length, remainingBytes);
                            int read = await chunkStream.ReadAsync(copyBuffer.AsMemory(0, toRead), token)
                                .ConfigureAwait(false);
                            if (read <= 0)
                            {
                                throw new EndOfStreamException(
                                    $"Unexpected EOF slicing '{slice.Path}' from chunk '{step.Chunk.Name}'.");
                            }

                            await activeShardStream.WriteAsync(copyBuffer.AsMemory(0, read), token)
                                .ConfigureAwait(false);
                            remainingBytes -= read;
                        }

                        merged[slice.Path] = new NeteaseGamesBaseIndexWriter.Row(
                            slice.Path,
                            (uint)slice.Size,
                            (ushort)currentShard,
                            (uint)sliceDestOffset,
                            slice.Hash);

                        currentOffset += slice.Size;
                    }
                }

                TryDelete(staged);
            }

            if (activeShardStream is not null)
            {
                await activeShardStream.FlushAsync(token).ConfigureAwait(false);
            }
        }
        finally
        {
            if (activeShardStream is not null)
            {
                await activeShardStream.DisposeAsync().ConfigureAwait(false);
            }
        }

        // 4. Atomically rebuild and replace the index database(s).
        int finalMaxShard = 0;
        foreach (NeteaseGamesBaseIndexWriter.Row row in merged.Values)
        {
            if (row.ShardId > finalMaxShard)
            {
                finalMaxShard = row.ShardId;
            }
        }

        if (plan.IsShaderTier)
        {
            WriteMergedShaderIndexes(patchDirectory, merged.Values, finalMaxShard);
        }
        else
        {
            WriteMergedBaseIndex(patchDirectory, merged.Values, finalMaxShard, extraMpkinfoFamilies ?? "[]");
        }

        SharedStatic.InstanceLogger?.LogInformation(
            "[NeteaseGames] Applied incremental {Tier} update: {Chunks} chunks ({Bytes} B downloaded, {Appended} B appended), {Removed} removed, max_index={MaxShard}",
            plan.IsShaderTier ? "shader" : "base",
            plan.Chunks.Count,
            plan.DownloadSize,
            plan.AppendedPayloadSize,
            plan.RemovedPaths.Count,
            finalMaxShard);

        return null;
    }

    private static async Task<string?> DownloadChunkWithFallbackAsync(
        NeteaseGamesIncrementalChunkStep step,
        string stagedPath,
        NeteaseGamesDownloader downloader,
        Action<long, int>? progress,
        Action<long>? onBytes,
        NeteaseGamesPerFileProgressTracker? perFileTracker,
        CancellationToken token)
    {
        using NeteaseGamesPerFileProgressTracker.TransferScope scope =
            perFileTracker is not null && step.Chunk.Size > 0
                ? perFileTracker.Begin(step.Chunk.Size)
                : default;

        long reported = 0;
        Action<long>? chunkProgress = (onBytes is not null || perFileTracker is not null)
            ? written =>
            {
                long clamped = Math.Min(written, step.Chunk.Size);
                long delta = clamped - reported;
                if (delta <= 0)
                {
                    return;
                }

                reported = clamped;
                onBytes?.Invoke(delta);
                scope.Update(reported);
            }
            : null;

        bool ok = await DownloadSingleSourceAsync(
            step.PrimarySourceVersion, step.Chunk, stagedPath, downloader, chunkProgress,
            suppressPerFile: perFileTracker is not null, token).ConfigureAwait(false);

        if (!ok && !string.IsNullOrEmpty(step.FallbackSourceVersion))
        {
            TryDelete(stagedPath);
            ok = await DownloadSingleSourceAsync(
                step.FallbackSourceVersion, step.Chunk, stagedPath, downloader, chunkProgress,
                suppressPerFile: perFileTracker is not null, token).ConfigureAwait(false);
        }

        if (!ok)
        {
            TryDelete(stagedPath);
            return $"{step.Chunk.Section}/{step.Chunk.Name}";
        }

        long actualSize = new FileInfo(stagedPath).Length;
        if (actualSize != step.Chunk.Size)
        {
            SharedStatic.InstanceLogger?.LogError(
                "[NeteaseGames] Incremental chunk '{Chunk}' is {Actual} bytes, expected {Expected}",
                step.Chunk.Name, actualSize, step.Chunk.Size);
            TryDelete(stagedPath);
            return $"{step.Chunk.Section}/{step.Chunk.Name}";
        }

        scope.MarkCompleted();

        if (onBytes is not null)
        {
            long remainder = actualSize - reported;
            if (remainder > 0)
            {
                onBytes(remainder);
            }

            progress?.Invoke(0, 1);
        }
        else
        {
            progress?.Invoke(actualSize, 1);
        }

        return null;
    }

    private static Task<bool> DownloadSingleSourceAsync(
        string sourceVersion,
        NeteaseGamesBigChunk chunk,
        string stagedPath,
        NeteaseGamesDownloader downloader,
        Action<long>? progress,
        bool suppressPerFile,
        CancellationToken token)
    {
        NeteaseGamesDownloadItem item = new()
        {
            RelativePath = NeteaseGamesContentEndpoints.GetBigPatchContentPath(
                sourceVersion, chunk.Section, chunk.Name),
            TargetRelativePath = Path.GetFileName(stagedPath),
            Kind = NeteaseGamesDownloadKind.LooseFile,
            ExpectedSize = chunk.Size,
            StagedPath = stagedPath
        };

        return downloader.DownloadAsync(item, progress, token, suppressPerFile);
    }

    private static void WriteMergedBaseIndex(
        string patchDirectory,
        IEnumerable<NeteaseGamesBaseIndexWriter.Row> fileRows,
        int maxShardId,
        string extraMpkinfoFamilies)
    {
        List<NeteaseGamesBaseIndexWriter.Row> orderedFiles = [.. fileRows];
        orderedFiles.Sort(static (a, b) => StringComparer.Ordinal.Compare(a.Path, b.Path));

        List<NeteaseGamesBaseIndexWriter.Row> allRows = new(orderedFiles.Count + 256);
        allRows.AddRange(orderedFiles);
        foreach (string dir in EnumerateDirectParentDirectories(orderedFiles))
        {
            allRows.Add(new NeteaseGamesBaseIndexWriter.Row(dir, 0, 0, 0, 0, IsDirectory: true));
        }

        string indexPath = Path.Combine(patchDirectory, NeteaseGamesBaseIndex.FileName);
        string temporary = indexPath + ".tmp";

        using (FileStream stream = new(temporary, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20))
        {
            NeteaseGamesBaseIndexWriter.Write(stream, NeteaseGamesBaseIndex.TableName, allRows,
            [
                new KeyValuePair<string, string>("max_index",
                    Math.Max(0, maxShardId).ToString(CultureInfo.InvariantCulture)),
                new KeyValuePair<string, string>("extra_mpkinfo_families", extraMpkinfoFamilies)
            ]);
        }

        File.Move(temporary, indexPath, overwrite: true);
    }

    private static void WriteMergedShaderIndexes(
        string patchDirectory,
        IEnumerable<NeteaseGamesBaseIndexWriter.Row> fileRows,
        int maxShardId)
    {
        List<NeteaseGamesBaseIndexWriter.Row> orderedFiles = [.. fileRows];
        orderedFiles.Sort(static (a, b) => StringComparer.Ordinal.Compare(a.Path, b.Path));

        List<NeteaseGamesBaseIndexWriter.Row> sqliteRows = new(orderedFiles.Count + 8);
        List<NeteaseGamesBinaryMpkInfo.Entry> binaryEntries = new(orderedFiles.Count + 8);
        HashSet<string> emittedBinaryDirs = new(StringComparer.Ordinal);

        foreach (NeteaseGamesBaseIndexWriter.Row row in orderedFiles)
        {
            int slash = row.Path.LastIndexOf('/');
            if (slash > 0)
            {
                string parent = row.Path[..slash];
                if (emittedBinaryDirs.Add(parent))
                {
                    binaryEntries.Add(new NeteaseGamesBinaryMpkInfo.Entry(parent, 0, 0, 0, IsDirectory: true));
                }
            }

            sqliteRows.Add(row);
            binaryEntries.Add(new NeteaseGamesBinaryMpkInfo.Entry(row.Path, row.Offset, row.Size, row.ShardId));
        }

        foreach (string dir in EnumerateDirectParentDirectories(orderedFiles))
        {
            sqliteRows.Add(new NeteaseGamesBaseIndexWriter.Row(dir, 0, 0, 0, 0, IsDirectory: true));
        }

        string sqlitePath = Path.Combine(patchDirectory, NeteaseGamesGameInstaller.ShaderIndexFileName);
        string sqliteTmp = sqlitePath + ".tmp";
        using (FileStream stream = new(sqliteTmp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20))
        {
            NeteaseGamesBaseIndexWriter.Write(stream, NeteaseGamesBaseIndex.ShaderTableName, sqliteRows,
            [
                new KeyValuePair<string, string>("max_index",
                    Math.Max(0, maxShardId).ToString(CultureInfo.InvariantCulture))
            ]);
        }

        File.Move(sqliteTmp, sqlitePath, overwrite: true);

        string binaryPath = Path.Combine(patchDirectory, NeteaseGamesPaths.ShaderBinaryIndexFileName);
        string binaryTmp = binaryPath + ".tmp";
        using (FileStream binaryStream = new(binaryTmp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20))
        {
            NeteaseGamesBinaryMpkInfo.Write(binaryStream, binaryEntries);
        }

        File.Move(binaryTmp, binaryPath, overwrite: true);
    }

    private static List<string> EnumerateDirectParentDirectories(List<NeteaseGamesBaseIndexWriter.Row> rows)
    {
        HashSet<string> directories = new(StringComparer.Ordinal);
        foreach (NeteaseGamesBaseIndexWriter.Row row in rows)
        {
            int slash = row.Path.LastIndexOf('/');
            if (slash > 0)
            {
                directories.Add(row.Path[..slash]);
            }
        }

        List<string> ordered = [.. directories];
        ordered.Sort(StringComparer.Ordinal);
        return ordered;
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
            // Best effort staging cleanup.
        }
    }
}
