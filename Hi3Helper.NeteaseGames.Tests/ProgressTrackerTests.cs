using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Hi3Helper.NeteaseGames.Core;
using Hi3Helper.NeteaseGames.Core.Management;
using Hi3Helper.Plugin.Core.Management;
using Xunit;

namespace Hi3Helper.NeteaseGames.Tests;

/// <summary>
///     The progress the plugin reports is the only thing the host uses for the bar, the percentage and the speed
///     (<c>PluginGameInstallWrapper.UpdateProgressCallback</c> derives the speed from
///     <c>DownloadedBytes - LastDownloaded</c>). A live run on 2026-10-26 oscillated between 5 MB and 9 MB out of
///     66 GB and jumped backwards, because the assemblers reported one chunk's size at a time as if it were the
///     running total. These tests pin the counter to "monotonically increasing, phase agnostic".
/// </summary>
public class ProgressTrackerTests
{
    /// <summary>Collects every value the tracker hands to the host.</summary>
    private sealed class Recorder
    {
        public List<long> Bytes { get; } = [];
        public List<int> Counts { get; } = [];

        public InstallProgressDelegate Callback => (in InstallProgress progress) =>
        {
            Bytes.Add(progress.DownloadedBytes);
            Counts.Add(progress.DownloadedCount);
        };
    }

    /// <summary>
    ///     The bug: the base assembler calls back once per chunk with <b>that chunk's size</b>. Feeding it straight to
    ///     the host made the counter restart from ~5 MB every time.
    /// </summary>
    [Fact]
    public void AddDelta_AccumulatesChunkSizes()
    {
        Recorder recorder = new();
        NeteaseGamesProgressTracker tracker = new(recorder.Callback, totalBytes: 1000, totalCount: 3);

        tracker.AddDelta(200);
        tracker.AddDelta(300);
        tracker.AddDelta(100);

        Assert.Equal([200L, 500L, 600L], recorder.Bytes);
    }

    /// <summary>
    ///     A second assembly phase starts its own chunk list from zero. Because deltas are added, the counter keeps
    ///     climbing across phases instead of dropping back to the size of the first chunk of the new phase.
    /// </summary>
    [Fact]
    public void AddDelta_KeepsClimbingAcrossPhases()
    {
        Recorder recorder = new();
        NeteaseGamesProgressTracker tracker = new(recorder.Callback, totalBytes: 1000, totalCount: 3);

        // base tier
        tracker.AddDelta(400);
        tracker.AddDelta(400);
        // shader tier: a fresh sequence of per-chunk sizes
        tracker.AddDelta(150);

        Assert.Equal([400L, 800L, 950L], recorder.Bytes);
        for (int i = 1; i < recorder.Bytes.Count; i++)
        {
            Assert.True(recorder.Bytes[i] >= recorder.Bytes[i - 1], "the counter must never decrease");
        }
    }

    /// <summary>
    ///     The delta downloader reports the running total of its own phase. A value below the previous maximum means
    ///     the phase started over (a retry re-reads the staged files from zero), and re-adding those bytes would
    ///     count them twice - so everything at or below the previous maximum is ignored, and the counter only moves
    ///     forward again once the phase passes where it had reached.
    /// </summary>
    [Fact]
    public void SetAbsolute_ConvertsToDeltasAndIgnoresRegression()
    {
        Recorder recorder = new();
        NeteaseGamesProgressTracker tracker = new(recorder.Callback, totalBytes: 1000, totalCount: 3);

        tracker.SetAbsolute(100);
        tracker.SetAbsolute(250);
        // a retry restarts the phase's own counter: these are bytes that were already counted
        tracker.SetAbsolute(50);
        tracker.SetAbsolute(120);
        tracker.SetAbsolute(300);

        Assert.Equal([100L, 250L, 300L], recorder.Bytes);
    }

    /// <summary>
    ///     Bytes left on disk by an interrupted run count from the start, so a resumed installation does not begin
    ///     at 0 % and then leap forward.
    /// </summary>
    [Fact]
    public void AddExisting_CountsTowardsTheTotal()
    {
        Recorder recorder = new();
        NeteaseGamesProgressTracker tracker = new(recorder.Callback, totalBytes: 1000, totalCount: 3);

        tracker.AddExisting(600);
        tracker.AddDelta(100);

        Assert.Equal([600L, 700L], recorder.Bytes);
    }

    /// <summary>
    ///     Every finished object advances the count, including the assembled chunks: a fresh installation downloads
    ///     ~11,000 chunks and 342 plan items, and the badge has to move during the assembly (it sat at "0 / 342" for
    ///     the whole first phase when only plan items were counted).
    /// </summary>
    [Fact]
    public void AddDelta_AdvancesTheCount()
    {
        Recorder recorder = new();
        NeteaseGamesProgressTracker tracker = new(recorder.Callback, totalBytes: 1000, totalCount: 3);

        tracker.AddDelta(100);
        tracker.AddDelta(100);

        Assert.Equal([1, 2], recorder.Counts);
    }

