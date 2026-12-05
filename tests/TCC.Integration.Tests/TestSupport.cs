using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using TCC.Core.Sensors;

namespace TCC.Integration.Tests;

/// <summary>A per-test temporary directory, deleted on dispose.</summary>
public sealed class TempDir : IDisposable
{
    public TempDir() => Directory.CreateDirectory(Path);

    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "tcc-tests", Guid.NewGuid().ToString("N"));

    public string Combine(params string[] parts) => System.IO.Path.Combine([Path, .. parts]);

    public void Dispose()
    {
        for (var attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                if (Directory.Exists(Path)) Directory.Delete(Path, recursive: true);
                return;
            }
            catch (IOException) { Thread.Sleep(100); }
            catch (UnauthorizedAccessException) { Thread.Sleep(100); }
        }
    }
}

/// <summary>Logger that records every entry (used to prove that renderers swallowed no exceptions).</summary>
public sealed class CapturingLogger : ILogger
{
    public ConcurrentQueue<(LogLevel Level, string Message, Exception? Exception)> Entries { get; } = new();

    public IEnumerable<Exception> Exceptions => Entries.Where(e => e.Exception is not null).Select(e => e.Exception!);

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
        Entries.Enqueue((logLevel, formatter(state, exception), exception));
}

/// <summary>An <see cref="IHardwareMonitor"/> whose snapshot the test controls.</summary>
public sealed class FakeMonitor : IHardwareMonitor
{
    public HardwareSnapshot Current { get; set; } = HardwareSnapshot.Empty;
    public event EventHandler<HardwareSnapshot>? Updated { add { } remove { } }
    public TimeSpan Interval { get; set; } = TimeSpan.FromSeconds(1);
    public bool IsRunning => false;
    public IReadOnlyList<SensorAvailabilityNote> AvailabilityNotes => [];
    public Task StartAsync(CancellationToken ct = default) => Task.CompletedTask;
    public Task StopAsync() => Task.CompletedTask;
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    public static HardwareSnapshot Snapshot(params (MetricId Id, double Value)[] metrics) => new()
    {
        Timestamp = DateTimeOffset.Now,
        Metrics = metrics.ToDictionary(m => m.Id, m => m.Value),
    };
}

public static class Poll
{
    /// <summary>Waits (generously) for a condition driven by background loops.</summary>
    public static async Task UntilAsync(Func<bool> condition, string what, int timeoutSeconds = 20)
    {
        var deadline = DateTime.UtcNow.AddSeconds(timeoutSeconds);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException($"Timed out waiting for: {what}");
            await Task.Delay(25);
        }
    }
}
