using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Server.Engines.ModernSpawner.Scripting.Language;
using Server.Engines.Spawners;

namespace Server.Engines.ModernSpawner.Scripting.Expressions;

/// <summary>
/// Base class for all expression AST nodes. Expressions evaluate on a <see cref="ScriptFrame" /> with Lua
/// semantics (spec §5.1): only nil and false are false, <c>and</c>/<c>or</c> return an operand, and type
/// errors throw <see cref="ScriptRuntimeError" /> carrying the node's source position.
/// </summary>
public abstract class ExpressionNode
{
    /// <summary>The 1-based source line of the token this node was parsed from.</summary>
    public int Line { get; internal set; }

    /// <summary>The 1-based source column of the token this node was parsed from.</summary>
    public int Column { get; internal set; }

    /// <summary>
    /// Evaluates this expression to a value.
    /// </summary>
    public abstract ScriptValue Evaluate(ScriptFrame frame);

    /// <summary>
    /// Evaluates this expression for its truthiness: false only for nil and false.
    /// Override in subclasses that can answer without building a value.
    /// </summary>
    public virtual bool EvaluateBoolean(ScriptFrame frame) => Evaluate(frame).IsTruthy;

    /// <summary>
    /// Evaluates this expression as a string, accepting a string or a number (formatted as Lua does).
    /// Any other value is a runtime error.
    /// </summary>
    public virtual string EvaluateString(ScriptFrame frame)
    {
        var value = Evaluate(frame);
        return value.Kind switch
        {
            ScriptValueKind.String => (string)value.Object,
            ScriptValueKind.Number => ScriptValue.FormatNumber(value.Number),
            _ when value.IsEnum    => ScriptValue.EnumName((Enum)value.Object),
            _                      => throw Error($"string expected, got {value.TypeName}")
        };
    }

    /// <summary>
    /// Evaluates this expression as a number. Any non-number value is a runtime error.
    /// Override in subclasses to avoid building a value when the result is known to be numeric.
    /// </summary>
    public virtual double EvaluateNumber(ScriptFrame frame)
    {
        var value = Evaluate(frame);
        if (value.Kind != ScriptValueKind.Number)
        {
            throw Error($"number expected, got {value.TypeName}");
        }

        return value.Number;
    }

    /// <summary>
    /// Returns true if this expression is known to produce a numeric result.
    /// </summary>
    public virtual bool IsNumeric => false;

    /// <summary>
    /// Returns true if this expression is known to produce a boolean result.
    /// </summary>
    public virtual bool IsBoolean => false;

    /// <summary>
    /// Returns true if this expression is known to produce a string result.
    /// </summary>
    public virtual bool IsString => false;

    /// <summary>A runtime error positioned at this node.</summary>
    protected ScriptRuntimeError Error(string message) => new(message, Line, Column);
}

/// <summary>
/// The <c>nil</c> literal.
/// </summary>
public sealed class NilLiteralExpression : ExpressionNode
{
    public override ScriptValue Evaluate(ScriptFrame frame) => ScriptValue.Nil;

    public override bool EvaluateBoolean(ScriptFrame frame) => false;
}

/// <summary>
/// A numeric literal.
/// </summary>
public sealed class DoubleLiteralExpression : ExpressionNode
{
    private readonly double _value;

    public DoubleLiteralExpression(double value) => _value = value;

    public override bool IsNumeric => true;

    public override ScriptValue Evaluate(ScriptFrame frame) => ScriptValue.From(_value);

    public override double EvaluateNumber(ScriptFrame frame) => _value;

    public override bool EvaluateBoolean(ScriptFrame frame) => true;
}

/// <summary>
/// A boolean literal.
/// </summary>
public sealed class BooleanLiteralExpression : ExpressionNode
{
    private readonly bool _value;

    public BooleanLiteralExpression(bool value) => _value = value;

    public override bool IsBoolean => true;

    public override ScriptValue Evaluate(ScriptFrame frame) => ScriptValue.From(_value);

    public override bool EvaluateBoolean(ScriptFrame frame) => _value;
}

/// <summary>
/// A string literal.
/// </summary>
public sealed class StringLiteralExpression : ExpressionNode
{
    private readonly string _value;

    public StringLiteralExpression(string value) => _value = value ?? string.Empty;

    public override bool IsString => true;

    public override ScriptValue Evaluate(ScriptFrame frame) => ScriptValue.From(_value);

