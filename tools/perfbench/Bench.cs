// Headless perf benchmark for the OpenFootball match sim + team AI (pure C#, no Unity).
// Runs AI-vs-AI full matches through SinglePlayerMatchSession.StepOnce and reports per-tick cost,
// GC allocation and a final state hash (must stay identical across optimizations: no gameplay change).
using System;
using System.Diagnostics;
using OpenFifa.Core;

public static class Bench
{
    public static int Main(string[] args)
    {
        int matches = args.Length > 0 ? int.Parse(args[0]) : 3;
        ulong seed0 = args.Length > 1 ? ulong.Parse(args[1]) : 1UL;
        // Warm-up (JIT + static caches across rare set-piece/shot/goal/penalty AI paths) so cold one-time cctors/JIT never skew seed=1..3.
        for (ulong ws = 1000; ws < 1006; ws++) Run(seed0 + ws, int.MaxValue, out _, out _, out _, out _, out _, out _, out _, out _);
        {
            var spWarm = new SinglePlayerMatchSession(new SinglePlayerMatchOptions { Seed = 99901, HumanTeam = SimTeam.Home });
            MatchScenarioBuilder.SetupPenaltyRestart(spWarm.Sim, SimTeam.Home);
            for (int w = 0; w < 120; w++) spWarm.StepOnce(null);
            MatchScenarioBuilder.SetupPenaltyRestart(spWarm.Sim, SimTeam.Away);
            for (int w = 0; w < 120; w++) spWarm.StepOnce(null);
            MatchScenarioBuilder.SetupAttackingDirectFreeKick(spWarm.Sim, SimTeam.Home);
            for (int w = 0; w < 120; w++) spWarm.StepOnce(null);
            MatchScenarioBuilder.SetupCornerRestart(spWarm.Sim, SimTeam.Home);
            for (int w = 0; w < 120; w++) spWarm.StepOnce(null);
        }
        double totalMs = 0; long totalAlloc = 0; long totalTicks = 0; double worst = 0; int steadyGen0 = 0;
        long worstTickIdx = 0; SimMatchPhase worstPhase = SimMatchPhase.InPlay; ulong worstSeed = seed0;
        var all = new System.Collections.Generic.List<double>();
        for (int m = 0; m < matches; m++)
        {
            ulong curSeed = seed0 + (ulong)m;
            var samples = Run(curSeed, int.MaxValue, out long ticks, out long alloc, out int gen0Delta, out ulong hash, out string score, out double mWorst, out long mWorstTick, out SimMatchPhase mWorstPhase);
            double ms = 0; foreach (var s in samples) ms += s;
            if (mWorst > worst) { worst = mWorst; worstTickIdx = mWorstTick; worstPhase = mWorstPhase; worstSeed = curSeed; }
            all.AddRange(samples);
            totalMs += ms; totalAlloc += alloc; totalTicks += ticks; steadyGen0 += gen0Delta;
            Console.WriteLine($"match seed={curSeed} ticks={ticks} score={score} hash={hash:X16} ms={ms:F1} us/tick={ms * 1000 / ticks:F2} alloc/tick={alloc / (double)ticks:F4}B gen0={gen0Delta} max_us={mWorst * 1000:F1}@{mWorstTick}({mWorstPhase})");
        }
        // Re-verify the exact worst tick's seed immediately to distinguish deterministic sim cost vs Linux CFS host preemption.
        var verifySamples = Run(worstSeed, int.MaxValue, out _, out _, out _, out _, out _, out double verifyWorst, out long verifyWorstTick, out SimMatchPhase verifyWorstPhase);
        double rerunAtWorstTickUs = (worstTickIdx >= 0 && worstTickIdx < verifySamples.Count) ? verifySamples[(int)worstTickIdx] * 1000.0 : -1.0;
        Console.WriteLine($"WORST_TICK_VERIFY seed={worstSeed} orig_tick={worstTickIdx} orig_us={worst * 1000:F1} rerun_same_tick_us={rerunAtWorstTickUs:F1} rerun_max_us={verifyWorst * 1000:F1}@{verifyWorstTick}({verifyWorstPhase})");
        all.Sort();
        double P(double q) => all[Math.Min(all.Count - 1, (int)(q * all.Count))] * 1000;
        Console.WriteLine($"SUMMARY ticks={totalTicks} mean_us={totalMs * 1000 / totalTicks:F2} p50_us={P(0.5):F2} p99_us={P(0.99):F2} p999_us={P(0.999):F2} max_us={worst * 1000:F1} max_tick={worstTickIdx} max_phase={worstPhase} rerun_same_tick_us={rerunAtWorstTickUs:F1} alloc_per_tick_B={totalAlloc / (double)totalTicks:F4} gen0={steadyGen0}");
        return 0;
    }

    static System.Collections.Generic.List<double> Run(ulong seed, int maxTicks, out long ticks, out long alloc, out int gen0Delta, out ulong hash, out string score, out double worstMs, out long worstTick, out SimMatchPhase worstPhase)
    {
        var session = new SinglePlayerMatchSession(new SinglePlayerMatchOptions { Seed = seed, HumanTeam = SimTeam.Home });
        var samples = new System.Collections.Generic.List<double>(400000);
        var sw = new Stopwatch();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        int g0Before = GC.CollectionCount(0);
        long a0 = GC.GetAllocatedBytesForCurrentThread();
        ticks = 0;
        worstMs = 0; worstTick = 0; worstPhase = SimMatchPhase.InPlay;
        while (!session.IsFinished && ticks < maxTicks)
        {
            SimMatchPhase ph = session.Sim.Phase;
            sw.Restart();
            session.StepOnce(null);
            sw.Stop();
            double el = sw.Elapsed.TotalMilliseconds;
            if (el > worstMs) { worstMs = el; worstTick = ticks; worstPhase = ph; }
            samples.Add(el);
            ticks++;
        }
        alloc = GC.GetAllocatedBytesForCurrentThread() - a0;
        gen0Delta = GC.CollectionCount(0) - g0Before;
        hash = session.Sim.ComputeStateHash();
        score = $"{session.Sim.State.HomeScore}-{session.Sim.State.AwayScore}";
        return samples;
    }
}
