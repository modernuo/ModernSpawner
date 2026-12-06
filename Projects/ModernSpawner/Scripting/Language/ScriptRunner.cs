using System;
using System.Collections.Generic;
using Server.Logging;

namespace Server.Engines.ModernSpawner.Scripting.Language;

/// <summary>How a <see cref="ScriptRunner.Run" /> ended.</summary>
public enum ScriptResult : byte
{
    /// <summary>Nothing ran: the script is empty, invalid or missing.</summary>
    Skipped,

    /// <summary>The script ran to its end or to a <c>return</c>.</summary>
    Completed,

    /// <summary>The script ran and cancelled the spawn it runs for.</summary>
    Cancelled,

    /// <summary>The script stopped at a runtime failure; statements before it keep their effects.</summary>
    Failed
}

/// <summary>
/// Runs compiled scripts (spec §6.2). A runtime failure stops the whole script with no rollback and is logged;
/// a failing or invalid condition counts as false. Runs take their frame from a fixed pool, so a run allocates
/// nothing on its success path, and nesting is capped at <see cref="MaxDepth" /> runs inside the outermost one.
/// Nothing a script does escapes as an exception.
/// </summary>
public static class ScriptRunner
{
    /// <summary>How many runs may nest inside the outermost one.</summary>
    public const int MaxDepth = 10;

    /// <summary>How long a failure at one (script, line) stays quiet after it is logged.</summary>
    private const long LogIntervalMs = 60_000;

    /// <summary>Above this many remembered failures, entries older than the interval are pruned.</summary>
    private const int LogPruneThreshold = 256;

    // Rate-limit keys for failures that have no source line.
    private const int EngineBugLine = 0;
    private const int NestingLimitLine = -1;

    private static readonly ILogger Logger = LogFactory.GetLogger(typeof(ScriptRunner));

    // The outermost run plus MaxDepth nested runs.
    private static readonly ScriptFrame[] _frames = CreateFrames();

    private static readonly Dictionary<(CompiledScript Script, int Line), long> _lastLogged = new();

    private static int _depth;

    /// <summary>How many runs are in progress, which is how many pooled frames are in use.</summary>
    public static int Depth => _depth;

    /// <summary>
    /// Runs a statement script. An empty, invalid or missing script, or a condition kind, is
    /// <see cref="ScriptResult.Skipped" />.
    /// </summary>
    public static ScriptResult Run(
        CompiledScript script, ModernSpawner spawner, ModernSpawnerEntry entry, IEntity target, Mobile trigMob
    )
    {
        if (script?.Body == null || ReferenceEquals(script, CompiledScript.Empty(script.Kind)))
        {
            return ScriptResult.Skipped;
        }

        if (_depth > MaxDepth)
        {
            ReportNestingLimit(script, spawner);
            return ScriptResult.Failed;
        }

        var frame = RentFrame(script, spawner, entry, target, trigMob);
        try
        {
            script.Body.Execute(frame);
            return frame.Cancelled ? ScriptResult.Cancelled : ScriptResult.Completed;
        }
        catch (ScriptRuntimeError e)
        {
            ReportFailure(script, spawner, e);
            return ScriptResult.Failed;
        }
        catch (Exception e)
        {
            ReportEngineBug(script, spawner, e);
            return ScriptResult.Failed;
        }
        finally
        {
            ReturnFrame(frame);
        }
    }

    /// <summary>
    /// Evaluates a condition script. A missing or empty script, and any script without a condition, is true;
    /// an invalid script, and a condition that fails, is false.
    /// </summary>
    public static bool EvaluateCondition(
        CompiledScript script, ModernSpawner spawner, ModernSpawnerEntry entry, Mobile trigMob
    )
    {
        if (script == null)
        {
            return true;
        }

        if (!script.IsValid)
        {
            return false;
        }

        if (script.Condition == null)
        {
            return true;
        }

        if (_depth > MaxDepth)
        {
            ReportNestingLimit(script, spawner);
            return false;
        }

        var frame = RentFrame(script, spawner, entry, null, trigMob);
        try
        {
            return script.Condition.EvaluateBoolean(frame);
        }
        catch (ScriptRuntimeError e)
        {
            ReportFailure(script, spawner, e);
            return false;
        }
        catch (Exception e)
        {
            ReportEngineBug(script, spawner, e);
            return false;
        }
        finally
        {
            ReturnFrame(frame);
        }
    }

