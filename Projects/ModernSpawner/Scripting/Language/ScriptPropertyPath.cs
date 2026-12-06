using System;
using System.Collections.Generic;
using System.Linq.Expressions;
using System.Reflection;
using Server.Commands;

namespace Server.Engines.ModernSpawner.Scripting.Language;

/// <summary>
/// One property path after a root (<c>trigMob.Combatant.Hits</c>), bound when the script compiles and read or
/// written many times (spec §5.6).
/// <list type="bullet">
/// <item>A fixed deny-list is checked on every segment name, ignoring case, at every level (ruling R14):
/// a write path may not name <c>AccessLevel</c>, <c>Account</c>, <c>Serial</c>, <c>Deleted</c> or
/// <c>Player</c>; a read path may not name <c>Account</c>, and reads the [CommandProperty] gate allows for the
/// others stay possible (<c>when: trigMob.Player</c>). It needs no type, so it is a compile error, and it is
/// checked again at run time for paths built without the binder.</item>
/// <item><c>spawner</c> and <c>entry</c> paths resolve at compile time through
/// <see cref="ScriptVisibleProperties" />.</item>
/// <item>Every other root resolves per runtime type through
/// <see cref="Properties.GetPropertyInfoChain(AccessLevel, Type, string, PropertyAccess, out string)" /> at
/// <see cref="ModernSpawnerAccess.ScriptLevel" />, so reads need <c>[CommandProperty]</c> with a read level at
/// or below it and writes also need the leaf's write level. The chain compiles to typed delegates, so numbers,
/// booleans and enums read without boxing, and a one-entry inline cache maps the last runtime type to its
/// chain without allocating on a hit.</item>
/// </list>
/// Every failure is a <see cref="ScriptRuntimeError" /> at the path's line and column.
/// </summary>
public sealed class ScriptPropertyPath
{
    private const int MaxEnumBoxes = 64;

    /// <summary>
    /// How many resolved chains are shared. Non-literal <c>setOn</c> paths can be built per run, so past this the
    /// shared cache stops growing; a path still keeps its own last chain in its inline cache.
    /// </summary>
    internal const int MaxCachedChains = 1024;

    // Ruling R14: writes are denied all five names; reads are denied only Account.
    private static readonly string[] _writeDenyList = ["AccessLevel", "Account", "Serial", "Deleted", "Player"];
    private static readonly string[] _readDenyList = ["Account"];

    // Resolved chains, so a path that meets a type another path already resolved compiles nothing (capped).
    private static readonly Dictionary<(Type, string, PropertyAccess, AccessLevel), Chain> _chains = new();

    private readonly string[] _segments;

    // The chain of a spawner or entry path, fixed at compile time; null for paths resolved per runtime type.
    private readonly Chain _fixed;

    // The inline cache: the chain of the last runtime type this path met.
    private Chain _last;

    private ScriptPropertyPath(
        string rootName, string[] segments, PropertyAccess access, int line, int column, ScriptVisibleRoot visibleRoot,
        bool isVisibleRoot
    )
    {
        RootName = rootName;
        _segments = segments;
        Text = string.Join('.', segments);
        Access = access;
        Line = line;
        Column = column;

        // Resolution splits Text on '.', so a segment that is empty or holds a '.' would make the segments
        // checked here differ from those resolved; such a path is malformed, and the deny-list runs over exactly
        // the segments resolution uses.
        CompileError = CheckSegments(segments) ?? CheckDenyList(Text.Split('.'), access);
        if (isVisibleRoot)
        {
            CompileError ??= BindVisible(visibleRoot, out _fixed);
            _fixed ??= Chain.Failed(null, AccessLevel.Owner, CompileError);
            StaticLeafType = _fixed.LeafType;
        }
    }

    /// <summary>The root the path is read through, as written.</summary>
    public string RootName { get; }

    /// <summary>The path after the root, joined with '.'.</summary>
    public string Text { get; }

    public PropertyAccess Access { get; }

    public int Line { get; }

    public int Column { get; }

    /// <summary>The error binding found without a runtime type, or null. A path with one fails every run.</summary>
    public string CompileError { get; }

