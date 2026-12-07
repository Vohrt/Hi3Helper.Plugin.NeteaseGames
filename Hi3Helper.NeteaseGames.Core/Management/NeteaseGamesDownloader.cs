using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Hi3Helper.Plugin.Core;
using Hi3Helper.Plugin.Core.Utility;
using Microsoft.Extensions.Logging;

namespace Hi3Helper.NeteaseGames.Core.Management;

/// <summary>What an object of a download plan is used for; it decides where it is moved to.</summary>
public enum NeteaseGamesDownloadKind
{
    /// <summary>An <c>mpk</c> shard that lives in the patch directory.</summary>
    Package,

    /// <summary>A package index (<c>*.mpkinfo</c>) that lives next to the packages.</summary>
    Index,

    /// <summary>A regular game file that is stored below the installation root.</summary>
    LooseFile,

    /// <summary>
    ///     A file the launcher keeps next to the packages but that the patch list does not describe
    ///     (<c>shadercachelist_dx12.txt</c>). It lives in the patch directory and is written last before the
    ///     version record.
    /// </summary>
    SideFile,

    /// <summary>
    ///     One of the three standalone files the base tier carries outside its shards (<c>prerequisite</c>,
    ///     <c>Misc/lazycode_zstd_dict</c>, the <c>4a/</c> blob). They belong in <c>LocalData\Patch</c> - the official
    ///     installation keeps them there, next to the shards, and the game looks for them there (measured
    ///     2026-10-26).
    /// </summary>
    BaseFile
}

/// <summary>A single object of a download plan.</summary>
public sealed class NeteaseGamesDownloadItem
{
    /// <summary>The path of the object relative to the content root (used for the URL).</summary>
    public string RelativePath { get; init; } = string.Empty;

    /// <summary>The path the object is written to, relative to its root (see <see cref="Kind" />).</summary>
    public string TargetRelativePath { get; init; } = string.Empty;

    /// <summary>What the object is.</summary>
    public NeteaseGamesDownloadKind Kind { get; init; }

    /// <summary>The expected MD5 of the object, when the server announces one.</summary>
    public string? ExpectedMd5 { get; init; }

    /// <summary>The expected size of the object, or 0 when it is unknown.</summary>
    public long ExpectedSize { get; init; }

    /// <summary>
    ///     The hosts that may serve this object, in order, or <c>null</c> for the default content hosts.
    ///     <para>
    ///         ⚠ The engine payload (mini pack) lives on <b>a different host</b> than the patch packages
    ///         (<c>h74.gdl.netease.com</c> vs <c>h74.gph.netease.com</c>) and it <b>requires</b> the URL signature;
    ///         the content hosts answer 404 for it. The downloader therefore cannot pick a host globally - every
    ///         item has to say where it comes from.
    ///     </para>
    /// </summary>
    public IReadOnlyList<string>? Hosts { get; init; }

    /// <summary>
    ///     Whether the request has to carry the <c>key1</c>/<c>key2</c> signature. The content hosts accept both
    ///     signed and unsigned requests; the engine payload host answers <c>403</c> without it.
    /// </summary>
    public bool RequiresSignature { get; init; }

    /// <summary>The absolute path the object is staged at.</summary>
    public string StagedPath { get; set; } = string.Empty;

    /// <summary>
    ///     Resolves the final path of the object.
    ///     <para>
    ///         The path comes from a remote manifest, so it is validated here: a path that escapes its root
    ///         (<c>..\</c> or an absolute path) is rejected instead of being written outside the installation.
    ///     </para>
    /// </summary>
    /// <param name="root">The root directory of the object kind.</param>
    public string ResolveTargetPath(string root)
    {
        if (string.IsNullOrWhiteSpace(TargetRelativePath))
        {
            throw new InvalidDataException("The plan item has no target path.");
        }

        string normalizedRoot = Path.GetFullPath(root);
        string candidate = Path.GetFullPath(Path.Combine(normalizedRoot, TargetRelativePath));

        StringComparison comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        string prefix = normalizedRoot.EndsWith(Path.DirectorySeparatorChar)
            ? normalizedRoot
            : normalizedRoot + Path.DirectorySeparatorChar;

        if (!candidate.StartsWith(prefix, comparison) &&
            !string.Equals(candidate, normalizedRoot, comparison))
        {
            throw new InvalidDataException(
                $"The path '{TargetRelativePath}' escapes the installation directory.");
        }

        return candidate;
    }
}

