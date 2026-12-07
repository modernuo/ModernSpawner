using System;
using Server.Engines.ModernSpawner.Behaviors;
using Server.Engines.ModernSpawner.Scripting.Language;
using Server.Logging;

namespace Server.Engines.ModernSpawner;

/// <summary>Raised when something this spawner spawned dies. See <see cref="ModernSpawner.SpawnedDeath" />.</summary>
public delegate void SpawnedDeathHandler(ModernSpawner spawner, ModernSpawnerEntry entry, ISpawnable spawned, Mobile killer);

/// <summary>
/// The attached behaviour (Tier 2): one instance per spawner, created from the stored name and settings when staff
/// set it, when an import or a dupe carries it, and when the world finishes loading. Every callback runs after the
/// Tier-1 script of the same hook, goes only to the instance that was attached when the hook began, and is
/// isolated: an exception is logged and the spawner carries on.
/// </summary>
public partial class ModernSpawner
{
    /// <summary>How long a throwing callback stays quiet after it is logged.</summary>
    private const long BehaviorErrorLogIntervalMs = 60_000;

    private static readonly ILogger BehaviorLogger = LogFactory.GetLogger(typeof(SpawnerBehavior));

    // Runtime only: when each callback last logged a failure, created on the first one, and which callbacks
    // have logged at all (one bit per BehaviorCallback), so the tick array holds only real ticks.
    private long[] _behaviorErrorLoggedAt;
    private int _behaviorErrorLoggedMask;

    /// <summary>The attached behaviour instance, or null: none is set, or the stored name is not registered.</summary>
    [CommandProperty(AccessLevel.GameMaster)]
    public SpawnerBehavior Behavior { get; private set; }

    /// <summary>
    /// Raised on each death of something this spawner spawned, after the entry's death script and the behaviour's
    /// <see cref="SpawnerBehavior.OnSpawnedDeath" />. Subscribers are not saved; a behaviour subscribes in
    /// <see cref="SpawnerBehavior.OnAttached" /> and unsubscribes in <see cref="SpawnerBehavior.OnDetached" /> and
    /// <see cref="SpawnerBehavior.OnDeleted" />.
    /// </summary>
    public event SpawnedDeathHandler SpawnedDeath;

    /// <summary>The behaviour name scripts compile with: the stored one, attached or not.</summary>
    internal string ScriptBehaviorName => _behaviorName;

    /// <summary>How many handlers <see cref="SpawnedDeath" /> has; for tests.</summary>
    internal int SpawnedDeathSubscriberCount => SpawnedDeath?.GetInvocationList().Length ?? 0;

    /// <summary>
    /// Attaches the behaviour <paramref name="name" /> with <paramref name="settings" /> for
    /// <paramref name="editor" />, or detaches it when the name is blank. Refuses an editor below
    /// <see cref="ModernSpawnerAccess.AttachBehavior" />, an unknown name and settings the behaviour does not accept,
    /// changing nothing; on success the old instance is detached, the canonical name and the settings are stored,
    /// the new instance is attached and the change is audited.
    /// </summary>
    /// <param name="name">The behaviour's name, any case; null or blank detaches.</param>
    /// <param name="settings">The settings text; ignored when detaching.</param>
    /// <param name="editor">The staff member making the change.</param>
    /// <param name="error">Why the change was refused, or null.</param>
    /// <returns>True when the change was made.</returns>
    public bool TrySetBehavior(string name, string settings, Mobile editor, out string error)
    {
        if (editor == null || editor.AccessLevel < ModernSpawnerAccess.AttachBehavior)
        {
            error = "access denied";
            return false;
        }

        if (Deleted)
        {
            error = "the spawner is deleted";
            return false;
        }

        var oldName = _behaviorName;

        if (string.IsNullOrWhiteSpace(name))
        {
            if (oldName == null && _behaviorSettings == null)
            {
                // Nothing to clear: no field write and no audit line.
                error = null;
                return true;
            }

            DetachBehavior(BehaviorCallback.Detached);
            BehaviorName = null;
            BehaviorSettings = null;
            SpawnerAudit.BehaviorChanged(editor, this, oldName, null);
            error = null;
            return true;
        }

        name = name.Trim();
        if (!SpawnerBehaviors.TryGet(name, out var info))
        {
            error = $"unknown behaviour '{name}'";
            return false;
        }

        settings = string.IsNullOrWhiteSpace(settings) ? null : settings.Trim();
        if (!TryCreateBehavior(info, settings, out var behavior, out error))
        {
            return false;
        }

        DetachBehavior(BehaviorCallback.Detached);
        BehaviorName = info.Name;
        BehaviorSettings = settings;
        AttachBehavior(behavior);
        SpawnerAudit.BehaviorChanged(editor, this, oldName, info.Name);
        return true;
    }