    /// <summary>
    ///     A resumed prefix arrives as one callback carrying several bytes and several units, and must land as
    ///     exactly that many units - otherwise a resumed run's badge starts behind its byte counter.
    /// </summary>
    [Fact]
    public void AddDelta_AcceptsAUnitCountForAResumedPrefix()
    {
        Recorder recorder = new();
        NeteaseGamesProgressTracker tracker = new(recorder.Callback, totalBytes: 1000, totalCount: 10);

        tracker.AddDelta(500, units: 6);
        tracker.AddDelta(100, units: 1);

        Assert.Equal([6, 7], recorder.Counts);
        Assert.Equal([500L, 600L], recorder.Bytes);
    }

    /// <summary>The delta downloader reports bytes separately, so its completion callback only moves the count.</summary>
    [Fact]
    public void AddCompletedUnit_CountsWithoutBytes()
    {
        Recorder recorder = new();
        NeteaseGamesProgressTracker tracker = new(recorder.Callback, totalBytes: 1000, totalCount: 3);

        tracker.AddCompletedUnit();
        tracker.AddCompletedUnit();

        Assert.Equal([1, 2], recorder.Counts);
        Assert.Equal([0L, 0L], recorder.Bytes);
    }

    /// <summary>Completion lands both counters on their maximum.</summary>
    [Fact]
    public void Complete_ReachesBothMaximums()
    {
        Recorder recorder = new();
        NeteaseGamesProgressTracker tracker = new(recorder.Callback, totalBytes: 1000, totalCount: 342);

        tracker.AddDelta(100);
        tracker.Complete();

        Assert.Equal(1000, recorder.Bytes[^1]);
        Assert.Equal(342, recorder.Counts[^1]);
    }

    /// <summary>An overshoot must not produce a percentage above 100.</summary>
    [Fact]
    public void Bytes_AreClampedToTheTotal()
    {
        Recorder recorder = new();
        NeteaseGamesProgressTracker tracker = new(recorder.Callback, totalBytes: 100, totalCount: 1);

        tracker.AddDelta(80);
        tracker.AddDelta(80);

        Assert.Equal([80L, 100L], recorder.Bytes);
    }

    /// <summary>A tracker with no host callback must still account bytes (it is used on the non-UI paths too).</summary>
    [Fact]
    public void NullDelegate_StillTracks()
    {
        NeteaseGamesProgressTracker tracker = new(null, totalBytes: 100, totalCount: 1);

        tracker.AddDelta(40);
        tracker.AddDelta(60);

        Assert.Equal(100, tracker.Bytes);
    }

    /// <summary>
    ///     Streaming chunk bytes must advance the outer byte total on the throttle cadence without incrementing the
    ///     completed chunk count; completing the chunk via <c>AddDelta(0, 1)</c> then moves only the count.
    /// </summary>
    [Fact]
    public void AddBytes_StreamsThrottledDeltasWithoutAdvancingCount()
    {
        long tick = 1000;
        Recorder recorder = new();
        NeteaseGamesProgressTracker tracker = new(
            recorder.Callback,
            totalBytes: 1000,
            totalCount: 2,
            clock: () => tick,
            streamThrottleMs: 100);

        tracker.AddBytes(100);
        Assert.Equal([100L], recorder.Bytes);
        Assert.Equal([0], recorder.Counts);

        // Within 100ms throttle window: bytes are accounted internally, host callback is skipped.
        tick += 40;
        tracker.AddBytes(150);
        Assert.Single(recorder.Bytes);
        Assert.Equal(250, tracker.Bytes);

        // Once 100ms elapses, accumulated bytes flush immediately.
        tick += 70;
        tracker.AddBytes(50);
        Assert.Equal([100L, 300L], recorder.Bytes);
        Assert.Equal([0, 0], recorder.Counts);

        // Chunk completion advances count immediately without double-counting bytes.
        tracker.AddDelta(0, 1);
        Assert.Equal([100L, 300L, 300L], recorder.Bytes);
        Assert.Equal([0, 0, 1], recorder.Counts);
    }

    private sealed class SlowSplitStream(byte[] data, int sliceSize, int failAfterBytes = -1) : Stream
    {
        private int _pos;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => data.Length;
        public override long Position { get => _pos; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (failAfterBytes >= 0 && _pos >= failAfterBytes)
            {
                throw new IOException("Simulated mid-chunk disconnect");
            }

            if (_pos >= data.Length)
            {
                return ValueTask.FromResult(0);
            }

            int take = Math.Min(sliceSize, Math.Min(buffer.Length, data.Length - _pos));
            data.AsSpan(_pos, take).CopyTo(buffer.Span);
            _pos += take;
            return ValueTask.FromResult(take);
        }
    }

