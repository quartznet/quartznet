using System;
using System.Collections.Generic;
using System.Globalization;

using Quartz.Logging;

namespace Quartz.Tests.Integration;

/// <summary>
/// Records the warnings and errors logged while it is the current log provider.
/// </summary>
/// <remarks>
/// <see cref="LogProvider" /> is process-wide, so a fixture that installs this is <c>[NonParallelizable]</c>,
/// and installs it before it builds the store or scheduler whose loggers it records: a logger is bound to the
/// provider current when it is created.
/// </remarks>
internal sealed class RecordingLogProvider : ILogProvider
{
    private readonly List<LogEntry> entries = new List<LogEntry>();

    public IReadOnlyList<LogEntry> Entries
    {
        get
        {
            lock (entries)
            {
                return entries.ToArray();
            }
        }
    }

    public void Clear()
    {
        lock (entries)
        {
            entries.Clear();
        }
    }

    public Logger GetLogger(string name)
    {
        return (logLevel, messageFunc, exception, formatParameters) =>
        {
            // LibLog asks whether a level is enabled by passing no message.
            if (messageFunc is null)
            {
                return true;
            }

            if (logLevel >= LogLevel.Warn)
            {
                string message = messageFunc();
                if (formatParameters is { Length: > 0 })
                {
                    try
                    {
                        message = string.Format(CultureInfo.InvariantCulture, message, formatParameters);
                    }
                    catch (FormatException)
                    {
                        // A template with named holes; the template is enough to tell entries apart.
                    }
                }

                lock (entries)
                {
                    entries.Add(new LogEntry(logLevel, message, exception));
                }
            }

            return true;
        };
    }

    public IDisposable OpenNestedContext(string message) => NoContext.Instance;

    public IDisposable OpenMappedContext(string key, object value, bool destructure = false) => NoContext.Instance;

    private sealed class NoContext : IDisposable
    {
        public static readonly NoContext Instance = new NoContext();

        public void Dispose()
        {
        }
    }
}

internal sealed class LogEntry
{
    public LogEntry(LogLevel level, string message, Exception exception)
    {
        Level = level;
        Message = message;
        Exception = exception;
    }

    public LogLevel Level { get; }

    public string Message { get; }

    public Exception Exception { get; }

    public override string ToString() => Exception is null ? $"{Level}: {Message}" : $"{Level}: {Message}{Environment.NewLine}{Exception}";
}
