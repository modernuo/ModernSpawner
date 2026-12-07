using System;
using Server.Engines.ModernSpawner.Scripting.Expressions;
using Server.Engines.ModernSpawner.Scripting.Language;
using Server.Logging;

namespace Server.Engines.ModernSpawner.Behaviors;

/// <summary>Where a <see cref="KillWaveGauntlet" /> is in its run.</summary>
public enum GauntletStage
{
    Idle,
    Wave,
    Boss,
    Cooldown
}

/// <summary>
/// A sample behaviour and the template for writing one: a kill-wave gauntlet. Waves are the controller's own
/// subgroups 1..N, each spawned whole and cleared by killing it; then a chain of boss spawners, each spawned once
/// and cleared by killing what it spawned; then a cooldown before it can run again.
/// <para>
/// <b>Recipe.</b> Put the wave creatures on the controller in subgroups 1..N, keep the controller running with the
/// before-spawn script <c>cancel()</c> (so its own timer and trigger cycles spawn nothing) and give it a trigger,
/// usually proximity. Each boss is an ordinary spawner kept stopped. Attach with, for example,
/// <c>waves 3 waveDelay 10 bosses 0x4000A1B2,0x4000A1B3 cooldown 600</c>.
/// </para>
/// <para>
/// <b>Settings.</b> <c>waves n</c> (required, 1-20): how many subgroups are waves. <c>waveDelay seconds</c>
/// (default 5): the pause after a wave is cleared, before the next wave or the first boss. <c>bosses serial,…</c>
/// (optional, at most 10): the boss spawners, run in order. <c>cooldown seconds</c> (default 300): the wait after
/// the last stage before a new run may start.
/// </para>
/// <para>
/// <b>Callbacks.</b> <see cref="TryConfigure" /> checks the settings and refuses what it cannot use, which is the
/// staff member's only feedback. <see cref="OnAttached" /> finds the boss spawners and subscribes to their
/// <see cref="ModernSpawner.SpawnedDeath" />; it runs when the world has finished loading too, so the bosses exist
/// by then whatever order they were read in. Progress is not saved: attaching starts Idle and removes any wave
/// creature left alive, so a restart never leaves a half-run gauntlet. <see cref="OnTriggered" /> starts a run,
/// once per trigger-fired cycle even though the <c>cancel()</c> script vetoed the cycle itself.
/// <see cref="OnSpawnedDeath" /> ends a wave on its last kill. <see cref="OnDetached" /> and
/// <see cref="OnDeleted" /> cancel the timer and unsubscribe, because subscriptions and timers are the behaviour's
/// own and nothing else clears them.
/// </para>
/// <para>
/// Not everything ends with a death: staff may delete a wave creature, a boss or a whole boss spawner. While a
/// wave or a boss is live, a check every <see cref="StallCheckInterval" /> moves the run on once nothing of the
/// stage is left, so the chain never hangs. A boss spawner that is gone, or that spawns nothing, is skipped.
/// </para>
/// <para>
/// Detaching mid-run cancels the run but leaves the wave creatures alive; the next attach clears them. Stopping
/// the controller does not stop a run: waves are filled by hand with <see cref="ModernSpawner.FillSubgroup" />,
/// which does not depend on the spawner's timer.
/// </para>
/// <para>
/// Scripts compiled for this behaviour can call <c>startGauntlet()</c> (starts a run from Idle; true if it
/// started), <c>gauntletWave()</c> (the current wave, 1..N, or 0 outside the waves) and <c>gauntletStage()</c>
/// (<c>"idle"</c>, <c>"wave"</c>, <c>"boss"</c> or <c>"cooldown"</c>).
/// </para>
/// </summary>
[SpawnerBehavior(Name, "Waves from subgroups 1..N, then a chain of boss spawners, then a cooldown")]
public sealed class KillWaveGauntlet : SpawnerBehavior
{
    public const string Name = "KillWaveGauntlet";
    public const int MaxWaves = 20;
    public const int MaxBosses = 10;