    public override string EvaluateString(ScriptFrame frame) => _value;

    public override bool EvaluateBoolean(ScriptFrame frame) => true;
}

/// <summary>
/// A root reference or a property read through one (e.g., trigMob, trigMob.Karma, target.Hits).
/// Reading a property through a nil or deleted root is a runtime error.
/// Caches the property path at construction to avoid allocations during evaluation.
/// </summary>
public class PropertyAccessExpression : ExpressionNode
{
    private readonly ObjectNameType _objectType;
    private readonly string _cachedPropertyPath;
    private bool _typeInfoResolved;
    private bool _isNumeric;
    private bool _isBoolean;

    public string ObjectName { get; }
    public List<string> PropertyPath { get; }

    public override bool IsNumeric => ResolveTypeInfo()._isNumeric;
    public override bool IsBoolean => ResolveTypeInfo()._isBoolean;

    public PropertyAccessExpression(string objectName, List<string> propertyPath)
    {
        ObjectName = objectName;
        PropertyPath = propertyPath;

        // Cache property path at construction (one-time string allocation)
        _cachedPropertyPath = string.Join(".", propertyPath);

        // Parse object name at construction to avoid per-evaluation string operations
        _objectType = ParseObjectName(objectName);
    }

    public override ScriptValue Evaluate(ScriptFrame frame)
    {
        if (PropertyPath.Count == 0)
        {
            if (_objectType == ObjectNameType.Unknown)
            {
                throw Error($"unknown name '{ObjectName}'");
            }

            return ScriptValue.FromObject(ResolveObject(frame));
        }

        return ScriptValue.FromObject(PropertyAccessorCache.GetValue(ResolveRoot(frame), _cachedPropertyPath, '.'));
    }

    /// <summary>
    /// Numeric properties are read without boxing.
    /// </summary>
    public override double EvaluateNumber(ScriptFrame frame)
    {
        if (IsNumeric)
        {
            return PropertyAccessorCache.GetNumericValue(ResolveRoot(frame), _cachedPropertyPath, '.');
        }

        return base.EvaluateNumber(frame);
    }

    /// <summary>
    /// Boolean properties are read without boxing; numeric properties are always truthy.
    /// </summary>
    public override bool EvaluateBoolean(ScriptFrame frame)
    {
        if (IsBoolean)
        {
            return PropertyAccessorCache.GetBooleanValue(ResolveRoot(frame), _cachedPropertyPath, '.');
        }

        if (IsNumeric)
        {
            ResolveRoot(frame);
            return true;
        }

        return base.EvaluateBoolean(frame);
    }

    /// <summary>
    /// The root a property is read through; nil and deleted roots are runtime errors.
    /// </summary>
    private object ResolveRoot(ScriptFrame frame)
    {
        if (_objectType == ObjectNameType.Unknown)
        {
            throw Error($"unknown name '{ObjectName}'");
        }

        var root = ResolveObject(frame);
        if (root == null)
        {
            throw Error($"attempt to read '{_cachedPropertyPath}' through nil '{ObjectName}'");
        }

        if (root is IEntity { Deleted: true })
        {
            throw Error($"attempt to read '{_cachedPropertyPath}' through deleted '{ObjectName}'");
        }

        return root;
    }

    /// <summary>The property path after the root, joined with '.'.</summary>
    internal string PropertyPathText => _cachedPropertyPath;

    /// <summary>The root object this expression names, which may be null.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal object ResolveObject(ScriptFrame frame)
    {
        return _objectType switch
        {
            ObjectNameType.TriggeringMobile => frame.TrigMob,
            ObjectNameType.Target           => frame.Target,
            ObjectNameType.Spawner          => frame.Spawner,
            ObjectNameType.Entry            => frame.Entry,
            _                               => null
        };
    }

    /// <summary>
    /// Lazily resolves type information on first access.
    /// This is done lazily because we need a concrete type to check property types,
    /// which we may not have at parse time.
    /// </summary>
    private PropertyAccessExpression ResolveTypeInfo()
    {
        if (_typeInfoResolved)
        {
            return this;
        }

        // Get the base type for this object reference
        var baseType = _objectType switch
        {
            ObjectNameType.TriggeringMobile => typeof(Mobile),
            ObjectNameType.Target           => typeof(IEntity), // Could be Mobile or Item
            ObjectNameType.Spawner          => typeof(BaseSpawner),
            ObjectNameType.Entry            => typeof(SpawnerEntry),
            _                               => null
        };

        if (baseType != null && PropertyPath.Count > 0)
        {
            _isNumeric = PropertyAccessorCache.IsNumericProperty(baseType, _cachedPropertyPath, '.');
            _isBoolean = PropertyAccessorCache.IsBooleanProperty(baseType, _cachedPropertyPath, '.');
        }

        _typeInfoResolved = true;
        return this;
    }

