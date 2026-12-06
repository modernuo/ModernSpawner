using System;
using System.Collections.Generic;
using Server.Engines.ModernSpawner.Scripting.Language;
using Server.Logging;

namespace Server.Engines.ModernSpawner.Scripting.Expressions;

/// <summary>
/// The main expression engine that compiles and evaluates expressions.
/// </summary>
public class ExpressionEngine
{
    private static readonly ILogger Logger = LogFactory.GetLogger(typeof(ExpressionEngine));

    /// <summary>
    /// Singleton instance for convenience.
    /// </summary>
    public static ExpressionEngine Instance { get; } = new();

    /// <summary>
    /// Cache of compiled expressions.
    /// </summary>
    private readonly Dictionary<string, CompiledExpression> _cache = new();

    /// <summary>
    /// The frame evaluations run on. The game loop is single-threaded, so one frame per engine suffices.
    /// </summary>
    private readonly ScriptFrame _frame = new();

    private bool _frameInUse;

    /// <summary>
    /// Compiles an expression string into a reusable compiled expression.
    /// </summary>
    public CompiledExpression Compile(string expression)
    {
        if (string.IsNullOrWhiteSpace(expression))
        {
            return CompiledExpression.Empty;
        }

        // Check cache
        if (_cache.TryGetValue(expression, out var cached))
        {
            return cached;
        }

        var compiled = CompileInternal(expression);
        _cache[expression] = compiled;
        return compiled;
    }

    /// <summary>
    /// Evaluates an expression and returns the result.
    /// </summary>
    public object Evaluate(string expression, ScriptContext context)
    {
        var compiled = Compile(expression);
        return Evaluate(compiled, context);
    }

    /// <summary>
    /// Evaluates a compiled expression and returns the result: null for nil, a boxed bool or double, or
    /// the string, entity or other value.
    /// </summary>
    public object Evaluate(CompiledExpression expression, ScriptContext context)
    {
        if (expression?.IsValid != true || context == null)
        {
            return null;
        }

        var frame = RentFrame(context.Spawner, context.Entry, context.Target, context.TriggeringMobile);
        try
        {
            return expression.Root.Evaluate(frame).ToObject();
        }
        catch (Exception ex)
        {
            ReportEvaluationError(expression, ex);
            return null;
        }
        finally
        {
            ReturnFrame(frame);
        }
    }

    /// <summary>
    /// Evaluates an expression as a boolean.
    /// </summary>
    public bool EvaluateBoolean(string expression, ScriptContext context)
    {
        var compiled = Compile(expression);
        return EvaluateBoolean(compiled, context);
    }

    /// <summary>
    /// Evaluates a compiled expression for its Lua truthiness. A runtime error counts as false.
    /// </summary>
    public bool EvaluateBoolean(CompiledExpression expression, ScriptContext context)
    {
        if (context == null)
        {
            return false;
        }

        return EvaluateBoolean(expression, context.Spawner, context.Entry, context.Target, context.TriggeringMobile);
    }

    /// <summary>
    /// Evaluates a trigger's <c>when:</c> condition for its Lua truthiness, with the spawner and the
    /// triggering mobile as roots. Builds nothing per call; a runtime error counts as false.
    /// </summary>
    public bool EvaluateWhen(CompiledExpression expression, ModernSpawner spawner, Mobile trigMob) =>
        EvaluateBoolean(expression, spawner, null, null, trigMob);

    private bool EvaluateBoolean(
        CompiledExpression expression, ModernSpawner spawner, ModernSpawnerEntry entry, IEntity target, Mobile trigMob
    )
    {
        if (expression?.IsValid != true)
        {
            return false;
        }

        var frame = RentFrame(spawner, entry, target, trigMob);
        try
        {
            return expression.Root.EvaluateBoolean(frame);
        }
        catch (Exception ex)
        {
            ReportEvaluationError(expression, ex);
            return false;
        }
        finally
        {
            ReturnFrame(frame);
        }
    }

    /// <summary>
    /// Evaluates an expression as a number.
    /// </summary>
    public double EvaluateNumber(string expression, ScriptContext context)
    {
        var compiled = Compile(expression);
        return EvaluateNumber(compiled, context);
    }

    /// <summary>
    /// Evaluates a compiled expression as a number. A non-number result or a runtime error gives 0.
    /// </summary>
    public double EvaluateNumber(CompiledExpression expression, ScriptContext context)
    {
        if (expression?.IsValid != true || context == null)
        {
            return 0;
        }

        var frame = RentFrame(context.Spawner, context.Entry, context.Target, context.TriggeringMobile);
        try
        {
            return expression.Root.EvaluateNumber(frame);
        }
        catch (Exception ex)
        {
            ReportEvaluationError(expression, ex);
            return 0;
        }
        finally
        {
            ReturnFrame(frame);
        }
    }