    /// <summary>
    /// Stores an imported (or duped) behaviour as it is and attaches it if it can be: an unknown name or
    /// settings the behaviour refuses are kept and logged, and the spawner runs without an instance. Settings over
    /// <see cref="Behaviors.BehaviorSettings.MaxLength" /> are cut to it, with a warning.
    /// </summary>
    /// <param name="name">The stored name; null or blank clears the behaviour.</param>
    /// <param name="settings">The stored settings text, or null.</param>
    internal void SetBehaviorFromImport(string name, string settings)
    {
        StoreBehaviorFromImport(name, settings);
        AttachStoredBehavior();
    }

    /// <summary>
    /// The store half of <see cref="SetBehaviorFromImport" />: detaches the current instance and records the name
    /// (in its registered spelling when it resolves) and settings, without attaching. An import calls this before
    /// it imports scripts, so they compile against the behaviour's functions, then attaches with
    /// <see cref="AttachImportedBehavior" />.
    /// </summary>
    internal void StoreBehaviorFromImport(string name, string settings)
    {
        name = string.IsNullOrWhiteSpace(name) ? null : name.Trim();
        settings = string.IsNullOrWhiteSpace(settings) ? null : settings;

        if (name != null && SpawnerBehaviors.TryGet(name, out var info))
        {
            name = info.Name;
        }

        if (settings != null && settings.Length > Behaviors.BehaviorSettings.MaxLength)
        {
            BehaviorLogger.Warning(
                "Behaviour settings on spawner {Serial} are longer than {Max} characters and were cut",
                Serial,
                Behaviors.BehaviorSettings.MaxLength
            );
            settings = settings[..Behaviors.BehaviorSettings.MaxLength];
        }

        DetachBehavior(BehaviorCallback.Detached);
        BehaviorName = name;
        BehaviorSettings = name == null ? null : settings;
    }

    /// <summary>Attaches what <see cref="StoreBehaviorFromImport" /> stored, if it can be.</summary>
    internal void AttachImportedBehavior() => AttachStoredBehavior();

    /// <summary>
    /// Attaches an instance of the stored behaviour when there is a name and nothing is attached yet. An unknown
    /// name or refused settings are logged and leave the spawner without an instance.
    /// </summary>
    private void AttachStoredBehavior()
    {
        if (_behaviorName == null || Behavior != null || Deleted)
        {
            return;
        }

        if (!SpawnerBehaviors.TryGet(_behaviorName, out var info))
        {
            BehaviorLogger.Warning(
                "Spawner {Serial} names behaviour '{Behavior}', which is not registered; it runs without it",
                Serial,
                _behaviorName
            );
            return;
        }

        if (!TryCreateBehavior(info, _behaviorSettings, out var behavior, out var error))
        {
            BehaviorLogger.Warning(
                "Spawner {Serial} could not attach behaviour '{Behavior}': {Error}",
                Serial,
                _behaviorName,
                error
            );
            return;
        }

        AttachBehavior(behavior);
    }

    /// <summary>Creates and configures a fresh instance; false with the reason when the settings are refused.</summary>
    private bool TryCreateBehavior(SpawnerBehaviorInfo info, string settingsText, out SpawnerBehavior behavior, out string error)
    {
        behavior = null;

        if (!Behaviors.BehaviorSettings.TryParse(settingsText, out var settings, out error))
        {
            return false;
        }

        var created = info.Create();
        created.Spawner = this;

        try
        {
            if (!created.TryConfigure(settings, out error))
            {
                error ??= "settings refused";
                return false;
            }
        }
        catch (Exception e)
        {
            BehaviorLogger.Error(e, "Behaviour '{Behavior}' threw configuring spawner {Serial}", info.Name, Serial);
            error = e.Message;
            return false;
        }

        behavior = created;
        error = null;
        return true;
    }

