using System.Collections.Concurrent;
using System.Diagnostics;
using TCC.Core.Devices;

namespace TCC.Protocols.Tests;

public class DeviceCommandQueueTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    /// <summary>Occupies the worker until <see cref="Release"/> so work can be queued behind it deterministically.</summary>
    private sealed class Blocker
    {
        private readonly ManualResetEventSlim _gate = new();
        public Task Task { get; }
        public Blocker(DeviceCommandQueue q) => Task = q.EnqueueAsync("block", _ => _gate.Wait(Timeout));
        public void Release() => _gate.Set();
    }

    [Fact]
    public async Task Commands_RunInSubmissionOrder_OnOneThread()
    {
        await using var q = new DeviceCommandQueue("t", TimeSpan.Zero);
        var order = new ConcurrentQueue<int>();
        var threads = new ConcurrentBag<int>();
        var tasks = Enumerable.Range(0, 50).Select(i => q.EnqueueAsync($"c{i}", _ =>
        {
            order.Enqueue(i);
            threads.Add(Environment.CurrentManagedThreadId);
        })).ToList();
        await Task.WhenAll(tasks).WaitAsync(Timeout);
        Assert.Equal(Enumerable.Range(0, 50), order);
        Assert.Single(threads.Distinct());
        Assert.NotEqual(Environment.CurrentManagedThreadId, threads.First());
        // The counter is bumped right after a command's task completes; one more command guarantees the first 50 are counted.
        await q.EnqueueAsync("sync", _ => { }).WaitAsync(Timeout);
        Assert.InRange(q.Statistics.CommandsRun, 50, 51);
    }

    [Fact]
    public async Task Commands_ReturnValues()
    {
        await using var q = new DeviceCommandQueue("t", TimeSpan.Zero);
        Assert.Equal(42, await q.EnqueueAsync("answer", _ => 42).WaitAsync(Timeout));
    }

    [Fact]
    public async Task Commands_RunBeforePendingFrames()
    {
        await using var q = new DeviceCommandQueue("t", TimeSpan.Zero);
        var order = new ConcurrentQueue<string>();
        var blocker = new Blocker(q);
        var frame = q.SubmitFrameAsync(_ => order.Enqueue("frame"));
        var command = q.EnqueueAsync("cmd", _ => order.Enqueue("command"));
        blocker.Release();
        await Task.WhenAll(blocker.Task, frame, command).WaitAsync(Timeout);
        Assert.Equal(["command", "frame"], order);
    }

    [Fact]
    public async Task Frames_AreCoalesced_NewestWins()
    {
        await using var q = new DeviceCommandQueue("t", TimeSpan.Zero);
        var sent = new ConcurrentQueue<int>();
        var blocker = new Blocker(q);
        for (var i = 1; i <= 4; i++)
        {
            var n = i;
            q.SubmitFrame(_ => sent.Enqueue(n));
        }
        var last = q.SubmitFrameAsync(_ => sent.Enqueue(5));
        blocker.Release();
        await last.WaitAsync(Timeout);

        Assert.Equal([5], sent);
        var stats = q.Statistics;
        Assert.Equal(1, stats.FramesSent);
        Assert.Equal(4, stats.FramesDropped);
        Assert.Equal(0, stats.Errors);
    }

    [Fact]
    public async Task SupersededFrameTask_CompletesWithoutRunning()
    {
        await using var q = new DeviceCommandQueue("t", TimeSpan.Zero);
        var ran = new ConcurrentQueue<string>();
        var blocker = new Blocker(q);
        var first = q.SubmitFrameAsync(_ => ran.Enqueue("first"));
        Assert.False(first.IsCompleted);
        var second = q.SubmitFrameAsync(_ => ran.Enqueue("second"));
        Assert.True(first.IsCompletedSuccessfully);  // replaced: counts as handled
        blocker.Release();
        await second.WaitAsync(Timeout);
        Assert.Equal(["second"], ran);
    }

    [Fact]
    public async Task ClearPendingFrame_DropsIt_AndCompletesItsTask()
    {
        await using var q = new DeviceCommandQueue("t", TimeSpan.Zero);
        var ran = false;
        var blocker = new Blocker(q);
        var frame = q.SubmitFrameAsync(_ => ran = true);
        q.ClearPendingFrame();
        Assert.True(frame.IsCompletedSuccessfully);
        blocker.Release();
        await blocker.Task.WaitAsync(Timeout);
        await q.EnqueueAsync("flush", _ => { }).WaitAsync(Timeout);
        Assert.False(ran);
        Assert.Equal(0, q.Statistics.FramesSent);
    }

    [Fact]
    public async Task CommandErrors_SurfaceThroughTheTask_AndTheWorkerContinues()
    {
        await using var q = new DeviceCommandQueue("t", TimeSpan.Zero);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => q.EnqueueAsync("bad", _ => throw new InvalidOperationException("boom")).WaitAsync(Timeout));
        Assert.Equal("boom", ex.Message);
        Assert.Equal("ok", await q.EnqueueAsync("good", _ => "ok").WaitAsync(Timeout));
    }

    [Fact]
    public async Task FrameErrors_AreReportedThroughTheEvent_AndCounted()
    {
        await using var q = new DeviceCommandQueue("t", TimeSpan.Zero);
        var errors = new ConcurrentQueue<Exception>();
        q.FrameError += errors.Enqueue;
        q.FrameError += _ => throw new Exception("a misbehaving handler must not kill the worker");

        await q.SubmitFrameAsync(_ => throw new IOException("write failed")).WaitAsync(Timeout);
        var ok = false;
        await q.SubmitFrameAsync(_ => ok = true).WaitAsync(Timeout);

        Assert.IsType<IOException>(Assert.Single(errors));
        Assert.True(ok);
        var stats = q.Statistics;
        Assert.Equal(1, stats.Errors);
        Assert.Equal(1, stats.FramesSent);
    }

    [Fact]
    public async Task CancelledCommand_DoesNotRun()
    {
        await using var q = new DeviceCommandQueue("t", TimeSpan.Zero);
        var blocker = new Blocker(q);
        using var cts = new CancellationTokenSource();
        var ran = false;
        var task = q.EnqueueAsync("cancel-me", _ => ran = true, cts.Token);
        cts.Cancel();
        blocker.Release();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task.WaitAsync(Timeout));
        Assert.False(ran);
    }

    [Fact]
    public async Task CommandsSeeACancellableToken()
    {
        await using var q = new DeviceCommandQueue("t", TimeSpan.Zero);
        using var cts = new CancellationTokenSource();
        var started = new TaskCompletionSource();
        var task = q.EnqueueAsync("long", t =>
        {
            started.SetResult();
            t.WaitHandle.WaitOne(Timeout);
            t.ThrowIfCancellationRequested();
        }, cts.Token);
        await started.Task.WaitAsync(Timeout);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task.WaitAsync(Timeout));
    }

    [Fact]
    public async Task MinFrameGap_IsRespected()
    {
        var gap = TimeSpan.FromMilliseconds(60);
        await using var q = new DeviceCommandQueue("t", gap);
        long firstEnd = 0, secondStart = 0;
        await q.SubmitFrameAsync(_ => firstEnd = Stopwatch.GetTimestamp()).WaitAsync(Timeout);
        await q.SubmitFrameAsync(_ => secondStart = Stopwatch.GetTimestamp()).WaitAsync(Timeout);
        Assert.True(Stopwatch.GetElapsedTime(firstEnd, secondStart) >= gap);
    }

    [Fact]
    public async Task Dispose_FinishesQueuedCommands_DropsFrames_ThenRejectsWork()
    {
        var q = new DeviceCommandQueue("t", TimeSpan.Zero);
        var ran = new ConcurrentQueue<string>();
        var blocker = new Blocker(q);
        var c1 = q.EnqueueAsync("c1", _ => ran.Enqueue("c1"));
        var c2 = q.EnqueueAsync("c2", _ => ran.Enqueue("c2"));
        var frame = q.SubmitFrameAsync(_ => ran.Enqueue("frame"));

        var dispose = q.DisposeAsync().AsTask();
        blocker.Release();
        await dispose.WaitAsync(Timeout);

        await Task.WhenAll(c1, c2).WaitAsync(Timeout);
        Assert.True(frame.IsCompletedSuccessfully);
        Assert.Equal(["c1", "c2"], ran);

        Assert.Throws<ObjectDisposedException>(() => { _ = q.EnqueueAsync("late", _ => { }); });
        Assert.Throws<ObjectDisposedException>(() => { _ = q.SubmitFrameAsync(_ => { }); });
        q.SubmitFrame(_ => ran.Enqueue("late frame"));   // silently ignored
        await q.DisposeAsync();                         // idempotent
        Assert.DoesNotContain("late frame", ran);
    }
}
