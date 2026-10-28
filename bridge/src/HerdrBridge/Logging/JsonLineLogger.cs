using System.Text;

using HerdrBridge.Core;
using HerdrBridge.Secrets;
using Microsoft.Extensions.Logging;

namespace HerdrBridge.Logging;

/// <summary>
/// Strukturierte Logs als JSON-Zeilen in eine Datei mit Größen-Rotation (herdr-ha-bridge.log, .1, .2 …),
/// optional zusätzlich auf die Konsole. Jede Zeile läuft durch <see cref="SecretRedactor"/>.
/// </summary>
public sealed class JsonLineLoggerProvider : ILoggerProvider
{
    private readonly Lock _gate = new();
    private readonly string? _directory;
    private readonly long _maxBytes;
    private readonly int _maxFiles;
    private readonly bool _console;
    private readonly LogLevel _minLevel;
    private readonly TimeProvider _time;
    private StreamWriter? _writer;

    public const string FileName = "herdr-ha-bridge.log";

    public JsonLineLoggerProvider(string? directory, long maxBytes, int maxFiles, bool console, LogLevel minLevel, TimeProvider? time = null)
    {
        _directory = directory;
        _maxBytes = Math.Max(64 * 1024, maxBytes);
        _maxFiles = Math.Max(1, maxFiles);
        _console = console;
        _minLevel = minLevel;
        _time = time ?? TimeProvider.System;
        if (_directory is not null)
        {
            Directory.CreateDirectory(_directory);
        }
    }

    public string? CurrentFile => _directory is null ? null : Path.Combine(_directory, FileName);

    public ILogger CreateLogger(string categoryName) => new JsonLineLogger(this, ShortCategory(categoryName));

    internal bool IsEnabled(LogLevel level) => level >= _minLevel && level != LogLevel.None;

    internal void Write(LogLevel level, string category, EventId eventId, string message, Exception? exception,
        IReadOnlyList<KeyValuePair<string, object?>>? state)
    {
        var line = Json.Write(w =>
        {
            w.WriteStartObject();
            w.WriteString("ts", _time.GetUtcNow().UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", System.Globalization.CultureInfo.InvariantCulture));
            w.WriteString("level", LevelName(level));
            w.WriteString("cat", category);
            if (eventId.Id != 0)
            {
                w.WriteNumber("event_id", eventId.Id);
            }

            w.WriteString("msg", message);
            if (state is not null)
            {
                foreach (var (key, value) in state)
                {
                    if (key == "{OriginalFormat}" || string.IsNullOrEmpty(key))
                    {
                        continue;
                    }

                    w.WriteString(SafeKey(key), Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? "");
                }
            }

            if (exception is not null)
            {
                w.WriteString("exception", exception.GetType().FullName);
                w.WriteString("exception_message", exception.Message);
                if (exception.InnerException is { } inner)
                {
                    w.WriteString("inner_exception", inner.GetType().FullName + ": " + inner.Message);
                }
            }

            w.WriteEndObject();
        });

        line = SecretRedactor.Redact(line);

        lock (_gate)
        {
            if (_console)
            {
                Console.Out.WriteLine(line);
            }

            if (_directory is null)
            {
                return;
            }

            try
            {
                EnsureWriter();
                _writer!.WriteLine(line);
                _writer.Flush();
                if (_writer.BaseStream.Length >= _maxBytes)
                {
                    Rotate();
                }
            }
            catch (IOException)
            {
                // Logging darf die Bridge nie stoppen.
                _writer?.Dispose();
                _writer = null;
            }
        }
    }

    private void EnsureWriter()
    {
        if (_writer is not null)
        {
            return;
        }

        var stream = new FileStream(CurrentFile!, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
        _writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    private void Rotate()
    {
        _writer?.Dispose();
        _writer = null;
        var basePath = CurrentFile!;
        var oldest = $"{basePath}.{_maxFiles - 1}";
        if (File.Exists(oldest))
        {
            File.Delete(oldest);
        }

        for (var i = _maxFiles - 2; i >= 1; i--)
        {
            var src = $"{basePath}.{i}";
            if (File.Exists(src))
            {
                File.Move(src, $"{basePath}.{i + 1}", overwrite: true);
            }
        }

        if (_maxFiles > 1)
        {
            File.Move(basePath, $"{basePath}.1", overwrite: true);
        }
        else
        {
            File.Delete(basePath);
        }
    }

    private static string ShortCategory(string category)
    {
        var idx = category.LastIndexOf('.');
        return idx >= 0 ? category[(idx + 1)..] : category;
    }

    private static string SafeKey(string key)
    {
        var sb = new StringBuilder(key.Length);
        foreach (var c in key)
        {
            sb.Append(char.IsLetterOrDigit(c) || c == '_' ? char.ToLowerInvariant(c) : '_');
        }

        return sb.ToString();
    }

    private static string LevelName(LogLevel level) => level switch
    {
        LogLevel.Trace => "trace",
        LogLevel.Debug => "debug",
        LogLevel.Information => "info",
        LogLevel.Warning => "warn",
        LogLevel.Error => "error",
        LogLevel.Critical => "critical",
        _ => "none",
    };

    public void Dispose()
    {
        lock (_gate)
        {
            _writer?.Dispose();
            _writer = null;
        }
    }

    private sealed class JsonLineLogger(JsonLineLoggerProvider provider, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => provider.IsEnabled(logLevel);

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel))
            {
                return;
            }

            var message = formatter(state, exception);
            provider.Write(logLevel, category, eventId, message, exception, state as IReadOnlyList<KeyValuePair<string, object?>>);
        }
    }
}