    private sealed class StreamingChunkHandler : HttpMessageHandler
    {
        private readonly Dictionary<string, byte[]> _payloads;
        private bool _failedOnce;

        public StreamingChunkHandler(Dictionary<string, byte[]> payloads) => _payloads = payloads;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string path = request.RequestUri!.AbsolutePath;
            foreach ((string name, byte[] bytes) in _payloads)
            {
                if (!path.EndsWith("/" + name, StringComparison.Ordinal))
                {
                    continue;
                }

                // Fail the very first request for c1 midway to verify retry watermark does not double-count.
                int failAt = !_failedOnce && name == "c1" ? bytes.Length / 2 : -1;
                if (failAt >= 0)
                {
                    _failedOnce = true;
                }

                HttpResponseMessage resp = new(HttpStatusCode.OK)
                {
                    Content = new StreamContent(new SlowSplitStream(bytes, sliceSize: 64, failAfterBytes: failAt))
                };
                resp.Content.Headers.ContentLength = bytes.Length;
                return Task.FromResult(resp);
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    /// <summary>
    ///     Regression test for v1.1.0 progress anomalies: base assembly must stream intermediate byte deltas into the
    ///     outer tracker while chunks are in flight (preventing 2-3s freezes and speed spikes) AND track the inner
    ///     per-file ring at the whole-shard granularity instead of resetting on every small chunk.
    /// </summary>
    [Fact]
    public async Task BaseAssembler_StreamsChunkBytesAndTracksPerShardPerFileProgress()
    {
        string root = Path.Combine(Path.GetTempPath(), $"sor_prog_{Guid.NewGuid():N}");
        string shardDir = Path.Combine(root, "shards");
        string stageDir = Path.Combine(root, "stage");
        Directory.CreateDirectory(root);
        try
        {
            byte[] c0 = new byte[256];
            byte[] c1 = new byte[256];
            byte[] c2 = new byte[256];
            Array.Fill(c0, (byte)0x11);
            Array.Fill(c1, (byte)0x22);
            Array.Fill(c2, (byte)0x33);
            const long shardTotal = 768;

            NeteaseGamesBaseAssemblyPlan plan = new() { ShardCount = 1 };
            plan.Steps.Add(new NeteaseGamesBaseAssembler.Step(new NeteaseGamesBigChunk("big_common", "c0", c0.Length, ["p0"], 1), 0, 0, "v1"));
            plan.Steps.Add(new NeteaseGamesBaseAssembler.Step(new NeteaseGamesBigChunk("big_common", "c1", c1.Length, ["p1"], 1), 0, 256, "v1"));
            plan.Steps.Add(new NeteaseGamesBaseAssembler.Step(new NeteaseGamesBigChunk("big_common", "c2", c2.Length, ["p2"], 1), 0, 512, "v1"));

            Recorder outer = new();
            NeteaseGamesProgressTracker tracker = new(outer.Callback, totalBytes: shardTotal, totalCount: 3, streamThrottleMs: 0);

            List<(long Done, long Total)> inner = [];
            NeteaseGamesPerFileProgressTracker perFile = new(
                emitter: (done, total) => inner.Add((done, total)),
                throttleMs: 0);

            using HttpClient http = new(new StreamingChunkHandler(new Dictionary<string, byte[]>
            {
                ["c0"] = c0,
                ["c1"] = c1,
                ["c2"] = c2
            }));
            NeteaseGamesDownloader downloader = new(http, ["https://mock.local/"], perFile);

            string? failed = await NeteaseGamesBaseAssembler.AssembleAsync(
                plan,
                shardDir,
                stageDir,
                downloader,
                tracker.AddDelta,
                TestContext.Current.CancellationToken,
                parallelism: 1,
                onBytes: tracker.AddBytes,
                perFileTracker: perFile);

            Assert.Null(failed);

            // Outer tracker must have received intermediate byte updates BEFORE chunk 1 completed (count == 0).
            Assert.Contains(outer.Bytes, static b => b > 0 && b < 256);
            Assert.Equal(shardTotal, tracker.Bytes);
            Assert.Equal(shardTotal, outer.Bytes[^1]);
            Assert.Equal(3, outer.Counts[^1]);

            for (int i = 1; i < outer.Bytes.Count; i++)
            {
                Assert.True(outer.Bytes[i] >= outer.Bytes[i - 1], "outer bytes must never regress");
            }

            // Inner per-file ring must track the whole 768-byte shard (never 256-byte individual chunks)
            // and increase monotonically from 0 to 768 without jumping backwards between chunks.
            Assert.NotEmpty(inner);
            Assert.All(inner, e => Assert.Equal(shardTotal, e.Total));
            Assert.Equal((shardTotal, shardTotal), inner[^1]);
            for (int i = 1; i < inner.Count; i++)
            {
                Assert.True(inner[i].Done >= inner[i - 1].Done, "per-shard inner ring must not jump backwards across chunks");
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