    /// <summary>How often a live wave or boss is checked for having gone without a death.</summary>
    public static readonly TimeSpan StallCheckInterval = TimeSpan.FromSeconds(10);

    private static readonly ILogger Logger = LogFactory.GetLogger(typeof(KillWaveGauntlet));

    private int _waves;
    private TimeSpan _waveDelay;
    private TimeSpan _cooldown;
    private Serial[] _bossSerials;

    // Resolved on attach; a boss deleted later stays here, marked Deleted, and is skipped when reached.
    private ModernSpawner[] _bosses = [];

    private int _bossIndex;

    // The current wave is cleared and the wave-delay timer is running.
    private bool _waveCleared;

    // A wave is being filled: a death during the fill (a spawn script, say) cannot clear a wave still being placed.
    private bool _filling;

    // One timer at a time: the stall check while a stage is live, otherwise the delay to the next stage.
    private TimerExecutionToken _timer;

    public GauntletStage Stage { get; private set; }

    /// <summary>The current wave, 1..N, while <see cref="Stage" /> is <see cref="GauntletStage.Wave" />.</summary>
    public int Wave { get; private set; }

    public int Waves => _waves;

    /// <summary>How many boss spawners were found on attach.</summary>
    internal int BossCount => _bosses.Length;

    public override bool TryConfigure(BehaviorSettings settings, out string error)
    {
        if (!settings.TryGetInt("waves", out var waves) || waves < 1)
        {
            error = "waves must be 1 or more";
            return false;
        }

        if (waves > MaxWaves)
        {
            error = $"waves must be {MaxWaves} or fewer";
            return false;
        }

        if (!TryGetSeconds(settings, "waveDelay", TimeSpan.FromSeconds(5), out var waveDelay, out error)
            || !TryGetSeconds(settings, "cooldown", TimeSpan.FromSeconds(300), out var cooldown, out error))
        {
            return false;
        }

        Serial[] bosses = [];
        if (settings.TryGetString("bosses", out _) && !TryGetBosses(settings, Spawner, out bosses, out error))
        {
            return false;
        }

        _waves = waves;
        _waveDelay = waveDelay;
        _cooldown = cooldown;
        _bossSerials = bosses;
        error = null;
        return true;
    }

    public override void OnAttached()
    {
        var serials = _bossSerials ?? [];

        // Held as it grows, so Teardown removes exactly what was subscribed even if the loop throws midway.
        var bosses = _bosses = new ModernSpawner[serials.Length];
        var count = 0;

        for (var i = 0; i < serials.Length; i++)
        {
            // A boss deleted since the settings were checked, or before a restart, is dropped, not fatal. The
            // controller itself is refused by TryConfigure; it is dropped here too in case it was not set then.
            if (World.FindItem(serials[i]) is ModernSpawner { Deleted: false } boss && boss != Spawner)
            {
                bosses[count++] = boss;
                boss.SpawnedDeath += OnBossDeath;

                // Serials are shard-local, so after a cross-shard import one may now name a different spawner.
                Logger.Information(
                    "Gauntlet on spawner {Serial} resolved boss {Boss} at {Location}; check it is the intended spawner",
                    Spawner.Serial,
                    serials[i],
                    boss.Location
                );
            }
            else
            {
                Logger.Warning(
                    "Gauntlet on spawner {Serial} dropped boss {Boss}: it is missing, not a spawner or the controller",
                    Spawner.Serial,
                    serials[i]
                );
            }
        }

        if (count != bosses.Length)
        {
            _bosses = bosses[..count];
        }

        // Progress is not saved, so whatever a previous run left alive is cleared rather than half-resumed.
        var entries = Spawner.ModernEntries;
        for (var i = 0; i < entries.Count; i++)
        {
            if (entries[i].Subgroup >= 1 && entries[i].Subgroup <= _waves)
            {
                Spawner.RemoveSpawn(entries[i]);
            }
        }

        SetIdle();
    }

