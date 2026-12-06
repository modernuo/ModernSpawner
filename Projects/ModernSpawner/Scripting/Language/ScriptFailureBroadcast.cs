using System;
using System.Collections.Generic;
using Server.Commands;

namespace Server.Engines.ModernSpawner.Scripting.Language;

/// <summary>
/// Tells online staff (at or above <see cref="ModernSpawnerAccess.Open" />) that a spawner's script failed (ruling P3).
/// One line per spawner per <see cref="PerSpawnerIntervalMs" />, at most <see cref="MaxPerMinute" /> lines per minute
/// shard-wide; when the minute rolls over a single "N more script failures suppressed" line reports the rest.
/// Only failure paths call it, so the allocations here never touch a successful run.
/// </summary>
internal static class ScriptFailureBroadcast
{
    public const long PerSpawnerIntervalMs = 60_000;
    public const int MaxPerMinute = 20;

    /// <summary>The longest line sent; the spawner name and the message are shortened to fit.</summary>
    public const int MaxLineLength = 200;

    /// <summary>The most characters of the spawner name a line carries.</summary>
    public const int MaxNameLength = 40;

    // The message keeps at least this much even after a long prefix.
    private const int MinMessageLength = 24;
    private const int PruneThreshold = 256;
    private const int Hue = 0x22;

    private static readonly Dictionary<Serial, long> _lastSent = new();
    private static long _windowStart;
    private static bool _windowOpen;
    private static int _sentInWindow;
    private static int _suppressed;

    /// <summary>Time source in milliseconds; tests replace it because <see cref="Core.TickCount" /> does not follow the fixture clock.</summary>
    internal static Func<long> Clock = static () => Core.TickCount;

    /// <summary>Receives each line instead of sending it when set.</summary>
    internal static Action<string> TestSink;

    /// <param name="line">The failing line; zero or less means the failure has no source position.</param>
    public static void Report(ModernSpawner spawner, ScriptKind kind, int line, int column, string message)
    {
        if (spawner == null || !ModernSpawnerAccess.BroadcastFailures)
        {
            return;
        }

        var now = Clock();

        if (_lastSent.TryGetValue(spawner.Serial, out var last) && now - last < PerSpawnerIntervalMs)
        {
            return;
        }

        if (!_windowOpen || now - _windowStart >= PerSpawnerIntervalMs)
        {
            if (_suppressed > 0)
            {
                Send($"[ModernSpawner] {_suppressed} more script failures suppressed");
            }

            _windowOpen = true;
            _windowStart = now;
            _sentInWindow = 0;
            _suppressed = 0;
        }

        if (_sentInWindow >= MaxPerMinute)
        {
            _suppressed++;
            return;
        }

        if (_lastSent.Count >= PruneThreshold)
        {
            Prune(now);
        }

        _lastSent[spawner.Serial] = now;
        _sentInWindow++;

        var position = line > 0 ? $" at {line}:{column}" : "";
        var prefix =
            $"[ModernSpawner] {Clip(spawner.Name, MaxNameLength)} ({spawner.Serial}) at {spawner.Location} {spawner.Map}: {kind} failed{position}: ";
        Send($"{prefix}{Clip(message, Math.Max(MaxLineLength - prefix.Length, MinMessageLength))}");
    }

    /// <summary>
    /// <paramref name="text" /> on one line (CR and LF become spaces) and at most <paramref name="max" /> characters,
    /// the last one an ellipsis when it was cut. Null is empty.
    /// </summary>
    internal static string Clip(string text, int max)
    {
        if (string.IsNullOrEmpty(text))
        {
            return "";
        }

        var cut = text.Length > max;
        return string.Create(
            cut ? max : text.Length,
            (text, cut),
            static (span, state) =>
            {
                state.text.AsSpan(0, span.Length).CopyTo(span);
                span.Replace('\r', ' ');
                span.Replace('\n', ' ');
                if (state.cut)
                {
                    span[^1] = '\u2026';
                }
            }
        );
    }

    private static void Send(string text)
    {
        if (TestSink != null)
        {
            TestSink(text);
            return;
        }

        CommandHandlers.BroadcastMessage(ModernSpawnerAccess.Open, Hue, text);
    }

    private static void Prune(long now)
    {
        foreach (var (key, last) in _lastSent)
        {
            if (now - last >= PerSpawnerIntervalMs)
            {
                _lastSent.Remove(key);
            }
        }
    }

    internal static void ResetForTests()
    {
        Clock = static () => Core.TickCount;
        TestSink = null;
        _lastSent.Clear();
        _windowOpen = false;
        _windowStart = 0;
        _sentInWindow = 0;
        _suppressed = 0;
    }
}
