using System;

namespace Server.Engines.ModernSpawner.Scripting.Language;

/// <summary>
/// A failure while a script runs, such as comparing nil or reading a property through a nil root. It is
/// thrown only inside a run and caught by the runner, which reports it with its source position.
/// </summary>
public sealed class ScriptRuntimeError : Exception
{
    /// <summary>The 1-based source line of the failing construct.</summary>
    public int Line { get; }

    /// <summary>The 1-based source column of the failing construct.</summary>
    public int Column { get; }

    /// <summary>The failure without its source position.</summary>
    public string Reason { get; }

    public ScriptRuntimeError(string message, int line, int column) : base($"{line}:{column}: {message}")
    {
        Line = line;
        Column = column;
        Reason = message;
    }
}
