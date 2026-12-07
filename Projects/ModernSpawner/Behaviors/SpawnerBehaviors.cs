using System;
using System.Collections.Generic;
using System.Linq.Expressions;
using System.Reflection;
using Server.Engines.ModernSpawner.Scripting.Expressions;
using Server.Engines.ModernSpawner.Scripting.Language;
using Server.Logging;

namespace Server.Engines.ModernSpawner.Behaviors;

/// <summary>
/// The registry of <see cref="SpawnerBehavior" />s, filled once by a scan of the loaded server assemblies at
/// <see cref="Configure" />. Each behaviour's factory and script functions are compiled to delegates then, so
/// nothing reflects after startup. A behaviour or function that cannot be registered is logged and left out.
/// </summary>
public static class SpawnerBehaviors
{
    private static readonly ILogger Logger = LogFactory.GetLogger(typeof(SpawnerBehaviors));

    /// <summary>How long a throwing script function stays quiet in the log after it is logged.</summary>
    private const long ErrorLogIntervalMs = 60_000;

    private static readonly MethodInfo _createFunction =
        typeof(SpawnerBehaviors).GetMethod(nameof(CreateFunction), BindingFlags.NonPublic | BindingFlags.Static);

    private static readonly Dictionary<string, SpawnerBehaviorInfo> _behaviors = new(StringComparer.OrdinalIgnoreCase);

    private static bool _configured;

    /// <summary>Every registered behaviour.</summary>
    public static IReadOnlyCollection<SpawnerBehaviorInfo> All => _behaviors.Values;

    /// <summary>
    /// Registers every non-abstract <see cref="SpawnerBehavior" /> with a <see cref="SpawnerBehaviorAttribute" />
    /// in the loaded server assemblies. Runs once; later calls do nothing.
    /// </summary>
    public static void Configure()
    {
        if (_configured)
        {
            return;
        }

        foreach (var assembly in AssemblyHandler.Assemblies ?? [])
        {
            foreach (var type in GetLoadableTypes(assembly))
            {
                if (type != null && type.IsSubclassOf(typeof(SpawnerBehavior)) && !type.IsAbstract
                    && type.IsDefined(typeof(SpawnerBehaviorAttribute), false))
                {
                    Register(type);
                }
            }
        }

        _configured = true;
    }

