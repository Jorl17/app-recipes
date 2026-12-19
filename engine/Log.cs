using System;
using System.IO;

namespace AppRecipes;

/// <summary>The kinds of log line. Each is shown in its own colour, in the console and in the setup window.</summary>
enum LogLevel
{
    /// <summary>A heading or neutral information.</summary>
    Info,
    /// <summary>Something we change, or would change in a plan.</summary>
    Change,
    /// <summary>Something already in place, or skipped.</summary>
    Skip,
    Warning,
    Error,
    /// <summary>A note from the recipe for the person installing.</summary>
    Note,
}

/// <summary>
/// Sends each log line to a sink, the console or the setup window, and
/// writes it with a time to a log file when there is one.
/// </summary>
sealed class Log : IDisposable
{
    readonly StreamWriter? file;
    readonly Action<LogLevel, string> sink;

    public Log(string? filePath, Action<LogLevel, string> sink)
    {
        this.sink = sink;
        if (filePath != null) file = new StreamWriter(filePath, append: false) { AutoFlush = true };
    }

    public void Info(string message) => Write(LogLevel.Info, message);
    public void Change(string message) => Write(LogLevel.Change, message);
    public void Skip(string message) => Write(LogLevel.Skip, message);
    public void Warning(string message) => Write(LogLevel.Warning, "WARNING: " + message);
    public void Error(string message) => Write(LogLevel.Error, "ERROR: " + message);
    public void Note(string message) => Write(LogLevel.Note, message);

    void Write(LogLevel level, string message)
    {
        sink(level, message);
        file?.WriteLine($"{DateTime.Now:HH:mm:ss} {message}");
    }

    public void Dispose() => file?.Dispose();

    /// <summary>Write a log line to the console in the colour of its level.</summary>
    public static void ToConsole(LogLevel level, string message)
    {
        var previous = Console.ForegroundColor;
        Console.ForegroundColor = level switch
        {
            LogLevel.Change => ConsoleColor.Green,
            LogLevel.Skip => ConsoleColor.DarkGray,
            LogLevel.Warning => ConsoleColor.Yellow,
            LogLevel.Error => ConsoleColor.Red,
            LogLevel.Note => ConsoleColor.Cyan,
            _ => ConsoleColor.Gray,
        };
        Console.WriteLine(message);
        Console.ForegroundColor = previous;
    }
}