    public override void OnDetached() => Teardown();

    public override void OnDeleted() => Teardown();

    public override void OnTriggered(Mobile trigMob) => Start();

    public override void OnSpawnedDeath(ModernSpawnerEntry entry, ISpawnable spawned, Mobile killer)
    {
        if (Stage == GauntletStage.Wave && !_waveCleared && !_filling && entry.Subgroup == Wave
            && !AnyWaveAlive(spawned))
        {
            ClearWave();
        }
    }

    /// <summary>Starts a run from Idle; false when one is running or cooling down.</summary>
    public bool Start()
    {
        if (Stage != GauntletStage.Idle || Spawner is not { Deleted: false } spawner || spawner.Behavior != this)
        {
            return false;
        }

        StartWave(1);
        return true;
    }

    [ScriptFunction("startGauntlet", Result = ScriptValueKind.Boolean)]
    public ScriptValue StartGauntlet(ScriptFrame frame, ExpressionNode[] args) => ScriptValue.From(Start());

    [ScriptFunction("gauntletWave", Pure = true, Result = ScriptValueKind.Number)]
    public ScriptValue GauntletWave(ScriptFrame frame, ExpressionNode[] args) =>
        ScriptValue.From(Stage == GauntletStage.Wave ? Wave : 0);

    [ScriptFunction("gauntletStage", Pure = true, Result = ScriptValueKind.String)]
    public ScriptValue GauntletStageName(ScriptFrame frame, ExpressionNode[] args) =>
        ScriptValue.From(
            Stage switch
            {
                GauntletStage.Wave     => "wave",
                GauntletStage.Boss     => "boss",
                GauntletStage.Cooldown => "cooldown",
                _                      => "idle"
            }
        );

    private void StartWave(int wave)
    {
        _timer.Cancel();
        Stage = GauntletStage.Wave;
        Wave = wave;
        _waveCleared = false;

        _filling = true;
        try
        {
            Spawner.FillSubgroup(wave);
        }
        finally
        {
            _filling = false;
        }

        // Judged once the fill is done: a wave that placed nothing (every entry disabled or failing), or whose
        // creatures all died while it was placed, is cleared at once rather than waited on. A detach or a new
        // stage during the fill has already taken over.
        if (Stage == GauntletStage.Wave && Wave == wave && !_waveCleared)
        {
            if (AnyWaveAlive(null))
            {
                StartStallCheck();
            }
            else
            {
                ClearWave();
            }
        }
    }

    private void ClearWave()
    {
        _waveCleared = true;
        _timer.Cancel();
        Timer.StartTimer(_waveDelay, AfterWaveDelay, out _timer);
    }

    private void AfterWaveDelay()
    {
        if (Wave < _waves)
        {
            StartWave(Wave + 1);
        }
        else
        {
            StartBoss(0);
        }
    }

    /// <summary>Spawns the first boss from <paramref name="index" /> on that is there and spawns something.</summary>
    private void StartBoss(int index)
    {
        _timer.Cancel();

        for (var i = index; i < _bosses.Length; i++)
        {
            var boss = _bosses[i];
            if (boss.Deleted)
            {
                continue;
            }

            Stage = GauntletStage.Boss;
            Wave = 0;
            _bossIndex = i;
            boss.Spawn();

            // A spawn script or a death during the spawn may have moved the run on, or a detach ended it.
            if (Stage != GauntletStage.Boss || _bossIndex != i)
            {
                return;
            }

            if (AnyBossAlive(boss, null))
            {
                StartStallCheck();
                return;
            }
        }

        Stage = GauntletStage.Cooldown;
        Wave = 0;
        Timer.StartTimer(_cooldown, SetIdle, out _timer);
    }