    /// <summary>
    /// Whether <paramref name="name" /> is a root. Roots are case-sensitive, as names are in Lua (spec §5.1).
    /// </summary>
    internal static bool IsRootName(string name) => ParseObjectName(name) != ObjectNameType.Unknown;

    private static ObjectNameType ParseObjectName(string name) =>
        name switch
        {
            "trigMob" => ObjectNameType.TriggeringMobile,
            "target"  => ObjectNameType.Target,
            "spawner" => ObjectNameType.Spawner,
            "entry"   => ObjectNameType.Entry,
            _         => ObjectNameType.Unknown
        };

    private enum ObjectNameType : byte
    {
        Unknown,
        TriggeringMobile,
        Target,
        Spawner,
        Entry
    }
}

/// <summary>
/// A read of a declared local, from its slot in <see cref="ScriptFrame.Locals" />.
/// </summary>
public sealed class LocalExpression : ExpressionNode
{
    public int Slot { get; }

    public string Name { get; }

    public LocalExpression(int slot, string name)
    {
        Slot = slot;
        Name = name;
    }

    public override ScriptValue Evaluate(ScriptFrame frame) => frame.Locals[Slot];
}

/// <summary>
/// A binary expression (e.g., a + b, x &lt; y, p and q, s .. t).
/// </summary>
public class BinaryExpression : ExpressionNode
{
    public ExpressionNode Left { get; }
    public TokenType Operator { get; }
    public ExpressionNode Right { get; }

    public BinaryExpression(ExpressionNode left, TokenType op, ExpressionNode right)
    {
        Left = left;
        Operator = op;
        Right = right;
    }

    /// <summary>
    /// Arithmetic operators produce numeric results.
    /// </summary>
    public override bool IsNumeric => Operator is TokenType.Plus or TokenType.Minus
        or TokenType.Star or TokenType.Slash;

    /// <summary>
    /// Comparisons produce booleans; <c>and</c>/<c>or</c> do only when both operands do.
    /// </summary>
    public override bool IsBoolean => Operator switch
    {
        TokenType.Less or TokenType.LessEqual or TokenType.Greater or TokenType.GreaterEqual
            or TokenType.Equal or TokenType.NotEqual => true,
        TokenType.And or TokenType.Or => Left.IsBoolean && Right.IsBoolean,
        _ => false
    };

    /// <summary>
    /// Concatenation produces a string.
    /// </summary>
    public override bool IsString => Operator == TokenType.Concat;

    public override ScriptValue Evaluate(ScriptFrame frame)
    {
        switch (Operator)
        {
            case TokenType.And:
                {
                    var left = Left.Evaluate(frame);
                    return left.IsTruthy ? Right.Evaluate(frame) : left;
                }
            case TokenType.Or:
                {
                    var left = Left.Evaluate(frame);
                    return left.IsTruthy ? left : Right.Evaluate(frame);
                }
            case TokenType.Concat:
                {
                    return ScriptValue.From(EvaluateString(frame));
                }
        }

        if (IsNumeric)
        {
            return ScriptValue.From(EvaluateNumber(frame));
        }

        if (IsBoolean)
        {
            return ScriptValue.From(EvaluateBoolean(frame));
        }

        throw Error($"unknown binary operator {Operator}");
    }

    /// <summary>
    /// Arithmetic without building values; <c>and</c>/<c>or</c> fall back to the operand they return.
    /// </summary>
    public override double EvaluateNumber(ScriptFrame frame)
    {
        return Operator switch
        {
            TokenType.Plus  => ArithmeticOperand(Left, frame) + ArithmeticOperand(Right, frame),
            TokenType.Minus => ArithmeticOperand(Left, frame) - ArithmeticOperand(Right, frame),
            TokenType.Star  => ArithmeticOperand(Left, frame) * ArithmeticOperand(Right, frame),
            TokenType.Slash => DivideNumbers(ArithmeticOperand(Left, frame), ArithmeticOperand(Right, frame)),
            _               => base.EvaluateNumber(frame)
        };
    }

