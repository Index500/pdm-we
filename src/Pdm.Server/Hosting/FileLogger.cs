using System.Collections.Concurrent;
using System.Text;

namespace Pdm.Server.Hosting;

/// <summary>
/// Schlichtes Tagesprotokoll als Textdatei (server-JJJJMMTT.log), damit Fehler beim Anwender ohne Ereignisanzeige
/// nachvollziehbar sind. Haelt die letzten 30 Tage.
/// </summary>
public sealed class FileLoggerProvider : ILoggerProvider
{
    private readonly string _directory;
    private readonly string _prefix;
    private readonly object _gate = new();
    private readonly ConcurrentDictionary<string, FileLogger> _loggers = new();
    private string? _currentDay;
    private StreamWriter? _writer;

    public FileLoggerProvider(string directory, string prefix)
    {
        _directory = directory;
        _prefix = prefix;
        Directory.CreateDirectory(directory);
        CleanUp();
    }

    public ILogger CreateLogger(string categoryName) => _loggers.GetOrAdd(categoryName, c => new FileLogger(this, c));

    internal void Write(LogLevel level, string category, string message, Exception? exception)
    {
        var now = DateTime.Now;
        var line = new StringBuilder()
            .Append(now.ToString("yyyy-MM-dd HH:mm:ss.fff")).Append(' ')
            .Append(Short(level)).Append(' ')
            .Append(category).Append(": ").Append(message);
        if (exception is not null) line.AppendLine().Append(exception);
        lock (_gate)
        {
            try
            {
                var day = now.ToString("yyyyMMdd");
                if (day != _currentDay || _writer is null)
                {
                    _writer?.Dispose();
                    _writer = new StreamWriter(new FileStream(Path.Combine(_directory, $"{_prefix}-{day}.log"), FileMode.Append, FileAccess.Write, FileShare.ReadWrite),
                        new UTF8Encoding(false)) { AutoFlush = true };
                    _currentDay = day;
                }
                _writer.WriteLine(line.ToString());
            }
            catch (IOException) { /* Protokoll darf den Betrieb nie stoeren */ }
            catch (UnauthorizedAccessException) { }
        }
    }

    private void CleanUp()
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(_directory, _prefix + "-*.log"))
            {
                if (File.GetLastWriteTime(f) < DateTime.Now.AddDays(-30)) File.Delete(f);
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static string Short(LogLevel level) => level switch
    {
        LogLevel.Trace => "TRC",
        LogLevel.Debug => "DBG",
        LogLevel.Information => "INF",
        LogLevel.Warning => "WRN",
        LogLevel.Error => "ERR",
        LogLevel.Critical => "CRT",
        _ => "   ",
    };

    public void Dispose()
    {
        lock (_gate)
        {
            _writer?.Dispose();
            _writer = null;
        }
    }

    private sealed class FileLogger(FileLoggerProvider provider, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel)) return;
            provider.Write(logLevel, category, formatter(state, exception), exception);
        }
    }
}