    private void OnBossDeath(ModernSpawner boss, ModernSpawnerEntry entry, ISpawnable spawned, Mobile killer)
    {
        if (Stage == GauntletStage.Boss && ReferenceEquals(boss, _bosses[_bossIndex]) && !AnyBossAlive(boss, spawned))
        {
            StartBoss(_bossIndex + 1);
        }
    }

    private void StartStallCheck()
    {
        _timer.Cancel();
        Timer.StartTimer(StallCheckInterval, StallCheckInterval, CheckStall, out _timer);
    }

    private void CheckStall()
    {
        if (Stage == GauntletStage.Wave)
        {
            if (!_waveCleared && !AnyWaveAlive(null))
            {
                ClearWave();
            }

            return;
        }

        if (Stage == GauntletStage.Boss)
        {
            var boss = _bosses[_bossIndex];
            if (boss.Deleted || !AnyBossAlive(boss, null))
            {
                StartBoss(_bossIndex + 1);
            }
        }
    }

    private void SetIdle()
    {
        _timer.Cancel();
        Stage = GauntletStage.Idle;
        Wave = 0;
        _waveCleared = false;
    }

    private void Teardown()
    {
        SetIdle();

        for (var i = 0; i < _bosses.Length; i++)
        {
            if (_bosses[i] != null)
            {
                _bosses[i].SpawnedDeath -= OnBossDeath;
            }
        }

        _bosses = [];
    }

    /// <summary>Whether anything of the current wave is alive, not counting <paramref name="dying" />.</summary>
    private bool AnyWaveAlive(ISpawnable dying)
    {
        var entries = Spawner.ModernEntries;
        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            if (entry.Subgroup != Wave)
            {
                continue;
            }

            var spawned = entry.Spawned;
            for (var j = 0; j < spawned.Count; j++)
            {
                if (IsAlive(spawned[j], dying))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool AnyBossAlive(ModernSpawner boss, ISpawnable dying)
    {
        foreach (var spawned in boss.Spawned.Keys)
        {
            if (IsAlive(spawned, dying))
            {
                return true;
            }
        }

        return false;
    }

    // A death is reported before the creature is deleted, so the one dying still looks alive and is left out.
    private static bool IsAlive(ISpawnable spawned, ISpawnable dying) =>
        spawned is { Deleted: false } && !ReferenceEquals(spawned, dying) && spawned is not Mobile { Alive: false };

    private static bool TryGetSeconds(
        BehaviorSettings settings, string name, TimeSpan fallback, out TimeSpan value, out string error
    )
    {
        error = null;
        if (!settings.TryGetString(name, out _))
        {
            value = fallback;
            return true;
        }

        if (settings.TryGetSeconds(name, out value))
        {
            return true;
        }

        error = $"{name} must be a number of seconds";
        return false;
    }

    private static bool TryGetBosses(
        BehaviorSettings settings, ModernSpawner controller, out Serial[] bosses, out string error
    )
    {
        if (!settings.TryGetSerials("bosses", out bosses))
        {
            error = "bosses must be serials separated by commas";
            return false;
        }

        if (bosses.Length > MaxBosses)
        {
            error = $"at most {MaxBosses} bosses";
            return false;
        }

        for (var i = 0; i < bosses.Length; i++)
        {
            var serial = bosses[i];

            // A serial that names nothing passes, so a boss deleted before a restart does not stop the gauntlet
            // from attaching; OnAttached drops it.
            if (!serial.IsItem || World.FindItem(serial) is { } item && item is not ModernSpawner)
            {
                error = $"bosses: {serial} is not a spawner";
                return false;
            }

            if (controller != null && serial == controller.Serial)
            {
                error = $"bosses: {serial} is the gauntlet's own spawner";
                return false;
            }

            for (var j = 0; j < i; j++)
            {
                if (bosses[j] == serial)
                {
                    error = $"bosses lists {serial} more than once";
                    return false;
                }
            }
        }

        error = null;
        return true;
    }
}
