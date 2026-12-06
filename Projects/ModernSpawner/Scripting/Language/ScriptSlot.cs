namespace Server.Engines.ModernSpawner.Scripting.Language;

/// <summary>
/// The compiled form of one stored script source, kept beside the string field it comes from. The program itself
/// is the shared one from <see cref="ScriptCompiler" />; the slot only remembers which source it was compiled for,
/// and behaviour name, so a run compares two references instead of hashing the source. A source that does not compile is logged once,
/// when the slot first compiles it, and is never run.
/// </summary>
internal struct ScriptSlot
{
    private string _source;
    private string _behaviorName;
    private CompiledScript _script;

    /// <summary>The compiled program for <paramref name="source" />, compiling it on first use.</summary>
    /// <param name="source">The stored source; null means no script.</param>
    /// <param name="kind">The hook the source runs in.</param>
    /// <param name="behaviorName">The behaviour whose functions the source may call, or null.</param>
    /// <param name="spawner">The spawner the script belongs to, named in the log line for an invalid source.</param>
    public CompiledScript Get(string source, ScriptKind kind, string behaviorName, ModernSpawner spawner)
    {
        if (source == null)
        {
            return CompiledScript.Empty(kind);
        }

        if (_script != null && ReferenceEquals(_source, source) && ReferenceEquals(_behaviorName, behaviorName))
        {
            return _script;
        }

        var script = ScriptCompiler.Compile(source, kind, behaviorName);
        _source = source;
        _behaviorName = behaviorName;
        _script = script;

        if (!script.IsValid)
        {
            ScriptRunner.ReportInvalid(script, spawner);
        }

        return script;
    }
}
