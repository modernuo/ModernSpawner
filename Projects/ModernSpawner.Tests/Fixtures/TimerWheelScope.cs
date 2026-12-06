using System;
using System.Reflection;

namespace Server.Engines.ModernSpawner.Tests.Fixtures;

/// <summary>
/// Gives a test an empty timer wheel of its own and puts the process-wide one back on dispose, so turning the
/// wheel fires only the timers the test started, never ones other tests left scheduled. Modelled on ModernUO's
/// <c>UOContent.Tests</c> helper of the same name, which is internal to that assembly. Unlike that helper it never
/// rewinds <see cref="Core.Now" />: the clock here only moves forward (see
/// <see cref="ModernSpawnerTestServer.AdvanceClock" />).
/// </summary>
internal sealed class TimerWheelScope : IDisposable
{
    private const BindingFlags PrivateStatic = BindingFlags.NonPublic | BindingFlags.Static;

    private static readonly FieldInfo _ringsField = GetTimerField("_rings");
    private static readonly FieldInfo _ringIndexesField = GetTimerField("_ringIndexes");
    private static readonly FieldInfo _lastTickTurnedField = GetTimerField("_lastTickTurned");

    private readonly long _savedTick;
    private readonly Timer[][] _savedRings;
    private readonly int[] _savedRingIndexes;
    private readonly long _savedLastTickTurned;
    private bool _disposed;

    public TimerWheelScope()
    {
        _savedTick = Core._tickCount;
        _savedRings = (Timer[][])Rings.Clone();
        _savedRingIndexes = (int[])RingIndexes.Clone();
        _savedLastTickTurned = (long)_lastTickTurnedField.GetValue(null)!;

        Core._tickCount = 0;
        Timer.Init(0);
    }

    private static Timer[][] Rings => (Timer[][])_ringsField.GetValue(null)!;

    private static int[] RingIndexes => (int[])_ringIndexesField.GetValue(null)!;

    /// <summary>
    /// Moves <see cref="Core.Now" /> forward with <see cref="ModernSpawnerTestServer.AdvanceClock" /> and the tick
    /// with it, then fires every timer of this scope that came due.
    /// </summary>
    public static void Advance(TimeSpan time)
    {
        ModernSpawnerTestServer.AdvanceClock(time);
        Core._tickCount += (long)time.TotalMilliseconds;
        Timer.Slice(Core._tickCount);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        StopAll(Rings);

        var rings = Rings;
        for (var i = 0; i < rings.Length; i++)
        {
            rings[i] = _savedRings[i];
        }

        Array.Copy(_savedRingIndexes, RingIndexes, _savedRingIndexes.Length);
        _lastTickTurnedField.SetValue(null, _savedLastTickTurned);
        Core._tickCount = _savedTick;
    }

    // Stop() unlinks the slot's head and promotes the next timer, so draining heads empties a slot.
    private static void StopAll(Timer[][] rings)
    {
        for (var i = 0; i < rings.Length; i++)
        {
            var ring = rings[i];
            for (var slot = 0; slot < ring.Length; slot++)
            {
                Timer head;
                while ((head = ring[slot]) != null)
                {
                    head.Stop();

                    if (ring[slot] == head)
                    {
                        // A head that was already stopped never unlinks itself.
                        ring[slot] = null;
                    }
                }
            }
        }
    }

    private static FieldInfo GetTimerField(string name) =>
        typeof(Timer).GetField(name, PrivateStatic) ??
        throw new InvalidOperationException($"Timer.{name} not found; the timer wheel was refactored.");
}