/// <summary>
///     The list of objects that have to be downloaded for an install or an update.
///     <para>
///         The plan is the <b>single</b> source of truth for the reported sizes: the host asks
///         <c>GetGameSizeAsync</c> / <c>GetGameDownloadedSizeAsync</c> before it starts the routine and then
///         compares them with the progress that is reported during it, so all three numbers must come from
///         the same place or the host computes a wrong remaining size (and a wrong disk space requirement).
///     </para>
/// </summary>
public sealed class NeteaseGamesDownloadPlan
{
    /// <summary>The objects of the plan.</summary>
    public List<NeteaseGamesDownloadItem> Items { get; } = [];

    /// <summary>
    ///     The <b>patch</b> version the installation is brought to (line 3 of the remote manifest), or 0 when the
    ///     version must not change.
    ///     <para>
    ///         This is the only counter a delta update advances. It is written to
    ///         <c>patchmd5_windows64_normal.txt</c> (the official launcher's own record) and to
    ///         <c>Documents\versiondata.json</c>'s <c>patch_version</c>.
    ///     </para>
    /// </summary>
    public long PatchVersion { get; init; }

    /// <summary>
    ///     The <b>base package</b> version (<c>pkgversion</c>), or 0 when it must not change.
    ///     <para>
    ///         ⚠ This is a different counter from <see cref="PatchVersion"/>. A delta update never advances it;
    ///         only a round that actually rewrites the base tier may. Writing the patch version here (which an
    ///         earlier revision did) overwrote 6,521,279 with 6,593,596 and corrupted the official launcher's
    ///         bookkeeping. Leave it 0 unless the base tier changed.
    ///     </para>
    /// </summary>
    public long PackageVersion { get; init; }

    /// <summary>
    ///     The decrypted remote patch manifest (<c>OB_patchmd5_*.txt</c>) the plan was built from.
    ///     <para>
    ///         It is written back as the launcher's own record once the update succeeded, with its version fields
    ///         replaced by <see cref="PatchVersion"/> - the official launcher reads that file, not
    ///         <c>pkgversion</c>.
    ///     </para>
    /// </summary>
    public string? LauncherRecord { get; init; }

    /// <summary>
    ///     Set when the remote list could not be obtained or carried no packages.
    ///     <para>
    ///         An empty plan normally means "nothing to do", but without a remote list it means "unknown". The
    ///         installer must fail in that case instead of reporting the installation as complete.
    ///     </para>
    /// </summary>
    public bool IsRemoteListUnavailable { get; set; }

    /// <summary>
    ///     Set for an <c>Install</c> plan whose base or shader tier cannot be assembled in a form the game accepts.
    ///     The installer refuses such a plan before downloading tens of gigabytes.
    /// </summary>
    public bool IsFreshInstallUnsupported { get; set; }

    /// <summary>
    ///     Whether this plan represents a fresh installation (writing the full vendor bookkeeping set on commit).
    /// </summary>
    public bool IsFreshInstall { get; init; }

    /// <summary>
    ///     Whether this plan applies an engine payload (mini-pack) update to an existing installation.
    /// </summary>
    public bool HasEngineUpdate { get; init; }

    /// <summary>
    ///     The <c>current_version</c> timestamp from the mini-pack manifest (written to <c>latest_engine_ver</c>).
    /// </summary>
    public string LatestEngineVersion { get; set; } = string.Empty;

    /// <summary>
    ///     The engine version string (e.g. <c>261120211740_e1149906e_s2-release</c>) for <c>gameversion</c>.
    /// </summary>
    public string EngineVersion { get; set; } = string.Empty;

    /// <summary>
    ///     The <c>pkgcheck</c> hash of <c>package_resource.info</c> announced by <c>md5_engine.txt</c>.
    /// </summary>
    public string PackageCheck { get; set; } = string.Empty;

