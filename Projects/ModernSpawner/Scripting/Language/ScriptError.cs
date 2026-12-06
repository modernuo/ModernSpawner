namespace Server.Engines.ModernSpawner.Scripting.Language;

/// <summary>
/// A compile error in a script, positioned at the 1-based line and column of the token it concerns.
/// </summary>
public readonly record struct ScriptError(string Message, int Line, int Column)
{
    public override string ToString() => $"{Line}:{Column}: {Message}";
}
