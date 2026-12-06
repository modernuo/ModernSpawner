using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Server.Commands;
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

    /// <summary>The literal's text, for compile-time checks of a call's arguments.</summary>
    public string Value => _value;

    public override bool IsString => true;

    public override ScriptValue Evaluate(ScriptFrame frame) => ScriptValue.From(_value);

    public override string EvaluateString(ScriptFrame frame) => _value;

    public override bool EvaluateBoolean(ScriptFrame frame) => true;
}

/// <summary>
/// A root reference or a property read through one (e.g., trigMob, trigMob.Karma, target.Hits).
/// Reading a property through a nil or deleted root is a runtime error; a bare root naming a deleted entity reads as nil.
/// The property path is a <see cref="ScriptPropertyPath" />, bound by the binder (or on first use): it applies the
/// deny-list, the script-visible list for <c>spawner</c>/<c>entry</c> and the [CommandProperty] read gate.
/// </summary>
public class PropertyAccessExpression : ExpressionNode
{
    private readonly ObjectNameType _objectType;
    private ScriptPropertyPath _path;
    private bool _typeInfoResolved;
    private bool _isNumeric;
    private bool _isBoolean;

    public string ObjectName { get; }
    public IReadOnlyList<string> PropertyPath { get; }

    public override bool IsNumeric => ResolveTypeInfo()._isNumeric;
    public override bool IsBoolean => ResolveTypeInfo()._isBoolean;

    public PropertyAccessExpression(string objectName, List<string> propertyPath)
    {
        ObjectName = objectName;
        PropertyPath = propertyPath;

        // Parse object name at construction to avoid per-evaluation string operations
        _objectType = ParseObjectName(objectName);
    }

    /// <summary>
    /// The read path after the root, created at its source position the first time it is needed (normally by
    /// the binder). Null for a bare root.
    /// </summary>
    internal ScriptPropertyPath Path =>
        PropertyPath.Count == 0
            ? null
            : _path ??= ScriptPropertyPath.Create(ObjectName, PropertyPath, PropertyAccess.Read, Line, Column);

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

        return Path.Read(ResolveRoot(frame));
    }

    /// <summary>
    /// Numeric properties are read without boxing.
    /// </summary>
    public override double EvaluateNumber(ScriptFrame frame)
    {
        if (PropertyPath.Count == 0)
        {
            return base.EvaluateNumber(frame);
        }

        return Path.ReadNumber(ResolveRoot(frame));
    }

    /// <summary>
    /// The property is always read, so a nil link or a denied property fails; booleans, numbers and enums
    /// read without boxing.
    /// </summary>
    public override bool EvaluateBoolean(ScriptFrame frame)
    {
        if (PropertyPath.Count == 0)
        {
            return base.EvaluateBoolean(frame);
        }

        return Path.ReadTruthy(ResolveRoot(frame));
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
            throw Error($"attempt to read '{Path.Text}' through nil '{ObjectName}'");
        }

        if (root is IEntity { Deleted: true })
        {
            throw Error($"attempt to read '{Path.Text}' through deleted '{ObjectName}'");
        }

        return root;
    }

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
    /// Lazily resolves whether the leaf is numeric or boolean, which picks the typed evaluation paths. For
    /// <c>spawner</c> and <c>entry</c> the leaf type is known; for other roots it is read off the root's base
    /// type, and a runtime type that disagrees falls back to the general read.
    /// </summary>
    private PropertyAccessExpression ResolveTypeInfo()
    {
        if (_typeInfoResolved)
        {
            return this;
        }

        if (PropertyPath.Count > 0 && _objectType != ObjectNameType.Unknown)
        {
            var leafType = Path.StaticLeafType;
            if (leafType == null && _objectType is ObjectNameType.TriggeringMobile or ObjectNameType.Target)
            {
                var baseType = _objectType == ObjectNameType.TriggeringMobile ? typeof(Mobile) : typeof(IEntity);
                leafType = PropertyAccessorCache.GetPropertyType(baseType, Path.Text, '.');
            }

            _isNumeric = leafType != null && !leafType.IsEnum && Type.GetTypeCode(leafType) is TypeCode.SByte
                or TypeCode.Byte or TypeCode.Int16 or TypeCode.UInt16 or TypeCode.Int32 or TypeCode.UInt32
                or TypeCode.Int64 or TypeCode.UInt64 or TypeCode.Single or TypeCode.Double or TypeCode.Decimal;
            _isBoolean = leafType == typeof(bool);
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

    /// <summary>The local's value; an entity deleted since it was stored reads as nil.</summary>
    public override ScriptValue Evaluate(ScriptFrame frame) => frame.Locals[Slot].Current();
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
/// A function call (e.g., random(50, 100), isNight()). The binder resolves it to a <see cref="ScriptFunction" />
/// at compile time; run time invokes that function and never looks a name up.
/// </summary>
public sealed class FunctionCallExpression : ExpressionNode
{
    private ScriptValueKind _resultKind;

    public FunctionCallExpression(string functionName, ExpressionNode[] arguments)
    {
        FunctionName = functionName;
        Arguments = arguments;
    }

    /// <summary>The name as written, which the binder resolves; run time does not read it.</summary>
    public string FunctionName { get; }

    public ExpressionNode[] Arguments { get; }

    /// <summary>The function the call is bound to, or null before binding.</summary>
    public ScriptFunction Function { get; private set; }

    public override bool IsNumeric => _resultKind == ScriptValueKind.Number;
    public override bool IsBoolean => _resultKind == ScriptValueKind.Boolean;
    public override bool IsString => _resultKind == ScriptValueKind.String;

    /// <summary>Binds the call to <paramref name="function" />; the binder calls this once, at compile time.</summary>
    internal void Bind(ScriptFunction function)
    {
        Function = function;
        _resultKind = function.ResultKind;
    }

    public override ScriptValue Evaluate(ScriptFrame frame)
    {
        var function = Function ?? throw Error($"function '{FunctionName}' is not bound");
        try
        {
            return function.Invoke(frame, Arguments);
        }
        catch (ScriptActionError e)
        {
            // A function's own failure has no position; it is reported at this call. Failures inside an
            // argument are already ScriptRuntimeErrors at the argument's position and pass through.
            throw Error(e.Message);
        }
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
