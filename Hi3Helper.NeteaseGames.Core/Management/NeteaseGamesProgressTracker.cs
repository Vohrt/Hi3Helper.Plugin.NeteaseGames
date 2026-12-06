using System;
using System.Threading;
using Hi3Helper.Plugin.Core.Management;

namespace Hi3Helper.NeteaseGames.Core.Management;

/// <summary>
///     Turns the progress of the individual phases of a run into the single cumulative counter the host expects.
///     <para>
///         <see cref="InstallProgress.DownloadedBytes" /> is documented as "how many bytes <b>already</b> downloaded"
///         and the host derives both the percentage and the speed from it
///         (<c>PluginGameInstallWrapper.UpdateProgressCallback</c>: <c>readDownload = DownloadedBytes - LastDownloaded</c>).
///         Reporting anything other than a monotonically increasing total therefore produces exactly the symptoms the
///         live run showed on 2026-10-26: the bar oscillating between 5 MB and 9 MB out of 66 GB, and going backwards.
///     </para>
///     <para>
///         A run has three phases that report in different shapes:
///     </para>
///     <list type="number">
///         <item>the base tier assembly - one callback per finished chunk, carrying that chunk's size;</item>
///         <item>the shader tier assembly - the same;</item>
///         <item>the delta download - one callback per write, carrying the running total of that phase, plus one
///             callback per finished object.</item>
///     </list>
///     <para>
///         This type absorbs all three: deltas are added, absolute phase values are converted to deltas, and the result
///         is always a single total that never decreases.
///     </para>
///     <para>
///         <b>The object count.</b> It is reported against the plan's item count, so only work that the plan actually
///         lists may advance it. The two assemblies download ~11,000 chunks that the host does not see as items (they
///         are one work unit for the user, the tier itself), so their chunk callbacks add bytes but not count - see
///         <see cref="AddAssemblyChunk" />. Without that split the "N / M" badge jumped to its maximum in the first
///         seconds, and simply not counting anything at all left it at "0 / 342" for the whole run (both observed
///         live on 2026-10-26).
///     </para>
/// </summary>
public sealed class NeteaseGamesProgressTracker
{
    /// <summary>Default minimum interval between streaming byte-only progress callbacks to the host.</summary>
    public const long DefaultStreamThrottleMs = 100;

    private readonly object _gate = new();
    private readonly InstallProgressDelegate? _delegate;
    private readonly Func<long> _clock;
    private readonly long _streamThrottleMs;
    private readonly long _totalBytes;
    private readonly int _totalCount;

    private long _bytes;
    private int _count;
    private long _lastAbsolute;
    private long _lastReportTick;

    /// <summary>
    ///     Creates a tracker.
    /// </summary>
    /// <param name="progressDelegate">The host's callback (may be <c>null</c>).</param>
    /// <param name="totalBytes">The total the percentage is computed against.</param>
    /// <param name="totalCount">The total number of objects the run reports.</param>
    /// <param name="clock">Optional monotonic millisecond clock (for deterministic tests).</param>
    /// <param name="streamThrottleMs">Minimum interval in ms between streaming <see cref="AddBytes" /> reports.</param>
    public NeteaseGamesProgressTracker(
        InstallProgressDelegate? progressDelegate,
        long totalBytes,
        int totalCount,
        Func<long>? clock = null,
        long streamThrottleMs = DefaultStreamThrottleMs)
    {
        _delegate = progressDelegate;
        _totalBytes = totalBytes;
        _totalCount = totalCount;
        _clock = clock ?? (() => Environment.TickCount64);
        _streamThrottleMs = Math.Max(0, streamThrottleMs);
    }

    /// <summary>The number of bytes accounted for so far.</summary>
    public long Bytes
    {
        get
        {
            lock (_gate)
            {
                return _bytes;
            }
        }
    }