    /// <summary>The assembly's types; when some fail to load, the ones that did, with a warning.</summary>
    private static Type[] GetLoadableTypes(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException e)
        {
            Logger.Warning(
                e,
                "Some types in {Assembly} could not be loaded; spawner behaviours among them are not registered",
                assembly.GetName().Name
            );
            return e.Types;
        }
    }

    /// <summary>Finds a behaviour by name, ignoring case.</summary>
    public static bool TryGet(string name, out SpawnerBehaviorInfo info)
    {
        if (name != null)
        {
            return _behaviors.TryGetValue(name, out info);
        }

        info = null;
        return false;
    }

    /// <summary>
    /// Registers one behaviour type. False, with the reason logged, when the type is not a concrete
    /// <see cref="SpawnerBehavior" /> with the attribute and a public parameterless constructor, or its name is
    /// taken. A script function that cannot be registered is logged and skipped; the behaviour still registers.
    /// </summary>
    internal static bool Register(Type type)
    {
        if (type == null || !type.IsSubclassOf(typeof(SpawnerBehavior)) || type.IsAbstract)
        {
            Logger.Error("Spawner behaviour {Type} is not a concrete SpawnerBehavior", type);
            return false;
        }

        var attribute = type.GetCustomAttribute<SpawnerBehaviorAttribute>(false);
        if (attribute == null || string.IsNullOrWhiteSpace(attribute.Name))
        {
            Logger.Error("Spawner behaviour {Type} has no [SpawnerBehavior] name", type);
            return false;
        }

        var name = attribute.Name;
        if (_behaviors.TryGetValue(name, out var existing))
        {
            Logger.Error(
                "Spawner behaviour {Type} is named '{Name}', which {Existing} already uses",
                type,
                name,
                existing.Type
            );
            return false;
        }

        var constructor = type.GetConstructor(Type.EmptyTypes);
        if (constructor == null)
        {
            Logger.Error("Spawner behaviour {Type} has no public parameterless constructor", type);
            return false;
        }

        var create = Expression.Lambda<Func<SpawnerBehavior>>(Expression.New(constructor)).Compile();
        _behaviors[name] = new SpawnerBehaviorInfo(name, attribute.Summary, type, create, CreateFunctions(type, name));
        return true;
    }

    internal static void UnregisterForTests(string name) => _behaviors.Remove(name);

    private static Dictionary<string, ScriptFunction> CreateFunctions(Type type, string behaviorName)
    {
        var functions = new Dictionary<string, ScriptFunction>(StringComparer.Ordinal);
        var create = _createFunction.MakeGenericMethod(type);

        foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static))
        {
            var attribute = method.GetCustomAttribute<ScriptFunctionAttribute>();
            if (attribute == null)
            {
                continue;
            }

            var fnName = attribute.Name;
            if (string.IsNullOrWhiteSpace(fnName))
            {
                Logger.Error("Script function {Method} on behaviour '{Behavior}' has no name", method.Name, behaviorName);
                continue;
            }

            if (!HasFunctionShape(method))
            {
                Logger.Error(
                    "Script function '{Function}' on behaviour '{Behavior}' must be a public instance method " +
                    "ScriptValue {Method}(ScriptFrame, ExpressionNode[])",
                    fnName,
                    behaviorName,
                    method.Name
                );
                continue;
            }

            if (ScriptFunctions.TryGet(fnName, out _))
            {
                Logger.Error(
                    "Script function '{Function}' on behaviour '{Behavior}' has the name of a built-in function or action",
                    fnName,
                    behaviorName
                );
                continue;
            }

            if (functions.ContainsKey(fnName))
            {
                Logger.Error(
                    "Script function '{Function}' is declared twice on behaviour '{Behavior}'",
                    fnName,
                    behaviorName
                );
                continue;
            }

            if (attribute.MinArgs < 0 || attribute.MaxArgs < attribute.MinArgs)
            {
                Logger.Error(
                    "Script function '{Function}' on behaviour '{Behavior}' takes {Min} to {Max} arguments, which is not a range",
                    fnName,
                    behaviorName,
                    attribute.MinArgs,
                    attribute.MaxArgs
                );
                continue;
            }

            var invoke = (Func<ScriptFrame, ExpressionNode[], ScriptValue>)create.Invoke(
                null,
                [method, fnName, behaviorName]
            );

            functions[fnName] = new ScriptFunction(
                fnName,
                attribute.MinArgs,
                attribute.MaxArgs,
                attribute.Pure,
                ScriptKindMask.All,
                attribute.Result,
                invoke
            );
        }

        return functions;
    }

    private static bool HasFunctionShape(MethodInfo method)
    {
        if (!method.IsPublic || method.IsStatic || method.IsGenericMethodDefinition
            || method.ReturnType != typeof(ScriptValue))
        {
            return false;
        }

        var parameters = method.GetParameters();
        return parameters.Length == 2
               && parameters[0].ParameterType == typeof(ScriptFrame)
               && parameters[1].ParameterType == typeof(ExpressionNode[]);
    }

    /// <summary>
    /// Wraps an open-instance delegate to <paramref name="method" /> as a script function body. A call resolves
    /// the running spawner's attached behaviour, and any failure other than a script error is reported as the
    /// call's failure, at its position.
    /// </summary>
    private static Func<ScriptFrame, ExpressionNode[], ScriptValue> CreateFunction<T>(
        MethodInfo method, string fnName, string behaviorName
    ) where T : SpawnerBehavior
    {
        var call = method.CreateDelegate<Func<T, ScriptFrame, ExpressionNode[], ScriptValue>>();
        var notAttached = $"'{fnName}': behaviour '{behaviorName}' is not attached";

        // A function called every tick must not fill the log: the full exception goes out at most once a minute.
        var logged = false;
        var loggedAt = 0L;

        return (frame, args) =>
        {
            if (frame.Spawner?.Behavior is not T behavior)
            {
                throw new ScriptActionError(notAttached);
            }

            try
            {
                return call(behavior, frame, args);
            }
            catch (Exception e) when (e is not (ScriptActionError or ScriptRuntimeError))
            {
                // The script failure carries only the message; the exception itself goes to the log.
                var now = Core.TickCount;
                if (!logged || now - loggedAt >= ErrorLogIntervalMs)
                {
                    logged = true;
                    loggedAt = now;
                    Logger.Error(
                        e,
                        "Script function '{Function}' of behaviour '{Behavior}' threw on spawner {Serial}",
                        fnName,
                        behaviorName,
                        frame.Spawner.Serial
                    );
                }

                throw new ScriptActionError($"'{fnName}': {e.Message}");
            }
        };
    }
}