    /// <summary>
    ///     Whether this fresh-install plan has resolved all required tier assemblies and vendor bookkeeping inputs
    ///     (<c>Patch.mpkinfo</c>, clean <c>ResourceExA.patchinfo</c>, binary v4 <c>ResourceExA.mpkinfo</c>,
    ///     <c>pkgversion</c>, <c>pkgcheck</c>, <c>latest_engine_ver</c>, and state files) verified on live S2
    ///     (2026-12-06) to launch cleanly with zero re-downloads.
    /// </summary>
    public bool IsVendorLayoutVerified { get; set; }

    /// <summary>
    ///     The base tier work of a fresh installation, or <c>null</c> when the plan has none.
    ///     <para>
    ///         The base tier cannot be expressed as a list of whole files to download: the vendor serves it only as
    ///         a pool of chunks, and the shard files are what the plugin writes to disk by concatenating those
    ///         chunks. Keeping the steps here keeps the reported size, the download progress and the assembly in
    ///         one place (see <see cref="NeteaseGamesBaseAssembler" />).
    ///     </para>
    /// </summary>
    public NeteaseGamesBaseAssemblyPlan? BaseAssembly { get; set; }

    /// <summary>The shader tier work of a fresh installation, or <c>null</c> when the plan has none.</summary>
    public NeteaseGamesBaseAssemblyPlan? ShaderAssembly { get; set; }

    /// <summary>
    ///     Incremental base-tier update plan (<c>Patch*.mpk</c> + <c>Patch.mpkinfo</c>) when an update round
    ///     advances <c>@bigpatchmd5@</c>, or <c>null</c> when the base tier did not change.
    /// </summary>
    public NeteaseGamesIncrementalTierPlan? BaseIncrementalPatch { get; set; }

    /// <summary>
    ///     Incremental shader-tier update plan (<c>ResourceExA*.mpk</c> + <c>ResourceExA.patchinfo</c> +
    ///     <c>ResourceExA.mpkinfo</c>) when an update round advances <c>@shadercachelistmd5@</c>, or <c>null</c>.
    /// </summary>
    public NeteaseGamesIncrementalTierPlan? ShaderIncrementalPatch { get; set; }

    /// <summary>The shader cache list of the round, when it was fetched (it carries the per-resource hash and size).</summary>
    public NeteaseGamesShaderCacheList? ShaderCacheList { get; set; }

    /// <summary>
    ///     The remote patch list of the round, when it was fetched.
    ///     <para>
    ///         Its <c>common</c> / <c>windows64_common</c> sections carry the 64 bit content hash of every resource,
    ///         which is what the vendor's base index stores in its <c>hash</c> column. Measured 2026-10-26: 232,449
    ///         of the vendor's 232,450 rows carry exactly the hash this list announces.
    ///     </para>
    /// </summary>
    public NeteaseGamesPatchList? RemotePatchList { get; set; }

    /// <summary>The staging directory every object is downloaded into.</summary>
    public string StagingDirectory { get; init; } = string.Empty;

    private long _downloaded;

    /// <summary>The number of packages in the plan.</summary>
    public int PackageCount => CountOf(NeteaseGamesDownloadKind.Package);

    /// <summary>The number of indexes in the plan.</summary>
    public int IndexCount => CountOf(NeteaseGamesDownloadKind.Index);

    /// <summary>The number of loose files in the plan.</summary>
    public int LooseCount => CountOf(NeteaseGamesDownloadKind.LooseFile);

    /// <summary>Whether the plan is empty (nothing to do).</summary>
    public bool IsEmpty => Items.Count == 0 &&
                           (BaseAssembly is null || BaseAssembly.Steps.Count == 0) &&
                           (ShaderAssembly is null || ShaderAssembly.Steps.Count == 0) &&
                           (BaseIncrementalPatch is null || !BaseIncrementalPatch.HasChanges) &&
                           (ShaderIncrementalPatch is null || !ShaderIncrementalPatch.HasChanges);