    private void AttachBehavior(SpawnerBehavior behavior)
    {
        Behavior = behavior;
        _behaviorErrorLoggedAt = null;
        _behaviorErrorLoggedMask = 0;
        CallBehavior(behavior, BehaviorCallback.Attached, null, null, null);
    }

    /// <summary>
    /// Detaches the current instance, if any, and tells it with <paramref name="callback" />: <c>Detached</c>, or
    /// <c>Deleted</c> when the spawner is being deleted. The spawner forgets the instance first, so nothing
    /// reaches it after this call, even when it is the instance's own callback that detaches it.
    /// </summary>
    private void DetachBehavior(BehaviorCallback callback)
    {
        var behavior = Behavior;
        if (behavior == null)
        {
            return;
        }

        Behavior = null;
        CallBehavior(behavior, callback, null, null, null);
    }

    /// <summary>
    /// Runs a hook's callback on <paramref name="captured" />, the instance that was attached when the hook began,
    /// unless a script or callback in between detached or replaced it.
    /// </summary>
    private void InvokeBehavior(
        SpawnerBehavior captured, BehaviorCallback callback, ModernSpawnerEntry entry = null, ISpawnable spawned = null,
        Mobile mobile = null
    )
    {
        if (captured != null && ReferenceEquals(captured, Behavior))
        {
            CallBehavior(captured, callback, entry, spawned, mobile);
        }
    }

    private void CallBehavior(
        SpawnerBehavior behavior, BehaviorCallback callback, ModernSpawnerEntry entry, ISpawnable spawned, Mobile mobile
    )
    {
        try
        {
            switch (callback)
            {
                case BehaviorCallback.Attached:
                    {
                        behavior.OnAttached();
                        break;
                    }
                case BehaviorCallback.Detached:
                    {
                        behavior.OnDetached();
                        break;
                    }
                case BehaviorCallback.Started:
                    {
                        behavior.OnStarted();
                        break;
                    }
                case BehaviorCallback.Stopped:
                    {
                        behavior.OnStopped();
                        break;
                    }
                case BehaviorCallback.Deleted:
                    {
                        behavior.OnDeleted();
                        break;
                    }
                case BehaviorCallback.Spawned:
                    {
                        behavior.OnSpawned(entry, spawned);
                        break;
                    }
                case BehaviorCallback.SpawnedDeath:
                    {
                        behavior.OnSpawnedDeath(entry, spawned, mobile);
                        break;
                    }
                case BehaviorCallback.Triggered:
                    {
                        behavior.OnTriggered(mobile);
                        break;
                    }
            }
        }
        catch (Exception e)
        {
            ReportBehaviorError(behavior, callback, e);
        }
    }

    /// <summary>Raises <see cref="SpawnedDeath" />; a subscriber that throws is logged and the rest still run.</summary>
    private void RaiseSpawnedDeath(ModernSpawnerEntry entry, ISpawnable spawned, Mobile killer)
    {
        var handlers = SpawnedDeath;
        if (handlers == null)
        {
            return;
        }

        foreach (var handler in Delegate.EnumerateInvocationList(handlers))
        {
            try
            {
                handler(this, entry, spawned, killer);
            }
            catch (Exception e)
            {
                BehaviorLogger.Error(e, "A SpawnedDeath subscriber threw on spawner {Serial}", Serial);
            }
        }
    }

    /// <summary>Logs a throwing callback, at most once a minute for each callback of this spawner.</summary>
    private void ReportBehaviorError(SpawnerBehavior behavior, BehaviorCallback callback, Exception e)
    {
        var now = Core.TickCount;
        var loggedAt = _behaviorErrorLoggedAt ??= new long[(int)BehaviorCallback.Count];
        var index = (int)callback;
        var bit = 1 << index;

        if ((_behaviorErrorLoggedMask & bit) != 0 && now - loggedAt[index] < BehaviorErrorLogIntervalMs)
        {
            return;
        }

        loggedAt[index] = now;
        _behaviorErrorLoggedMask |= bit;
        BehaviorLogger.Error(
            e,
            "Behaviour {Type} threw in {Callback} on spawner {Serial}",
            behavior.GetType().Name,
            callback,
            Serial
        );
    }

    private enum BehaviorCallback
    {
        Attached,
        Detached,
        Started,
        Stopped,
        Deleted,
        Spawned,
        SpawnedDeath,
        Triggered,
        Count
    }
}