    /// <summary>How many resolved chains the shared cache holds.</summary>
    internal static int CachedChainCount => _chains.Count;

    /// <summary>The leaf's CLR type when the root's type is known at compile time (spawner, entry); else null.</summary>
    public Type StaticLeafType { get; }

    private string Display => $"{RootName}.{Text}";

    /// <summary>
    /// A path through <paramref name="rootName" />: <c>spawner</c> and <c>entry</c> bind to the script-visible
    /// list; any other root resolves per runtime type.
    /// </summary>
    public static ScriptPropertyPath Create(
        string rootName, IReadOnlyList<string> segments, PropertyAccess access, int line, int column
    )
    {
        var copy = new string[segments.Count];
        for (var i = 0; i < copy.Length; i++)
        {
            copy[i] = segments[i];
        }

        return rootName switch
        {
            "spawner" => new ScriptPropertyPath(rootName, copy, access, line, column, ScriptVisibleRoot.Spawner, true),
            "entry"   => new ScriptPropertyPath(rootName, copy, access, line, column, ScriptVisibleRoot.Entry, true),
            _         => new ScriptPropertyPath(rootName, copy, access, line, column, default, false)
        };
    }

    /// <summary>
    /// Whether <paramref name="name" /> is denied to <paramref name="access" />, ignoring case (ruling R14): any
    /// write access checks the write list, a read checks only the read list.
    /// </summary>
    public static bool IsDenied(string name, PropertyAccess access)
    {
        var denyList = (access & PropertyAccess.Write) != 0 ? _writeDenyList : _readDenyList;
        foreach (var denied in denyList)
        {
            if (string.Equals(denied, name, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Reads the path through <paramref name="root" />, which is neither null nor deleted.</summary>
    public ScriptValue Read(object root)
    {
        var chain = Resolve(root);
        switch (chain.Kind)
        {
            case LeafKind.Number:
                {
                    return ScriptValue.From(ReadNumber(chain, root));
                }
            case LeafKind.Boolean:
                {
                    return ScriptValue.From(ReadBoolean(chain, root));
                }
            case LeafKind.Enum:
                {
                    return ScriptValue.FromObject(ReadEnum(chain, root));
                }
            default:
                {
                    if (!chain.ObjectGetter(root, out var value))
                    {
                        throw NilIntermediate("read");
                    }

                    return ScriptValue.FromObject(value);
                }
        }
    }

    /// <summary>Reads the path as a number; a numeric leaf reads without boxing.</summary>
    public double ReadNumber(object root)
    {
        var chain = Resolve(root);
        if (chain.Kind == LeafKind.Number)
        {
            return ReadNumber(chain, root);
        }

        var value = Read(root);
        if (value.Kind != ScriptValueKind.Number)
        {
            throw Error($"number expected, got {value.TypeName}");
        }

        return value.Number;
    }

    /// <summary>
    /// Reads the path for its truthiness. The read always happens, so a nil link or a denied property fails
    /// here as it would for any other read; booleans, numbers and enums read without boxing.
    /// </summary>
    public bool ReadTruthy(object root)
    {
        var chain = Resolve(root);
        switch (chain.Kind)
        {
            case LeafKind.Boolean:
                {
                    return ReadBoolean(chain, root);
                }
            case LeafKind.Number:
                {
                    ReadNumber(chain, root);
                    return true;
                }
            case LeafKind.Enum:
                {
                    if (!chain.EnumGetter(root, out _))
                    {
                        throw NilIntermediate("read");
                    }

                    return true;
                }
            default:
                {
                    return Read(root).IsTruthy;
                }
        }
    }

    /// <summary>
    /// Converts <paramref name="value" /> to the leaf's type (spec §5.5) and writes it through
    /// <paramref name="root" />, which is neither null nor deleted.
    /// </summary>
    public void Write(object root, in ScriptValue value, ScriptFrame frame = null)
    {
        var chain = Resolve(root);
        if (chain.LeafSetter == null)
        {
            throw Error($"'{Display}' cannot be written");
        }

        var owner = WalkToOwner(chain, root, out var linkPlayer);

        // Picked before the setter runs: a setter can start a nested script run, which must not change it.
        var subject = frame != null ? SpawnerAudit.PickWriteSubject(root, owner, linkPlayer) : null;

        // A number or boolean into a numeric or boolean leaf is converted and written without boxing. Anything
        // else, and every failure (which needs the error text), takes the boxed path below.
        if (!TryWriteTyped(chain, owner, value))
        {
            if (!ScriptConvert.TryConvert(value, chain.LeafType, out var converted, out var conversionError))
            {
                throw Error($"cannot assign to '{Display}': {conversionError}");
            }

            chain.LeafSetter(owner, converted);
        }

        if (frame != null && SpawnerAudit.ShouldLog("set", subject))
        {
            SpawnerAudit.Action(frame, "set", subject, $"{Display} = {value}");
        }
    }

    private static bool TryWriteTyped(Chain chain, object owner, in ScriptValue value)
    {
        if (value.Kind is not (ScriptValueKind.Number or ScriptValueKind.Boolean))
        {
            return false;
        }

        if (chain.BooleanSetter != null)
        {
            chain.BooleanSetter(owner, value.Number != 0);
            return true;
        }

        if (chain.NumberSetter != null && ScriptConvert.NumberFits(value.Number, chain.LeafTypeCode))
        {
            chain.NumberSetter(owner, value.Number);
            return true;
        }

        return false;
    }

    /// <summary>
    /// The leaf type this write path resolves to on <paramref name="rootType" /> at <paramref name="level" />,
    /// under the same gates as a write; null with <paramref name="error" /> set when it does not resolve. Lets a
    /// caller convert a value once and write it many times with <see cref="WriteConverted" />.
    /// </summary>
    public Type ResolveLeafType(Type rootType, AccessLevel level, out string error)
    {
        var chain = Resolve(rootType, level);
        error = chain.Error ?? (chain.LeafSetter == null ? $"'{Display}' cannot be written" : null);
        return error == null ? chain.LeafType : null;
    }

    /// <summary>
    /// Writes a value already converted to the leaf's type (see <see cref="ResolveLeafType" />) through
    /// <paramref name="root" />, resolved at <paramref name="level" />, with the same walk and outrank checks as
    /// <see cref="Write" />. Failures are <see cref="ScriptRuntimeError" />s at the path's position.
    /// </summary>
    public void WriteConverted(object root, object converted, AccessLevel level)
    {
        var chain = Resolve(root.GetType(), level);
        if (chain.Error != null)
        {
            throw Error(chain.Error);
        }

        if (chain.LeafSetter == null)
        {
            throw Error($"'{Display}' cannot be written");
        }

        chain.LeafSetter(WalkToOwner(chain, root, out _), converted);
    }

    /// <summary>
    /// Ruling R15, as ModernUO's Properties.WalkChain does: the root, every object reached on the way and the
    /// leaf's owner are each checked before anything is written; any that outranks the script level fails it.
    /// <paramref name="linkPlayer" /> is the first object reached on the way that touches a player, or null.
    /// </summary>
    private object WalkToOwner(Chain chain, object root, out object linkPlayer)
    {
        linkPlayer = null;
        if (ScriptAccessGuard.Outranks(root))
        {
            throw Error(ScriptAccessGuard.OutranksMessage);
        }

        switch (chain.OwnerGetter(root, out var owner, out linkPlayer))
        {
            case WalkResult.NilLink:
                {
                    throw NilIntermediate("write");
                }
            case WalkResult.Outranks:
                {
                    throw Error(ScriptAccessGuard.OutranksMessage);
                }
        }

        return owner;
    }

    private double ReadNumber(Chain chain, object root)
    {
        if (!chain.NumberGetter(root, out var value))
        {
            throw NilIntermediate("read");
        }

        return value;
    }

    private bool ReadBoolean(Chain chain, object root)
    {
        if (!chain.BooleanGetter(root, out var value))
        {
            throw NilIntermediate("read");
        }

        return value;
    }

    /// <summary>An enum leaf's value, boxed once per distinct value and reused, so repeated reads do not allocate.</summary>
    private object ReadEnum(Chain chain, object root)
    {
        if (!chain.EnumGetter(root, out var raw))
        {
            throw NilIntermediate("read");
        }

        if (chain.EnumBoxes.TryGetValue(raw, out var boxed))
        {
            return boxed;
        }

        boxed = Enum.ToObject(chain.LeafType, raw);
        if (chain.EnumBoxes.Count < MaxEnumBoxes)
        {
            chain.EnumBoxes[raw] = boxed;
        }

        return boxed;
    }

    private Chain Resolve(object root)
    {
        var chain = _fixed ?? Resolve(root.GetType(), ModernSpawnerAccess.ScriptLevel);
        if (chain.Error != null)
        {
            throw Error(chain.Error);
        }

        return chain;
    }

    /// <summary>The chain for a runtime type at a level, through the inline cache; it may carry an error.</summary>
    private Chain Resolve(Type type, AccessLevel level)
    {
        if (_fixed != null)
        {
            return _fixed;
        }

        var chain = _last;
        if (chain == null || chain.RootType != type || chain.Level != level)
        {
            var key = (type, Text, Access, level);
            if (!_chains.TryGetValue(key, out chain))
            {
                chain = Build(type, level);
                if (_chains.Count < MaxCachedChains)
                {
                    _chains[key] = chain;
                }
            }

            _last = chain;
        }

        return chain;
    }

    /// <summary>Resolves the path on <paramref name="type" /> at <paramref name="level" />, gated by [CommandProperty].</summary>
    private Chain Build(Type type, AccessLevel level)
    {
        if (CompileError != null)
        {
            return Chain.Failed(type, level, CompileError);
        }

        var properties = Properties.GetPropertyInfoChain(level, type, Text, Access, out var failReason);
        if (properties == null)
        {
            return Chain.Failed(type, level, DescribeFailure(type, failReason));
        }

        var error = Chain.Validate(properties, Access);
        return error != null
            ? Chain.Failed(type, level, $"'{Display}' on {type.Name}: {error}")
            : Chain.Compile(type, level, properties, Access);
    }

    /// <summary>
    /// Why a gated resolution failed: the property exists above the script level (access denied), it exists but
    /// cannot be written, or scripts cannot see it at all (no such property, or no [CommandProperty]).
    /// </summary>
    private string DescribeFailure(Type type, string failReason)
    {
        if (Properties.GetPropertyInfoChain(AccessLevel.Owner, type, Text, Access, out _) != null)
        {
            return $"access denied: '{Display}' on {type.Name}: {failReason}";
        }

        if ((Access & PropertyAccess.Write) != 0 &&
            Properties.GetPropertyInfoChain(AccessLevel.Owner, type, Text, PropertyAccess.Read, out _) != null)
        {
            return $"'{Display}' on {type.Name} is read-only";
        }

        return $"'{Display}' is not a script-visible property of {type.Name}: {failReason}";
    }

    private string BindVisible(ScriptVisibleRoot root, out Chain chain)
    {
        chain = null;
        if (_segments.Length != 1)
        {
            return $"'{Display}' is not script-visible: only direct properties of {RootName} can be used";
        }

        if (!ScriptVisibleProperties.TryGet(root, _segments[0], out var property, out var writable))
        {
            return $"'{Display}' is not script-visible";
        }

        if ((Access & PropertyAccess.Write) != 0 && !writable)
        {
            return $"'{Display}' is read-only";
        }

        chain = Chain.Compile(ScriptVisibleProperties.RootType(root), AccessLevel.Owner, [property], Access);
        return null;
    }

    private string CheckSegments(string[] segments)
    {
        if (segments.Length == 0)
        {
            return $"malformed property path after '{RootName}'";
        }

        foreach (var segment in segments)
        {
            if (string.IsNullOrEmpty(segment) || segment.Contains('.', StringComparison.Ordinal))
            {
                return $"malformed property path '{Display}'";
            }
        }

        return null;
    }

    private static string CheckDenyList(string[] segments, PropertyAccess access)
    {
        foreach (var segment in segments)
        {
            if (IsDenied(segment, access))
            {
                return (access & PropertyAccess.Write) != 0
                    ? $"access denied: scripts may not write through or to '{segment}'"
                    : $"access denied: scripts may not read '{segment}'";
            }
        }

        return null;
    }

    private ScriptRuntimeError NilIntermediate(string verb) => Error($"attempt to {verb} '{Display}' through a nil value");

    private ScriptRuntimeError Error(string message) => new(message, Line, Column);

    private enum LeafKind : byte
    {
        Other,
        Number,
        Boolean,
        Enum
    }

    /// <summary>How walking a write chain to the leaf's owner ended.</summary>
    private enum WalkResult : byte
    {
        Ok,
        NilLink,
        Outranks
    }

    /// <summary>
    /// Walks a write chain to the object that owns the leaf, checking every object it reaches with
    /// <see cref="ScriptAccessGuard.Outranks" />, and gives back the first of them that touches a player.
    /// </summary>
    private delegate WalkResult OwnerWalker(object root, out object owner, out object linkPlayer);

    /// <summary>Reads a chain's leaf; false when a link before the leaf is null.</summary>
    private delegate bool ChainGetter<T>(object root, out T value);


    /// <summary>A path resolved on one root type, compiled to typed delegates, or the reason it cannot be.</summary>
    private sealed class Chain
    {
        public Type RootType { get; private init; }

        public AccessLevel Level { get; private init; }

        public string Error { get; private init; }

        public Type LeafType { get; private init; }

        public LeafKind Kind { get; private init; }

        public ChainGetter<double> NumberGetter { get; private init; }

        public ChainGetter<bool> BooleanGetter { get; private init; }

        public ChainGetter<long> EnumGetter { get; private init; }

        public ChainGetter<object> ObjectGetter { get; private init; }

        /// <summary>The object that owns the leaf (the root for a one-segment path); write chains only.</summary>
        public OwnerWalker OwnerGetter { get; private init; }

        /// <summary>Sets the leaf on its owner; write chains only.</summary>
        public Action<object, object> LeafSetter { get; private init; }

        /// <summary>Sets a numeric leaf from an already range-checked number; null for other leaf types.</summary>
        public Action<object, double> NumberSetter { get; private init; }

        /// <summary>Sets a boolean leaf; null for other leaf types.</summary>
        public Action<object, bool> BooleanSetter { get; private init; }

        public TypeCode LeafTypeCode => Type.GetTypeCode(LeafType);

        public Dictionary<long, object> EnumBoxes { get; private init; }

        public static Chain Failed(Type rootType, AccessLevel level, string error) =>
            new() { RootType = rootType, Level = level, Error = error };

        /// <summary>Why the chain cannot be compiled for <paramref name="access" />, or null.</summary>
        public static string Validate(PropertyInfo[] properties, PropertyAccess access)
        {
            for (var i = 0; i < properties.Length; i++)
            {
                var property = properties[i];
                var getter = property.GetGetMethod();
                var isLeaf = i == properties.Length - 1;
                var type = property.PropertyType;

                if (type.IsByRef || type.IsPointer || type.IsByRefLike || property.GetIndexParameters().Length > 0)
                {
                    return $"'{property.Name}' cannot be used by scripts";
                }

                if ((!isLeaf || (access & PropertyAccess.Read) != 0) && (getter == null || getter.IsStatic))
                {
                    return $"'{property.Name}' cannot be read";
                }

                if (!isLeaf && (access & PropertyAccess.Write) != 0 && type.IsValueType)
                {
                    return $"cannot write through '{property.Name}', which is a value";
                }

                if (isLeaf && (access & PropertyAccess.Write) != 0)
                {
                    var setter = property.GetSetMethod();
                    if (setter == null || setter.IsStatic)
                    {
                        return $"'{property.Name}' is read-only";
                    }
                }
            }

            return null;
        }

        public static Chain Compile(Type rootType, AccessLevel level, PropertyInfo[] properties, PropertyAccess access)
        {
            var leafType = properties[^1].PropertyType;
            var kind = leafType == typeof(bool) ? LeafKind.Boolean
                : leafType.IsEnum ? LeafKind.Enum
                : IsNumericType(leafType) ? LeafKind.Number
                : LeafKind.Other;

            var canRead = (access & PropertyAccess.Read) != 0;

            return new Chain
            {
                RootType = rootType,
                Level = level,
                LeafType = leafType,
                Kind = kind,
                NumberGetter = canRead && kind == LeafKind.Number
                    ? CompileGetter<double>(rootType, properties, leaf => Expression.Convert(leaf, typeof(double)))
                    : null,
                BooleanGetter = canRead && kind == LeafKind.Boolean
                    ? CompileGetter<bool>(rootType, properties, leaf => leaf)
                    : null,
                EnumGetter = canRead && kind == LeafKind.Enum
                    ? CompileGetter<long>(
                        rootType,
                        properties,
                        leaf => Expression.Convert(Expression.Convert(leaf, Enum.GetUnderlyingType(leafType)), typeof(long))
                    )
                    : null,
                ObjectGetter = canRead
                    ? CompileGetter<object>(rootType, properties, leaf => Expression.Convert(leaf, typeof(object)))
                    : null,
                OwnerGetter = (access & PropertyAccess.Write) != 0 ? CompileOwnerGetter(rootType, properties) : null,
                LeafSetter = (access & PropertyAccess.Write) != 0 ? CompileLeafSetter(rootType, properties) : null,
                NumberSetter = (access & PropertyAccess.Write) != 0 && IsTypedNumeric(leafType)
                    ? CompileTypedSetter<double>(rootType, properties)
                    : null,
                BooleanSetter = (access & PropertyAccess.Write) != 0 && leafType == typeof(bool)
                    ? CompileTypedSetter<bool>(rootType, properties)
                    : null,
                EnumBoxes = kind == LeafKind.Enum ? new Dictionary<long, object>() : null
            };
        }

        private static ChainGetter<T> CompileGetter<T>(
            Type rootType, PropertyInfo[] properties, Func<Expression, Expression> convertLeaf
        )
        {
            var root = Expression.Parameter(typeof(object), "root");
            var result = Expression.Parameter(typeof(T).MakeByRefType(), "value");
            var exit = Expression.Label(typeof(bool), "exit");
            var variables = new List<ParameterExpression>();
            var body = new List<Expression>();

            var leaf = Navigate(Expression.Convert(root, rootType), properties, exit, variables, body);

            body.Add(Expression.Assign(result, convertLeaf(Expression.Property(leaf, properties[^1]))));
            body.Add(Expression.Label(exit, Expression.Constant(true)));

            return Expression.Lambda<ChainGetter<T>>(Expression.Block(typeof(bool), variables, body), root, result).Compile();
        }

        /// <summary>
        /// Compiles the walk to the leaf's owner. Write chains have only reference links before the leaf
        /// (<see cref="Validate" />), so each one is null-checked and then checked against the script level. The
        /// root is checked by the caller.
        /// </summary>
        private static OwnerWalker CompileOwnerGetter(Type rootType, PropertyInfo[] properties)
        {
            var root = Expression.Parameter(typeof(object), "root");
            var result = Expression.Parameter(typeof(object).MakeByRefType(), "owner");
            var linkPlayer = Expression.Parameter(typeof(object).MakeByRefType(), "linkPlayer");
            var exit = Expression.Label(typeof(WalkResult), "exit");
            var outranks = typeof(ScriptAccessGuard).GetMethod(nameof(ScriptAccessGuard.Outranks))!;
            var isPlayerLink = typeof(SpawnerAudit).GetMethod(
                nameof(SpawnerAudit.IsPlayerLink),
                BindingFlags.Static | BindingFlags.NonPublic
            )!;
            var variables = new List<ParameterExpression>();
            var body = new List<Expression> { Expression.Assign(linkPlayer, Expression.Constant(null)) };

            Expression current = Expression.Convert(root, rootType);
            for (var i = 0; i < properties.Length - 1; i++)
            {
                var type = properties[i].PropertyType;
                var link = Expression.Variable(type, properties[i].Name);
                variables.Add(link);
                body.Add(Expression.Assign(link, Expression.Property(current, properties[i])));
                body.Add(
                    Expression.IfThen(
                        Expression.ReferenceEqual(link, Expression.Constant(null, type)),
                        Expression.Return(exit, Expression.Constant(WalkResult.NilLink))
                    )
                );
                body.Add(
                    Expression.IfThen(
                        Expression.Call(outranks, Expression.Convert(link, typeof(object))),
                        Expression.Return(exit, Expression.Constant(WalkResult.Outranks))
                    )
                );
                var boxedLink = Expression.Convert(link, typeof(object));
                body.Add(
                    Expression.IfThen(
                        Expression.AndAlso(
                            Expression.ReferenceEqual(linkPlayer, Expression.Constant(null)),
                            Expression.Call(isPlayerLink, boxedLink)
                        ),
                        Expression.Assign(linkPlayer, boxedLink)
                    )
                );
                current = link;
            }

            body.Add(Expression.Assign(result, Expression.Convert(current, typeof(object))));
            body.Add(Expression.Label(exit, Expression.Constant(WalkResult.Ok)));

            return Expression.Lambda<OwnerWalker>(
                    Expression.Block(typeof(WalkResult), variables, body),
                    root,
                    result,
                    linkPlayer
                )
                .Compile();
        }

        private static bool IsTypedNumeric(Type type) => !type.IsEnum && type != typeof(decimal) && IsNumericType(type);

        private static Action<object, T> CompileTypedSetter<T>(Type rootType, PropertyInfo[] properties)
        {
            var owner = Expression.Parameter(typeof(object), "owner");
            var value = Expression.Parameter(typeof(T), "value");
            var leaf = properties[^1];
            var ownerType = properties.Length > 1 ? properties[^2].PropertyType : rootType;

            var assign = Expression.Assign(
                Expression.Property(Expression.Convert(owner, ownerType), leaf),
                Expression.Convert(value, leaf.PropertyType)
            );

            return Expression.Lambda<Action<object, T>>(assign, owner, value).Compile();
        }

        private static Action<object, object> CompileLeafSetter(Type rootType, PropertyInfo[] properties)
        {
            var owner = Expression.Parameter(typeof(object), "owner");
            var value = Expression.Parameter(typeof(object), "value");
            var leaf = properties[^1];
            var ownerType = properties.Length > 1 ? properties[^2].PropertyType : rootType;

            var assign = Expression.Assign(
                Expression.Property(Expression.Convert(owner, ownerType), leaf),
                Expression.Convert(value, leaf.PropertyType)
            );

            return Expression.Lambda<Action<object, object>>(assign, owner, value).Compile();
        }

        /// <summary>
        /// Emits the reads of every link before the leaf into locals, returning false from the delegate when a
        /// reference link is null, and gives back the expression that owns the leaf.
        /// </summary>
        private static Expression Navigate(
            Expression current, PropertyInfo[] properties, LabelTarget exit, List<ParameterExpression> variables,
            List<Expression> body
        )
        {
            for (var i = 0; i < properties.Length - 1; i++)
            {
                var type = properties[i].PropertyType;
                var link = Expression.Variable(type, properties[i].Name);
                variables.Add(link);
                body.Add(Expression.Assign(link, Expression.Property(current, properties[i])));

                if (!type.IsValueType)
                {
                    body.Add(
                        Expression.IfThen(
                            Expression.ReferenceEqual(link, Expression.Constant(null, type)),
                            Expression.Return(exit, Expression.Constant(false))
                        )
                    );
                }

                current = link;
            }

            return current;
        }

        private static bool IsNumericType(Type type) =>
            Type.GetTypeCode(type) is TypeCode.SByte or TypeCode.Byte or TypeCode.Int16 or TypeCode.UInt16
                or TypeCode.Int32 or TypeCode.UInt32 or TypeCode.Int64 or TypeCode.UInt64 or TypeCode.Single
                or TypeCode.Double or TypeCode.Decimal;
    }
}
