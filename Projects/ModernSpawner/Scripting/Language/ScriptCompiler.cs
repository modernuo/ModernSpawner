using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Server.Engines.ModernSpawner.Scripting.Expressions;
using Server.Logging;

namespace Server.Engines.ModernSpawner.Scripting.Language;

/// <summary>
/// Compiles script sources once into shared, immutable <see cref="CompiledScript" />s (spec §6.1). Results,
/// valid or not, are cached by (kind, behavior, source), so identical scripts on many spawners share one
/// program and nothing is re-parsed per run. The cache never evicts.
/// </summary>
public static class ScriptCompiler
{
    private static readonly ILogger Logger = LogFactory.GetLogger(typeof(ScriptCompiler));

    private static readonly Dictionary<(ScriptKind Kind, string BehaviorName, string Source), CompiledScript> _cache =
        new();

    /// <summary>
    /// Compiles <paramref name="source" /> for a hook. A null or whitespace source gives the shared
    /// <see cref="CompiledScript.Empty" /> script for the kind. Condition kinds parse one expression; every
    /// other kind parses a block.
    /// </summary>
    public static CompiledScript Compile(string source, ScriptKind kind, string behaviorName = null)
    {
        if (string.IsNullOrWhiteSpace(source))
        {
            return CompiledScript.Empty(kind);
        }

        ref var compiled = ref CollectionsMarshal.GetValueRefOrAddDefault(_cache, (kind, behaviorName, source), out _);
        return compiled ??= CompileGuarded(source, kind, behaviorName);
    }

    /// <summary>
    /// The backstop: an exception from the compiler is a compiler bug, never the script's, so it becomes an
    /// invalid script carrying one error at 0:0 and is logged. The result is cached, so it is logged once.
    /// </summary>
    private static CompiledScript CompileGuarded(string source, ScriptKind kind, string behaviorName)
    {
        try
        {
            return CompileUncached(source, kind, behaviorName);
        }
        catch (Exception e)
        {
            Logger.Error(e, "Internal compiler error compiling a {Kind} script: {Source}", kind, source);
            return CompiledScript.Failed(
                source, kind, behaviorName, [new ScriptError($"internal compiler error: {e.GetType().Name}: {e.Message}", 0, 0)]
            );
        }
    }

    /// <summary>Empties the compile cache.</summary>
    public static void ClearCache() => _cache.Clear();

    private static CompiledScript CompileUncached(string source, ScriptKind kind, string behaviorName)
    {
        var lexer = new ExpressionLexer(source);
        var tokens = lexer.Tokenize();
        if (lexer.ScriptErrors.Count > 0)
        {
            return CompiledScript.Failed(source, kind, behaviorName, [.. lexer.ScriptErrors]);
        }

        // The parser stops at its first error and records it, so a null result always comes with an error.
        var parser = new StatementParser(tokens);

        // A parsed script is then bound to its hook, which can report several errors at once.
        var errors = parser.ScriptErrors;

        if (CompiledScript.IsConditionKind(kind))
        {
            var condition = parser.ParseCondition();
            if (errors.Count == 0)
            {
                Binder.Bind(condition, kind, behaviorName, errors);
            }

            return errors.Count > 0
                ? CompiledScript.Failed(source, kind, behaviorName, [.. errors])
                : CompiledScript.FromCondition(source, kind, behaviorName, condition);
        }

        var body = parser.ParseScript();
        if (errors.Count == 0)
        {
            Binder.Bind(body, kind, behaviorName, errors);
        }

        return errors.Count > 0
            ? CompiledScript.Failed(source, kind, behaviorName, [.. errors])
            : CompiledScript.FromBody(source, kind, behaviorName, body, parser.LocalCount);
    }
}
