using System.Collections.Concurrent;

namespace SPCStandard.Services;

public sealed class FileLoggerProvider(string directory, TimeProvider time) : ILoggerProvider
{
    private readonly ConcurrentDictionary<string, FileLogger> loggers = new(StringComparer.OrdinalIgnoreCase);

    public ILogger CreateLogger(string categoryName) => loggers.GetOrAdd(categoryName, name => new FileLogger(name, directory, time));

    public void Dispose() => loggers.Clear();
}

public sealed class FileLogger(string category, string directory, TimeProvider time) : ILogger
{
    private static readonly object Gate = new();

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        if (!IsEnabled(logLevel)) return;
        Directory.CreateDirectory(directory);
        var now = time.GetLocalNow();
        var file = Path.Combine(directory, $"spc-{now:yyyyMMdd}.log");
        var line = $"{now:yyyy-MM-dd HH:mm:ss.fff zzz} [{logLevel}] {category}: {formatter(state, exception)}";
        if (exception is not null) line += Environment.NewLine + exception;
        lock (Gate) File.AppendAllText(file, line + Environment.NewLine);
    }
}