    /// <summary>
    ///     The number of objects the run actually downloads: every assembled chunk plus every incremental chunk
    ///     plus every plan item.
    ///     <para>
    ///         This is the denominator of the host's "N / M" badge. It deliberately counts chunks: the two tier
    ///         assemblies download ~11,000 of them and take the overwhelming majority of a fresh installation, so
    ///         reporting only <see cref="Items" /> (342) left the badge at "0 / 342" for the whole assembly phase
    ///         (measured 2026-10-26).
    ///     </para>
    /// </summary>
    public int TotalWorkUnits
        => Items.Count +
           (BaseAssembly?.Steps.Count ?? 0) +
           (ShaderAssembly?.Steps.Count ?? 0) +
           (BaseIncrementalPatch?.Chunks.Count ?? 0) +
           (ShaderIncrementalPatch?.Chunks.Count ?? 0);

    /// <summary>The number of bytes that are already on disk.</summary>
    public long DownloadedSize => Interlocked.Read(ref _downloaded);

    /// <summary>The total number of bytes to download.</summary>
    /// <remarks>
    ///     The base / shader assembly contributes only its chunk bytes: the standalone loose chunks it also carries
    ///     are added to <see cref="Items" /> as ordinary objects, and counting them in both places overstated the
    ///     total by 119,967 bytes on the live branch (measured 2026-10-26).
    /// </remarks>
    public long TotalSize
    {
        get
        {
            long total = BaseAssembly?.AssemblySize ?? 0;
            if (ShaderAssembly is not null)
            {
                total += ShaderAssembly.AssemblySize;
            }

            if (BaseIncrementalPatch is not null)
            {
                total += BaseIncrementalPatch.DownloadSize;
            }

            if (ShaderIncrementalPatch is not null)
            {
                total += ShaderIncrementalPatch.DownloadSize;
            }

            foreach (NeteaseGamesDownloadItem item in Items)
            {
                total += item.ExpectedSize;
            }

            return total;
        }
    }

    /// <summary>Whether any object carries a verifiable MD5.</summary>
    public bool HasVerifiableObjects
    {
        get
        {
            foreach (NeteaseGamesDownloadItem item in Items)
            {
                if (!string.IsNullOrEmpty(item.ExpectedMd5))
                {
                    return true;
                }
            }

            return false;
        }
    }

    /// <summary>Records that an object was downloaded.</summary>
    /// <param name="bytes">The size of the object.</param>
    public void ReportDownloaded(long bytes) => Interlocked.Add(ref _downloaded, bytes);