    /// <summary>
    /// Truthiness without building values for comparisons and logical operators.
    /// </summary>
    public override bool EvaluateBoolean(ScriptFrame frame)
    {
        return Operator switch
        {
            // Truthiness of `a and b` / `a or b` is the truthiness of the operand returned.
            TokenType.And => Left.EvaluateBoolean(frame) && Right.EvaluateBoolean(frame),
            TokenType.Or  => Left.EvaluateBoolean(frame) || Right.EvaluateBoolean(frame),

            TokenType.Less or TokenType.LessEqual or TokenType.Greater or TokenType.GreaterEqual =>
                Compare(frame),

            TokenType.Equal    => AreEqual(frame),
            TokenType.NotEqual => !AreEqual(frame),

            _ => base.EvaluateBoolean(frame)
        };
    }

    public override string EvaluateString(ScriptFrame frame)
    {
        if (Operator == TokenType.Concat)
        {
            return string.Concat(ConcatOperand(Left, frame), ConcatOperand(Right, frame));
        }

        return base.EvaluateString(frame);
    }

    private double ArithmeticOperand(ExpressionNode operand, ScriptFrame frame)
    {
        if (operand.IsNumeric)
        {
            return operand.EvaluateNumber(frame);
        }

        var value = operand.Evaluate(frame);
        if (value.Kind != ScriptValueKind.Number)
        {
            throw Error($"attempt to perform arithmetic on a {value.TypeName} value");
        }

        return value.Number;
    }

    private string ConcatOperand(ExpressionNode operand, ScriptFrame frame)
    {
        if (operand.IsString)
        {
            return operand.EvaluateString(frame);
        }

        var value = operand.Evaluate(frame);
        return value.Kind switch
        {
            ScriptValueKind.String => (string)value.Object,
            ScriptValueKind.Number => ScriptValue.FormatNumber(value.Number),
            _ when value.IsEnum    => ScriptValue.EnumName((Enum)value.Object),
            _                      => throw Error($"attempt to concatenate a {value.TypeName} value")
        };
    }

    /// <summary>
    /// Ordering: numbers (and enums, by underlying value) numerically, strings ordinally; nil, mixed kinds,
    /// enum against string and enums of different types are runtime errors.
    /// </summary>
    private bool Compare(ScriptFrame frame)
    {
        if (Left.IsNumeric && Right.IsNumeric)
        {
            return CompareNumbers(Left.EvaluateNumber(frame), Right.EvaluateNumber(frame));
        }

        var left = Left.Evaluate(frame);
        var right = Right.Evaluate(frame);

        if (ScriptValue.TryGetOrderingNumbers(left, right, out var l, out var r))
        {
            return CompareNumbers(l, r);
        }

        if (left.Kind != ScriptValueKind.String || right.Kind != ScriptValueKind.String)
        {
            throw Error($"attempt to compare {left.TypeName} with {right.TypeName}");
        }

        var order = string.CompareOrdinal((string)left.Object, (string)right.Object);

        return Operator switch
        {
            TokenType.Less      => order < 0,
            TokenType.LessEqual => order <= 0,
            TokenType.Greater   => order > 0,
            _                   => order >= 0
        };
    }

    private bool CompareNumbers(double left, double right) =>
        Operator switch
        {
            TokenType.Less      => left < right,
            TokenType.LessEqual => left <= right,
            TokenType.Greater   => left > right,
            _                   => left >= right
        };

    /// <summary>
    /// Lua equality: never fails; different kinds are unequal.
    /// </summary>
    private bool AreEqual(ScriptFrame frame)
    {
        if (Left.IsNumeric && Right.IsNumeric)
        {
            return Left.EvaluateNumber(frame) == Right.EvaluateNumber(frame);
        }

        if (Left.IsBoolean && Right.IsBoolean)
        {
            return Left.EvaluateBoolean(frame) == Right.EvaluateBoolean(frame);
        }

        var left = Left.Evaluate(frame);
        var right = Right.Evaluate(frame);
        return ScriptValue.RawEquals(left, right);
    }

    /// <summary>
    /// Division follows Lua: dividing by zero gives an infinity, and 0/0 gives NaN.
    /// </summary>
    private static double DivideNumbers(double left, double right) => left / right;
}

/// <summary>
/// A unary expression (e.g., not x, -5).
/// </summary>
public class UnaryExpression : ExpressionNode
{
    public TokenType Operator { get; }
    public ExpressionNode Operand { get; }

