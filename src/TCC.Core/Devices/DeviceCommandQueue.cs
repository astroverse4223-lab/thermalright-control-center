using System.Diagnostics;

namespace TCC.Core.Devices;

/// <summary>
/// Serializes all communication with ONE physical device on a dedicated worker thread.
/// <list type="bullet">
/// <item>Commands (handshake, configuration) run strictly in submission order and always before pending frames.</item>
/// <item>Frames are coalesced: submitting a frame replaces any frame not yet sent ("newest wins").</item>
/// <item>A minimum gap between frames protects firmware that garbles back-to-back frames.</item>
/// </list>
/// No other code path may touch the device transport, which prevents conflicting commands from
/// independent components (effects engine, profile switch, diagnostics).
/// </summary>
public sealed class DeviceCommandQueue : IAsyncDisposable
{
    private readonly object _gate = new();
    private readonly Queue<WorkItem> _commands = new();
    private readonly Thread _worker;
    private readonly CancellationTokenSource _stopping = new();
    private Action<CancellationToken>? _pendingFrame;
    private TaskCompletionSource? _pendingFrameCompletion;
    private long _lastFrameTicks;
    private bool _disposed;

    private long _framesSent, _framesDropped, _commandsRun, _errors;

    public DeviceCommandQueue(string name, TimeSpan minFrameGap)
    {
        Name = name;
        MinFrameGap = minFrameGap;
        _worker = new Thread(Run) { IsBackground = true, Name = $"device-queue:{name}" };
        _worker.Start();
    }

    public string Name { get; }
    public TimeSpan MinFrameGap { get; set; }

    /// <summary>Raised on the worker thread when a frame write fails. Commands report failures through their Task instead.</summary>
    public event Action<Exception>? FrameError;

    public QueueStatistics Statistics => new(
        Interlocked.Read(ref _framesSent), Interlocked.Read(ref _framesDropped),
        Interlocked.Read(ref _commandsRun), Interlocked.Read(ref _errors));

    public Task EnqueueAsync(string name, Action<CancellationToken> op, CancellationToken ct = default) =>
        EnqueueAsync<object?>(name, t => { op(t); return null; }, ct);

    public Task<T> EnqueueAsync<T>(string name, Func<CancellationToken, T> op, CancellationToken ct = default)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var item = new WorkItem(name, token =>
        {
            try { tcs.TrySetResult(op(token)); }
            catch (OperationCanceledException oce) { tcs.TrySetCanceled(oce.CancellationToken); }
            catch (Exception ex) { tcs.TrySetException(ex); }
        }, ct, () => tcs.TrySetCanceled(ct));

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _commands.Enqueue(item);
            Monitor.PulseAll(_gate);
        }
        return tcs.Task;
    }

    /// <summary>Submits a frame writer. Replaces (drops) any frame that has not been sent yet.</summary>
    public void SubmitFrame(Action<CancellationToken> writeFrame)
    {
        lock (_gate)
        {
            if (_disposed) return;
            if (_pendingFrame is not null)
            {
                _framesDropped++;
                _pendingFrameCompletion?.TrySetResult(); // superseded frames count as "handled"
                _pendingFrameCompletion = null;
            }
            _pendingFrame = writeFrame;
            Monitor.PulseAll(_gate);
        }
    }

    /// <summary>Submits a frame and completes once it (or a newer frame that replaced it) has been processed.</summary>
    public Task SubmitFrameAsync(Action<CancellationToken> writeFrame)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_pendingFrame is not null)
            {
                _framesDropped++;
                _pendingFrameCompletion?.TrySetResult();
            }
            _pendingFrame = writeFrame;
            _pendingFrameCompletion = tcs;
            Monitor.PulseAll(_gate);
        }
        return tcs.Task;
    }

    /// <summary>Drops a frame that has not been sent yet (e.g. before switching modes).</summary>
    public void ClearPendingFrame()
    {
        lock (_gate)
        {
            _pendingFrame = null;
            _pendingFrameCompletion?.TrySetResult();
            _pendingFrameCompletion = null;
        }
    }

    private void Run()
    {
        var token = _stopping.Token;
        while (true)
        {
            WorkItem? command = null;
            Action<CancellationToken>? frame = null;
            TaskCompletionSource? frameDone = null;

            lock (_gate)
            {
                while (!_disposed && _commands.Count == 0 && _pendingFrame is null)
                    Monitor.Wait(_gate);

                if (_disposed && _commands.Count == 0) break;

                if (_commands.Count > 0)
                {
                    command = _commands.Dequeue();
                }
                else
                {
                    // Respect the inter-frame gap without holding the lock longer than needed.
                    var wait = RemainingFrameGap();
                    if (wait > TimeSpan.Zero)
                    {
                        Monitor.Wait(_gate, wait);
                        continue; // re-evaluate: a command may have arrived meanwhile
                    }
                    frame = _pendingFrame;
                    frameDone = _pendingFrameCompletion;
                    _pendingFrame = null;
                    _pendingFrameCompletion = null;
                }
            }

            if (command is not null)
            {
                if (command.Cancellation.IsCancellationRequested) { command.OnCancelled(); continue; }
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, command.Cancellation);
                command.Execute(linked.Token);
                Interlocked.Increment(ref _commandsRun);
                continue;
            }

            if (frame is not null)
            {
                try
                {
                    frame(token);
                    Interlocked.Increment(ref _framesSent);
                }
                catch (OperationCanceledException)
                {
                    // The queue is stopping (or the frame was cancelled): drop the frame. An exception escaping this
                    // dedicated thread would terminate the process.
                }
                catch (Exception ex)
                {
                    Interlocked.Increment(ref _errors);
                    try { FrameError?.Invoke(ex); } catch { /* never let a handler kill the worker */ }
                }
                finally
                {
                    Interlocked.Exchange(ref _lastFrameTicks, Stopwatch.GetTimestamp());
                    frameDone?.TrySetResult();
                }
            }
        }

        // Fail anything still queued.
        lock (_gate)
        {
            while (_commands.Count > 0) _commands.Dequeue().OnCancelled();
            _pendingFrameCompletion?.TrySetResult();
        }
    }

    private TimeSpan RemainingFrameGap()
    {
        var last = Interlocked.Read(ref _lastFrameTicks);
        if (last == 0) return TimeSpan.Zero;
        var elapsed = Stopwatch.GetElapsedTime(last);
        return elapsed >= MinFrameGap ? TimeSpan.Zero : MinFrameGap - elapsed;
    }

    /// <summary>Stops accepting work, lets queued commands finish, then stops the worker.</summary>
    public async ValueTask DisposeAsync()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _pendingFrame = null;
            Monitor.PulseAll(_gate);
        }
        await Task.Run(() => _worker.Join(TimeSpan.FromSeconds(5))).ConfigureAwait(false);
        _stopping.Cancel();
        _stopping.Dispose();
    }

    private sealed record WorkItem(string Name, Action<CancellationToken> Execute, CancellationToken Cancellation, Action OnCancelled);
}

public readonly record struct QueueStatistics(long FramesSent, long FramesDropped, long CommandsRun, long Errors);

/// <summary>A device that sends its traffic through a <see cref="DeviceCommandQueue"/> and can report its counters.</summary>
public interface IQueueStatisticsSource
{
    QueueStatistics Statistics { get; }
}