    /// <summary>Deletes the staging directory; a leftover directory is not fatal.</summary>
    public void CleanStaging()
    {
        if (string.IsNullOrEmpty(StagingDirectory))
        {
            return;
        }

        try
        {
            if (Directory.Exists(StagingDirectory))
            {
                Directory.Delete(StagingDirectory, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SharedStatic.InstanceLogger?.LogWarning(
                "[NeteaseGames] The staging directory '{Path}' could not be removed: {Msg}", StagingDirectory, ex.Message);
        }
    }

    private int CountOf(NeteaseGamesDownloadKind kind)
    {
        int count = 0;
        foreach (NeteaseGamesDownloadItem item in Items)
        {
            if (item.Kind == kind)
            {
                count++;
            }
        }

        return count;
    }

    /// <summary>
    ///     Assigns the staged paths of every object below the given staging directory.
    /// </summary>
    /// <param name="stagingDirectory">The staging directory.</param>
    public void AssignStaging(string stagingDirectory)
    {
        int index = 0;
        foreach (NeteaseGamesDownloadItem item in Items)
        {
            // A staged path must never be empty: the downloader opens the file and the applier moves it, and an
            // empty path turns into ArgumentException("path") - which on a 60 GB run happens only at the very end.
            // A side file whose target name is empty borrows the last segment of its remote path instead.
            string name = Path.GetFileName(item.TargetRelativePath);
            if (string.IsNullOrEmpty(name))
            {
                name = Path.GetFileName(item.RelativePath);
            }

            // The staged name is an ordinal, so two objects with the same file name (a package and its index
            // often share the stem) can never overwrite each other while they are being downloaded.
            item.StagedPath = Path.Combine(stagingDirectory, $"{index:D6}_{name}");
            index++;
        }
    }
}

/// <summary>
///     Downloads the NetEase content payload.
///     <para>
///         The host and the signing requirement are properties of the <b>object</b>, not of the downloader:
///         patch packages come from the content hosts (<c>h74.gph.netease.com</c> and its mirrors, signed or not),
///         while the engine payload lives on <c>h74.gdl.netease.com</c> and answers <c>403</c> without the
///         signature. Downloads resume from a partial file and are verified by MD5 when the server announces one.
///     </para>
/// </summary>
public sealed class NeteaseGamesDownloader
{
    /// <summary>How many transfers may overlap by default.</summary>
    public const int DefaultParallelism = 4;

    /// <summary>The size of the copy buffer.</summary>
    private const int BufferSize = 1024 * 1024;

    /// <summary>How often a single object is attempted per content host before it is given up.</summary>
    private const int AttemptsPerHost = 2;

    private readonly HttpClient _httpClient;
    private readonly List<string> _contentRoots;
    private readonly NeteaseGamesPerFileProgressTracker? _perFileTracker;

    /// <summary>
    ///     Creates a downloader.
    /// </summary>
    /// <param name="httpClient">The client used for the transfers.</param>
    /// <param name="contentRoots">The content roots to try, in order; the defaults are used when null.</param>
    /// <param name="perFileTracker">
    ///     Optional serialized per-file progress tracker fed into Collapse's inner progress ring.
    /// </param>
    public NeteaseGamesDownloader(
        HttpClient httpClient,
        IEnumerable<string>? contentRoots = null,
        NeteaseGamesPerFileProgressTracker? perFileTracker = null)
    {
        _httpClient = httpClient;
        _contentRoots = contentRoots is null
            ? [NeteaseGamesEndpoints.ContentHostUrl, .. NeteaseGamesContentEndpoints.ContentMirrorHosts.Select(h => "https://" + h + "/")]
            : [.. contentRoots];
        _perFileTracker = perFileTracker;
    }

    /// <summary>Builds the candidate URLs for a content path.</summary>
    /// <param name="relativePath">The path relative to the content root.</param>
    public IReadOnlyList<Uri> BuildUris(string relativePath)
        => BuildUris(relativePath, hosts: null, requiresSignature: false);

    /// <summary>
    ///     Builds the candidate URLs for a content path on the given hosts.
    /// </summary>
    /// <param name="relativePath">The path relative to the content root.</param>
    /// <param name="hosts">The hosts to try, in order, or <c>null</c> for the default content hosts.</param>
    /// <param name="requiresSignature">Whether to append the <c>key1</c>/<c>key2</c> signature.</param>
    public IReadOnlyList<Uri> BuildUris(string relativePath, IReadOnlyList<string>? hosts, bool requiresSignature)
    {
        List<Uri> uris = [];
        DateTimeOffset now = DateTimeOffset.UtcNow;
        IEnumerable<string> roots = hosts is { Count: > 0 }
            ? hosts.Select(h => h.Contains("://", StringComparison.Ordinal) ? h.TrimEnd('/') + "/" : "https://" + h.TrimEnd('/') + "/")
            : _contentRoots;

        foreach (string root in roots)
        {
            string url = root.TrimEnd('/') + "/" + relativePath.TrimStart('/');
            uris.Add(new Uri(requiresSignature ? NeteaseGamesUrlSigner.Sign(url, now) : url));
        }

        return uris;
    }

    /// <summary>
    ///     Downloads an object into its staged path, resuming a partial download when possible and verifying
    ///     the MD5 afterwards.
    /// </summary>
    /// <param name="item">The object to download.</param>
    /// <param name="progress">Reports the number of bytes that are on disk.</param>
    /// <param name="token">Cancel token.</param>
    /// <param name="suppressPerFile">
    ///     When <c>true</c>, skips opening a per-item scope on the per-file progress tracker (used by
    ///     <see cref="NeteaseGamesBaseAssembler" /> when tracking a higher-level ~500 MB shard file scope).
    /// </param>
    /// <returns>Whether the object is complete and verified.</returns>
    public async Task<bool> DownloadAsync(
        NeteaseGamesDownloadItem item,
        Action<long>? progress,
        CancellationToken token,
        bool suppressPerFile = false)
    {
        string? directory = Path.GetDirectoryName(item.StagedPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        using NeteaseGamesPerFileProgressTracker.TransferScope perFile =
            !suppressPerFile && _perFileTracker is not null && item.ExpectedSize > 0
                ? _perFileTracker.Begin(item.ExpectedSize)
                : default;

        long alreadyDownloaded = 0;
        if (File.Exists(item.StagedPath))
        {
            alreadyDownloaded = new FileInfo(item.StagedPath).Length;

            // An object whose size the manifest does not announce cannot be resumed: there is no way to tell a
            // partial file from a complete one, and the staged file may be the previous round's copy. Keeping it
            // made the request carry "Range: bytes=<file length>-" against a file of exactly that length, which the
            // edge answers with 416 - and a fresh installation then failed on the last object of the plan
            // (measured 2026-10-26, shadercachelist_dx12.txt, 7,985,520 bytes staged).
            if (item.ExpectedSize <= 0)
            {
                DeleteStaged(item);
                alreadyDownloaded = 0;
            }

            // A file that is already complete must not be requested again: the resume would ask for a range
            // that starts behind the end of the file, and the edge answers with "416 Not Satisfiable".
            if (item.ExpectedSize > 0 && alreadyDownloaded == item.ExpectedSize)
            {
                if (await IsVerifiedAsync(item, token).ConfigureAwait(false))
                {
                    SharedStatic.InstanceLogger?.LogInformation(
                        "[NeteaseGames] '{Path}' is already complete ({Size} bytes)", item.StagedPath, alreadyDownloaded);
                    progress?.Invoke(alreadyDownloaded);
                    perFile.Update(alreadyDownloaded, force: true);
                    perFile.MarkCompleted();
                    return true;
                }

                DeleteStaged(item);
                alreadyDownloaded = 0;
            }
        }

        perFile.Update(alreadyDownloaded, force: true);

        Exception? lastError = null;
        foreach (Uri uri in BuildUris(item.RelativePath, item.Hosts, item.RequiresSignature))
        {
            for (int attempt = 1; attempt <= AttemptsPerHost; attempt++)
            {
                token.ThrowIfCancellationRequested();

                // A retry always starts from whatever is on disk at that moment; a corrupt or partly written
                // file is dropped first, otherwise the next attempt would append to garbage.
                if (File.Exists(item.StagedPath))
                {
                    long current = new FileInfo(item.StagedPath).Length;
                    if (item.ExpectedSize > 0 && current > item.ExpectedSize)
                    {
                        DeleteStaged(item);
                        current = 0;
                    }

                    alreadyDownloaded = current;
                }

                try
                {
                    (bool ok, bool corrupt) = await DownloadFromAsync(uri, item, alreadyDownloaded, progress, perFile, token)
                        .ConfigureAwait(false);
                    if (ok)
                    {
                        perFile.MarkCompleted();
                        return true;
                    }

                    if (corrupt)
                    {
                        DeleteStaged(item);
                        alreadyDownloaded = 0;
                        perFile.Update(0, force: true);
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex) when (ex is HttpRequestException or IOException)
                {
                    lastError = ex;
                    SharedStatic.InstanceLogger?.LogWarning(
                        "[NeteaseGames] Download failed for {Uri} (attempt {Attempt}/{Attempts}): {Msg}",
                        uri, attempt, AttemptsPerHost, ex.Message);
                }

                if (attempt < AttemptsPerHost)
                {
                    // Exponential backoff: a busy edge recovers within a second or two.
                    TimeSpan delay = TimeSpan.FromMilliseconds(400 * (1 << (attempt - 1)));
                    try
                    {
                        await Task.Delay(delay, token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                }
            }
        }

        if (lastError is not null)
        {
            SharedStatic.InstanceLogger?.LogError(
                "[NeteaseGames] '{Path}' could not be downloaded: {Msg}", item.RelativePath, lastError.Message);
            return false;
        }

        SharedStatic.InstanceLogger?.LogError(
            "[NeteaseGames] '{Path}' was refused by every content host", item.RelativePath);
        return false;
    }

    /// <summary>Deletes the staged file of an object, ignoring the failure.</summary>
    private static void DeleteStaged(NeteaseGamesDownloadItem item)
    {
        try
        {
            if (File.Exists(item.StagedPath))
            {
                File.Delete(item.StagedPath);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The next attempt overwrites it anyway.
        }
    }

    /// <summary>Checks whether a staged file matches the announced size and MD5.</summary>
    private static async Task<bool> IsVerifiedAsync(NeteaseGamesDownloadItem item, CancellationToken token)
    {
        if (item.ExpectedSize > 0 && new FileInfo(item.StagedPath).Length != item.ExpectedSize)
        {
            return false;
        }

        if (string.IsNullOrEmpty(item.ExpectedMd5))
        {
            // Nothing to verify against: trust the size the server announced.
            return item.ExpectedSize > 0;
        }

        string actual = await ComputeMd5Async(item.StagedPath, token).ConfigureAwait(false);
        return string.Equals(actual, item.ExpectedMd5, StringComparison.OrdinalIgnoreCase);
    }

    private async Task<(bool Ok, bool Corrupt)> DownloadFromAsync(
        Uri uri,
        NeteaseGamesDownloadItem item,
        long alreadyDownloaded,
        Action<long>? progress,
        NeteaseGamesPerFileProgressTracker.TransferScope perFile,
        CancellationToken token)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, uri);
        if (alreadyDownloaded > 0)
        {
            request.Headers.Range = new RangeHeaderValue(alreadyDownloaded, null);
        }

        using HttpResponseMessage response = await _httpClient
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token)
            .ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            SharedStatic.InstanceLogger?.LogWarning(
                "[NeteaseGames] Content host refused {Uri} with {Status}", uri, (int)response.StatusCode);

            // 416 means the range we asked for is past the end of the object. Whatever is on disk is not a usable
            // prefix, so it is dropped and the next attempt (or the next host) starts from zero instead of asking
            // for the same impossible range again - which is how a single unknown-size object failed every host
            // and cancelled the whole run (measured 2026-10-26).
            if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable && alreadyDownloaded > 0)
            {
                DeleteStaged(item);
                return (false, true);
            }

            return (false, false);
        }

        // Strict HTTP 206 validation: if a CDN/proxy returned 206 without a matching Content-Range start offset,
        // appending would silently corrupt the file. Reject as corrupt so the next attempt restarts cleanly from 0.
        bool append = false;
        if (alreadyDownloaded > 0 && response.StatusCode == HttpStatusCode.PartialContent)
        {
            ContentRangeHeaderValue? contentRange = response.Content.Headers.ContentRange;
            if (contentRange?.From != alreadyDownloaded ||
                (item.ExpectedSize > 0 && contentRange.Length is { } totalLen && totalLen != item.ExpectedSize))
            {
                SharedStatic.InstanceLogger?.LogWarning(
                    "[NeteaseGames] Host returned mismatched HTTP 206 Content-Range '{Range}' for '{Path}' (requested offset {Offset}, expected size {Size}); restarting from 0",
                    contentRange, item.RelativePath, alreadyDownloaded, item.ExpectedSize);
                return (false, true);
            }

            append = true;
        }

        // The server may ignore the range (200) - then the file has to be written from the beginning again.
        long written = append ? alreadyDownloaded : 0;
        if (!append && alreadyDownloaded > 0)
        {
            perFile.Update(0, force: true);
        }

        await using Stream source = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        await using (FileStream target = new(
            item.StagedPath,
            append ? FileMode.Append : FileMode.Create,
            FileAccess.Write,
            FileShare.None,
            bufferSize: BufferSize,
            useAsync: true))
        {
            // The buffer is rented: a content package is up to 800 MB, and allocating a fresh megabyte per file
            // (or per retry) puts avoidable pressure on the large object heap.
            byte[] buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
            nint speedLimiterContext = SpeedLimiterService.CreateServiceContext();
            try
            {
                int read;
                while ((read = await source.ReadAsync(buffer.AsMemory(0, BufferSize), token).ConfigureAwait(false)) > 0)
                {
                    await target.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
                    written += read;
                    progress?.Invoke(written);
                    perFile.Update(written);
                    await SpeedLimiterService.AddBytesOrWaitAsync(speedLimiterContext, read, token).ConfigureAwait(false);
                }
            }
            finally
            {
                SpeedLimiterService.FreeServiceContext(speedLimiterContext);
                ArrayPool<byte>.Shared.Return(buffer);
            }

            await target.FlushAsync(token).ConfigureAwait(false);
        }

        if (item.ExpectedSize > 0 && written != item.ExpectedSize)
        {
            SharedStatic.InstanceLogger?.LogWarning(
                "[NeteaseGames] '{Path}' has a wrong size ({Actual} instead of {Expected})",
                item.RelativePath, written, item.ExpectedSize);
            return (false, true);
        }

        if (string.IsNullOrEmpty(item.ExpectedMd5))
        {
            return (true, false);
        }

        string actual = await ComputeMd5Async(item.StagedPath, token).ConfigureAwait(false);
        if (!string.Equals(actual, item.ExpectedMd5, StringComparison.OrdinalIgnoreCase))
        {
            SharedStatic.InstanceLogger?.LogWarning(
                "[NeteaseGames] MD5 mismatch for '{Path}': expected {Expected}, got {Actual}",
                item.RelativePath, item.ExpectedMd5, actual);
            return (false, true);
        }

        return (true, false);
    }

    /// <summary>
    ///     Downloads every object of a plan concurrently, reporting the total number of bytes on disk.
    ///     <para>
    ///         A game payload is tens of gigabytes across hundreds of objects, so the transfers are overlapped.
    ///         The reported progress is the sum over all objects (it never goes backwards because each object
    ///         only grows), which is exactly what the host expects from a single byte counter.
    ///     </para>
    /// </summary>
    /// <param name="items">The objects to download.</param>
    /// <param name="parallelism">How many transfers may run at the same time.</param>
    /// <param name="progress">Reports the total number of bytes that are on disk.</param>
    /// <param name="token">Cancel token.</param>
    /// <returns>The objects that could not be downloaded (empty on success).</returns>
    public async Task<IReadOnlyList<NeteaseGamesDownloadItem>> DownloadAllAsync(
        IReadOnlyList<NeteaseGamesDownloadItem> items,
        int parallelism,
        Action<long>? progress,
        CancellationToken token,
        Action? completed = null)
    {
        ArgumentNullException.ThrowIfNull(items);

        List<NeteaseGamesDownloadItem> failed = [];
        if (items.Count == 0)
        {
            return failed;
        }

        // Per object byte counters: the total is their sum, so an object that already had bytes on disk from a
        // previous run is accounted for from the start.
        long[] perItem = new long[items.Count];
        for (int i = 0; i < items.Count; i++)
        {
            perItem[i] = GetExistingLength(items[i].StagedPath);
        }

        long total = 0;
        foreach (long value in perItem)
        {
            total += value;
        }

        progress?.Invoke(total);

        object gate = new();
        long reported = total;

        await Parallel.ForEachAsync(
            Enumerable.Range(0, items.Count),
            new ParallelOptions
            {
                MaxDegreeOfParallelism = Math.Max(1, parallelism),
                CancellationToken = token
            },
            async (index, innerToken) =>
            {
                NeteaseGamesDownloadItem item = items[index];

                // Each object reports its own running total; the shared counter is advanced by the delta.
                long itemStart = perItem[index];
                bool ok = await DownloadAsync(
                        item,
                        bytes =>
                        {
                            long delta = bytes - itemStart;
                            if (delta <= 0)
                            {
                                return;
                            }

                            itemStart = bytes;
                            long current;
                            lock (gate)
                            {
                                reported += delta;
                                current = reported;
                            }

                            progress?.Invoke(current);
                        },
                        innerToken)
                    .ConfigureAwait(false);

                if (!ok)
                {
                    lock (gate)
                    {
                        failed.Add(item);
                    }

                    return;
                }

                completed?.Invoke();
            }).ConfigureAwait(false);

        return failed;
    }

    /// <summary>Returns the length of a file, or 0 when it does not exist.</summary>
    private static long GetExistingLength(string path)
    {
        try
        {
            return File.Exists(path) ? new FileInfo(path).Length : 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    /// <summary>Computes the MD5 of a file.</summary>
    /// <param name="path">The path of the file.</param>
    /// <param name="token">Cancel token.</param>
    public static async Task<string> ComputeMd5Async(string path, CancellationToken token)
    {
        await using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 1024, useAsync: true);
        byte[] hash = await MD5.HashDataAsync(stream, token).ConfigureAwait(false);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}