    /// <summary>
    /// Binds the engine's reusable frame to a run, so evaluating allocates nothing. A nested evaluation
    /// (an expression whose property getter evaluates another) gets a fresh frame instead.
    /// </summary>
    private ScriptFrame RentFrame(ModernSpawner spawner, ModernSpawnerEntry entry, IEntity target, Mobile trigMob)
    {
        ScriptFrame frame;
        if (_frameInUse)
        {
            frame = new ScriptFrame();
        }
        else
        {
            frame = _frame;
            _frameInUse = true;
        }

        frame.Initialize(ScriptKind.TriggerWhen, spawner, entry, target, trigMob);
        return frame;
    }

    private void ReturnFrame(ScriptFrame frame)
    {
        frame.Reset();
        if (frame == _frame)
        {
            _frameInUse = false;
        }
    }

    /// <summary>
    /// Reports an expression that threw while being evaluated, once per compiled expression.
    /// </summary>
    /// <remarks>
    /// A <c>when:</c> condition is evaluated on the movement and speech paths, so an expression that
    /// throws - a property that does not exist on the mobile that happened to walk past, say - would
    /// otherwise log on every event. The compiled expression remembers that it has been reported, so
    /// the shard gets one line per broken expression rather than one per step.
    /// </remarks>
    /// <param name="expression">The expression that threw.</param>
    /// <param name="ex">What it threw.</param>
    private static void ReportEvaluationError(CompiledExpression expression, Exception ex)
    {
        if (expression == null || expression.HasReportedEvaluationError)
        {
            return;
        }

        expression.HasReportedEvaluationError = true;
        Logger.Warning(ex, "Expression {Expression} threw while being evaluated.", expression.Source);
    }

    /// <summary>
    /// Clears the expression cache.
    /// </summary>
    public void ClearCache()
    {
        _cache.Clear();
    }

    private static CompiledExpression CompileInternal(string expression)
    {
        var errors = new List<string>();

        // Tokenize
        var lexer = new ExpressionLexer(expression);
        var tokens = lexer.Tokenize();
        errors.AddRange(lexer.Errors);

        if (errors.Count > 0)
        {
            return CompiledExpression.Failed(expression, [.. errors]);
        }

        // Parse
        var parser = new ExpressionParser(tokens);
        var root = parser.Parse();
        errors.AddRange(parser.Errors);

        if (errors.Count > 0 || root == null)
        {
            return CompiledExpression.Failed(expression, [.. errors]);
        }

        // Bind as a when: condition, the only use left for this engine: pure functions and its own roots.
        var bindErrors = new List<ScriptError>();
        Binder.Bind(root, ScriptKind.TriggerWhen, bindErrors);
        if (bindErrors.Count > 0)
        {
            foreach (var error in bindErrors)
            {
                errors.Add(error.ToString());
            }

            return CompiledExpression.Failed(expression, [.. errors]);
        }

        return new CompiledExpression(expression, root);
    }
}

/// <summary>
/// A compiled expression that can be evaluated multiple times efficiently.
/// </summary>
public class CompiledExpression
{
    /// <summary>
    /// The original expression string.
    /// </summary>
    public string Source { get; }

    /// <summary>
    /// The root AST node of the compiled expression.
    /// </summary>
    public ExpressionNode Root { get; }

    /// <summary>
    /// Any errors that occurred during compilation.
    /// </summary>
    public string[] Errors { get; }

    /// <summary>
    /// Whether the expression was compiled successfully.
    /// </summary>
    public bool IsValid => Root != null && Errors.Length == 0;

    /// <summary>
    /// Whether a failed evaluation of this expression has already been logged. Compiled expressions
    /// are cached and shared, so this turns a per-event log into a per-expression one.
    /// </summary>
    internal bool HasReportedEvaluationError { get; set; }

    /// <summary>
    /// An empty expression that evaluates to nil.
    /// </summary>
    public static CompiledExpression Empty { get; } = new(string.Empty, new NilLiteralExpression());

    public CompiledExpression(string source, ExpressionNode root)
    {
        Source = source;
        Root = root;
        Errors = [];
    }

    private CompiledExpression(string source, string[] errors)
    {
        Source = source;
        Root = null;
        Errors = errors;
    }

    public static CompiledExpression Failed(string source, string[] errors)
    {
        return new CompiledExpression(source, errors);
    }
}