    private static ScriptFrame RentFrame(
        CompiledScript script, ModernSpawner spawner, ModernSpawnerEntry entry, IEntity target, Mobile trigMob
    )
    {
        var frame = _frames[_depth];
        frame.Initialize(script, spawner, entry, target, trigMob);
        _depth++;
        return frame;
    }

    private static void ReturnFrame(ScriptFrame frame)
    {
        frame.Reset();
        _depth--;
    }

    private static ScriptFrame[] CreateFrames()
    {
        var frames = new ScriptFrame[MaxDepth + 1];
        for (var i = 0; i < frames.Length; i++)
        {
            frames[i] = new ScriptFrame();
        }

        return frames;
    }

    private static void ReportFailure(CompiledScript script, ModernSpawner spawner, ScriptRuntimeError e)
    {
        if (ShouldLog(script, e.Line))
        {
            Logger.Warning(
                "Script failed on spawner {Serial} ({Kind}) at {Line}:{Column}: {Message}",
                SerialOf(spawner),
                script.Kind,
                e.Line,
                e.Column,
                e.Reason
            );
        }

        ScriptFailureBroadcast.Report(spawner, script.Kind, e.Line, e.Column, e.Reason);
    }

    private static void ReportEngineBug(CompiledScript script, ModernSpawner spawner, Exception e)
    {
        if (ShouldLog(script, EngineBugLine))
        {
            Logger.Error(
                e,
                "Script failed on spawner {Serial} ({Kind}): script engine bug",
                SerialOf(spawner),
                script.Kind
            );
        }

        ScriptFailureBroadcast.Report(spawner, script.Kind, EngineBugLine, 0, "script engine bug");
    }

    private static void ReportNestingLimit(CompiledScript script, ModernSpawner spawner)
    {
        if (ShouldLog(script, NestingLimitLine))
        {
            Logger.Warning(
                "Script failed on spawner {Serial} ({Kind}): script nesting limit ({Limit}) reached",
                SerialOf(spawner),
                script.Kind,
                MaxDepth
            );
        }

        ScriptFailureBroadcast.Report(
            spawner,
            script.Kind,
            NestingLimitLine,
            0,
            $"script nesting limit ({MaxDepth}) reached"
        );
    }

    /// <summary>
    /// Logs a stored script that does not compile (spec §6.3): it was imported or loaded as it was and will never
    /// run. Callers log each stored source once, when they first compile it.
    /// </summary>
    internal static void ReportInvalid(CompiledScript script, ModernSpawner spawner)
    {
        var errors = script.Errors;
        var first = errors.Count > 0 ? errors[0] : default;
        Logger.Warning(
            "Script on spawner {Serial} ({Kind}) does not compile and will not run, {Count} error(s); first at {Line}:{Column}: {Message}",
            SerialOf(spawner),
            script.Kind,
            errors.Count,
            first.Line,
            first.Column,
            first.Message
        );
        ScriptFailureBroadcast.Report(
            spawner,
            script.Kind,
            first.Line,
            first.Column,
            $"does not compile and will not run ({errors.Count} error(s)): {first.Message}"
        );
    }

    private static Serial SerialOf(ModernSpawner spawner) => spawner == null ? Serial.MinusOne : spawner.Serial;

    /// <summary>
    /// Whether a failure at <paramref name="line" /> of <paramref name="script" /> should be logged now: at most
    /// once per minute for each (script, line). Records the log when it returns true.
    /// </summary>
    internal static bool ShouldLog(CompiledScript script, int line)
    {
        var now = Core.TickCount;
        var key = (script, line);

        if (_lastLogged.TryGetValue(key, out var last) && now - last < LogIntervalMs)
        {
            return false;
        }

        if (_lastLogged.Count >= LogPruneThreshold)
        {
            Prune(now);
        }

        _lastLogged[key] = now;
        return true;
    }

    private static void Prune(long now)
    {
        foreach (var (key, last) in _lastLogged)
        {
            if (now - last >= LogIntervalMs)
            {
                _lastLogged.Remove(key);
            }
        }
    }
}