    public UnaryExpression(TokenType op, ExpressionNode operand)
    {
        Operator = op;
        Operand = operand;
    }

    public override bool IsNumeric => Operator == TokenType.Minus;
    public override bool IsBoolean => Operator == TokenType.Not;

    public override double EvaluateNumber(ScriptFrame frame)
    {
        if (Operator != TokenType.Minus)
        {
            return base.EvaluateNumber(frame);
        }

        if (Operand.IsNumeric)
        {
            return -Operand.EvaluateNumber(frame);
        }

        var value = Operand.Evaluate(frame);
        if (value.Kind != ScriptValueKind.Number)
        {
            throw Error($"attempt to perform arithmetic on a {value.TypeName} value");
        }

        return -value.Number;
    }

    public override bool EvaluateBoolean(ScriptFrame frame)
    {
        if (Operator == TokenType.Not)
        {
            return !Operand.EvaluateBoolean(frame);
        }

        return base.EvaluateBoolean(frame);
    }

    public override ScriptValue Evaluate(ScriptFrame frame)
    {
        return Operator switch
        {
            TokenType.Not   => ScriptValue.From(EvaluateBoolean(frame)),
            TokenType.Minus => ScriptValue.From(EvaluateNumber(frame)),
            _               => throw Error($"unknown unary operator {Operator}")
        };
    }
}

/// <summary>
/// A function call expression (e.g., random(50, 100), isNight()).
/// </summary>
public class FunctionCallExpression : ExpressionNode
{
    public string FunctionName { get; }
    public List<ExpressionNode> Arguments { get; }
    private readonly bool _isNumeric;
    private readonly bool _isBoolean;
    private readonly bool _isString;

    public FunctionCallExpression(string functionName, List<ExpressionNode> arguments)
    {
        FunctionName = functionName;
        Arguments = arguments;
        _isNumeric = BuiltInFunctions.IsNumericFunction(functionName);
        _isBoolean = BuiltInFunctions.IsBooleanFunction(functionName);
        _isString = BuiltInFunctions.IsStringFunction(functionName);
    }

    public override bool IsString => _isString;
    public override bool IsNumeric => _isNumeric;
    public override bool IsBoolean => _isBoolean;

    public override double EvaluateNumber(ScriptFrame frame)
    {
        return _isNumeric
            ? BuiltInFunctions.InvokeNumeric(FunctionName, Arguments, frame)
            : base.EvaluateNumber(frame);
    }

    public override bool EvaluateBoolean(ScriptFrame frame)
    {
        return _isBoolean
            ? BuiltInFunctions.InvokeBoolean(FunctionName, Arguments, frame)
            : base.EvaluateBoolean(frame);
    }

    public override string EvaluateString(ScriptFrame frame)
    {
        return _isString
            ? BuiltInFunctions.InvokeString(FunctionName, Arguments, frame)
            : base.EvaluateString(frame);
    }

    public override ScriptValue Evaluate(ScriptFrame frame)
    {
        if (_isNumeric)
        {
            return ScriptValue.From(BuiltInFunctions.InvokeNumeric(FunctionName, Arguments, frame));
        }

        if (_isBoolean)
        {
            return ScriptValue.From(BuiltInFunctions.InvokeBoolean(FunctionName, Arguments, frame));
        }

        if (_isString)
        {
            return ScriptValue.From(BuiltInFunctions.InvokeString(FunctionName, Arguments, frame));
        }

        return BuiltInFunctions.Invoke(FunctionName, Arguments, frame);
    }
}

/// <summary>
/// A grouped expression (parentheses). Forwards every typed path to its inner expression.
/// </summary>
public class GroupExpression : ExpressionNode
{
    public ExpressionNode Inner { get; }

    public GroupExpression(ExpressionNode inner)
    {
        Inner = inner;
    }

    public override bool IsNumeric => Inner.IsNumeric;
    public override bool IsBoolean => Inner.IsBoolean;
    public override bool IsString => Inner.IsString;

    public override ScriptValue Evaluate(ScriptFrame frame) => Inner.Evaluate(frame);

    public override bool EvaluateBoolean(ScriptFrame frame) => Inner.EvaluateBoolean(frame);

    public override double EvaluateNumber(ScriptFrame frame) => Inner.EvaluateNumber(frame);

    public override string EvaluateString(ScriptFrame frame) => Inner.EvaluateString(frame);
}
