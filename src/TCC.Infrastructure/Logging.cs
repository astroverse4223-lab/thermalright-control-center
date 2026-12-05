using Microsoft.Extensions.Logging;
using Serilog;
using Serilog.Core;
using Serilog.Events;

namespace TCC.Infrastructure;

/// <summary>A log entry kept in memory for the Diagnostics page.</summary>
public sealed record LogEntry(DateTimeOffset Timestamp, string Level, string Source, string Message, string? Exception);

/// <summary>Bounded in-memory log buffer (Serilog sink).</summary>
public sealed class InMemoryLogSink(int capacity = 1000) : ILogEventSink
{
    private readonly LinkedList<LogEntry> _entries = new();
    private readonly object _gate = new();

    public event Action<LogEntry>? EntryAdded;

    public void Emit(LogEvent e)
    {
        var source = e.Properties.TryGetValue("SourceContext", out var sc) ? sc.ToString().Trim('"') : "";
        var dot = source.LastIndexOf('.');
        var entry = new LogEntry(e.Timestamp, e.Level.ToString(), dot >= 0 ? source[(dot + 1)..] : source, e.RenderMessage(), e.Exception?.ToString());
        lock (_gate)
        {
            _entries.AddLast(entry);
            while (_entries.Count > capacity) _entries.RemoveFirst();
        }
        EntryAdded?.Invoke(entry);
    }

    public IReadOnlyList<LogEntry> Snapshot()
    {
        lock (_gate) return _entries.ToList();
    }
}

public static class LoggingSetup
{
    public static readonly LoggingLevelSwitch LevelSwitch = new(LogEventLevel.Information);
    public static InMemoryLogSink Memory { get; } = new();

    /// <summary>Configures Serilog: rolling daily files (7 days, 10 MB cap each) plus the in-memory sink.</summary>
    public static ILoggerFactory Create(AppPaths paths, bool verbose)
    {
        LevelSwitch.MinimumLevel = verbose ? LogEventLevel.Debug : LogEventLevel.Information;
        Directory.CreateDirectory(paths.LogsDirectory);
        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.ControlledBy(LevelSwitch)
            .MinimumLevel.Override("Microsoft", LogEventLevel.Warning)
            .Enrich.FromLogContext()
            .WriteTo.File(Path.Combine(paths.LogsDirectory, "tcc-.log"),
                rollingInterval: RollingInterval.Day, retainedFileCountLimit: 7, fileSizeLimitBytes: 10 * 1024 * 1024,
                rollOnFileSizeLimit: true, shared: true,
                outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff} [{Level:u3}] {SourceContext}: {Message:lj}{NewLine}{Exception}")
            .WriteTo.Sink(Memory)
            .CreateLogger();
        return LoggerFactory.Create(b => b.ClearProviders().AddSerilog(Log.Logger, dispose: false).SetMinimumLevel(LogLevel.Trace));
    }

    public static void SetVerbose(bool verbose) =>
        LevelSwitch.MinimumLevel = verbose ? LogEventLevel.Debug : LogEventLevel.Information;

    public static void Shutdown() => Log.CloseAndFlush();
}