    /// <summary>
    ///     Records bytes that were already on disk before this run (a resumed installation). They count towards the
    ///     total, otherwise the bar would start at zero on a resumed run and jump when the first new byte arrives.
    /// </summary>
    /// <param name="bytes">The number of bytes already present.</param>
    /// <param name="count">The number of objects those bytes represent.</param>
    public void AddExisting(long bytes, int count = 0)
    {
        if (bytes <= 0 && count <= 0)
        {
            return;
        }

        lock (_gate)
        {
            _bytes += Math.Max(0, bytes);
            _count += Math.Max(0, count);
        }

        Report();
    }

    /// <summary>
    ///     Streams incremental downloaded bytes without advancing the completed work-unit count, throttled to
    ///     <see cref="DefaultStreamThrottleMs" /> so the host's total ring, downloaded size, speed, and ETA update
    ///     smoothly while large chunks are in flight instead of freezing until chunk completion.
    /// </summary>
    /// <param name="bytes">Positive byte delta received since the previous report.</param>
    public void AddBytes(long bytes)
    {
        if (bytes <= 0)
        {
            return;
        }

        lock (_gate)
        {
            _bytes += bytes;
        }

        Report(force: false);
    }

    /// <summary>
    ///     Adds the bytes of one finished object (the assemblers report this way) and counts it as one work unit.
    /// </summary>
    /// <param name="bytes">The size of the object that just finished.</param>
    /// <param name="units">How many work units that object stands for (one, unless a resumed prefix is folded in).</param>
    public void AddDelta(long bytes, int units = 1)
    {
        if (bytes <= 0 && units <= 0)
        {
            return;
        }

        lock (_gate)
        {
            _bytes += Math.Max(0, bytes);
            _count += Math.Max(0, units);
        }

        Report(force: true);
    }

    /// <summary>
    ///     Counts one finished work unit without adding bytes (the delta downloader reports bytes as a running total,
    ///     but finishes its objects one at a time).
    /// </summary>
    public void AddCompletedUnit()
    {
        lock (_gate)
        {
            _count++;
        }

        Report();
    }

    /// <summary>Marks the run as finished: the byte counter and the object count both reach their maximum.</summary>
    public void Complete()
    {
        lock (_gate)
        {
            _bytes = _totalBytes;
            _count = _totalCount;
        }

        Report();
    }

    /// <summary>
    ///     Records an absolute value from a phase that reports a running total (the delta downloader). The difference
    ///     against the previous absolute value is what gets added, so a phase that starts again at zero cannot make the
    ///     overall counter go backwards.
    /// </summary>
    /// <param name="absolute">The phase's running total.</param>
    public void SetAbsolute(long absolute)
    {
        long delta;
        lock (_gate)
        {
            delta = absolute - _lastAbsolute;
            if (delta <= 0)
            {
                return;
            }

            _lastAbsolute = absolute;
            _bytes += delta;
        }

        Report();
    }

    /// <summary>Reports the current total to the host immediately.</summary>
    public void Report() => Report(force: true);

    private void Report(bool force)
    {
        if (_delegate is null)
        {
            return;
        }

        long bytes;
        int count;
        lock (_gate)
        {
            long now = _clock();
            if (!force && _lastReportTick != 0 && now - _lastReportTick < _streamThrottleMs)
            {
                return;
            }

            _lastReportTick = now;
            bytes = _bytes;
            count = _count;
        }

        // A tracker can overshoot when a resumed phase re-reports bytes it had already counted; clamping keeps the
        // percentage the host computes inside 0..100.
        if (_totalBytes > 0 && bytes > _totalBytes)
        {
            bytes = _totalBytes;
        }

        if (_totalCount > 0 && count > _totalCount)
        {
            count = _totalCount;
        }

        InstallProgress progress = new()
        {
            DownloadedBytes = bytes,
            TotalBytesToDownload = _totalBytes,
            DownloadedCount = count,
            TotalCountToDownload = _totalCount,
            StateCount = count,
            TotalStateToComplete = _totalCount
        };

        _delegate(in progress);
    }
}
