using Microsoft.Extensions.Logging;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;

namespace SheetMusic.Api.Test.Infrastructure;

public sealed class RecordingLogger<T> : ILogger<T>
{
    private readonly ConcurrentQueue<(LogLevel Level, string Message)> entries = new();

    public IReadOnlyList<LogLevel> Levels => entries.Select(entry => entry.Level).ToList();

    public IReadOnlyList<string> Warnings => entries.Where(entry => entry.Level == LogLevel.Warning).Select(entry => entry.Message).ToList();

    public ConcurrentQueue<Exception> Exceptions { get; } = new();

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        entries.Enqueue((logLevel, formatter(state, exception)));

        if (exception is not null)
            Exceptions.Enqueue(exception);
    }
}
