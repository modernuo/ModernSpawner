using System;
using System.Diagnostics;
using Server.Engines.ModernSpawner.Scripting.Language;
using Server.Engines.ModernSpawner.Tests.Fixtures;
using Server.Items;
using Server.Mobiles;
using Xunit;
using Xunit.Abstractions;

namespace Server.Engines.ModernSpawner.Tests.Perf;

/// <summary>
/// Performance gates for the script language. The <c>when:</c> allocation gate always runs; the entry-spawn
/// benchmark is opt-in (<c>MODERNSPAWNER_PERF=1</c>) and never fails on timing.
/// </summary>
[Collection("Sequential ModernSpawner Tests")]
public sealed class ScriptPerfTests : IDisposable
{
    private const string PerfEnvironmentVariable = "MODERNSPAWNER_PERF";
    private const string SpawnScript = "local h = random(1, 100); target.Hue = h; target.Name = \"x\"";
    private const int Iterations = 10_000;
    private const int BenchmarkIterations = 200_000;
    private const int MeasuredRounds = 3;

    private static readonly double NanosecondsPerTick = 1_000_000_000.0 / Stopwatch.Frequency;

    private readonly ITestOutputHelper _output;
    private readonly ModernSpawner _spawner;

    public ScriptPerfTests(ITestOutputHelper output)
    {
        _output = output;
        ModernSpawnerTestServer.Initialize();
        ScriptCompiler.ClearCache();
        _spawner = new ModernSpawner();
    }

    public void Dispose()
    {
        ScriptCompiler.ClearCache();
        _spawner.Delete();
    }

    [Fact]
    [Trait("Category", "Perf")]
    public void WhenCondition_DoesNotAllocate()
    {
        var script = ScriptCompiler.Compile("trigMob.Karma > 0 and trigMob.Fame >= 100", ScriptKind.TriggerWhen);
        Assert.True(script.IsValid);

        var mobile = new PlayerMobile { Karma = 25, Fame = 500 };
        try
        {
            // One warm-up evaluation: JIT, frame pool and the property cache's first resolve.
            Assert.True(ScriptRunner.EvaluateCondition(script, _spawner, null, mobile));

            var allocated = MinAllocatedPerRound(
                () =>
                {
                    var hits = 0;
                    for (var i = 0; i < Iterations; i++)
                    {
                        if (ScriptRunner.EvaluateCondition(script, _spawner, null, mobile))
                        {
                            hits++;
                        }
                    }

                    return hits;
                }
            );

            Assert.Equal(0L, allocated);
        }
        finally
        {
            mobile.Delete();
        }
    }

    [Fact]
    [Trait("Category", "Perf")]
    public void EntrySpawnScript_DoesNotAllocate()
    {
        var script = ScriptCompiler.Compile(SpawnScript, ScriptKind.EntrySpawn);
        Assert.True(script.IsValid);

        var target = new Item(0xEED);
        try
        {
            Assert.Equal(ScriptResult.Completed, ScriptRunner.Run(script, _spawner, null, target, null));

            var allocated = MinAllocatedPerRound(
                () =>
                {
                    var completed = 0;
                    for (var i = 0; i < Iterations; i++)
                    {
                        if (ScriptRunner.Run(script, _spawner, null, target, null) == ScriptResult.Completed)
                        {
                            completed++;
                        }
                    }

                    return completed;
                }
            );

            Assert.Equal(0L, allocated);
        }
        finally
        {
            target.Delete();
        }
    }

    [Fact]
    [Trait("Category", "Perf")]
    public void EntrySpawnScript_Benchmark()
    {
        if (Environment.GetEnvironmentVariable(PerfEnvironmentVariable) != "1")
        {
            _output.WriteLine($"Skipped: the entry-spawn script benchmark only runs with {PerfEnvironmentVariable}=1 set.");
            return;
        }

        var script = ScriptCompiler.Compile(SpawnScript, ScriptKind.EntrySpawn);
        Assert.True(script.IsValid);

        var target = new Item(0xEED);
        try
        {
            for (var i = 0; i < 10_000; i++)
            {
                Assert.Equal(ScriptResult.Completed, ScriptRunner.Run(script, _spawner, null, target, null));
            }

            var before = GC.GetAllocatedBytesForCurrentThread();
            var start = Stopwatch.GetTimestamp();
            for (var i = 0; i < BenchmarkIterations; i++)
            {
                ScriptRunner.Run(script, _spawner, null, target, null);
            }

            var elapsed = Stopwatch.GetTimestamp() - start;
            var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

            _output.WriteLine(
                $"entry-spawn script: {elapsed * NanosecondsPerTick / BenchmarkIterations:F1} ns/op, " +
                $"{(double)allocated / BenchmarkIterations:F1} bytes/op over {BenchmarkIterations} runs"
            );
        }
        finally
        {
            target.Delete();
        }
    }

    /// <summary>
    /// The fewest bytes this thread allocated across up to <see cref="MeasuredRounds" /> rounds of
    /// <paramref name="round" />, which returns how many of its <see cref="Iterations" /> runs succeeded. Tier-up
    /// and OSR fire on a timer, so on a slow runner their one-off work can land inside any single measured loop;
    /// a real per-run allocation shows up in every round.
    /// </summary>
    private static long MinAllocatedPerRound(Func<int> round)
    {
        var min = long.MaxValue;
        for (var r = 0; r < MeasuredRounds && min != 0; r++)
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            var succeeded = round();
            var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

            Assert.Equal(Iterations, succeeded);
            min = Math.Min(min, allocated);
        }

        return min;
    }
}
