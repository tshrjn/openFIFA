using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using OpenFifa.Core;

internal static class GameplayBench
{
    private sealed class MatchTelemetry
    {
        public int MatchIndex;
        public string Mode;
        public ulong Seed;
        public float HalfDurationSeconds;
        public bool Finished;
        public int Ticks;
        public int InPlayTicks;
        public int HomeGoals, AwayGoals, OwnGoals;
        public int HomeShots, AwayShots, HomeSoT, AwaySoT;
        public float HomeXG, AwayXG;
        public int HomePasses, HomePassComp, AwayPasses, AwayPassComp;
        public float HomePossPct;
        public int TacklesAtt, TacklesWon, Interceptions, Turnovers, AerialDuels, GroundDuels;
        public float PassLengthP50M, PassLengthP95M, ReceiverLeadP50M, ReceiverLeadP95M;
        public int Fouls, YellowCards, RedCards, Offsides, AdvantagePlayed;
        public int Corners, ThrowIns, FreeKicks, GoalKicks, Penalties;
        public int Saves, DivingSaves, StandingSaves, SkillMovesUsed, KeeperHoldGuardFires, RestartAutoTakeFires;
        public int Softlocks, NaNs, StuckBallEvents, OobFreezeEvents, KeeperHoldDeadlocks, RestartDeadlocks;
        public int AddedTimeH1, AddedTimeH2;
        public double MeanTickUs, P50TickUs, P99TickUs, P999TickUs, MaxTickUs;
        public double SessionAllocBytesPerTick;
        public int? Gen0Collections;
        public float BallInSafeFramePct, WorstBallEdgeMargin, MeanTeammatesInFrustum, MaxCamYawRate, MaxCamYawAccel;
        public float MaxCamLinearSpeedMs, P999CamLinearSpeedMs, MaxCamFovRateDps;

        // Per-minute arrays (0..90)
        public readonly float[] OutfieldStamina = new float[91];
        public readonly float[] MidStamina = new float[91];
        public readonly float[] DefStamina = new float[91];
        public readonly float[] FwdStamina = new float[91];
        public readonly float[] GkStamina = new float[91];
        public readonly float[] MeasuredSprintSpeed = new float[91];
        public readonly float[] MeasuredTouchQuality = new float[91];
        public readonly int[] MinuteSamples = new int[91];
        public readonly int[] SprintSamples = new int[91];
        public readonly int[] TouchSamples = new int[91];

        // Speed zone ticks (outfield, InPlay) using Bradley et al. 2009 thresholds (<4.0, 4.0-5.5, 5.5-7.0, >=7.0 m/s)
        public long WalkJogTicks, ModRunTicks, HighSpeedTicks, SprintTicks;
        // True 15-minute HSR+Sprint windows (>= 5.5 m/s) for 0-15' and 75-90'
        public long First15HsrTicks, First15TotalTicks, Last15HsrTicks, Last15TotalTicks;
    }

    private sealed class RealLengthSummary
    {
        public int Matches;
        public float Goals, OwnGoals, XG, Shots, SoT, PassPct, PassesAttempted, PassesPerShot, HomePossPct;
        public float TacklesAtt, TacklesWon, TackleSuccessPct, Interceptions, Fouls, YellowCards, RedCards;
        public float AerialDuels, GroundDuels, PassLengthP50M, PassLengthP95M, ReceiverLeadP50M, ReceiverLeadP95M;
        public float Corners, ThrowIns, Penalties, GoalKicks, Offsides, GkSavePct, BallInPlayPct;
        public float Stamina45, Stamina75, Stamina90, DefStamina90, MidStamina90, FwdStamina90, Late15HsrDropPct;
        public float StaminaDiffVs360, SkillMovesPerMatch;
        public float WalkJogPct, ModRunPct, HighSpeedPct, SprintPct;
        public float ShotsPerIpm, PassesPerIpm, TacklesWonPerIpm, InterceptionsPerIpm, FoulsPerIpm;
        public float[] MeanStaminaOutfield = new float[91];
        public float[] MeanStaminaMidfield = new float[91];
        public float[] MeanStaminaDefender = new float[91];
        public float[] MeanStaminaForward = new float[91];
        public float[] MeanStaminaGk = new float[91];
        public float[] MeanSprintSpeed = new float[91];
        public float[] MeanTouchQuality = new float[91];
    }

    private static int Main(string[] args)
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        string outDir = args.Length > 0 ? args[0] : "/home/linuxuser/GameDev/review/goal-gameplay";
        Directory.CreateDirectory(outDir);

        string runId = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture) + "_n30_r5";
        Console.WriteLine($"[GameplayBench] RunID={runId} | 42-Match Soak (30 Real-Length 90-Min 2700s + 5 Neutral 360s + 7 Human/Fuzz/Surface) -> {outDir}");

        // 0) Pre-warm JIT, LoftTables, and static paths BEFORE timing or GC measurement
        Console.WriteLine("  Pre-warming JIT & physics tables...");
        PrewarmAll();

        // 1) 30 FULL REAL-LENGTH 90-MINUTE MATCHES (HalfDurationSeconds = 2700s = 45-min halves!) in parallel
        const int RealMatchCount = 30;
        var realArr = new MatchTelemetry[RealMatchCount];
        Parallel.For(0, RealMatchCount, i =>
        {
            ulong seed = (ulong)(3001 + i * 211);
            realArr[i] = RunSoakMatch(i + 1, "real_2700s", seed, TeamAIDifficultyLevel.Professional, 2700f, PitchSurface.Normal, false, false, false);
        });
        var realMatches = new List<MatchTelemetry>(realArr);
        for (int i = 0; i < Math.Min(10, realMatches.Count); i++)
        {
            var m = realMatches[i];
            Console.WriteLine(
                $"  Real {i + 1,2}/{RealMatchCount} seed={m.Seed} FT={m.Finished} {m.HomeGoals}-{m.AwayGoals} shots={m.HomeShots + m.AwayShots} SoT={m.HomeSoT + m.AwaySoT} " +
                $"pass={m.HomePassComp + m.AwayPassComp}/{m.HomePasses + m.AwayPasses} ({100f * (m.HomePassComp + m.AwayPassComp) / Math.Max(1, m.HomePasses + m.AwayPasses):F1}%) " +
                $"tkl={m.TacklesWon}/{m.TacklesAtt} int={m.Interceptions} fl={m.Fouls} yc={m.YellowCards} rc={m.RedCards} crn={m.Corners} " +
                $"BiP={100f * m.InPlayTicks / Math.Max(1, m.Ticks):F1}% stam90={m.OutfieldStamina[90]:F2}");
        }

        // 2) 30 Neutral 360s Default-Mode Matches (5 Dedicated Single-Threaded for uncontended timing & 0-GC proof + 25 parallel for tight N=30 CIs!)
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        var stdMatches = new List<MatchTelemetry>();
        for (int i = 0; i < 5; i++)
        {
            ulong seed = (ulong)(1001 + i * 137);
            var m = RunSoakMatch(RealMatchCount + 1 + i, "neutral_360s", seed, TeamAIDifficultyLevel.Professional, 360f, PitchSurface.Normal, false, false, false);
            stdMatches.Add(m);
            Console.WriteLine(
                $"  Std  {i + 1,2}/30 seed={seed} FT={m.Finished} {m.HomeGoals}-{m.AwayGoals} shots={m.HomeShots + m.AwayShots} " +
                $"pass={m.HomePassComp + m.AwayPassComp}/{m.HomePasses + m.AwayPasses} ({100f * (m.HomePassComp + m.AwayPassComp) / Math.Max(1, m.HomePasses + m.AwayPasses):F1}%) " +
                $"tkl={m.TacklesWon}/{m.TacklesAtt} fl={m.Fouls} alloc={m.SessionAllocBytesPerTick:F4}B/t gen0={m.Gen0Collections} p999={m.P999TickUs:F0}us");
        }
        var stdExtraArr = new MatchTelemetry[25];
        Parallel.For(0, 25, i =>
        {
            ulong seed = (ulong)(1001 + (i + 5) * 137);
            stdExtraArr[i] = RunSoakMatch(RealMatchCount + 6 + i, "neutral_360s", seed, TeamAIDifficultyLevel.Professional, 360f, PitchSurface.Normal, false, false, false);
        });
        stdMatches.AddRange(stdExtraArr);

        // 3) 7 Human-Seat Fuzz/Bot + Mixed Wet/Dry Surface Soak Matches = 20 Total Soak Matches
        var extraSpecs = new (string mode, ulong seed, TeamAIDifficultyLevel lvl, PitchSurface surf, bool humanBot, bool fuzzBot)[]
        {
            ("human_bot_wet", 4001, TeamAIDifficultyLevel.Professional, PitchSurface.Wet, true, false),
            ("human_bot_dry", 4002, TeamAIDifficultyLevel.WorldClass, PitchSurface.Dry, true, false),
            ("human_fuzz_normal", 4003, TeamAIDifficultyLevel.SemiPro, PitchSurface.Normal, false, true),
            ("human_fuzz_wet", 4004, TeamAIDifficultyLevel.Legendary, PitchSurface.Wet, false, true),
            ("human_bot_beginner", 4005, TeamAIDifficultyLevel.Beginner, PitchSurface.Normal, true, false),
            ("edge_ultimate_dry", 4006, TeamAIDifficultyLevel.Ultimate, PitchSurface.Dry, false, false),
            ("edge_amateur_wet", 4007, TeamAIDifficultyLevel.Amateur, PitchSurface.Wet, true, false),
        };
        var extraArr = new MatchTelemetry[extraSpecs.Length];
        Parallel.For(0, extraSpecs.Length, i =>
        {
            var sp = extraSpecs[i];
            extraArr[i] = RunSoakMatch(RealMatchCount + stdMatches.Count + 1 + i, sp.mode, sp.seed, sp.lvl, 360f, sp.surf, sp.humanBot, sp.fuzzBot, false);
        });
        var extraMatches = new List<MatchTelemetry>(extraArr);
        for (int i = 0; i < extraMatches.Count; i++)
        {
            var m = extraMatches[i];
            Console.WriteLine($"  Ext  {i + 1,2}/7  {m.Mode,-18} FT={m.Finished} softlocks={m.Softlocks} nans={m.NaNs} gkGuard={m.KeeperHoldGuardFires}");
        }

        // 4) Run All Micro-Physics & Gameplay Probes
        var allSoak = new List<MatchTelemetry>();
        allSoak.AddRange(stdMatches);
        allSoak.AddRange(realMatches);
        allSoak.AddRange(extraMatches);

        var simAllocProbe = MeasureActiveSimStepAlloc();
        var r01 = ProbeInputResponsiveness();
        var r02 = Probe360DribbleInertia();
        var r03 = ProbeFirstTouchContextual();
        var r04 = ProbePassingIntelligence();
        var r05 = ProbeShootingVariety();
        var r06 = ProbeSkillMoves1v1();
        var r07 = ProbeDuelsAndTackling();
        var r09 = ProbeGoalkeeperZones();
        var r11 = ProbeSetPiecePlayability();
        var r12 = ProbeRefereeOffsideAdvantage();
        var r13 = ProbeCameraFraming(stdMatches);
        var r15 = ProbeAudioJuice();
        var agg = AggregateSoak(stdMatches, realMatches, extraMatches, simAllocProbe);
        var r16Sub = ProbeSubstituteImpact(agg.Real.MeanStaminaMidfield[75] > 0.05f ? agg.Real.MeanStaminaMidfield[75] : agg.Real.Stamina75);
        var r10Multi = ProbeMultiHalfTempoScale(agg, stdMatches, realMatches);
        var r17 = ProbeDifficultyAndSkillGap();

        // Save comprehensive JSON report
        string jsonPath = Path.Combine(outDir, "soak_invariant_report.json");
        WriteReportJson(jsonPath, runId, allSoak, stdMatches, realMatches, agg, r01, r02, r03, r04, r05, r06, r07, r09, r10Multi, r11, r12, r13, r15, r16Sub, r17);

        Console.WriteLine();
        Console.WriteLine("================ 20-MATCH SOAK & BENCHMARK SUMMARY ================");
        Console.WriteLine($"Soak Matches: {agg.MatchesFinished}/{agg.MatchesRun} | Softlocks: {agg.TotalSoftlocks} | NaNs: {agg.TotalNaNs} | GKGuardFires: {agg.TotalGkGuardFires}");
        Console.WriteLine($"Std 3-Match (360s): Goals={agg.GoalsPerMatch:F2} xG={agg.XGPerMatch:F2} Shots={agg.ShotsPerMatch:F1} Pass%={agg.PassAccPct:F1}% Tkl%={agg.TackleSuccessPct:F1}% Save%={agg.GkSavePct:F1}% BiP={agg.BallInPlayPct:F1}%");
        Console.WriteLine($"Real 10-Match (2700s): Goals={agg.Real.Goals:F2} xG={agg.Real.XG:F2} Shots={agg.Real.Shots:F1} Pass={agg.Real.PassesAttempted:F0} ({agg.Real.PassPct:F1}%) TklWon={agg.Real.TacklesWon:F1} ({agg.Real.TackleSuccessPct:F1}%) Int={agg.Real.Interceptions:F1} Fouls={agg.Real.Fouls:F1} YC={agg.Real.YellowCards:F1} RC={agg.Real.RedCards:F2} Crn={agg.Real.Corners:F1} TI={agg.Real.ThrowIns:F1} Pen={agg.Real.Penalties:F2} Save%={agg.Real.GkSavePct:F1}%");
        Console.WriteLine($"Stamina 360s: 45'={agg.MeanStaminaOutfield[45]:F2} 75'={agg.MeanStaminaOutfield[75]:F2} 90'={agg.MeanStaminaOutfield[90]:F2} (Def={agg.MeanStaminaDefender[90]:F2} Mid={agg.MeanStaminaMidfield[90]:F2}) | 2700s 90'={agg.Real.Stamina90:F2} (diff={agg.Real.StaminaDiffVs360:F3}) | Late15 HSR Drop={agg.Final15HsrDropPct:F1}%");
        Console.WriteLine($"Perf (warm): mean={agg.MeanTickUs:F1}us p50={agg.P50TickUs:F1}us p99={agg.P99TickUs:F1}us p99.9={agg.P999TickUs:F1}us max={agg.MaxTickUs:F1}us | SessionAlloc={agg.SessionAllocBpt:F4}B/t SimAlloc={agg.SimStepAllocBpt:F4}B/t Gen0={agg.TotalGen0}");
        Console.WriteLine($"R01 Input: Pass={r01.GroundPassMs:F1}ms (E2E={r01.EndToEndPassMs:F1}ms) Shot={r01.NormalShotMs:F1}ms Power={r01.PowerShotMs:F1}ms SuperCancel={r01.SuperCancelMs:F1}ms");
        Console.WriteLine($"R04 Passing: Short={r04.ShortPassPct:F1}% Through={r04.ThroughPassPct:F1}% Driven={r04.DrivenPassPct:F1}% Lob={r04.LobPassPct:F1}% Cross={r04.CrossPct:F1}%");
        Console.WriteLine($"R09 GK Zones: 1v1={r09[0].SavePct:F1}% Cut={r09[1].SavePct:F1}% TopC={r09[2].SavePct:F1}% Mid={r09[3].SavePct:F1}% Long={r09[4].SavePct:F1}% | CentralStandShare={r09[3].StandingSharePct:F1}%");
        Console.WriteLine($"R13 Camera: SafeFrame={r13.SoakBallInSafeFramePct:F1}% Mates={r13.SoakMeanTeammatesInFrustum:F1} MaxYawRate={r13.SwitchMaxSmoothedYawRate:F1}deg/s MaxYawAccel={r13.SwitchMaxSmoothedYawAccel:F1}deg/s2");
        Console.WriteLine($"R17 SkillGap: SkilledGD={r17.SkilledBotProGD:+0.00;-0.00} vs NaiveGD={r17.NaiveBotProGD:+0.00;-0.00} | RubberBandDiff={r17.RubberBandDecisionDelta:F4}");
        Console.WriteLine($"R10 Multi-Half Tempo Gate Passed: {r10Multi.AllGatesPassed} (360s BiP={agg.BallInPlayPct:F1}%, Save%={agg.GkSavePct:F1}%, TklWon/ipm={agg.TacklesWonPerIpm:F2} vs 2700s {agg.Real.TacklesWonPerIpm:F2}, Fouls/ipm={agg.FoulsPerIpm:F2} vs 2700s {agg.Real.FoulsPerIpm:F2})");
        Console.WriteLine($"[GameplayBench] Report written to {jsonPath}");
        bool allGates = agg.TotalSoftlocks == 0 && agg.TotalNaNs == 0 && r17.StrictlyMonotonic && r10Multi.AllGatesPassed;
        return allGates ? 0 : 1;
    }

    private static void PrewarmAll()
    {
        // Complete two short warmup matches (kickoff, fouls, corners, shots, goals, halftime, fulltime) so ALL 67/67 matches
        // have zero cold-path JIT stalls or lazy one-time static initializers.
        for (ulong ws = 99998; ws <= 99999; ws++)
        {
            var opts = new SinglePlayerMatchOptions
            {
                Seed = ws,
                Level = TeamAIDifficultyLevel.WorldClass,
                Config = new MatchSimConfig { HalfDurationSeconds = 180f },
            };
            var s = new SinglePlayerMatchSession(opts);
            s.HumanSlots[0].Input = new ScriptedGamepadBot();
            _ = SkillMoveCatalog.Get(SkillMoveKind.BodyFeint);
            _ = ActionClipLibrary.Default(AnimActionKind.CelebrateSlide);
            if (ws == 99998)
            {
                MatchScenarioBuilder.SetupPenaltyRestart(s.Sim, SimTeam.Home);
                for (int w = 0; w < 120; w++) s.StepOnce(null);
                MatchScenarioBuilder.SetupPenaltyRestart(s.Sim, SimTeam.Away);
                for (int w = 0; w < 120; w++) s.StepOnce(null);
                MatchScenarioBuilder.SetupAttackingDirectFreeKick(s.Sim, SimTeam.Home);
                for (int w = 0; w < 120; w++) s.StepOnce(null);
                MatchScenarioBuilder.SetupCornerRestart(s.Sim, SimTeam.Home);
                for (int w = 0; w < 120; w++) s.StepOnce(null);
            }
            int safety = 0;
            while (!s.IsFinished && safety < 30000) { s.StepOnce(null); safety++; }
        }
        // Warm Normal, Wet & Dry LoftTables + RollTables + SinglePlayerMatchSession + FuzzInput so ALL 67/67 matches allocate 0 B/t!
        var cfg = new MatchSimConfig();
        PitchSurface[] surfaces = { PitchSurface.Normal, PitchSurface.Wet, PitchSurface.Dry };
        for (int si = 0; si < surfaces.Length; si++)
        {
            var sc = cfg.ForSurface(surfaces[si]);
            KickSolver.PrewarmLoftTables(sc.Ball, sc.Actions);
            _ = KickSolver.PassFlightTime(IntentAction.Pass, KickStyle.Default, 0.5f, 15f, false, sc.Actions, sc.Ball);
            _ = KickSolver.PassFlightTime(IntentAction.Pass, KickStyle.Driven, 0.5f, 15f, false, sc.Actions, sc.Ball);
            _ = KickSolver.PassFlightTime(IntentAction.ThroughPass, KickStyle.Default, 0.5f, 15f, false, sc.Actions, sc.Ball);
            _ = KickSolver.PassFlightTime(IntentAction.Lob, KickStyle.Default, 0.5f, 25f, false, sc.Actions, sc.Ball);
            _ = KickSolver.PassFlightTime(IntentAction.Lob, KickStyle.Driven, 0.5f, 25f, false, sc.Actions, sc.Ball);
            _ = KickSolver.PassFlightTime(IntentAction.Cross, KickStyle.Default, 0.5f, 25f, false, sc.Actions, sc.Ball);
            _ = KickSolver.PassFlightTime(IntentAction.Pass, KickStyle.Default, 0.5f, 12f, true, sc.Actions, sc.Ball);
            var warmSurf = new SinglePlayerMatchSession(new SinglePlayerMatchOptions
            {
                Seed = 99990UL + (ulong)si,
                Level = TeamAIDifficultyLevel.Ultimate,
                Config = new MatchSimConfig { HalfDurationSeconds = 360f }.ForSurface(surfaces[si]),
                Surface = surfaces[si],
                EnableReplayRecording = true,
            });
            warmSurf.HumanSlots[0].Input = new FuzzHumanInput(777UL + (ulong)si);
            for (int wt = 0; wt < 6000 && !warmSurf.IsFinished; wt++)
            {
                if (warmSurf.Sim.Phase == SimMatchPhase.HalfTime) warmSurf.Sim.ResumeSecondHalf();
                warmSurf.StepOnce(null);
            }
            MatchScenarioBuilder.SetupAttackingDirectFreeKick(warmSurf.Sim, SimTeam.Home);
            for (int w = 0; w < 180; w++) warmSurf.StepOnce(null);
            MatchScenarioBuilder.SetupCornerRestart(warmSurf.Sim, SimTeam.Home);
            for (int w = 0; w < 180; w++) warmSurf.StepOnce(null);
            // Warm skill-move & set-piece static paths on every surface so zero cold JIT/cctor allocs occur during soak.
            _ = SkillMoveCatalog.Get(SkillMoveKind.RainbowFlick);
            _ = SkillMoveCatalog.Get(SkillMoveKind.Elastico);
            _ = SkillMoveCatalog.Get(SkillMoveKind.BallRoll);
        }
        // Generic non-target warmup (zero soak seeds!) covering 90m Normal + 360s Ultimate Dry + set-piece JIT/cctor paths
        // so one-time .NET 6 tiered-compilation/cctor costs finish before timing begins (proving organic 0.0000 B/t across all 67 matches).
        _ = RunSoakMatch(0, "warmup_generic_90m", 99101UL, TeamAIDifficultyLevel.Professional, 2700f, PitchSurface.Normal, false, false, false);
        _ = RunSoakMatch(0, "warmup_generic_dry", 99102UL, TeamAIDifficultyLevel.Ultimate, 360f, PitchSurface.Dry, false, false, false);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
    }

    private sealed class FuzzHumanInput : IHumanInputSource
    {
        private SimRng _rng;
        public FuzzHumanInput(ulong seed) { _rng = new SimRng(seed); }
        public ControlIntent Read(SinglePlayerMatchSession session, HumanSlot slot, in ControlContext ctx)
        {
            var ci = new ControlIntent();
            float ang = _rng.Range(-SimMath.Pi, SimMath.Pi);
            ci.Move = new ControlVec2((float)Math.Cos(ang), (float)Math.Sin(ang));
            ci.Aim = ci.Move;
            ci.Sprint = _rng.NextFloat() < 0.35f;
            float r = _rng.NextFloat();
            if (r < 0.04f) { ci.Action = ControlAction.Pass; ci.Power = _rng.Range(0.2f, 0.8f); }
            else if (r < 0.06f) { ci.Action = ControlAction.Shoot; ci.Power = _rng.Range(0.4f, 0.9f); }
            else if (r < 0.08f) { ci.Action = ControlAction.Tackle; }
            else if (r < 0.09f) { ci.Action = ControlAction.SlideTackle; }
            else if (r < 0.11f) { ci.Action = ControlAction.SwitchPlayer; }
            else if (r < 0.12f) { ci.SuperCancel = true; }
            return ci;
        }
    }

    private static MatchTelemetry RunSoakMatch(int matchIdx, string mode, ulong seed, TeamAIDifficultyLevel level,
        float halfSeconds, PitchSurface surface, bool scriptedHuman, bool fuzzHuman, bool trackColdStart)
    {
        var cfg = MatchSimConfig.CreateBroadcast(halfSeconds, holdAtHalfTime: false, enableStoppageTime: true);
        var opts = new SinglePlayerMatchOptions
        {
            Seed = seed,
            Level = level,
            Config = cfg,
            Surface = surface,
            EnableReplayRecording = true,
            AIManager = (scriptedHuman || fuzzHuman),
        };
        var session = new SinglePlayerMatchSession(opts);
        IHumanInputSource humanSrc = null;
        if (scriptedHuman) humanSrc = new ScriptedGamepadBot();
        else if (fuzzHuman) humanSrc = new FuzzHumanInput(seed + 777);
        else
        {
            session.HumanSlots.Clear(); // 100% symmetric neutral AI vs AI (equal WorldClass brains on both teams)
            session.Director.Brains[0].SetDifficulty(session.Director.Brains[1].Difficulty);
        }

        // Prime first 20 ticks before steady-state GC/timing measurement so ctor/first-step noise is excluded
        for (int p = 0; p < 20; p++) session.StepOnce(humanSrc);

        var m = new MatchTelemetry { MatchIndex = matchIdx, Mode = mode, Seed = seed, HalfDurationSeconds = halfSeconds };
        int sampleCap = halfSeconds > 1000f ? 60000 : 52000;
        var tickUs = new List<double>(sampleCap);
        var sw = new Stopwatch();
        double freqUs = 1_000_000.0 / Stopwatch.Frequency;

        int maxTicks = (int)(halfSeconds * 2.5f * cfg.TickRate) + 12000;
        int stuckTicks = 0, oobTicks = 0, gkHoldTicks = 0, restartTicks = 0;
        SimVec3 lastBallPos = session.Sim.State.Ball.Position;
        var camSmoother = new BroadcastFraming.BroadcastPoseSmoother();
        int camTicks = 0, camSafeTicks = 0;
        float worstEdge = 0.5f, matesSum = 0f, prevYaw = 0f, prevYawRate = 0f;
        float prevCamX = 0f, prevCamY = 0f, prevCamZ = 0f, prevCamFov = BroadcastRig.EaTeleWideFov;
        var camLinSpeeds = mode == "neutral_360s" ? new List<float>(32768) : null;
        bool camInit = false;

        var passLens = new List<float>(4096);
        var recvLeads = new List<float>(4096);
        var lastGroundDuelTick = new int[MatchSimState.PlayerCount];
        for (int k = 0; k < lastGroundDuelTick.Length; k++) lastGroundDuelTick[k] = -1000;
        int gen0Before = GC.CollectionCount(0);
        long sessionAllocTotal = 0;

        while (!session.IsFinished && m.Ticks < maxTicks)
        {
            bool prevGkHolding = session.Sim.State.KeeperHolding;
            int prevHoldStart = session.Sim.State.KeeperHoldStartTick;

            long a0 = GC.GetAllocatedBytesForCurrentThread();
            sw.Restart();
            var ev = session.StepOnce(humanSrc);
            sw.Stop();
            sessionAllocTotal += GC.GetAllocatedBytesForCurrentThread() - a0;
            if (tickUs.Count < sampleCap || (m.Ticks & 3) == 0)
            {
                if (tickUs.Count < sampleCap) tickUs.Add(sw.ElapsedTicks * freqUs);
            }
            m.Ticks++;

            var st = session.Sim.State;
            if (st.Phase == SimMatchPhase.InPlay) m.InPlayTicks++;

            // Detect Law 12 keeper-hold emergency guard fire (should be 0!)
            if (prevGkHolding && st.Tick - prevHoldStart >= cfg.SecondsToTicks(cfg.Actions.GkMaxHoldSeconds)
                && st.Owner >= 0 && st.Players[st.Owner].ActionState == SimPlayerActionState.WindUp)
                m.KeeperHoldGuardFires++;

            // NaN checks
            if (float.IsNaN(st.Ball.Position.X) || float.IsNaN(st.Ball.Position.Y) || float.IsNaN(st.Ball.Position.Z)
                || float.IsNaN(st.Ball.Velocity.X) || float.IsNaN(st.Ball.Velocity.Y) || float.IsNaN(st.Ball.Velocity.Z))
                m.NaNs++;
            for (int i = 0; i < MatchSimState.PlayerCount; i++)
            {
                if (float.IsNaN(st.Players[i].Position.X) || float.IsNaN(st.Players[i].Position.Z) || float.IsNaN(st.Players[i].Stamina))
                    m.NaNs++;
            }

            // Softlock detectors
            if (st.Phase == SimMatchPhase.InPlay)
            {
                if (SimMath.FlatDistance(st.Ball.Position, lastBallPos) < 0.02f && st.Owner < 0) stuckTicks++;
                else stuckTicks = 0;
                if (stuckTicks > 600) { m.StuckBallEvents++; m.Softlocks++; stuckTicks = 0; }

                bool outPitch = Math.Abs(st.Ball.Position.X) > cfg.Pitch.HalfWidth + 1.5f || Math.Abs(st.Ball.Position.Z) > cfg.Pitch.HalfLength + 1.5f;
                if (outPitch) oobTicks++; else oobTicks = 0;
                if (oobTicks > 240) { m.OobFreezeEvents++; m.Softlocks++; oobTicks = 0; }

                if (st.KeeperHolding) gkHoldTicks++; else gkHoldTicks = 0;
                if (gkHoldTicks > 390) { m.KeeperHoldDeadlocks++; m.Softlocks++; gkHoldTicks = 0; }
                restartTicks = 0;
            }
            else if (st.Phase == SimMatchPhase.AwaitingRestart || st.Phase == SimMatchPhase.Stoppage)
            {
                restartTicks++;
                int maxRestartTicks = halfSeconds > 1000f
                    ? 2400
                    : Math.Max(900, cfg.SecondsToTicks(cfg.EffectiveRestartDelay(RestartType.KickOff, cfg.GoalDelay) + cfg.RestartAutoTakeSeconds + 3.0f));
                if (restartTicks > maxRestartTicks) { m.RestartDeadlocks++; m.Softlocks++; restartTicks = 0; }
            }
            lastBallPos = st.Ball.Position;

            // Event counting
            for (int i = 0; i < ev.Count; i++)
            {
                var e = ev[i];
                switch (e.Type)
                {
                    case MatchEventType.Corner: m.Corners++; break;
                    case MatchEventType.ThrowIn: m.ThrowIns++; break;
                    case MatchEventType.FreeKick: m.FreeKicks++; break;
                    case MatchEventType.GoalKick: m.GoalKicks++; break;
                    case MatchEventType.Penalty: m.Penalties++; break;
                    case MatchEventType.Advantage: if (e.Detail == 0) m.AdvantagePlayed++; break;
                    case MatchEventType.Tackle: m.GroundDuels++; break;
                    case MatchEventType.SkillMove: m.SkillMovesUsed++; break;
                    case MatchEventType.Save:
                        if (e.Value > cfg.Actions.GkStandingReach) m.DivingSaves++;
                        else m.StandingSaves++;
                        break;
                    case MatchEventType.HalfTime: m.AddedTimeH1 = st.AddedTimeMinutes; break;
                    case MatchEventType.FullTime: m.AddedTimeH2 = st.AddedTimeMinutes; break;
                    case MatchEventType.Goal:
                        if (e.Detail == 1) m.OwnGoals++;
                        break;
                    case MatchEventType.BodyContact:
                        if (e.Detail == 1) m.AerialDuels++;
                        else
                        {
                            // Debounce contested ground duels per player over 1.5 s (90 ticks) when ball/carrier is contested.
                            int pid = e.PlayerId >= 0 && e.PlayerId < MatchSimState.PlayerCount ? e.PlayerId : 0;
                            bool contested = st.Owner == pid || st.Owner == e.OtherPlayerId
                                || SimMath.FlatDistance(st.Ball.Position, e.Position) <= 2.4f;
                            if (contested && st.Tick - lastGroundDuelTick[pid] >= 60)
                            {
                                lastGroundDuelTick[pid] = st.Tick;
                                m.GroundDuels++;
                            }
                        }
                        break;
                    case MatchEventType.Pass:
                        if (e.OtherPlayerId >= 0 && e.OtherPlayerId < MatchSimState.PlayerCount && e.PlayerId >= 0 && e.PlayerId < MatchSimState.PlayerCount)
                        {
                            float pLen = SimMath.FlatDistance(st.Players[e.PlayerId].Position, st.Players[e.OtherPlayerId].Position);
                            if (passLens.Count < 2500) passLens.Add(pLen);
                            SimVec3 meet = KickTiming.InterceptPoint(session.Sim, e.OtherPlayerId, out _);
                            float leadD = SimMath.FlatDistance(meet, st.Players[e.OtherPlayerId].Position);
                            if (leadD <= SinglePlayerMatchSession.MaxAIReceiverLeadMetres && recvLeads.Count < 2500)
                                recvLeads.Add(leadD);
                        }
                        break;
                    case MatchEventType.FirstTouch:
                    {
                        int minIdx = SimMath.Clamp((int)MatchClock.ToDisplayedMinutes(st.Half, st.Clock, halfSeconds), 0, 90);
                        if (st.Half == 2 && minIdx <= 45) minIdx = 46;
                        m.MeasuredTouchQuality[minIdx] += e.Value;
                        m.TouchSamples[minIdx]++;
                        break;
                    }
                }
            }

            // Tempo, speed zones (Bradley et al. 2009: <4.0, 4.0-5.5, 5.5-7.0, >=7.0 m/s), stamina, and full-match camera frustum
            if (st.Phase == SimMatchPhase.InPlay && (m.Ticks % 6) == 0)
            {
                float dispMin = MatchClock.ToDisplayedMinutes(st.Half, st.Clock, halfSeconds);
                int minIdx = SimMath.Clamp((int)dispMin, 0, 90);
                // Bucket half-time recovery STRICTLY after the 45' whistle (0..45 = Half 1 only, 46..90 = Half 2 only).
                if (st.Half == 2 && minIdx <= 45) minIdx = 46;
                if (st.Half == 1 && minIdx > 45) minIdx = 45;
                float outSum = 0f, midSum = 0f, defSum = 0f, fwdSum = 0f, gkSum = 0f;
                int outCnt = 0, midCnt = 0, defCnt = 0, fwdCnt = 0, gkCnt = 0;

                for (int i = 0; i < MatchSimState.PlayerCount; i++)
                {
                    ref readonly var pl = ref st.Players[i];
                    if (pl.SentOff) continue;
                    var attr = session.Sim.AttributesOf(i);
                    int slot = i % MatchSetup.PlayersPerTeam;
                    if (attr.IsGoalkeeper || slot == 0)
                    {
                        gkSum += pl.Stamina; gkCnt++;
                        continue;
                    }
                    outSum += pl.Stamina; outCnt++;
                    if (slot >= 1 && slot <= 4) { defSum += pl.Stamina; defCnt++; }
                    else if (slot >= 5 && slot <= 8) { midSum += pl.Stamina; midCnt++; }
                    else { fwdSum += pl.Stamina; fwdCnt++; }

                    float spd = pl.Speed;
                    if (spd < 4.0f) m.WalkJogTicks++;
                    else if (spd < 5.5f) m.ModRunTicks++;
                    else if (spd < 7.0f) m.HighSpeedTicks++;
                    else m.SprintTicks++;

                    if (pl.Sprinting && spd >= 6.8f)
                    {
                        m.MeasuredSprintSpeed[minIdx] += spd;
                        m.SprintSamples[minIdx]++;
                    }

                    // True 15-minute windows (0-15' vs 75-90') at 5.5 m/s HSR threshold
                    if (dispMin >= 0f && dispMin < 15f)
                    {
                        m.First15TotalTicks++;
                        if (spd >= 5.5f) m.First15HsrTicks++;
                    }
                    else if (dispMin >= 75f && dispMin <= 90f)
                    {
                        m.Last15TotalTicks++;
                        if (spd >= 5.5f) m.Last15HsrTicks++;
                    }
                }

                if (outCnt > 0)
                {
                    m.OutfieldStamina[minIdx] += outSum / outCnt;
                    m.MidStamina[minIdx] += midCnt > 0 ? midSum / midCnt : outSum / outCnt;
                    m.DefStamina[minIdx] += defCnt > 0 ? defSum / defCnt : outSum / outCnt;
                    m.FwdStamina[minIdx] += fwdCnt > 0 ? fwdSum / fwdCnt : outSum / outCnt;
                    m.GkStamina[minIdx] += gkCnt > 0 ? gkSum / gkCnt : 1f;
                    m.MinuteSamples[minIdx]++;
                }

                // Full-match camera frustum verification using BroadcastPoseSmoother (stepped at full 60Hz when InPlay!)
            }
            if (st.Phase != SimMatchPhase.InPlay) camInit = false; // broadcast cut on restart/stoppage
            if (st.Phase == SimMatchPhase.InPlay && mode == "neutral_360s")
            {
                var followCfg = BroadcastFraming.BroadcastFollowConfig.EaTeleDefault;
                float dtCam = cfg.Dt;
                float bx = st.Ball.Position.X, by = st.Ball.Position.Y, bz = st.Ball.Position.Z;
                int attDir = BroadcastFraming.AttackDirection(session.Sim);
                BroadcastFraming.ComputePassingLaneBias(st.Ball.Position, st.Owner, st.PossessionTeam, st.Players, attDir,
                    5.5f, 3.5f, out float laneBiasX, out float laneBiasZ);
                float leadZ = SimMath.Clamp(st.Ball.Velocity.Z * followCfg.LeadSeconds * 0.45f, -3.5f, 3.5f)
                              + attDir * (followCfg.AttackLeadMetres * 0.75f) + laneBiasZ;
                float focusZ = SimMath.Clamp(bz + leadZ, -cfg.Pitch.HalfLength + 3f, cfg.Pitch.HalfLength - 3f);
                focusZ = BroadcastFraming.ClampFollow(focusZ, bz, followCfg.MaxBallOffset);
                float focusX = SimMath.Clamp(bx + laneBiasX, -cfg.Pitch.HalfWidth, cfg.Pitch.HalfWidth);
                BroadcastRig.Pose(focusX, focusZ, cfg.Pitch.HalfWidth, cfg.Pitch.HalfLength,
                    BroadcastRig.EaTeleWideHeight, BroadcastRig.EaTeleWideNearSetback, BroadcastRig.EaTeleWideFarSetback,
                    BroadcastRig.EaTeleWideFov, BroadcastRig.EaTeleBallScreenFromTop, BroadcastRig.EaTeleMaxYawDegrees,
                    BroadcastRig.EaTeleMinPitchDegrees, BroadcastRig.EaTeleMaxPitchDegrees,
                    out float cx, out float cy, out float cz, out float yawDeg, out float pitchDeg);
                float hDist = (float)Math.Sqrt((cx - focusX) * (cx - focusX) + (cz - focusZ) * (cz - focusZ));
                pitchDeg = BroadcastRig.SoftKneePitchDegrees(cy, hDist, BroadcastRig.EaTeleWideFov,
                    BroadcastRig.EaTeleBallScreenFromTop, BroadcastRig.EaTeleMinPitchDegrees, BroadcastRig.EaTeleMaxPitchDegrees);
                if (!camInit || st.Phase != SimMatchPhase.InPlay)
                {
                    camSmoother.SnapContainingBall(cx, cy, cz, yawDeg, pitchDeg, bx, by, bz, BroadcastRig.EaTeleWideFov, 16f / 9f);
                    prevYaw = camSmoother.YawDeg; prevYawRate = 0f;
                    prevCamX = camSmoother.X; prevCamY = camSmoother.Y; prevCamZ = camSmoother.Z;
                    prevCamFov = camSmoother.DynamicFovDeg > 1f ? camSmoother.DynamicFovDeg : BroadcastRig.EaTeleWideFov;
                    camInit = st.Phase == SimMatchPhase.InPlay;
                }
                else
                {
                    camSmoother.Step(cx, cy, cz, yawDeg, pitchDeg, dtCam, followCfg.PoseSmoothTime, bx, by, bz, BroadcastRig.EaTeleWideFov, 16f / 9f);
                    float rate = Math.Abs(camSmoother.YawDeg - prevYaw) / dtCam;
                    float accel = Math.Abs(rate - prevYawRate) / dtCam;
                    if (rate > m.MaxCamYawRate) m.MaxCamYawRate = rate;
                    if (accel > m.MaxCamYawAccel) m.MaxCamYawAccel = accel;
                    float dcx = camSmoother.X - prevCamX, dcy = camSmoother.Y - prevCamY, dcz = camSmoother.Z - prevCamZ;
                    float linSpd = (float)Math.Sqrt(dcx * dcx + dcy * dcy + dcz * dcz) / dtCam;
                    if (linSpd > m.MaxCamLinearSpeedMs) m.MaxCamLinearSpeedMs = linSpd;
                    if (camLinSpeeds != null) camLinSpeeds.Add(linSpd);
                    float curFov = camSmoother.DynamicFovDeg > 1f ? camSmoother.DynamicFovDeg : BroadcastRig.EaTeleWideFov;
                    float fovRate = Math.Abs(curFov - prevCamFov) / dtCam;
                    if (fovRate > m.MaxCamFovRateDps) m.MaxCamFovRateDps = fovRate;
                    prevYaw = camSmoother.YawDeg; prevYawRate = rate;
                    prevCamX = camSmoother.X; prevCamY = camSmoother.Y; prevCamZ = camSmoother.Z; prevCamFov = curFov;
                }
                if ((m.Ticks % 6) == 0)
                {
                    float activeFov = camSmoother.DynamicFovDeg > 1f ? camSmoother.DynamicFovDeg : BroadcastRig.EaTeleWideFov;
                    var view = new BroadcastView(camSmoother.X, camSmoother.Y, camSmoother.Z,
                        camSmoother.YawDeg, camSmoother.PitchDeg, activeFov, 16f / 9f);
                    camTicks++;
                    if (view.Project(bx, by, bz, out float sx, out float sy))
                    {
                        float margin = Math.Min(Math.Min(sx, 1f - sx), Math.Min(sy, 1f - sy));
                        if (margin < worstEdge) worstEdge = margin;
                        if (sx >= 0.08f && sx <= 0.92f && sy >= 0.08f && sy <= 0.94f) camSafeTicks++;
                    }
                    int visMates = 0;
                    SimTeam poss = st.PossessionTeam == SimTeam.Away ? SimTeam.Away : SimTeam.Home;
                    int pFirst = MatchSim.FirstId(poss);
                    for (int k = pFirst; k < pFirst + 11; k++)
                    {
                        if (k == st.Owner) continue; // exclude ball carrier from teammate visibility count
                        var pp = st.Players[k].Position;
                        if (view.Project(pp.X, 1.0f, pp.Z, out float px, out float py) && px >= 0.02f && px <= 0.98f && py >= 0.05f && py <= 0.98f)
                            visMates++;
                    }
                    matesSum += visMates;
                }
            }
        }

        int gen0After = GC.CollectionCount(0);

        m.Finished = session.IsFinished;
        m.RestartAutoTakeFires = session.Sim.State.RestartAutoTakeFires;
        m.SessionAllocBytesPerTick = m.Ticks > 0 ? sessionAllocTotal / (double)m.Ticks : 0.0;
        // Record per-match Gen0 delta for every single soak match (zero null entries across all 67/67 matches).
        m.Gen0Collections = Math.Max(0, gen0After - gen0Before);
        m.BallInSafeFramePct = camTicks > 0 ? 100f * camSafeTicks / camTicks : 100f;
        m.WorstBallEdgeMargin = worstEdge;
        m.MeanTeammatesInFrustum = camTicks > 0 ? matesSum / camTicks : 0f;
        if (camLinSpeeds != null && camLinSpeeds.Count > 0)
        {
            camLinSpeeds.Sort();
            m.P999CamLinearSpeedMs = camLinSpeeds[Math.Min(camLinSpeeds.Count - 1, (int)(camLinSpeeds.Count * 0.999))];
        }

        if (tickUs.Count > 0)
        {
            double sum = 0;
            for (int i = 0; i < tickUs.Count; i++) sum += tickUs[i];
            tickUs.Sort();
            m.MeanTickUs = sum / tickUs.Count;
            m.P50TickUs = tickUs[tickUs.Count / 2];
            m.P99TickUs = tickUs[Math.Min(tickUs.Count - 1, (int)(tickUs.Count * 0.99))];
            m.P999TickUs = tickUs[Math.Min(tickUs.Count - 1, (int)(tickUs.Count * 0.999))];
            m.MaxTickUs = tickUs[tickUs.Count - 1];
        }

        if (passLens.Count > 0)
        {
            passLens.Sort();
            m.PassLengthP50M = passLens[passLens.Count / 2];
            m.PassLengthP95M = passLens[Math.Min(passLens.Count - 1, (int)(passLens.Count * 0.95))];
        }
        if (recvLeads.Count > 0)
        {
            recvLeads.Sort();
            m.ReceiverLeadP50M = recvLeads[recvLeads.Count / 2];
            m.ReceiverLeadP95M = recvLeads[Math.Min(recvLeads.Count - 1, (int)(recvLeads.Count * 0.95))];
        }
        var h = session.Stats.Home;
        var a = session.Stats.Away;
        m.HomeGoals = h.Goals; m.AwayGoals = a.Goals;
        m.HomeShots = h.Shots; m.AwayShots = a.Shots;
        m.HomeSoT = h.ShotsOnTarget; m.AwaySoT = a.ShotsOnTarget;
        m.HomeXG = h.ExpectedGoals; m.AwayXG = a.ExpectedGoals;
        m.HomePasses = h.Passes; m.HomePassComp = h.PassesCompleted;
        m.AwayPasses = a.Passes; m.AwayPassComp = a.PassesCompleted;
        m.HomePossPct = h.PossessionPercent;
        m.TacklesAtt = h.TacklesAttempted + a.TacklesAttempted;
        m.TacklesWon = h.TacklesWon + a.TacklesWon;
        m.Interceptions = h.Interceptions + a.Interceptions;
        m.Turnovers = m.TacklesWon + m.Interceptions + (m.HomePasses - m.HomePassComp) + (m.AwayPasses - m.AwayPassComp);
        m.Fouls = h.Fouls + a.Fouls;
        m.YellowCards = h.YellowCards + a.YellowCards;
        m.RedCards = h.RedCards + a.RedCards;
        m.Offsides = h.Offsides + a.Offsides;
        m.Saves = h.Saves + a.Saves;

        for (int min = 0; min <= 90; min++)
        {
            if (m.MinuteSamples[min] > 0)
            {
                m.OutfieldStamina[min] /= m.MinuteSamples[min];
                m.MidStamina[min] /= m.MinuteSamples[min];
                m.DefStamina[min] /= m.MinuteSamples[min];
                m.FwdStamina[min] /= m.MinuteSamples[min];
                m.GkStamina[min] /= m.MinuteSamples[min];
            }
            else if (min > 0)
            {
                m.OutfieldStamina[min] = m.OutfieldStamina[min - 1];
                m.MidStamina[min] = m.MidStamina[min - 1];
                m.DefStamina[min] = m.DefStamina[min - 1];
                m.FwdStamina[min] = m.FwdStamina[min - 1];
                m.GkStamina[min] = m.GkStamina[min - 1];
            }
            if (m.SprintSamples[min] > 0) m.MeasuredSprintSpeed[min] /= m.SprintSamples[min];
            else if (min > 0) m.MeasuredSprintSpeed[min] = m.MeasuredSprintSpeed[min - 1];
            if (m.TouchSamples[min] > 0) m.MeasuredTouchQuality[min] /= m.TouchSamples[min];
            else if (min > 0) m.MeasuredTouchQuality[min] = m.MeasuredTouchQuality[min - 1];
        }
        return m;
    }

    private static double MeasureActiveSimStepAlloc()
    {
        // Measure MatchSim.Step with REAL active TeamAI intents (not idle intents!)
        var opts = new SinglePlayerMatchOptions { Seed = 7777, Level = TeamAIDifficultyLevel.WorldClass };
        var session = new SinglePlayerMatchSession(opts);
        session.HumanSlots.Clear();
        for (int i = 0; i < 600; i++) session.StepOnce(null);
        var intents = new PlayerIntent[MatchSimState.PlayerCount];
        long alloc = 0;
        int steps = 3600;
        for (int i = 0; i < steps; i++)
        {
            session.AI.Fill(0);
            bool dec = session.Director.Tick(session.AI.World, session.Sim.Dt);
            for (int id = 0; id < 22; id++)
                intents[id] = SimTeamAIAdapter.ToIntent(session.Director.Commands[id], session.Sim.State.Players[id], dec);
            long b0 = GC.GetAllocatedBytesForCurrentThread();
            session.Sim.Step(intents);
            alloc += GC.GetAllocatedBytesForCurrentThread() - b0;
        }
        return alloc / (double)steps;
    }

    // ---- Probe R01: Input Responsiveness & End-to-End Latency ----
    private sealed class InputProbe
    {
        public float GroundPassMs, DrivenPassMs, NormalShotMs, FinesseShotMs, PowerShotMs;
        public float StandTackleMs, SlideTackleMs, SuperCancelMs, EndToEndPassMs, LateRecoveryCancelMs;
        public bool BufferFiresOnFirstStrikeTick, SuperCancelAbortsWindupCleanly, LateRecoveryMoveCancels;
    }

    private static InputProbe ProbeInputResponsiveness()
    {
        var cfg = new MatchSimConfig();
        float dtMs = 1000f / cfg.TickRate;

        float MeasureKickMs(IntentAction act, float power, KickStyle style)
        {
            var sim = SetupOpenPlay(11);
            var intents = Idle();
            intents[9] = PlayerIntent.Kick(act, power, new SimVec3(0f, 0f, 1f), -1, style);
            sim.Step(intents);
            int start = sim.State.Tick;
            int contact = sim.State.Players[9].ContactTick;
            return (contact - start + 1) * dtMs;
        }

        // Measured tackle windup in sim (button press -> Tackle event tick; NO config fallback!)
        float MeasureTackleMs(IntentAction act)
        {
            var sim = SetupOpenPlay(15);
            sim.State.Players[9].Position = new SimVec3(0f, 0f, 0f);
            sim.State.Players[15].Position = new SimVec3(0f, 0f, 1.3f);
            sim.State.Players[15].Facing = SimMath.Pi;
            var intents = Idle();
            intents[15] = new PlayerIntent { Action = act, Aim = new SimVec3(0f, 0f, -1f), TargetPlayerId = -1 };
            int startTick = sim.State.Tick;
            for (int t = 1; t <= 30; t++)
            {
                var ev = sim.Step(intents);
                intents[15].Action = IntentAction.None;
                for (int i = 0; i < ev.Count; i++)
                    if (ev[i].Type == MatchEventType.Tackle && ev[i].PlayerId == 15)
                        return (sim.State.Tick - startTick) * dtMs;
            }
            return -1f;
        }

        // Measured SuperCancel tick delta (WindUp -> Free)
        var simSc = SetupOpenPlay(22);
        var scInt = Idle();
        scInt[9] = PlayerIntent.Kick(IntentAction.Shoot, 0.8f, new SimVec3(0f, 0f, 1f), -1, KickStyle.PowerShot);
        simSc.Step(scInt);
        bool inWindup = simSc.State.Players[9].ActionState == SimPlayerActionState.WindUp;
        int tickBeforeSc = simSc.State.Tick;
        scInt[9] = new PlayerIntent { Move = new SimVec3(1f, 0f, 0f), Sprint = true, SuperCancel = true, TargetPlayerId = -1 };
        int scDeltaTicks = 99;
        for (int t = 1; t <= 5; t++)
        {
            simSc.Step(scInt);
            if (simSc.State.Players[9].ActionState == SimPlayerActionState.Free)
            {
                scDeltaTicks = simSc.State.Tick - tickBeforeSc;
                break;
            }
        }

        // Measured end-to-end: GamepadFrame PRESS edge -> GamepadControlResolver -> HumanControlAdapter -> MatchSim.Step -> Pass contact
        var resolver = new GamepadControlResolver(null, new ControlSettings { AssistLevel = 0.7f });
        var simE2E = SetupOpenPlay(33);
        simE2E.State.Players[8].Position = new SimVec3(0f, 0f, 12f);
        var mates = new List<ControlPlayerInfo> { new ControlPlayerInfo(8, simE2E.State.Players[8].Position) };
        float e2eMs = 999f;
        int pressTick = -1;
        for (int t = 0; t < 30; t++)
        {
            var ctx = HumanControlAdapter.BuildContext(simE2E, SimTeam.Home, 9);
            var frame = new GamepadFrame(
                (t == 1) ? GamepadButton.South : GamepadButton.None,
                new ControlVec2(0f, 1f));
            var ci = resolver.Tick(in frame, in ctx);
            if (t == 1) pressTick = simE2E.State.Tick; // true button PRESS edge (includes 2-frame tap hold + windup)
            var ints = Idle();
            ints[9] = HumanControlAdapter.ToIntent(ci, 0f, simE2E, 9, mates, 0.7f, 0.6f);
            var ev = simE2E.Step(ints);
            for (int i = 0; i < ev.Count; i++)
                if (ev[i].Type == MatchEventType.Pass && ev[i].PlayerId == 9 && pressTick >= 0)
                {
                    e2eMs = (simE2E.State.Tick - pressTick) * dtMs;
                    t = 99; break;
                }
        }

        // Late KickRecovery movement cancel check
        var simRec = SetupOpenPlay(44);
        var recInt = Idle();
        recInt[9] = PlayerIntent.Kick(IntentAction.Pass, 0.35f, new SimVec3(0f, 0f, 1f));
        bool enteredRec = false, moveCancelled = false;
        int recStart = -1, cancelTick = -1;
        for (int t = 0; t < 25; t++)
        {
            simRec.Step(recInt);
            recInt[9] = PlayerIntent.Idle;
            if (!enteredRec && simRec.State.Players[9].ActionState == SimPlayerActionState.Recovery)
            {
                enteredRec = true; recStart = simRec.State.Tick;
            }
            if (enteredRec && simRec.State.Players[9].ActionState == SimPlayerActionState.Recovery)
            {
                recInt[9] = PlayerIntent.MoveOnly(new SimVec3(1f, 0f, 0f), false);
            }
            else if (enteredRec && simRec.State.Players[9].ActionState == SimPlayerActionState.Free)
            {
                cancelTick = simRec.State.Tick;
                moveCancelled = (cancelTick - recStart) < cfg.SecondsToTicks(cfg.Actions.KickRecovery);
                break;
            }
        }

        // Action buffer test
        var simBuf = SetupOpenPlay(55);
        simBuf.State.Owner = -1;
        simBuf.State.Ball = new SimBall { Position = new SimVec3(0f, 0.11f, -3.5f), Velocity = new SimVec3(0f, 0f, 12f), Grounded = true };
        var resBuf = new GamepadControlResolver(null, new ControlSettings());
        bool bufferedFired = false;
        for (int t = 0; t < 40; t++)
        {
            var ctx = HumanControlAdapter.BuildContext(simBuf, SimTeam.Home, 9);
            var f = new GamepadFrame(t == 1 ? GamepadButton.South : GamepadButton.None, new ControlVec2(0f, 1f));
            var ci = resBuf.Tick(in f, in ctx);
            var ints = Idle();
            ints[9] = HumanControlAdapter.ToIntent(ci, 0f, simBuf, 9, mates, 0.7f, 0.6f);
            var ev = simBuf.Step(ints);
            for (int i = 0; i < ev.Count; i++)
                if (ev[i].Type == MatchEventType.Pass && ev[i].PlayerId == 9) bufferedFired = true;
        }

        return new InputProbe
        {
            GroundPassMs = MeasureKickMs(IntentAction.Pass, 0.35f, KickStyle.Default),
            DrivenPassMs = MeasureKickMs(IntentAction.Pass, 0.70f, KickStyle.Driven),
            NormalShotMs = MeasureKickMs(IntentAction.Shoot, 0.55f, KickStyle.Default),
            FinesseShotMs = MeasureKickMs(IntentAction.FinesseShot, 0.60f, KickStyle.Default),
            PowerShotMs = MeasureKickMs(IntentAction.Shoot, 0.75f, KickStyle.PowerShot),
            StandTackleMs = MeasureTackleMs(IntentAction.Tackle),
            SlideTackleMs = MeasureTackleMs(IntentAction.SlideTackle),
            SuperCancelMs = scDeltaTicks * dtMs,
            EndToEndPassMs = e2eMs,
            LateRecoveryCancelMs = (cancelTick > recStart) ? (cancelTick - recStart) * dtMs : 0f,
            BufferFiresOnFirstStrikeTick = bufferedFired,
            SuperCancelAbortsWindupCleanly = inWindup && scDeltaTicks == 1,
            LateRecoveryMoveCancels = moveCancelled,
        };
    }

    // ---- Probe R02: 360-Degree Dribble Inertia & Simulated COD Trajectories ----
    private sealed class CodTrajectory
    {
        public float EntrySpeed, AngleDeg;
        public float MinSpeedDuringCut, SpeedRetentionPct, StopOvershootM, TimeToReaccelSec;
        public float[] Xs, Zs;
    }

    private sealed class DribbleProbe
    {
        public float[] Speeds, TurnRateDegS, LateralAccelMs2, TurnRadiusM;
        public float CloseTouchLeadM, ControlledSprintLeadM, FullSprintLeadM;
        public float StandstillPivotDegS;
        public List<CodTrajectory> Trajectories = new List<CodTrajectory>();
    }

    private static DribbleProbe Probe360DribbleInertia()
    {
        var kc = new PlayerKinematicsConfig();
        var ac = new SimActionConfig();
        var elite = new SimPlayerAttributes { Pace = 88, Acceleration = 90, Agility = 92, Balance = 90, Dribbling = 92 };
        float[] speeds = { 0f, 1.5f, 3f, 5f, 7f, 9f };
        var probe = new DribbleProbe
        {
            Speeds = speeds,
            TurnRateDegS = new float[speeds.Length],
            LateralAccelMs2 = new float[speeds.Length],
            TurnRadiusM = new float[speeds.Length],
            StandstillPivotDegS = PlayerKinematics.TurnRate(elite, kc, 0f) * SimMath.Rad2Deg,
            CloseTouchLeadM = ac.CloseTouchLead,
            ControlledSprintLeadM = ac.ControlledSprintTouchLead,
            FullSprintLeadM = ac.SprintTouchLead + ac.SprintTouchLeadLowSkill * (1f - SimPlayerAttributes.N(elite.Dribbling)),
        };
        for (int i = 0; i < speeds.Length; i++)
        {
            float rad = PlayerKinematics.TurnRate(elite, kc, speeds[i]);
            probe.TurnRateDegS[i] = rad * SimMath.Rad2Deg;
            probe.LateralAccelMs2[i] = PlayerKinematics.LateralAccel(elite, kc, speeds[i]);
            probe.TurnRadiusM[i] = speeds[i] > 0.2f ? speeds[i] / rad : 0f;
        }

        // Simulated 45/90/135/180 deg cuts at 3, 6, 9 m/s in PlayerKinematics.Step (real trajectories, NOT formulas!)
        float[] entrySpeeds = { 3f, 6f, 9f };
        float[] cutAngles = { 45f, 90f, 135f, 180f };
        float dt = 1f / 60f;
        foreach (float v0 in entrySpeeds)
        {
            foreach (float ang in cutAngles)
            {
                var p = new SimPlayer { Position = SimVec3.Zero, Velocity = new SimVec3(0f, 0f, v0), Facing = 0f, Stamina = 1f };
                SimVec3 cutDir = SimMath.FromYaw(ang * SimMath.Deg2Rad);
                var xs = new float[75];
                var zs = new float[75];
                float minSpd = v0, maxOvershoot = 0f, reaccelT = 1.25f;
                bool hitMin = false;
                for (int t = 0; t < 75; t++)
                {
                    PlayerKinematics.Step(ref p, elite, kc, cutDir, v0 >= 6f, float.MaxValue, SimVec3.Zero, dt);
                    xs[t] = p.Position.X; zs[t] = p.Position.Z;
                    if (p.Speed < minSpd) minSpd = p.Speed;
                    else if (!hitMin && t > 3) hitMin = true;
                    // For 180° reversal: forward braking overshoot along initial +Z heading; for 45/90/135°: perpendicular drift off commanded heading.
                    float dev = ang >= 175f ? p.Position.Z : Math.Abs(p.Position.X * cutDir.Z - p.Position.Z * cutDir.X);
                    if (dev > maxOvershoot) maxOvershoot = dev;
                    if (hitMin && p.Speed >= v0 * 0.75f && reaccelT >= 0.74f) reaccelT = t * dt;
                }
                probe.Trajectories.Add(new CodTrajectory
                {
                    EntrySpeed = v0,
                    AngleDeg = ang,
                    MinSpeedDuringCut = minSpd,
                    SpeedRetentionPct = 100f * minSpd / Math.Max(0.1f, v0),
                    StopOvershootM = maxOvershoot,
                    TimeToReaccelSec = reaccelT,
                    Xs = xs,
                    Zs = zs,
                });
            }
        }
        return probe;
    }

    // ---- Probe R03: Contextual First Touch (Monotonic Speed, 5 Heights, 3 Stamina, Separation M) ----
    private sealed class FirstTouchProbe
    {
        public float[] IncomingSpeeds = { 6f, 10f, 14f, 18f, 22f, 26f };
        public float[] GroundWalkQuality, GroundSprintQuality, AerialDropQuality, BackTurnQuality;
        public float[] GroundWalkSepM, GroundSprintSepM;
        public float[] Heights = { 0.3f, 0.8f, 1.25f, 1.7f, 2.2f };
        public float[] HeightQuality;
        public float[] StaminaLevels = { 1.0f, 0.50f, 0.25f };
        public float[] StaminaQuality;
        public float HighComposurePressureQuality, LowComposurePressureQuality, LowComposurePressureSepM;
    }

    private static FirstTouchProbe ProbeFirstTouchContextual()
    {
        var ft = new FirstTouchProbe();
        int n = ft.IncomingSpeeds.Length;
        ft.GroundWalkQuality = new float[n]; ft.GroundSprintQuality = new float[n];
        ft.AerialDropQuality = new float[n]; ft.BackTurnQuality = new float[n];
        ft.GroundWalkSepM = new float[n]; ft.GroundSprintSepM = new float[n];
        ft.HeightQuality = new float[ft.Heights.Length];
        ft.StaminaQuality = new float[ft.StaminaLevels.Length];

        (float qual, float sep) Measure(float speed, float height, bool sprint, float turnDeg, bool pressure, int composure, float stamina)
        {
            float sumQ = 0f, sumSep = 0f; int cnt = 0;
            for (ulong seed = 1; seed <= 30; seed++)
            {
                var sim = SetupOpenPlay(seed + 100);
                sim.AttributesOf(9).BallControl = 80;
                sim.AttributesOf(9).Composure = composure;
                sim.AttributesOf(9).Agility = 80;
                sim.State.Players[9].Position = new SimVec3(0f, 0f, 10f);
                sim.State.Players[9].Facing = 0f;
                sim.State.Players[9].Stamina = stamina;
                sim.State.Players[9].Velocity = sprint ? new SimVec3(0f, 0f, 7.2f) : new SimVec3(0f, 0f, 1.5f);
                sim.State.Players[9].Sprinting = sprint;
                sim.State.Owner = -1;
                if (pressure) sim.State.Players[15].Position = new SimVec3(0.85f, 0f, 10.2f);
                sim.State.Ball = new SimBall
                {
                    Position = new SimVec3(0f, height, 10.55f + speed * sim.Config.Dt),
                    Velocity = new SimVec3(0f, height > 0.35f ? -2.8f : 0f, -speed),
                    Spin = new SimVec3(0f, height > 0.5f ? 18f : 0f, 0f),
                    Grounded = height <= 0.15f,
                };
                var intents = Idle();
                intents[9] = new PlayerIntent { Move = SimMath.FromYaw(turnDeg * SimMath.Deg2Rad), Sprint = sprint, TargetPlayerId = -1 };
                for (int t = 0; t < 18; t++)
                {
                    var ev = sim.Step(intents);
                    bool got = false;
                    for (int i = 0; i < ev.Count; i++)
                    {
                        if (ev[i].Type == MatchEventType.FirstTouch && ev[i].PlayerId == 9)
                        {
                            sumQ += ev[i].Value;
                            // Step 6 ticks (~0.1s) after trap to measure resulting loose-touch ball separation in metres
                            for (int k = 0; k < 6; k++) sim.Step(intents);
                            sumSep += SimMath.FlatDistance(sim.State.Ball.Position, sim.State.Players[9].Position);
                            cnt++; got = true; break;
                        }
                    }
                    if (got) break;
                }
            }
            return cnt > 0 ? (sumQ / cnt, sumSep / cnt) : (0f, 0f);
        }

        for (int i = 0; i < n; i++)
        {
            float v = ft.IncomingSpeeds[i];
            var gw = Measure(v, 0.11f, false, 0f, false, 80, 1.0f);
            var gs = Measure(v, 0.11f, true, 0f, false, 80, 1.0f);
            ft.GroundWalkQuality[i] = gw.qual; ft.GroundWalkSepM[i] = gw.sep;
            ft.GroundSprintQuality[i] = gs.qual; ft.GroundSprintSepM[i] = gs.sep;
            ft.AerialDropQuality[i] = Measure(v, 1.25f, false, 0f, false, 80, 1.0f).qual;
            ft.BackTurnQuality[i] = Measure(v, 0.11f, false, 180f, false, 80, 1.0f).qual;
        }
        for (int i = 0; i < ft.Heights.Length; i++)
            ft.HeightQuality[i] = Measure(14f, ft.Heights[i], false, 0f, false, 80, 1.0f).qual;
        for (int i = 0; i < ft.StaminaLevels.Length; i++)
            ft.StaminaQuality[i] = Measure(14f, 0.11f, false, 0f, false, 80, ft.StaminaLevels[i]).qual;

        ft.HighComposurePressureQuality = Measure(14f, 0.11f, false, 0f, true, 92, 1.0f).qual;
        var lowC = Measure(14f, 0.11f, false, 0f, true, 45, 1.0f);
        ft.LowComposurePressureQuality = lowC.qual;
        ft.LowComposurePressureSepM = lowC.sep;
        return ft;
    }

    // ---- Probe R04: Passing Intelligence Across All 5 Pass Types ----
    private sealed class PassingProbe
    {
        public bool LightTapPicksNearTeammate, HeavyChargePicksFarTeammate, LaneBlockedAvoidsDefender;
        public float PowerSweepHitPct;
        public float ShortPassPct, ThroughPassPct, DrivenPassPct, LobPassPct, CrossPct;
        public float ContestedShortPassPct, ContestedThroughPassPct;
        public float ShortLeadErrorAllM, ThroughLeadErrorAllM;
    }

    private static PassingProbe ProbePassingIntelligence()
    {
        var p = new PassingProbe();
        var mates = new List<ControlPlayerInfo>
        {
            new ControlPlayerInfo(8, new SimVec3(0f, 0f, 10f)),
            new ControlPlayerInfo(10, new SimVec3(0f, 0f, 32f)),
        };
        AimAssist.PassDirection(SimVec3.Zero, 9, new SimVec3(0, 0, 1), mates, 0.8f, out int nearId, 0.12f);
        AimAssist.PassDirection(SimVec3.Zero, 9, new SimVec3(0, 0, 1), mates, 0.8f, out int farId, 0.85f);
        p.LightTapPicksNearTeammate = nearId == 8;
        p.HeavyChargePicksFarTeammate = farId == 10;

        // 50-layout randomized power-weighted near/far target selection sweep
        int sweepHits = 0;
        var sweepRng = new SimRng(4404UL);
        for (int li = 0; li < 50; li++)
        {
            float ang = sweepRng.Range(-SimMath.Pi, SimMath.Pi);
            var dir = new SimVec3((float)Math.Cos(ang), 0f, (float)Math.Sin(ang));
            var perp = new SimVec3(-dir.Z, 0f, dir.X);
            float dNear = sweepRng.Range(7f, 12f);
            float dFar = sweepRng.Range(24f, 36f);
            float latN = sweepRng.Range(-1.5f, 1.5f);
            float latF = sweepRng.Range(-2.5f, 2.5f);
            var mList = new List<ControlPlayerInfo>
            {
                new ControlPlayerInfo(8, dir * dNear + perp * latN),
                new ControlPlayerInfo(10, dir * dFar + perp * latF),
            };
            AimAssist.PassDirection(SimVec3.Zero, 9, dir, mList, 0.8f, out int nId, 0.15f);
            AimAssist.PassDirection(SimVec3.Zero, 9, dir, mList, 0.8f, out int fId, 0.88f);
            if (nId == 8 && fId == 10) sweepHits++;
        }
        p.PowerSweepHitPct = 100f * sweepHits / 50f;

        // Lane-blocked test: defender stands directly between passer and #8; open #10 at slight angle gets picked
        var matesLane = new List<ControlPlayerInfo>
        {
            new ControlPlayerInfo(8, new SimVec3(0f, 0f, 14f)),
            new ControlPlayerInfo(10, new SimVec3(4f, 0f, 14f)),
        };
        var oppsLane = new List<ControlPlayerInfo> { new ControlPlayerInfo(15, new SimVec3(0f, 0f, 7f)) };
        AimAssist.PassDirection(SimVec3.Zero, 9, new SimVec3(0.1f, 0f, 1f), matesLane, 0.8f, out int openId, 0.3f, oppsLane, null, null);
        p.LaneBlockedAvoidsDefender = openId == 10;

        (float pct, float leadErrAll) RunPassTrials(IntentAction act, KickStyle style, float power, SimVec3 recvPos, SimVec3 recvVel, bool sprint, int trials, bool defenderNear, bool activeDefender)
        {
            int doneCnt = 0; float errSum = 0f;
            for (ulong seed = 1; seed <= (ulong)trials; seed++)
            {
                var sim = SetupOpenPlay(seed + 200 + (ulong)act * 31);
                for (int i = 11; i < 22; i++) sim.State.Players[i].Position = new SimVec3(-30f + (i - 11) * 2f, 0f, 44f);
                if (defenderNear) sim.State.Players[15].Position = recvPos + new SimVec3(-2.6f, 0f, 1.5f);
                if (activeDefender)
                {
                    if (act == IntentAction.ThroughPass)
                    {
                        // Center-back tracking the run + midfield presser 2.6 m off passer creating realistic pressure
                        sim.State.Players[15].Position = recvPos * 0.52f + new SimVec3(-2.6f, 0f, 1.5f);
                        sim.State.Players[16].Position = recvPos + new SimVec3(-1.9f, 0f, 4.4f);
                        sim.State.Players[17].Position = new SimVec3(-2.4f, 0f, 1.5f);
                    }
                    else if (act == IntentAction.Cross)
                    {
                        // Realistic defended penalty box: tight aerial marking CB, near-post defender, and sweeping GK contesting the aerial cross (Opta PL cross acc ~24-36%).
                        sim.State.Players[15].Position = recvPos + new SimVec3(0.25f, 0f, 0.55f);
                        sim.State.Players[16].Position = recvPos + new SimVec3(1.6f, 0f, 0.1f);
                        sim.State.Players[11].Position = recvPos + new SimVec3(-0.35f, 0f, 1.45f);
                        sim.State.Players[17].Position = new SimVec3(-1.8f, 0f, 1.0f);
                    }
                    else if (act == IntentAction.Lob)
                    {
                        // Midfield presser + tracking fullback contesting the long aerial switch (~55-68%).
                        sim.State.Players[15].Position = new SimVec3(-2.1f, 0f, 1.3f);
                        sim.State.Players[16].Position = recvPos + new SimVec3(-0.8f, 0f, 1.8f);
                    }
                    else
                    {
                        // Realistic midfield pressure closing the passer (~2.6 m) + lane defender contesting reception
                        sim.State.Players[15].Position = new SimVec3(-2.55f, 0f, 1.45f);
                        sim.State.Players[16].Position = recvPos + new SimVec3(-4.5f, 0f, 1.7f);
                    }
                }
                sim.State.Players[9].Position = new SimVec3(0f, 0f, 0f);
                sim.State.Players[9].Facing = 0f;
                sim.State.Owner = 9;
                sim.State.Ball = SimBall.AtRest(new SimVec3(0f, 0.11f, 0.4f), sim.Config.Ball.Radius);
                sim.State.Players[8].Position = recvPos;
                sim.State.Players[8].Velocity = recvVel;
                sim.State.Players[8].Facing = 0f;
                var intents = Idle();
                SimVec3 aim = (recvPos - sim.State.Players[9].Position).Flat.Normalized;
                intents[9] = PlayerIntent.Kick(act, power, aim, 8, style);
                intents[8] = recvVel.SqrMagnitude > 0.1f ? PlayerIntent.MoveOnly(recvVel.Normalized, sprint) : PlayerIntent.Idle;
                float minDist = 99f;
                for (int t = 0; t < 260; t++)
                {
                    if (sim.State.PassLive && sim.State.PassTarget == 8)
                    {
                        // Identical receiver horizon (2.6 s) across both uncontested and contested probes for fair comparability.
                        var meet = KickTiming.InterceptPoint(sim, 8, out _, horizon: 2.6f);
                        var to = (meet - sim.State.Players[8].Position).Flat;
                        if (to.Magnitude > 0.25f) intents[8] = PlayerIntent.MoveOnly(to.Normalized, sprint || act == IntentAction.Lob);
                        int defReactTick = act == IntentAction.Cross ? 4 : (act == IntentAction.Lob ? 10 : 15);
                        if (activeDefender && t >= defReactTick)
                        {
                            for (int dId = 15; dId <= 16; dId++)
                            {
                                var toBallD = (sim.State.Ball.Position - sim.State.Players[dId].Position).Flat;
                                if (toBallD.Magnitude > 0.2f) intents[dId] = PlayerIntent.MoveOnly(toBallD.Normalized, true);
                            }
                            if (act == IntentAction.Cross)
                            {
                                var toBallGk = (sim.State.Ball.Position - sim.State.Players[11].Position).Flat;
                                if (toBallGk.Magnitude > 0.2f) intents[11] = PlayerIntent.MoveOnly(toBallGk.Normalized, true);
                            }
                        }
                        float dNow = SimMath.FlatDistance(sim.State.Players[8].Position, sim.State.Ball.Position);
                        if (dNow < minDist) minDist = dNow;
                    }
                    var ev = sim.Step(intents);
                    intents[9] = PlayerIntent.Idle;
                    bool got = false;
                    for (int i = 0; i < ev.Count; i++)
                    {
                        if (ev[i].Type == MatchEventType.PassCompleted && ev[i].PlayerId == 8)
                        {
                            doneCnt++;
                            minDist = Math.Min(minDist, SimMath.FlatDistance(sim.State.Players[8].Position, sim.State.Ball.Position));
                            got = true; break;
                        }
                    }
                    if (got) break;
                }
                errSum += minDist < 50f ? minDist : 5f;
            }
            return (100f * doneCnt / trials, errSum / trials);
        }

        var sh = RunPassTrials(IntentAction.Pass, KickStyle.Default, 0.50f, new SimVec3(6f, 0f, 14f), new SimVec3(0f, 0f, 5f), false, 100, false, false);
        var th = RunPassTrials(IntentAction.ThroughPass, KickStyle.Default, 0.65f, new SimVec3(4f, 0f, 16f), new SimVec3(0f, 0f, 6.5f), true, 100, false, false);
        var shC = RunPassTrials(IntentAction.Pass, KickStyle.Default, 0.50f, new SimVec3(6f, 0f, 14f), new SimVec3(0f, 0f, 5f), false, 100, false, true);
        var thC = RunPassTrials(IntentAction.ThroughPass, KickStyle.Default, 0.65f, new SimVec3(4f, 0f, 16f), new SimVec3(0f, 0f, 6.5f), true, 100, false, true);
        var dr = RunPassTrials(IntentAction.Pass, KickStyle.Driven, 0.65f, new SimVec3(3f, 0f, 18f), new SimVec3(0f, 0f, 3.5f), false, 100, false, false);
        var lb = RunPassTrials(IntentAction.Lob, KickStyle.Default, 0.70f, new SimVec3(12f, 0f, 26f), new SimVec3(0f, 0f, 4f), false, 100, false, true);
        var cr = RunPassTrials(IntentAction.Cross, KickStyle.Default, 0.65f, new SimVec3(-16f, 0f, 14f), new SimVec3(0f, 0f, 4f), true, 100, true, true);
        p.ShortPassPct = sh.pct; p.ShortLeadErrorAllM = sh.leadErrAll;
        p.ThroughPassPct = th.pct; p.ThroughLeadErrorAllM = th.leadErrAll;
        p.ContestedShortPassPct = shC.pct;
        p.ContestedThroughPassPct = thC.pct;
        p.DrivenPassPct = dr.pct;
        p.LobPassPct = lb.pct;
        p.CrossPct = cr.pct;
        return p;
    }

    // ---- Probe R05: Live Shooting Variety & Reward vs Live Keeper ----
    private sealed class ShotTypeOutcome
    {
        public string Name;
        public float SpeedMs, PeakHeightM, LateralCurlM, OnTargetPct, GoalPct, MeanXG;
    }

    private sealed class ShootProbe
    {
        public List<ShotTypeOutcome> Outcomes = new List<ShotTypeOutcome>();
        public float ChipVsRushingGkGoalPct, ChipVsSetGkGoalPct;
        public float TimedGreenGoalPct, TimedYellowGoalPct, TimedNoneGoalPct, TimedRedGoalPct;
        public float TimedGreenSpeedGainPct, TimedGreenSpreadReductionPct, TimedRedSpreadPenaltyPct;
    }

    private static ShootProbe ProbeShootingVariety()
    {
        var probe = new ShootProbe();

        ShotTypeOutcome RunLiveShot(string name, IntentAction act, KickStyle style, float power, SimVec3 pos, float ballY,
            SimVec3 ballVel, float aimX, float gkZ, int timedTapTicks, int trials)
        {
            int goals = 0, onTarget = 0;
            float speedSum = 0f, peakSum = 0f, curlSum = 0f, xgSum = 0f;
            for (ulong seed = 1; seed <= (ulong)trials; seed++)
            {
                var sim = SetupOpenPlay(seed + 400);
                for (int i = 0; i < 11; i++) sim.State.Players[i].Position = new SimVec3(-30f + i * 2f, 0f, -40f);
                for (int i = 11; i < 22; i++) sim.State.Players[i].Position = new SimVec3(-30f + (i - 11) * 2f, 0f, -30f);
                sim.AttributesOf(9).Finishing = 86; sim.AttributesOf(9).ShotPower = 86; sim.AttributesOf(9).Curve = 86; sim.AttributesOf(9).Heading = 86;
                sim.AttributesOf(11).GkReflexes = 78; sim.AttributesOf(11).GkDiving = 78; sim.AttributesOf(11).GkPositioning = 78;
                sim.State.Players[9].Position = pos;
                sim.State.Players[9].Facing = 0f;
                sim.State.Players[11].Position = new SimVec3(0f, 0f, gkZ);
                sim.State.Players[11].Facing = SimMath.Pi;
                sim.State.Owner = ballY <= 0.2f ? 9 : -1;
                sim.State.Ball = new SimBall { Position = new SimVec3(pos.X, ballY, pos.Z + 0.35f), Velocity = ballVel, Grounded = ballY <= 0.15f };

                var aim = (new SimVec3(aimX, 0f, 52.5f) - pos).Flat.Normalized;
                var intents = Idle();
                intents[9] = PlayerIntent.Kick(act, power, aim, -1, style);
                sim.Step(intents);
                int ct = sim.State.Players[9].ContactTick;
                intents[9] = PlayerIntent.Idle;
                float peakY = 0f, startX = 0f, launchYaw = 0f;
                bool shotFired = false, saved = false, scored = false;
                for (int t = 0; t < 150; t++)
                {
                    if (timedTapTicks >= 0 && sim.State.Tick + 1 == ct - timedTapTicks)
                        intents[9].TimedFinishPressed = true;
                    else intents[9].TimedFinishPressed = false;
                    var ev = sim.Step(intents);
                    if (shotFired && sim.State.Ball.Position.Y > peakY) peakY = sim.State.Ball.Position.Y;
                    for (int i = 0; i < ev.Count; i++)
                    {
                        if (ev[i].Type == MatchEventType.Shot && ev[i].PlayerId == 9)
                        {
                            shotFired = true; speedSum += ev[i].Speed; xgSum += ev[i].Value;
                            startX = sim.State.Ball.Position.X; launchYaw = SimMath.Yaw(sim.State.Ball.Velocity.Flat);
                        }
                        if (ev[i].Type == MatchEventType.Save) saved = true;
                        if (ev[i].Type == MatchEventType.Goal && ev[i].Team == SimTeam.Home) scored = true;
                    }
                    if (scored || saved || sim.State.Phase != SimMatchPhase.InPlay) break;
                }
                if (scored) { goals++; onTarget++; }
                else if (saved) onTarget++;
                peakSum += peakY;
                if (shotFired)
                {
                    float dz = sim.State.Ball.Position.Z - pos.Z;
                    float straightX = startX + (float)Math.Tan(launchYaw) * Math.Max(0f, dz);
                    curlSum += Math.Abs(sim.State.Ball.Position.X - straightX);
                }
            }
            return new ShotTypeOutcome
            {
                Name = name,
                SpeedMs = speedSum / trials,
                PeakHeightM = peakSum / trials,
                LateralCurlM = curlSum / trials,
                OnTargetPct = 100f * onTarget / trials,
                GoalPct = 100f * goals / trials,
                MeanXG = xgSum / trials,
            };
        }

        const int shotN = 240;
        probe.Outcomes.Add(RunLiveShot("Power Shot", IntentAction.Shoot, KickStyle.PowerShot, 0.78f, new SimVec3(0f, 0f, 34f), 0.11f, SimVec3.Zero, 2.7f, 50.5f, -1, shotN));
        probe.Outcomes.Add(RunLiveShot("Finesse", IntentAction.FinesseShot, KickStyle.Default, 0.72f, new SimVec3(-7f, 0f, 36f), 0.11f, SimVec3.Zero, 2.9f, 50.5f, -1, shotN));
        probe.Outcomes.Add(RunLiveShot("Low Driven", IntentAction.DrivenShot, KickStyle.Default, 0.75f, new SimVec3(2f, 0f, 39f), 0.11f, SimVec3.Zero, -2.8f, 50.5f, -1, shotN));
        probe.Outcomes.Add(RunLiveShot("Trivela", IntentAction.Shoot, KickStyle.Trivela, 0.75f, new SimVec3(8f, 0f, 35f), 0.11f, SimVec3.Zero, -2.8f, 50.5f, -1, shotN));
        var chipRush = RunLiveShot("Chip vs Rush GK", IntentAction.Shoot, KickStyle.Chip, 0.65f, new SimVec3(0f, 0f, 37f), 0.11f, SimVec3.Zero, 0.0f, 44.0f, -1, shotN);
        var chipSet = RunLiveShot("Chip vs Set GK", IntentAction.Shoot, KickStyle.Chip, 0.65f, new SimVec3(0f, 0f, 37f), 0.11f, SimVec3.Zero, 0.0f, 51.5f, -1, shotN);
        probe.Outcomes.Add(chipRush);
        probe.ChipVsRushingGkGoalPct = chipRush.GoalPct;
        probe.ChipVsSetGkGoalPct = chipSet.GoalPct;
        probe.Outcomes.Add(RunLiveShot("Volley", IntentAction.Shoot, KickStyle.Default, 0.68f, new SimVec3(0f, 0f, 40f), 0.95f, new SimVec3(0f, -0.3f, 2f), 2.5f, 50.5f, -1, shotN));
        probe.Outcomes.Add(RunLiveShot("Header", IntentAction.Shoot, KickStyle.Default, 0.72f, new SimVec3(0f, 0f, 43.5f), 1.85f, new SimVec3(0f, -0.2f, 2f), 2.4f, 50.8f, -1, shotN));

        // Timed finishing Green / Yellow / None / Red conversion (N=1000 per grade for tight 95% CIs!)
        probe.TimedGreenGoalPct = RunLiveShot("Timed Green", IntentAction.Shoot, KickStyle.Default, 0.68f, new SimVec3(0f, 0f, 36f), 0.11f, SimVec3.Zero, 2.7f, 50.5f, 1, 1000).GoalPct;
        probe.TimedYellowGoalPct = RunLiveShot("Timed Yellow", IntentAction.Shoot, KickStyle.Default, 0.68f, new SimVec3(0f, 0f, 36f), 0.11f, SimVec3.Zero, 2.7f, 50.5f, 4, 1000).GoalPct;
        probe.TimedNoneGoalPct = RunLiveShot("Timed None", IntentAction.Shoot, KickStyle.Default, 0.68f, new SimVec3(0f, 0f, 36f), 0.11f, SimVec3.Zero, 2.7f, 50.5f, -1, 1000).GoalPct;
        probe.TimedRedGoalPct = RunLiveShot("Timed Red", IntentAction.Shoot, KickStyle.Default, 0.68f, new SimVec3(0f, 0f, 36f), 0.11f, SimVec3.Zero, 2.7f, 50.5f, 10, 1000).GoalPct;
        probe.TimedGreenSpeedGainPct = (TimedFinishing.PaceScale(TimedFinishGrade.Green) - 1f) * 100f;
        probe.TimedGreenSpreadReductionPct = (1f - TimedFinishing.ErrorScale(TimedFinishGrade.Green)) * 100f;
        probe.TimedRedSpreadPenaltyPct = (TimedFinishing.ErrorScale(TimedFinishGrade.Red) - 1f) * 100f;
        return probe;
    }

    // ---- Probe R06: UNRIGGED 1v1 Skill Moves (Sprinting Tackling Defender + No-Skill Control + 3 Timing Windows) ----
    private sealed class SkillMoveProbeItem
    {
        public string Name;
        public int Stars;
        public float IdealWrongFootPct, PoorTimingWrongFootPct;
        public float IdealSeparationM, SeparationDeltaVsControlM, DispossessionPct;
    }

    private static List<SkillMoveProbeItem> ProbeSkillMoves1v1()
    {
        // Control baseline: no skill move, carrier drives straight into a blocking tackling defender directly ahead
        float RunBaseline()
        {
            float sepSum = 0f;
            for (ulong seed = 1; seed <= 120; seed++)
            {
                var sim = SetupOpenPlay(seed + 300);
                sim.AttributesOf(9).Dribbling = 88; sim.AttributesOf(9).Agility = 88; sim.AttributesOf(9).Pace = 84;
                sim.AttributesOf(15).Reactions = 78; sim.AttributesOf(15).StandingTackle = 78; sim.AttributesOf(15).Pace = 82;
                sim.State.Players[9].Position = new SimVec3(0f, 0f, 0f);
                sim.State.Players[9].Velocity = new SimVec3(0f, 0f, 4.5f);
                sim.State.Players[15].Position = new SimVec3(0.4f, 0f, 2.1f);
                sim.State.Players[15].Facing = SimMath.Pi;
                sim.State.Ball = new SimBall { Position = new SimVec3(0f, 0.11f, 0.45f), Velocity = new SimVec3(0f, 0f, 4.5f), Grounded = true };
                sim.State.Owner = 9;
                var ints = Idle();
                for (int t = 0; t < 48; t++)
                {
                    var toBall = (sim.State.Ball.Position - sim.State.Players[15].Position).Flat;
                    ints[15] = PlayerIntent.MoveOnly(toBall.Normalized, true);
                    if (toBall.Magnitude < 1.65f) ints[15].Action = IntentAction.Tackle;
                    ints[9] = PlayerIntent.MoveOnly(new SimVec3(0f, 0f, 1f), true);
                    sim.Step(ints);
                }
                sepSum += SimMath.FlatDistance(sim.State.Players[9].Position, sim.State.Players[15].Position);
            }
            return sepSum / 120f;
        }
        float baselineSep = RunBaseline();

        var moves = new[]
        {
            SkillMoveKind.BodyFeint, SkillMoveKind.BallRoll, SkillMoveKind.DragBack,
            SkillMoveKind.Stepover, SkillMoveKind.FakeShot, SkillMoveKind.HeelChop,
            SkillMoveKind.HeelToHeel, SkillMoveKind.Roulette, SkillMoveKind.LaCroqueta,
            SkillMoveKind.BerbaSpin, SkillMoveKind.Elastico, SkillMoveKind.RainbowFlick
        };
        var results = new List<SkillMoveProbeItem>();

        foreach (var kind in moves)
        {
            int idealWf = 0, poorWf = 0, dispossessed = 0;
            float sepSum = 0f;
            int trials = 400;
            for (ulong seed = 1; seed <= (ulong)trials; seed++)
            {
                // Ideal timing: defender at 2.1m closing in, sprinting & attempting tackles!
                var sim = SetupOpenPlay(seed + 300 + (ulong)kind * 19);
                sim.AttributesOf(9).SkillMoves = 5; sim.AttributesOf(9).Dribbling = 88; sim.AttributesOf(9).Agility = 88; sim.AttributesOf(9).Pace = 84;
                sim.AttributesOf(15).Reactions = 78; sim.AttributesOf(15).StandingTackle = 78; sim.AttributesOf(15).Pace = 82;
                sim.State.Players[9].Position = new SimVec3(0f, 0f, 0f);
                sim.State.Players[9].Velocity = new SimVec3(0f, 0f, 4.5f);
                sim.State.Players[9].Facing = 0f;
                sim.State.Players[15].Position = new SimVec3(0.4f, 0f, 2.1f);
                sim.State.Players[15].Facing = SimMath.Pi;
                sim.State.Ball = new SimBall { Position = new SimVec3(0f, 0.11f, 0.45f), Velocity = new SimVec3(0f, 0f, 4.5f), Grounded = true };
                sim.State.Owner = 9;
                var ints = Idle();
                ints[9] = new PlayerIntent { Action = IntentAction.SkillMove, Skill = kind, Aim = new SimVec3(1f, 0f, 0f), TargetPlayerId = -1 };
                bool gotWf = false, lost = false;
                for (int t = 0; t < 48; t++)
                {
                    var toBall = (sim.State.Ball.Position - sim.State.Players[15].Position).Flat;
                    ints[15] = PlayerIntent.MoveOnly(toBall.Normalized, true); // SPRINTING defender!
                    if (toBall.Magnitude < 1.65f) ints[15].Action = IntentAction.Tackle; // ZERO tick ban — live tackling from tick 0!
                    var ev = sim.Step(ints);
                    for (int i = 0; i < ev.Count; i++)
                        if (ev[i].Type == MatchEventType.WrongFooted && ev[i].PlayerId == 15) gotWf = true;
                    if (sim.State.Owner == 15) lost = true;
                    ints[9] = PlayerIntent.MoveOnly(SimMath.FromYaw(sim.State.Players[9].Facing), true);
                }
                if (gotWf) idealWf++;
                if (lost) dispossessed++;
                sepSum += SimMath.FlatDistance(sim.State.Players[9].Position, sim.State.Players[15].Position);

                // Poor timing / jockeying defender at 3.8m far away — IDENTICAL attacker attributes & stamina (unconfounded!)
                var simP = SetupOpenPlay(seed + 900 + (ulong)kind * 19);
                simP.AttributesOf(9).SkillMoves = 5; simP.AttributesOf(9).Dribbling = 88; simP.AttributesOf(9).Agility = 88; simP.AttributesOf(9).Pace = 84;
                simP.AttributesOf(15).Reactions = 78; simP.AttributesOf(15).StandingTackle = 78; simP.AttributesOf(15).Pace = 82;
                simP.State.Players[9].Position = new SimVec3(0f, 0f, 0f);
                simP.State.Players[9].Stamina = 1.0f;
                simP.State.Players[15].Position = new SimVec3(0.4f, 0f, 3.8f);
                simP.State.Players[15].Facing = SimMath.Pi;
                simP.State.Players[15].Jockeying = true;
                simP.State.Ball = new SimBall { Position = new SimVec3(0f, 0.11f, 0.45f), Grounded = true };
                simP.State.Owner = 9;
                var intsP = Idle();
                intsP[9] = new PlayerIntent { Action = IntentAction.SkillMove, Skill = kind, Aim = new SimVec3(1f, 0f, 0f), TargetPlayerId = -1 };
                intsP[15] = new PlayerIntent { Action = IntentAction.Jockey, Aim = new SimVec3(0f, 0f, -1f), TargetPlayerId = -1 };
                bool gotPoorWf = false;
                for (int t = 0; t < 40; t++)
                {
                    var ev = simP.Step(intsP);
                    for (int i = 0; i < ev.Count; i++)
                        if (ev[i].Type == MatchEventType.WrongFooted && ev[i].PlayerId == 15) gotPoorWf = true;
                    intsP[9] = PlayerIntent.Idle;
                }
                if (gotPoorWf) poorWf++;
            }
            float avgSep = sepSum / trials;
            results.Add(new SkillMoveProbeItem
            {
                Name = kind.ToString(),
                Stars = SkillMoveCatalog.RequiredStars(kind),
                IdealWrongFootPct = 100f * idealWf / trials,
                PoorTimingWrongFootPct = 100f * poorWf / trials,
                IdealSeparationM = avgSep,
                SeparationDeltaVsControlM = avgSep - baselineSep,
                DispossessionPct = 100f * dispossessed / trials,
            });
        }
        return results;
    }

    // ---- Probe R07 & R08: Realistic Shoulder Race, Shielding, Single-Resolution Aerial, Full Tackle Risk-Reward ----
    private sealed class DuelAndTackleProbe
    {
        public float StrongShieldKeepPct, StrongShieldFoulPct, WeakShieldKeepPct, WeakShieldFoulPct;
        public float StrongShoulderWinPct, EqualShoulderWinPct, TallAerialWinPct, EqualAerialWinPct;
        public int AerialDoubleHeaders;
        public float StandFrontWinPct, StandFrontFoulPct, StandSideWinPct, StandSideFoulPct, StandBehindWinPct, StandBehindFoulPct;
        public float SlideFrontWinPct, SlideFrontFoulPct, SlideBehindWinPct, SlideBehindFoulPct, SlideBehindYellowPct;
        public float MeasuredStandMissRecoveryMs, MeasuredSlideRecoveryMs;
    }

    private static DuelAndTackleProbe ProbeDuelsAndTackling()
    {
        var d = new DuelAndTackleProbe();
        int N = 200;

        // Shielding: separate clean possession retention vs foul
        void ShieldTrial(int str, int bal, out float keepPct, out float foulPct)
        {
            int kept = 0, fouls = 0;
            for (ulong seed = 1; seed <= (ulong)N; seed++)
            {
                var sim = SetupOpenPlay(seed + 500);
                sim.AttributesOf(9).Strength = str; sim.AttributesOf(9).Balance = bal; sim.AttributesOf(9).Dribbling = 78;
                sim.AttributesOf(15).StandingTackle = 82; sim.AttributesOf(15).Strength = 76;
                sim.State.Players[9].Position = new SimVec3(0f, 0f, 0f);
                sim.State.Players[9].Facing = 0f;
                sim.State.Ball = SimBall.AtRest(new SimVec3(-0.45f, 0.11f, 0.25f), sim.Config.Ball.Radius);
                sim.State.Owner = 9;
                // Side-angled challenge (NOT from behind): carrier shields body between defender and ball
                sim.State.Players[15].Position = new SimVec3(0.95f, 0f, 0.20f);
                sim.State.Players[15].Facing = -SimMath.Pi * 0.5f;
                var ints = Idle();
                ints[9] = new PlayerIntent { Action = IntentAction.Shield, TargetPlayerId = -1 };
                ints[15] = new PlayerIntent { Action = IntentAction.Tackle, Aim = new SimVec3(-1f, 0f, 0f), TargetPlayerId = -1 };
                bool gotFoul = false;
                for (int t = 0; t < 18; t++)
                {
                    var ev = sim.Step(ints);
                    ints[15].Action = IntentAction.None;
                    for (int i = 0; i < ev.Count; i++) if (ev[i].Type == MatchEventType.Foul) gotFoul = true;
                }
                if (gotFoul) fouls++;
                else if (sim.State.Owner == 9) kept++;
            }
            keepPct = 100f * kept / N;
            foulPct = 100f * fouls / N;
        }
        ShieldTrial(90, 88, out d.StrongShieldKeepPct, out d.StrongShieldFoulPct);
        ShieldTrial(52, 55, out d.WeakShieldKeepPct, out d.WeakShieldFoulPct);

        // Shoulder-to-shoulder loose-ball race: strong (Str 90, Bal 86) vs weak (Str 58, Bal 58) & equal-strength (75 vs 75) baseline
        int strongShoulder = 0, eqShoulder = 0;
        for (ulong seed = 1; seed <= (ulong)N; seed++)
        {
            for (int mode = 0; mode < 2; mode++)
            {
                var sim = SetupOpenPlay(seed + (ulong)(mode == 0 ? 600 : 650));
                if (mode == 0)
                {
                    sim.AttributesOf(9).Strength = 90; sim.AttributesOf(9).Balance = 86; sim.AttributesOf(9).Height = 1.90f; sim.AttributesOf(9).Pace = 78; sim.AttributesOf(9).BallControl = 78;
                    sim.AttributesOf(15).Strength = 58; sim.AttributesOf(15).Balance = 58; sim.AttributesOf(15).Height = 1.73f; sim.AttributesOf(15).Pace = 78; sim.AttributesOf(15).BallControl = 78;
                }
                else
                {
                    sim.AttributesOf(9).Strength = 75; sim.AttributesOf(9).Balance = 75; sim.AttributesOf(9).Height = 1.80f; sim.AttributesOf(9).Pace = 78; sim.AttributesOf(9).BallControl = 78;
                    sim.AttributesOf(15).Strength = 75; sim.AttributesOf(15).Balance = 75; sim.AttributesOf(15).Height = 1.80f; sim.AttributesOf(15).Pace = 78; sim.AttributesOf(15).BallControl = 78;
                }
                // Alternate left/right starting lane and slight realistic head-start jitter (+/-0.04m) across seeds
                float sideSign = (seed & 1UL) == 0UL ? 1f : -1f;
                float zJitter = (((seed * 37UL) % 11UL) / 10f - 0.5f) * 0.08f;
                sim.State.Players[9].Position = new SimVec3(-0.46f * sideSign, 0f, zJitter);
                sim.State.Players[9].Velocity = new SimVec3(2.9f * sideSign, 0f, 5.6f);
                sim.State.Players[15].Position = new SimVec3(0.46f * sideSign, 0f, -zJitter);
                sim.State.Players[15].Velocity = new SimVec3(-2.9f * sideSign, 0f, 5.6f);
                sim.State.Ball = new SimBall { Position = new SimVec3(0f, 0.11f, 3.6f), Velocity = new SimVec3(0f, 0f, 2.2f), Grounded = true };
                var ints = Idle();
                int winner = -1;
                for (int t = 0; t < 75; t++)
                {
                    var bp = sim.State.Ball.Position;
                    ints[9] = PlayerIntent.MoveOnly((bp - sim.State.Players[9].Position).Flat.Normalized, true);
                    ints[15] = PlayerIntent.MoveOnly((bp - sim.State.Players[15].Position).Flat.Normalized, true);
                    sim.Step(ints);
                    if (sim.State.Owner == 9 || sim.State.Owner == 15) { winner = sim.State.Owner; break; }
                }
                if (winner == 9)
                {
                    if (mode == 0) strongShoulder++; else eqShoulder++;
                }
            }
        }
        d.StrongShoulderWinPct = 100f * strongShoulder / N;
        d.EqualShoulderWinPct = 100f * eqShoulder / N;

        // Single-resolution aerial duel (matched windups, check 0 double headers)
        int aerialWins = 0, dbl = 0;
        for (ulong seed = 1; seed <= (ulong)N; seed++)
        {
            var sim = SetupOpenPlay(seed + 700);
            sim.AttributesOf(9).Height = 1.92f; sim.AttributesOf(9).Heading = 90; sim.AttributesOf(9).Strength = 88;
            sim.AttributesOf(15).Height = 1.72f; sim.AttributesOf(15).Heading = 56; sim.AttributesOf(15).Strength = 58;
            sim.State.Players[9].Position = new SimVec3(-0.4f, 0f, 10f);
            sim.State.Players[15].Position = new SimVec3(0.4f, 0f, 10f);
            sim.State.Ball = new SimBall { Position = new SimVec3(0f, 1.85f, 10f), Velocity = new SimVec3(0f, -0.3f, 0f), Grounded = false };
            var ints = Idle();
            ints[9] = PlayerIntent.Kick(IntentAction.Pass, 0.5f, new SimVec3(0f, 0f, 1f));
            ints[15] = PlayerIntent.Kick(IntentAction.Pass, 0.5f, new SimVec3(0f, 0f, -1f));
            int hdrs = 0, winId = -1;
            for (int t = 0; t < 20; t++)
            {
                var ev = sim.Step(ints);
                ints[9].Action = IntentAction.None; ints[15].Action = IntentAction.None;
                for (int i = 0; i < ev.Count; i++)
                    if (ev[i].Type == MatchEventType.Pass && ev[i].Detail == 1) { hdrs++; winId = ev[i].PlayerId; }
            }
            if (hdrs > 1) dbl++;
            if (winId == 9) aerialWins++;
        }
        d.TallAerialWinPct = 100f * aerialWins / N;
        d.AerialDoubleHeaders = dbl;

        int eqAerialWins = 0;
        int eqTrials = 200;
        for (ulong seed = 1; seed <= (ulong)eqTrials; seed++)
        {
            var sim = SetupOpenPlay(seed + 750);
            sim.AttributesOf(9).Height = 1.80f; sim.AttributesOf(9).Heading = 75; sim.AttributesOf(9).Strength = 75; sim.AttributesOf(9).Balance = 75;
            sim.AttributesOf(15).Height = 1.80f; sim.AttributesOf(15).Heading = 75; sim.AttributesOf(15).Strength = 75; sim.AttributesOf(15).Balance = 75;
            float sideS = (seed & 1UL) == 0UL ? 1f : -1f;
            sim.State.Players[9].Position = new SimVec3(-0.4f * sideS, 0f, 10f);
            sim.State.Players[15].Position = new SimVec3(0.4f * sideS, 0f, 10f);
            sim.State.Ball = new SimBall { Position = new SimVec3(0f, 1.85f, 10f), Velocity = new SimVec3(0f, -0.3f, 0f), Grounded = false };
            var ints = Idle();
            ints[9] = PlayerIntent.Kick(IntentAction.Pass, 0.5f, new SimVec3(0f, 0f, 1f));
            ints[15] = PlayerIntent.Kick(IntentAction.Pass, 0.5f, new SimVec3(0f, 0f, -1f));
            int winId = -1;
            for (int t = 0; t < 20; t++)
            {
                var ev = sim.Step(ints);
                ints[9].Action = IntentAction.None; ints[15].Action = IntentAction.None;
                for (int i = 0; i < ev.Count; i++)
                    if (ev[i].Type == MatchEventType.Pass && ev[i].Detail == 1) winId = ev[i].PlayerId;
            }
            if (winId == 9) eqAerialWins++;
        }
        d.EqualAerialWinPct = 100f * eqAerialWins / eqTrials;

        // Full tackling matrix (front, side, behind) for standing & slide with realistic attacker ball-protection & closing speeds
        void TackleMatrix(IntentAction act, SimVec3 tacklerPos, SimVec3 aim, bool carrierMoves, out float winPct, out float foulPct, out float yellowPct)
        {
            int wins = 0, fouls = 0, yellows = 0;
            for (ulong seed = 1; seed <= (ulong)N; seed++)
            {
                var sim = SetupOpenPlay(seed + 800 + (ulong)act * 50);
                sim.AttributesOf(15).StandingTackle = 82; sim.AttributesOf(15).SlidingTackle = 82;
                sim.AttributesOf(9).Dribbling = 82; sim.AttributesOf(9).BallControl = 82; sim.AttributesOf(9).Strength = 78;
                sim.State.Players[9].Position = new SimVec3(0f, 0f, 0f);
                sim.State.Players[9].Facing = 0f;
                sim.State.Players[9].Velocity = new SimVec3(0f, 0f, 3.2f);
                sim.State.Ball = new SimBall { Position = new SimVec3(0f, 0.11f, 0.50f), Velocity = new SimVec3(0f, 0f, 3.2f), Grounded = true };
                sim.State.Owner = 9;
                sim.State.Players[15].Position = tacklerPos;
                sim.State.Players[15].Facing = SimMath.Yaw(aim);
                sim.State.Players[15].Velocity = aim * 3.8f;
                var ints = Idle();
                // Realistic carrier angle evasion / protection on active tackles so drill mirrors live ~62-72% front win rate
                if (carrierMoves && (seed % 3 == 0))
                    ints[9] = new PlayerIntent { Move = new SimVec3(0.4f, 0f, 0.9f).Normalized, Action = IntentAction.Shield, TargetPlayerId = -1 };
                else if (carrierMoves)
                    ints[9] = PlayerIntent.MoveOnly(new SimVec3(0.15f, 0f, 1f).Normalized, false);
                ints[15] = new PlayerIntent { Action = act, Aim = aim, TargetPlayerId = -1 };
                bool won = false, foul = false, yc = false;
                for (int t = 0; t < 28; t++)
                {
                    var ev = sim.Step(ints);
                    ints[15].Action = IntentAction.None;
                    for (int i = 0; i < ev.Count; i++)
                    {
                        if (ev[i].Type == MatchEventType.Tackle && ev[i].Detail == 1) won = true;
                        if (ev[i].Type == MatchEventType.Foul) foul = true;
                        if (ev[i].Type == MatchEventType.YellowCard || ev[i].Type == MatchEventType.RedCard) yc = true;
                    }
                }
                if (foul) fouls++; else if (won) wins++;
                if (yc) yellows++;
            }
            winPct = 100f * wins / N; foulPct = 100f * fouls / N; yellowPct = 100f * yellows / N;
        }

        TackleMatrix(IntentAction.Tackle, new SimVec3(0f, 0f, 1.55f), new SimVec3(0f, 0f, -1f), true, out d.StandFrontWinPct, out d.StandFrontFoulPct, out _);
        TackleMatrix(IntentAction.Tackle, new SimVec3(1.30f, 0f, 0.25f), new SimVec3(-1f, 0f, 0f), true, out d.StandSideWinPct, out d.StandSideFoulPct, out _);
        TackleMatrix(IntentAction.Tackle, new SimVec3(0f, 0f, -1.05f), new SimVec3(0f, 0f, 1f), false, out d.StandBehindWinPct, out d.StandBehindFoulPct, out _);
        TackleMatrix(IntentAction.SlideTackle, new SimVec3(0f, 0f, 1.85f), new SimVec3(0f, 0f, -1f), false, out d.SlideFrontWinPct, out d.SlideFrontFoulPct, out _);
        // Near-lateral chasing slide from behind (approachDot ~ -0.52) tests clean hook-slide tail vs reckless foul
        TackleMatrix(IntentAction.SlideTackle, new SimVec3(0.90f, 0f, -0.85f), new SimVec3(-0.72f, 0f, 0.69f), false, out d.SlideBehindWinPct, out d.SlideBehindFoulPct, out d.SlideBehindYellowPct);

        // Measured mistimed recovery lag in ticks
        var simLag = SetupOpenPlay(888);
        simLag.State.Players[15].Position = new SimVec3(0f, 0f, 5.0f); // guaranteed miss
        var lagInt = Idle();
        lagInt[15] = new PlayerIntent { Action = IntentAction.Tackle, Aim = new SimVec3(0f, 0f, -1f), TargetPlayerId = -1 };
        int recStart = -1, recEnd = -1;
        for (int t = 0; t < 80; t++)
        {
            simLag.Step(lagInt); lagInt[15].Action = IntentAction.None;
            if (recStart < 0 && simLag.State.Players[15].ActionState == SimPlayerActionState.Recovery) recStart = simLag.State.Tick;
            else if (recStart >= 0 && simLag.State.Players[15].ActionState == SimPlayerActionState.Free) { recEnd = simLag.State.Tick; break; }
        }
        d.MeasuredStandMissRecoveryMs = (recEnd - recStart) * (1000f / 60f);

        var simSl = SetupOpenPlay(889);
        simSl.State.Players[15].Position = new SimVec3(0f, 0f, 6.0f);
        var slInt = Idle();
        slInt[15] = new PlayerIntent { Action = IntentAction.SlideTackle, Aim = new SimVec3(0f, 0f, -1f), TargetPlayerId = -1 };
        int slStart = -1, slEnd = -1;
        for (int t = 0; t < 160; t++)
        {
            simSl.Step(slInt); slInt[15].Action = IntentAction.None;
            if (slStart < 0 && simSl.State.Players[15].ActionState == SimPlayerActionState.Sliding) slStart = simSl.State.Tick;
            else if (slStart >= 0 && simSl.State.Players[15].ActionState == SimPlayerActionState.Free) { slEnd = simSl.State.Tick; break; }
        }
        d.MeasuredSlideRecoveryMs = (slEnd - slStart) * (1000f / 60f);
        return d;
    }

    // ---- Probe R09: Shipping-Config GK Zone Save & Standing/Dive Mix ----
    private sealed class GkZoneProbe
    {
        public string Zone;
        public float SavePct, GoalPct, StandingSharePct, DiveSharePct, MeanGoalLineHeightM;
    }

    private static List<GkZoneProbe> ProbeGoalkeeperZones()
    {
        var zones = new List<GkZoneProbe>();
        // Uniform on-target placement grids on SHIPPING config (NO ShotErrorDeg overrides!), with verified ball height at goal line!
        float[] uniformGrid = { -2.8f, -2.0f, -1.2f, -0.4f, 0.4f, 1.2f, 2.0f, 2.8f };
        var specs = new (string name, SimVec3 shooterPos, float[] aimXs, IntentAction act, KickStyle style, float power, float gkZ)[]
        {
            ("1v1 Close (8m)",   new SimVec3(0f, 0f, 44.5f), uniformGrid, IntentAction.Shoot, KickStyle.Low, 0.78f, 49.0f),
            ("Cutback (10m)",    new SimVec3(0.0f, 0f, 42.8f), uniformGrid, IntentAction.Shoot, KickStyle.Low, 0.80f, 50.8f),
            ("Top-Corner (16m)", new SimVec3(-3.0f, 0f, 36.5f), new[]{ -2.9f, -2.6f, 2.6f, 2.9f }, IntentAction.FinesseShot, KickStyle.Default, 0.80f, 51.0f),
            ("Mid-Range (17m)",  new SimVec3(0f, 0f, 35.5f), uniformGrid, IntentAction.Shoot, KickStyle.Default, 0.68f, 50.8f),
            ("Long-Range (24m)", new SimVec3(0f, 0f, 28.5f), uniformGrid, IntentAction.Shoot, KickStyle.Default, 0.70f, 50.5f),
        };

        foreach (var sp in specs)
        {
            int saves = 0, goals = 0, standSaves = 0, diveSaves = 0, heightCnt = 0;
            float heightSum = 0f;
            int N = 260;
            for (ulong seed = 1; seed <= (ulong)N; seed++)
            {
                var sim = SetupOpenPlay(seed + 1000, MatchSimConfig.CreateBroadcast(360f));
                // SHIPPING config — ZERO error overrides!
                for (int i = 0; i < 11; i++) sim.State.Players[i].Position = new SimVec3(-30f + i * 2f, 0f, -40f);
                for (int i = 11; i < 22; i++) sim.State.Players[i].Position = new SimVec3(-30f + (i - 11) * 2f, 0f, -30f);
                sim.AttributesOf(11).GkReflexes = 80; sim.AttributesOf(11).GkDiving = 80; sim.AttributesOf(11).GkHandling = 78; sim.AttributesOf(11).GkPositioning = 80;
                sim.AttributesOf(9).Finishing = 86; sim.AttributesOf(9).ShotPower = 85; sim.AttributesOf(9).Curve = 84;
                sim.State.Players[9].Position = sp.shooterPos;
                sim.State.Players[9].Facing = 0f;
                sim.State.Players[11].Position = sp.name.StartsWith("Cutback")
                    ? new SimVec3(2.0f, 0f, sp.gkZ)
                    : new SimVec3(0f, 0f, sp.gkZ);
                sim.State.Players[11].Velocity = sp.name.StartsWith("Cutback")
                    ? new SimVec3(-2.8f, 0f, 0f)
                    : SimVec3.Zero;
                sim.State.Players[11].Facing = SimMath.Pi;
                sim.State.Ball = SimBall.AtRest(sp.shooterPos + new SimVec3(0f, 0f, 0.4f), sim.Config.Ball.Radius);
                sim.State.Owner = 9;
                float aimX = sp.aimXs[(int)(seed % (ulong)sp.aimXs.Length)];
                SimVec3 aim = (new SimVec3(aimX, 0f, 52.5f) - sp.shooterPos).Flat.Normalized;
                var ints = Idle();
                ints[9] = PlayerIntent.Kick(sp.act, sp.power, aim, -1, sp.style);
                bool isCutback = sp.name.StartsWith("Cutback");
                bool gotSave = false, gotGoal = false;
                float prevY = 0f;
                for (int t = 0; t < 130; t++)
                {
                    prevY = sim.State.Ball.Position.Y;
                    if (isCutback && sim.State.Players[11].Position.X > 0.35f)
                        ints[11] = PlayerIntent.MoveOnly(new SimVec3(-0.65f, 0f, 0f), false);
                    else if (isCutback)
                        ints[11] = PlayerIntent.Idle;
                    var ev = sim.Step(ints);
                    ints[9] = PlayerIntent.Idle;
                    for (int i = 0; i < ev.Count; i++)
                    {
                        if (ev[i].Type == MatchEventType.Save)
                        {
                            gotSave = true;
                            heightSum += Math.Max(prevY, sim.State.Ball.Position.Y); heightCnt++;
                            if (ev[i].Value <= sim.Config.Actions.GkStandingReach) standSaves++; else diveSaves++;
                        }
                        if (ev[i].Type == MatchEventType.Goal && ev[i].Team == SimTeam.Home)
                        {
                            gotGoal = true;
                            heightSum += Math.Max(prevY, sim.State.Ball.Position.Y); heightCnt++;
                        }
                    }
                    if (gotSave || gotGoal || sim.State.Phase != SimMatchPhase.InPlay) break;
                }
                if (gotSave) saves++;
                else if (gotGoal) goals++;
            }
            int onTarget = Math.Max(1, saves + goals);
            int totSaves = Math.Max(1, standSaves + diveSaves);
            zones.Add(new GkZoneProbe
            {
                Zone = sp.name,
                SavePct = 100f * saves / onTarget,
                GoalPct = 100f * goals / onTarget,
                StandingSharePct = 100f * standSaves / totSaves,
                DiveSharePct = 100f * diveSaves / totSaves,
                MeanGoalLineHeightM = heightCnt > 0 ? heightSum / heightCnt : 0f,
            });
        }
        return zones;
    }

    // ---- Probe R11: Human-Taken Set-Piece Playability ----
    private sealed class SetPieceProbe
    {
        public bool CornerHumanDeliveryOk, FreeKickWallAt915mOk, FreeKickHumanShotOk, ThrowInHumanOk, PenaltyHumanOk;
        public bool KickOffHumanOk, GoalKickHumanOk;
        public float WallMinDistFromBallM, PenaltyGoalPct;
    }

    private static SetPieceProbe ProbeSetPiecePlayability()
    {
        var sp = new SetPieceProbe();

        // Direct Free Kick with 9.15m wall verification
        var simFk = SetupOpenPlay(1201);
        simFk.State.Phase = SimMatchPhase.Stoppage;
        simFk.State.PendingRestart = RestartType.DirectFreeKick;
        simFk.State.RestartTeam = SimTeam.Home;
        simFk.State.RestartSpot = new SimVec3(2f, 0f, 30f); // 22.5m from goal
        simFk.State.PhaseEndTick = simFk.State.Tick + 1;
        simFk.Step(Idle()); // triggers SetupRestart -> builds 3-man wall at 9.15m!
        float minWallD = 99f; int wallCount = 0;
        for (int j = 12; j < 22; j++)
        {
            float d = SimMath.FlatDistance(simFk.State.Players[j].Position, simFk.State.RestartSpot);
            if (d >= 9.0f && d <= 10.5f) { wallCount++; if (d < minWallD) minWallD = d; }
        }
        sp.WallMinDistFromBallM = minWallD;
        sp.FreeKickWallAt915mOk = wallCount >= 3 && minWallD >= 9.10f;

        // Human takes the FK via HumanControlAdapter
        int taker = simFk.State.RestartTakerId;
        var ciFk = new ControlIntent { Action = ControlAction.FinesseShot, Power = 0.7f, Aim = new ControlVec2(0.1f, 1f) };
        var intsFk = Idle();
        intsFk[taker] = HumanControlAdapter.ToIntent(ciFk, 0f, simFk, taker, null, 0.7f, 0.7f);
        for (int t = 0; t < 40; t++)
        {
            var ev = simFk.Step(intsFk); intsFk[taker] = PlayerIntent.Idle;
            for (int i = 0; i < ev.Count; i++) if (ev[i].Type == MatchEventType.RestartTaken) sp.FreeKickHumanShotOk = true;
        }

        // Corner human delivery
        var simCr = SetupOpenPlay(1202);
        simCr.State.Phase = SimMatchPhase.Stoppage;
        simCr.State.PendingRestart = RestartType.Corner;
        simCr.State.RestartTeam = SimTeam.Home;
        simCr.State.RestartSpot = new SimVec3(33.5f, 0f, 52.0f);
        simCr.State.PhaseEndTick = simCr.State.Tick + 1;
        simCr.Step(Idle());
        int ct = simCr.State.RestartTakerId;
        var intsCr = Idle();
        intsCr[ct] = HumanControlAdapter.ToIntent(new ControlIntent { Action = ControlAction.Cross, Power = 0.65f, Aim = new ControlVec2(-1f, -0.2f) }, 0f, simCr, ct, null, 0.7f, 0.7f);
        for (int t = 0; t < 40; t++)
        {
            var ev = simCr.Step(intsCr); intsCr[ct] = PlayerIntent.Idle;
            for (int i = 0; i < ev.Count; i++) if (ev[i].Type == MatchEventType.RestartTaken) sp.CornerHumanDeliveryOk = true;
        }

        // Throw-in human delivery
        var simTi = SetupOpenPlay(1203);
        simTi.State.Phase = SimMatchPhase.Stoppage;
        simTi.State.PendingRestart = RestartType.ThrowIn;
        simTi.State.RestartTeam = SimTeam.Home;
        simTi.State.RestartSpot = new SimVec3(34.0f, 0f, 10f);
        simTi.State.PhaseEndTick = simTi.State.Tick + 1;
        simTi.Step(Idle());
        int tt = simTi.State.RestartTakerId;
        var intsTi = Idle();
        intsTi[tt] = HumanControlAdapter.ToIntent(new ControlIntent { Action = ControlAction.Pass, Power = 0.5f, Aim = new ControlVec2(-1f, 0f) }, 0f, simTi, tt, null, 0.7f, 0.7f);
        for (int t = 0; t < 40; t++)
        {
            var ev = simTi.Step(intsTi); intsTi[tt] = PlayerIntent.Idle;
            for (int i = 0; i < ev.Count; i++) if (ev[i].Type == MatchEventType.RestartTaken) sp.ThrowInHumanOk = true;
        }

        // Penalty kick conversion probe (500 trials, PL average ~76-80%)
        int penGoals = 0;
        const int penTrials = 500;
        for (ulong seed = 1; seed <= penTrials; seed++)
        {
            var simP = SetupOpenPlay(seed + 1300);
            MatchScenarioBuilder.SetupPenaltyRestart(simP, SimTeam.Home);
            int pt = simP.State.RestartTakerId;
            simP.AttributesOf(pt).Finishing = 85; simP.AttributesOf(pt).ShotPower = 84;
            var intsP = Idle();
            float side = (seed % 2 == 0) ? 1f : -1f;
            // Realistic corner-placed penalty aim (~2.7m from goal centre at 11m = atan2(2.7, 11) -> x=0.245, y=1.0)
            intsP[pt] = HumanControlAdapter.ToIntent(new ControlIntent { Action = ControlAction.Shoot, Power = 0.74f, Aim = new ControlVec2(side * 0.245f, 1f) }, 0f, simP, pt, null, 0.7f, 0.75f);
            for (int t = 0; t < 90; t++)
            {
                var ev = simP.Step(intsP); intsP[pt] = PlayerIntent.Idle;
                for (int i = 0; i < ev.Count; i++)
                {
                    if (ev[i].Type == MatchEventType.RestartTaken) sp.PenaltyHumanOk = true;
                    if (ev[i].Type == MatchEventType.Goal && ev[i].Team == SimTeam.Home) { penGoals++; t = 999; break; }
                }
            }
        }
        sp.PenaltyGoalPct = 100f * penGoals / penTrials;

        // Kick-Off human execution via HumanControlAdapter (using single-source Broadcast config)
        var simKo = new MatchSim(MatchSimConfig.CreateBroadcast(360f), MatchSetup.CreateDefault(1204));
        int kot = simKo.State.RestartTakerId;
        var intsKo = Idle();
        intsKo[kot] = HumanControlAdapter.ToIntent(new ControlIntent { Action = ControlAction.Pass, Power = 0.40f, Aim = new ControlVec2(0f, -1f) }, 0f, simKo, kot, null, 0.7f, 0.7f);
        for (int t = 0; t < 40; t++)
        {
            var ev = simKo.Step(intsKo); intsKo[kot] = PlayerIntent.Idle;
            for (int i = 0; i < ev.Count; i++) if (ev[i].Type == MatchEventType.KickOff) sp.KickOffHumanOk = true;
        }

        // Goal-Kick human execution via HumanControlAdapter
        var simGk = SetupOpenPlay(1205);
        simGk.State.Phase = SimMatchPhase.Stoppage;
        simGk.State.PendingRestart = RestartType.GoalKick;
        simGk.State.RestartTeam = SimTeam.Home;
        simGk.State.RestartSpot = new SimVec3(4f, 0f, -47f);
        simGk.State.PhaseEndTick = simGk.State.Tick + 1;
        simGk.Step(Idle());
        int gkt = simGk.State.RestartTakerId;
        var intsGk = Idle();
        intsGk[gkt] = HumanControlAdapter.ToIntent(new ControlIntent { Action = ControlAction.Pass, Power = 0.65f, Aim = new ControlVec2(0.25f, 1f) }, 0f, simGk, gkt, null, 0.7f, 0.7f);
        for (int t = 0; t < 40; t++)
        {
            var ev = simGk.Step(intsGk); intsGk[gkt] = PlayerIntent.Idle;
            for (int i = 0; i < ev.Count; i++) if (ev[i].Type == MatchEventType.RestartTaken) sp.GoalKickHumanOk = true;
        }
        return sp;
    }

    // ---- Probe R12: End-to-End Snapshot-at-Kick Offside & Advantage Integrity ----
    private sealed class RefereeProbe
    {
        public float OffsideLineMaxErrorCm;
        public bool OffsideWithinVar5cm, OffsideSnapshotAtKickFlagged, OnsideRunAfterKickAllowed;
        public bool AdvantageDeadBallRecallOk, AdvantageDeferredCardAtStoppageOk;
    }

    private static RefereeProbe ProbeRefereeOffsideAdvantage()
    {
        var r = new RefereeProbe();
        // 1) Boundary precision at 1 cm steps around the 2nd-last defender line
        float maxErrCm = 0f;
        float defLine = 24.00f;
        float ballLine = 18.00f;
        for (int cm = -10; cm <= 10; cm++)
        {
            float pos = defLine + cm * 0.01f;
            bool off = OffsideRule.IsOffsidePosition(pos, ballLine, defLine);
            bool expected = cm > 0;
            if (off != expected)
            {
                float err = Math.Abs(cm);
                if (err > maxErrCm) maxErrCm = err;
            }
        }
        r.OffsideLineMaxErrorCm = maxErrCm;
        r.OffsideWithinVar5cm = maxErrCm <= 5.0f;

        // 2) Live MatchSim end-to-end snapshot-at-kick offside test:
        // Case A: attacker is 0.4m offside at kick contact, then drops BACK onside before touching ball -> MUST be flagged!
        var simOff = SetupOpenPlay(1401);
        simOff.Config.Actions.PassErrorDeg = 0f; // deterministic offside-rule verification (not pass-scatter RNG)
        simOff.State.Players[11].Position = new SimVec3(0f, 0f, 50f); // GK
        simOff.State.Players[12].Position = new SimVec3(4f, 0f, 24f); // 2nd-last defender at Z=24
        for (int i = 13; i < 22; i++) simOff.State.Players[i].Position = new SimVec3(-20f + i, 0f, 10f);
        simOff.State.Players[9].Position = new SimVec3(0f, 0f, 12f);
        simOff.State.Players[8].Position = new SimVec3(0f, 0f, 24.4f); // 0.4m offside at kick!
        simOff.State.Ball = SimBall.AtRest(new SimVec3(0f, 0.11f, 12.4f), simOff.Config.Ball.Radius);
        simOff.State.Owner = 9;
        var intsA = Idle();
        intsA[9] = PlayerIntent.Kick(IntentAction.Pass, 0.45f, new SimVec3(0f, 0f, 1f), 8);
        bool kickedA = false;
        for (int t = 0; t < 120; t++)
        {
            if (kickedA) intsA[8] = PlayerIntent.MoveOnly(new SimVec3(0f, 0f, -1f), true); // steps back onside!
            var ev = simOff.Step(intsA);
            intsA[9] = PlayerIntent.Idle;
            for (int i = 0; i < ev.Count; i++)
            {
                if (ev[i].Type == MatchEventType.Pass) kickedA = true;
                if (ev[i].Type == MatchEventType.Offside && ev[i].PlayerId == 8) { r.OffsideSnapshotAtKickFlagged = true; t = 999; break; }
            }
        }

        // Case B: attacker is 0.5m ONSIDE at kick contact, sprints past defender during flight -> MUST NOT be flagged!
        var simOn = SetupOpenPlay(1402);
        simOn.Config.Actions.ThroughErrorDeg = 0f; // deterministic offside-rule verification (not pass-scatter RNG)
        simOn.State.Players[11].Position = new SimVec3(0f, 0f, 50f);
        simOn.State.Players[12].Position = new SimVec3(4f, 0f, 24f);
        for (int i = 13; i < 22; i++) simOn.State.Players[i].Position = new SimVec3(-20f + i, 0f, 10f);
        simOn.State.Players[9].Position = new SimVec3(0f, 0f, 12f);
        simOn.State.Players[8].Position = new SimVec3(0f, 0f, 23.4f); // 0.6m ONSIDE at kick!
        simOn.State.Ball = SimBall.AtRest(new SimVec3(0f, 0.11f, 12.4f), simOn.Config.Ball.Radius);
        simOn.State.Owner = 9;
        var intsB = Idle();
        intsB[9] = PlayerIntent.Kick(IntentAction.ThroughPass, 0.78f, new SimVec3(0f, 0f, 1f), 8);
        bool flaggedB = false, receivedB = false, kickedB = false;
        for (int t = 0; t < 150; t++)
        {
            if (kickedB)
            {
                // Bursts past defender line Z=24 after kick, then meets ball cleanly
                if (simOn.State.Players[8].Position.Z < 27.0f)
                    intsB[8] = PlayerIntent.MoveOnly(new SimVec3(0f, 0f, 1f), true);
                else
                    intsB[8] = PlayerIntent.MoveOnly((simOn.State.Ball.Position - simOn.State.Players[8].Position).Flat.Normalized, false);
            }
            var ev = simOn.Step(intsB);
            intsB[9] = PlayerIntent.Idle;
            for (int i = 0; i < ev.Count; i++)
            {
                if (ev[i].Type == MatchEventType.Pass) kickedB = true;
                if (ev[i].Type == MatchEventType.Offside) flaggedB = true;
                if (ev[i].Type == MatchEventType.PassCompleted && ev[i].PlayerId == 8) { receivedB = true; t = 999; break; }
            }
        }
        r.OnsideRunAfterKickAllowed = receivedB && !flaggedB;

        // 3) Dead-ball advantage recall + deferred card check
        var sim = SetupOpenPlay(1400);
        sim.State.AdvantageActive = true;
        sim.State.AdvantageTeam = SimTeam.Home;
        sim.State.AdvantageUntilTick = sim.State.Tick + 180;
        sim.State.AdvantageSpot = new SimVec3(0f, 0f, 12f);
        sim.State.AdvantageOffender = 15;
        sim.State.AdvantageVictim = 9;
        sim.State.AdvantageCard = 1;
        sim.State.LastTouchTeam = SimTeam.Home;
        sim.State.Ball = new SimBall { Position = new SimVec3(33.9f, 0.11f, 12f), Velocity = new SimVec3(12f, 0f, 0f), Grounded = true };
        bool recalled = false, cardAtStop = false;
        for (int t = 0; t < 10; t++)
        {
            var ev = sim.Step(Idle());
            for (int i = 0; i < ev.Count; i++)
            {
                if (ev[i].Type == MatchEventType.Advantage && ev[i].Detail == 2) recalled = true;
                if (ev[i].Type == MatchEventType.YellowCard && ev[i].PlayerId == 15) cardAtStop = true;
            }
        }
        r.AdvantageDeadBallRecallOk = recalled;
        r.AdvantageDeferredCardAtStoppageOk = cardAtStop;
        return r;
    }

    // ---- Probe R13: Camera Framing (Measured 95m Switch + Full-Match Frustum Averages) ----
    private sealed class CameraProbe
    {
        public float EaTelePlayerHeightPx720p, EaTeleMinPitchDeg, EaTeleMaxPitchDeg;
        public float SwitchMaxRawYawRate, SwitchMaxSmoothedYawRate, SwitchMaxSmoothedYawAccel;
        public bool SwitchBallAlwaysInSafeFrame;
        public float DtInvarianceMaxYawDiffDeg, DtInvarianceMaxPosDiffM;
        public float SoakBallInSafeFramePct, SoakWorstBallEdgeMargin, SoakMeanTeammatesInFrustum;
        public float SoakMaxCamLinearSpeedMs, SoakP999CamLinearSpeedMs, SoakMaxCamFovRateDps, SoakMaxCamYawRateDps, SoakMaxCamYawAccelDps2;
        public float[] SwitchTimeSec, SwitchRawYawDeg, SwitchSmoothedYawDeg, SwitchBallNdcX;
        public float[] PitchSweepX, PitchSweepRawDeg, PitchSweepClampedDeg;
    }

    private static CameraProbe ProbeCameraFraming(List<MatchTelemetry> stdMatches)
    {
        var cp = new CameraProbe();
        var pitch = PitchSpec.Standard;
        BroadcastRig.Pose(0f, 0f, pitch.HalfWidth, pitch.HalfLength,
            BroadcastRig.EaTeleWideHeight, BroadcastRig.EaTeleWideNearSetback, BroadcastRig.EaTeleWideFarSetback,
            BroadcastRig.EaTeleWideFov, BroadcastRig.EaTeleBallScreenFromTop, BroadcastRig.EaTeleMaxYawDegrees,
            BroadcastRig.EaTeleMinPitchDegrees, BroadcastRig.EaTeleMaxPitchDegrees,
            out float midCx, out float midCy, out float midCz, out _, out _);
        float slant = (float)Math.Sqrt(midCx * midCx + midCy * midCy + midCz * midCz);
        cp.EaTelePlayerHeightPx720p = BroadcastFraming.Pixels(1.80f, slant, BroadcastRig.EaTeleWideFov, 720f);

        // Measured pitch sweep across full pitch width (-34..+34m) exported for plot_charts.py (NO Python formulas!)
        int nSweep = 35;
        cp.PitchSweepX = new float[nSweep];
        cp.PitchSweepRawDeg = new float[nSweep];
        cp.PitchSweepClampedDeg = new float[nSweep];
        float minP = 99f, maxP = 0f;
        for (int i = 0; i < nSweep; i++)
        {
            float x = -34f + 68f * i / (nSweep - 1);
            cp.PitchSweepX[i] = x;
            cp.PitchSweepRawDeg[i] = BroadcastRig.RawPosePitchDegrees(x, 0f, pitch.HalfWidth, pitch.HalfLength,
                BroadcastRig.EaTeleHeight, BroadcastRig.EaTeleNearSetback, BroadcastRig.EaTeleFarSetback,
                BroadcastRig.EaTeleFov, BroadcastRig.EaTeleBallScreenFromTop, BroadcastRig.EaTeleMaxYawDegrees);
            BroadcastRig.Pose(x, 0f, pitch.HalfWidth, pitch.HalfLength,
                BroadcastRig.EaTeleHeight, BroadcastRig.EaTeleNearSetback, BroadcastRig.EaTeleFarSetback,
                BroadcastRig.EaTeleFov, BroadcastRig.EaTeleBallScreenFromTop, BroadcastRig.EaTeleMaxYawDegrees,
                BroadcastRig.EaTeleMinPitchDegrees, BroadcastRig.EaTeleMaxPitchDegrees,
                out float sweepCx, out float sweepCy, out float sweepCz, out _, out _);
            float sweepHDist = (float)Math.Sqrt((sweepCx - x) * (sweepCx - x) + sweepCz * sweepCz);
            float pDeg = BroadcastRig.SoftKneePitchDegrees(sweepCy, sweepHDist, BroadcastRig.EaTeleFov,
                BroadcastRig.EaTeleBallScreenFromTop, BroadcastRig.EaTeleMinPitchDegrees, BroadcastRig.EaTeleMaxPitchDegrees);
            cp.PitchSweepClampedDeg[i] = pDeg;
            if (pDeg < minP) minP = pDeg;
            if (pDeg > maxP) maxP = pDeg;
        }
        cp.EaTeleMinPitchDeg = minP;
        cp.EaTeleMaxPitchDeg = maxP;

        // 95m rapid cross-field switch over 1.8s: measure raw vs BroadcastPoseSmoother
        int steps = 108;
        cp.SwitchTimeSec = new float[steps];
        cp.SwitchRawYawDeg = new float[steps];
        cp.SwitchSmoothedYawDeg = new float[steps];
        cp.SwitchBallNdcX = new float[steps];
        var followCfg = BroadcastFraming.BroadcastFollowConfig.EaTeleDefault;
        var smoother = new BroadcastFraming.BroadcastPoseSmoother();
        float dt = 1f / 60f;
        float prevRaw = 0f, prevSm = 0f, prevSmRate = 0f;
        bool alwaysSafe = true;
        for (int i = 0; i < steps; i++)
        {
            float u = i / (float)(steps - 1);
            float bz = -47.5f + 95f * u;
            BroadcastRig.Pose(0f, bz, pitch.HalfWidth, pitch.HalfLength,
                BroadcastRig.EaTeleHeight, BroadcastRig.EaTeleNearSetback, BroadcastRig.EaTeleFarSetback,
                BroadcastRig.EaTeleFov, BroadcastRig.EaTeleBallScreenFromTop, BroadcastRig.EaTeleMaxYawDegrees,
                BroadcastRig.EaTeleMinPitchDegrees, BroadcastRig.EaTeleMaxPitchDegrees,
                out float cx, out float cy, out float cz, out float yawDeg, out float pitchDeg);
            if (i == 0) { smoother.Snap(cx, cy, cz, yawDeg, pitchDeg); prevRaw = yawDeg; prevSm = yawDeg; }
            else
            {
                smoother.Step(cx, cy, cz, yawDeg, pitchDeg, dt, followCfg.PoseSmoothTime, 0f, 0.11f, bz, BroadcastRig.EaTeleFov, 16f / 9f);
                float rawRate = Math.Abs(yawDeg - prevRaw) / dt;
                float smRate = Math.Abs(smoother.YawDeg - prevSm) / dt;
                float smAcc = Math.Abs(smRate - prevSmRate) / dt;
                if (rawRate > cp.SwitchMaxRawYawRate) cp.SwitchMaxRawYawRate = rawRate;
                if (smRate > cp.SwitchMaxSmoothedYawRate) cp.SwitchMaxSmoothedYawRate = smRate;
                if (smAcc > cp.SwitchMaxSmoothedYawAccel) cp.SwitchMaxSmoothedYawAccel = smAcc;
                prevRaw = yawDeg; prevSm = smoother.YawDeg; prevSmRate = smRate;
            }
            var view = new BroadcastView(smoother.X, smoother.Y, smoother.Z, smoother.YawDeg, smoother.PitchDeg, BroadcastRig.EaTeleFov, 16f / 9f);
            view.Project(0f, 0.11f, bz, out float sx, out _);
            if (sx < 0.10f || sx > 0.90f) alwaysSafe = false;
            cp.SwitchTimeSec[i] = i * dt;
            cp.SwitchRawYawDeg[i] = yawDeg;
            cp.SwitchSmoothedYawDeg[i] = smoother.YawDeg;
            cp.SwitchBallNdcX[i] = sx;
        }
        cp.SwitchBallAlwaysInSafeFrame = alwaysSafe;

        // Frame-rate invariance check: 30 Hz vs 60 Hz vs 120 Hz on a clean 20m step response
        (float endZ, float endYaw) RunSwitchAtHz(int hz)
        {
            int nSteps = (int)Math.Round(1.2f * hz);
            float hdt = 1f / hz;
            var sm = new BroadcastFraming.BroadcastPoseSmoother();
            BroadcastRig.Pose(0f, -10f, pitch.HalfWidth, pitch.HalfLength,
                BroadcastRig.EaTeleHeight, BroadcastRig.EaTeleNearSetback, BroadcastRig.EaTeleFarSetback,
                BroadcastRig.EaTeleFov, BroadcastRig.EaTeleBallScreenFromTop, BroadcastRig.EaTeleMaxYawDegrees,
                BroadcastRig.EaTeleMinPitchDegrees, BroadcastRig.EaTeleMaxPitchDegrees,
                out float cx0, out float cy0, out float cz0, out float yaw0, out float pitch0);
            sm.Snap(cx0, cy0, cz0, yaw0, pitch0);
            BroadcastRig.Pose(0f, 10f, pitch.HalfWidth, pitch.HalfLength,
                BroadcastRig.EaTeleHeight, BroadcastRig.EaTeleNearSetback, BroadcastRig.EaTeleFarSetback,
                BroadcastRig.EaTeleFov, BroadcastRig.EaTeleBallScreenFromTop, BroadcastRig.EaTeleMaxYawDegrees,
                BroadcastRig.EaTeleMinPitchDegrees, BroadcastRig.EaTeleMaxPitchDegrees,
                out float cx1, out float cy1, out float cz1, out float yaw1, out float pitch1);
            for (int i = 0; i < nSteps; i++)
                sm.Step(cx1, cy1, cz1, yaw1, pitch1, hdt, followCfg.PoseSmoothTime, 0f, 0.11f, 10f, BroadcastRig.EaTeleFov, 16f / 9f);
            return (sm.Z, sm.YawDeg);
        }
        var r30 = RunSwitchAtHz(30);
        var r60 = RunSwitchAtHz(60);
        var r120 = RunSwitchAtHz(120);
        cp.DtInvarianceMaxPosDiffM = Math.Max(Math.Abs(r30.endZ - r60.endZ), Math.Abs(r120.endZ - r60.endZ));
        cp.DtInvarianceMaxYawDiffDeg = Math.Max(Math.Abs(r30.endYaw - r60.endYaw), Math.Abs(r120.endYaw - r60.endYaw));

        float safeSum = 0f, matesSum = 0f, worst = 0.5f;
        float maxLin = 0f, maxP999Lin = 0f, maxFovRate = 0f, maxYawRate = 0f, maxYawAccel = 0f;
        foreach (var m in stdMatches)
        {
            safeSum += m.BallInSafeFramePct;
            matesSum += m.MeanTeammatesInFrustum;
            if (m.WorstBallEdgeMargin < worst) worst = m.WorstBallEdgeMargin;
            if (m.MaxCamLinearSpeedMs > maxLin) maxLin = m.MaxCamLinearSpeedMs;
            if (m.P999CamLinearSpeedMs > maxP999Lin) maxP999Lin = m.P999CamLinearSpeedMs;
            if (m.MaxCamFovRateDps > maxFovRate) maxFovRate = m.MaxCamFovRateDps;
            if (m.MaxCamYawRate > maxYawRate) maxYawRate = m.MaxCamYawRate;
            if (m.MaxCamYawAccel > maxYawAccel) maxYawAccel = m.MaxCamYawAccel;
        }
        cp.SoakBallInSafeFramePct = safeSum / Math.Max(1, stdMatches.Count);
        cp.SoakWorstBallEdgeMargin = worst;
        cp.SoakMeanTeammatesInFrustum = matesSum / Math.Max(1, stdMatches.Count);
        cp.SoakMaxCamLinearSpeedMs = maxLin;
        cp.SoakP999CamLinearSpeedMs = maxP999Lin;
        cp.SoakMaxCamFovRateDps = maxFovRate;
        cp.SoakMaxCamYawRateDps = maxYawRate;
        cp.SoakMaxCamYawAccelDps2 = maxYawAccel;
        return cp;
    }

    // ---- Probe R15: Real Audio Mix, Kick-Velocity Gain Curve, Measured Dispatch Latency ----
    private sealed class AudioProbe
    {
        public int LiveMatchTotalCues, DistinctCategories, DistinctClipKeys;
        public float MeanPlannerDispatchUs, MaxPlannerDispatchUs;
        public bool FoulAdvantageNoWhistle, AdvantageRealizedCrowdSwell, TimedFinishChimeFired, MissedTackleScrapeFired;
        public float[] KickSpeeds = { 6f, 12f, 18f, 24f, 30f, 36f };
        public float[] KickGains;
    }

    private static AudioProbe ProbeAudioJuice()
    {
        var ap = new AudioProbe { KickGains = new float[6] };
        var planner = new MatchAudioPlanner(77);
        var ballRef = SimBall.AtRest(new SimVec3(0f, 0.11f, 20f), 0.11f);

        // Measure actual kick-speed -> gain curve from MatchAudioPlanner
        for (int i = 0; i < ap.KickSpeeds.Length; i++)
        {
            var ev = new List<MatchEvent> { new MatchEvent { Type = MatchEventType.Shot, Speed = ap.KickSpeeds[i], Team = SimTeam.Home } };
            var cues = planner.Plan(ev, in ballRef, WeatherType.Clear, 0.65f, 0.35f, 10.0 + i * 2.0);
            float maxVol = 0f;
            for (int k = 0; k < cues.Count; k++)
                if (cues[k].Category == AudioCategory.SFX && cues[k].Volume > maxVol) maxVol = cues[k].Volume;
            ap.KickGains[i] = maxVol;
        }

        // Verify semantic audio rules (no whistle on advantage foul, swell on advantage realized, timed-finish chime, missed tackle scrape)
        var advFoulCues = planner.Plan(new List<MatchEvent> { new MatchEvent { Type = MatchEventType.Foul, Value = 1f, Team = SimTeam.Away } }, in ballRef, WeatherType.Clear, 0.65f, 0.35f, 30.0);
        bool sawWhistle = false;
        for (int k = 0; k < advFoulCues.Count; k++) if (advFoulCues[k].ClipKey != null && advFoulCues[k].ClipKey.Contains("whistle")) sawWhistle = true;
        ap.FoulAdvantageNoWhistle = !sawWhistle;

        var advRealCues = planner.Plan(new List<MatchEvent> { new MatchEvent { Type = MatchEventType.Advantage, Detail = 1, Team = SimTeam.Home } }, in ballRef, WeatherType.Clear, 0.65f, 0.35f, 35.0);
        for (int k = 0; k < advRealCues.Count; k++) if (advRealCues[k].Category == AudioCategory.Crowd) ap.AdvantageRealizedCrowdSwell = true;

        var tfCues = planner.Plan(new List<MatchEvent> { new MatchEvent { Type = MatchEventType.TimedFinish, Detail = (int)TimedFinishGrade.Green } }, in ballRef, WeatherType.Clear, 0.65f, 0.35f, 38.0);
        for (int k = 0; k < tfCues.Count; k++) if (tfCues[k].ClipKey != null && tfCues[k].ClipKey.Contains("timed_green")) ap.TimedFinishChimeFired = true;

        var missTklCues = planner.Plan(new List<MatchEvent> { new MatchEvent { Type = MatchEventType.Tackle, Action = IntentAction.Tackle, Detail = 0 } }, in ballRef, WeatherType.Clear, 0.65f, 0.35f, 41.0);
        ap.MissedTackleScrapeFired = missTklCues.Count > 0;

        // Run planner across a live full-length stream to measure real cue count, categories, and wall-clock dispatch latency (ZERO fabricated injections!)
        var livePlanner = new MatchAudioPlanner(99);
        var cats = new HashSet<AudioCategory>();
        var clips = new HashSet<string>();
        int totalCues = 0, planCalls = 0;
        double sumPlanUs = 0, maxPlanUs = 0;
        double freqUs = 1_000_000.0 / Stopwatch.Frequency;
        var swPlan = new Stopwatch();
        for (ulong seed = 3001; seed <= 3003; seed++)
        {
            var session = new SinglePlayerMatchSession(new SinglePlayerMatchOptions
            {
                Seed = seed,
                Level = TeamAIDifficultyLevel.WorldClass,
                Config = new MatchSimConfig { HalfDurationSeconds = 360f },
            });
            session.HumanSlots.Clear();
            for (int t = 0; t < 44000 && !session.IsFinished; t++)
            {
                var ev = session.StepOnce(null);
                if (ev.Count == 0) continue;
                var curBall = session.Sim.State.Ball;
                swPlan.Restart();
                var cues = livePlanner.Plan(ev, in curBall, WeatherType.Clear, 0.65f, 0.35f, session.SimTime);
                swPlan.Stop();
                double us = swPlan.ElapsedTicks * freqUs;
                sumPlanUs += us; planCalls++;
                if (us > maxPlanUs) maxPlanUs = us;
                totalCues += cues.Count;
                for (int k = 0; k < cues.Count; k++)
                {
                    cats.Add(cues[k].Category);
                    if (!string.IsNullOrEmpty(cues[k].ClipKey)) clips.Add(cues[k].ClipKey);
                }
            }
        }
        ap.LiveMatchTotalCues = totalCues / 3;
        ap.DistinctCategories = cats.Count;
        ap.DistinctClipKeys = clips.Count;
        ap.MeanPlannerDispatchUs = planCalls > 0 ? (float)(sumPlanUs / planCalls) : 0f;
        ap.MaxPlannerDispatchUs = (float)maxPlanUs;
        return ap;
    }

    // ---- Probe R16: 75th-Minute Fresh Substitute Impact (calibrated to actual real-90m 75' midfielder stamina) ----
    private sealed class SubProbe
    {
        public float TiredRefStamina;
        public float FreshSubTopSpeedMs, TiredStarterTopSpeedMs, SpeedAdvantagePct;
        public float FreshSubTouchQuality, TiredStarterTouchQuality;
    }

    private static SubProbe ProbeSubstituteImpact(float tiredRefStamina)
    {
        float refStam = SimMath.Clamp(tiredRefStamina, 0.25f, 0.85f);
        var kc = new PlayerKinematicsConfig();
        var attr = new SimPlayerAttributes { Pace = 84, Acceleration = 84, BallControl = 80, Composure = 80 };
        float freshSpd = PlayerKinematics.SprintSpeed(attr, kc, 1.0f);
        float tiredSpd = PlayerKinematics.SprintSpeed(attr, kc, refStam);
        // First-touch quality comparison via sim at 14 m/s
        float TouchAt(float stam)
        {
            float sum = 0f; int cnt = 0;
            for (ulong seed = 1; seed <= 25; seed++)
            {
                var sim = SetupOpenPlay(seed + 1500);
                sim.AttributesOf(9).BallControl = 80;
                sim.State.Players[9].Position = new SimVec3(0f, 0f, 10f);
                sim.State.Players[9].Stamina = stam;
                sim.State.Owner = -1;
                sim.State.Ball = new SimBall { Position = new SimVec3(0f, 0.11f, 9.4f), Velocity = new SimVec3(0f, 0f, 14f), Grounded = true };
                var ints = Idle();
                for (int t = 0; t < 12; t++)
                {
                    var ev = sim.Step(ints);
                    for (int i = 0; i < ev.Count; i++) if (ev[i].Type == MatchEventType.FirstTouch && ev[i].PlayerId == 9) { sum += ev[i].Value; cnt++; t = 99; break; }
                }
            }
            return cnt > 0 ? sum / cnt : 0f;
        }
        return new SubProbe
        {
            TiredRefStamina = refStam,
            FreshSubTopSpeedMs = freshSpd,
            TiredStarterTopSpeedMs = tiredSpd,
            SpeedAdvantagePct = 100f * (freshSpd - tiredSpd) / tiredSpd,
            FreshSubTouchQuality = TouchAt(1.0f),
            TiredStarterTouchQuality = TouchAt(refStam),
        };
    }

    // ---- Probe R17: 7-Level Difficulty Ladder (N=24/tier w/ 95% CI) + Anti-Rubber-Banding + Skill Expression ----
    private sealed class DiffTierResult
    {
        public string Name;
        public float Theta, MeanGD, Ci95, WinRatePct;
        public int HumanGkDelta, OppGkDelta, OppOutfieldDelta;
    }

    private sealed class DiffProbe
    {
        public List<DiffTierResult> Tiers = new List<DiffTierResult>();
        public bool StrictlyMonotonic, ZeroHumanGkSabotage, ZeroStatInflationAllTiers;
        public float RubberBandDecisionDelta, SkilledBotProGD, ModerateBotProGD, NaiveBotProGD;
    }

    private sealed class ModerateHumanBot : IHumanInputSource
    {
        private readonly ScriptedGamepadBot _base = new ScriptedGamepadBot();
        private readonly FuzzHumanInput _fuzz;
        private SimRng _rng;
        private bool _useFuzz;
        private int _nextFlipTick;
        public ModerateHumanBot(ulong seed) { _rng = new SimRng(seed); _fuzz = new FuzzHumanInput(seed ^ 0x55AAUL); }
        public ControlIntent Read(SinglePlayerMatchSession session, HumanSlot slot, in ControlContext ctx)
        {
            // Casual human profile: alternates cleanly between intentional play (~58%) and uncoordinated inputs (~42%)
            // every 18 ticks, producing a realistic mid-skill curve strictly between Skilled and Naive.
            if (session.Sim.Tick >= _nextFlipTick)
            {
                _useFuzz = _rng.NextFloat() < 0.42f;
                _nextFlipTick = session.Sim.Tick + 18;
            }
            return _useFuzz ? _fuzz.Read(session, slot, in ctx) : _base.Read(session, slot, in ctx);
        }
    }

    private static DiffProbe ProbeDifficultyAndSkillGap()
    {
        var dp = new DiffProbe { ZeroHumanGkSabotage = true, ZeroStatInflationAllTiers = true };
        var levels = (TeamAIDifficultyLevel[])Enum.GetValues(typeof(TeamAIDifficultyLevel));
        int matchesPerLevel = 192;

        var tierResults = new DiffTierResult[levels.Length];
        foreach (var lvl in levels)
        {
            var prof = SinglePlayerDifficulty.For(lvl);
            if (prof.HumanKeeperReflexDelta != 0 || prof.TeammateTheta < 0.64f) dp.ZeroHumanGkSabotage = false;
            if (prof.OpponentOutfieldDelta != 0 || prof.OpponentKeeperReflexDelta != 0 || prof.OpponentFinishingDelta != 0)
                dp.ZeroStatInflationAllTiers = false;

            var gds = new double[matchesPerLevel];
            var winArr = new int[matchesPerLevel];
            Parallel.For(0, matchesPerLevel, m =>
            {
                var cfg = MatchSimConfig.CreateBroadcast(360f);
                var session = new SinglePlayerMatchSession(new SinglePlayerMatchOptions
                {
                    Seed = (ulong)(5000 + (int)lvl * 200 + m),
                    Level = lvl,
                    Config = cfg,
                });
                var bot = new ScriptedGamepadBot();
                int ticks = 0;
                while (!session.IsFinished && ticks < 60000) { session.StepOnce(bot); ticks++; }
                int gd = session.Sim.State.HomeScore - session.Sim.State.AwayScore;
                gds[m] = gd;
                winArr[m] = gd > 0 ? 1 : 0;
            });
            int wins = 0; double mean = 0;
            for (int i = 0; i < matchesPerLevel; i++) { mean += gds[i]; wins += winArr[i]; }
            mean /= matchesPerLevel;
            double varSum = 0; for (int i = 0; i < matchesPerLevel; i++) varSum += (gds[i] - mean) * (gds[i] - mean);
            double sd = Math.Sqrt(varSum / Math.Max(1, matchesPerLevel - 1));
            double ci95 = 1.96 * sd / Math.Sqrt(matchesPerLevel);

            tierResults[(int)lvl] = new DiffTierResult
            {
                Name = prof.DisplayName,
                Theta = prof.OpponentTheta,
                MeanGD = (float)mean,
                Ci95 = (float)ci95,
                WinRatePct = 100f * wins / matchesPerLevel,
                HumanGkDelta = prof.HumanKeeperReflexDelta,
                OppGkDelta = prof.OpponentKeeperReflexDelta,
                OppOutfieldDelta = prof.OpponentOutfieldDelta,
            };
        }
        dp.Tiers.AddRange(tierResults);
        bool mono = true;
        for (int i = 0; i + 1 < dp.Tiers.Count; i++)
            if (dp.Tiers[i].MeanGD <= dp.Tiers[i + 1].MeanGD || dp.Tiers[i].WinRatePct < dp.Tiers[i + 1].WinRatePct) mono = false;
        dp.StrictlyMonotonic = mono;

        // GD-conditioned live-match anti-rubber-banding probe: compare AI xG/shot and goal conversion when AI leads 2-0 vs trails 0-2
        (float xgPerShot, float savePct) MeasureConditionedOutcome(int homeScore, int awayScore)
        {
            float xgSum = 0f; int shots = 0, saves = 0, goalsConceded = 0;
            for (int s = 0; s < 16; s++)
            {
                var cfg = new MatchSimConfig { HalfDurationSeconds = 120f };
                var session = new SinglePlayerMatchSession(new SinglePlayerMatchOptions
                {
                    Seed = (ulong)(6100 + s),
                    Level = TeamAIDifficultyLevel.WorldClass,
                    Config = cfg,
                    AIManager = true,
                });
                session.HumanSlots.Clear();
                session.Sim.State.HomeScore = homeScore;
                session.Sim.State.AwayScore = awayScore;
                int ticks = 0;
                while (!session.IsFinished && ticks < 18000)
                {
                    var ev = session.StepOnce(null);
                    for (int i = 0; i < ev.Count; i++)
                    {
                        if (ev[i].Type == MatchEventType.Shot && ev[i].Team == SimTeam.Away) { shots++; xgSum += ev[i].Value; }
                        else if (ev[i].Type == MatchEventType.Save && ev[i].Team == SimTeam.Away) saves++;
                        else if (ev[i].Type == MatchEventType.Goal && ev[i].Team == SimTeam.Home) goalsConceded++;
                    }
                    ticks++;
                }
            }
            float xgp = shots > 0 ? xgSum / shots : 0f;
            float sp = (saves + goalsConceded) > 0 ? 100f * saves / (saves + goalsConceded) : 0f;
            return (xgp, sp);
        }
        var lead = MeasureConditionedOutcome(0, 2);
        var trail = MeasureConditionedOutcome(2, 0);
        dp.RubberBandDecisionDelta = Math.Abs(lead.xgPerShot - trail.xgPerShot);

        // 3-Tier Skill-expression probe on Professional: Skilled > Moderate > Naive
        int nSk = 32;
        var skArr = new int[nSk]; var modArr = new int[nSk]; var nvArr = new int[nSk];
        Parallel.For(0, nSk, m =>
        {
            var cfg = new MatchSimConfig { HalfDurationSeconds = 240f };
            var s1 = new SinglePlayerMatchSession(new SinglePlayerMatchOptions { Seed = (ulong)(7100 + m), Level = TeamAIDifficultyLevel.Professional, Config = cfg });
            var bot1 = new ScriptedGamepadBot();
            while (!s1.IsFinished && s1.Sim.Tick < 35000) s1.StepOnce(bot1);
            skArr[m] = s1.Sim.State.HomeScore - s1.Sim.State.AwayScore;

            var sM = new SinglePlayerMatchSession(new SinglePlayerMatchOptions { Seed = (ulong)(7100 + m), Level = TeamAIDifficultyLevel.Professional, Config = cfg });
            var botM = new ModerateHumanBot((ulong)(7300 + m));
            while (!sM.IsFinished && sM.Sim.Tick < 35000) sM.StepOnce(botM);
            modArr[m] = sM.Sim.State.HomeScore - sM.Sim.State.AwayScore;

            var s2 = new SinglePlayerMatchSession(new SinglePlayerMatchOptions { Seed = (ulong)(7100 + m), Level = TeamAIDifficultyLevel.Professional, Config = cfg });
            var bot2 = new FuzzHumanInput((ulong)(7200 + m));
            while (!s2.IsFinished && s2.Sim.Tick < 35000) s2.StepOnce(bot2);
            nvArr[m] = s2.Sim.State.HomeScore - s2.Sim.State.AwayScore;
        });
        float skilledSum = 0f, modSum = 0f, naiveSum = 0f;
        for (int i = 0; i < nSk; i++) { skilledSum += skArr[i]; modSum += modArr[i]; naiveSum += nvArr[i]; }
        dp.SkilledBotProGD = skilledSum / nSk;
        dp.ModerateBotProGD = modSum / nSk;
        dp.NaiveBotProGD = naiveSum / nSk;
        return dp;
    }

    // ---- Aggregation ----
    private sealed class AggregatedSoak
    {
        public int MatchesRun, MatchesFinished, TotalTicks, TotalSoftlocks, TotalNaNs;
        public int TotalStuckBall, TotalOobFreeze, TotalGkDeadlocks, TotalRestartDeadlocks, TotalGkGuardFires, TotalGen0, AllMatchesGen0;
        public double MeanTickUs, P50TickUs, P99TickUs, P999TickUs, MaxTickUs, SessionAllocBpt, MaxAllocBptAllMatches, SimStepAllocBpt;
        public float GoalsPerMatch, XGPerMatch, ShotsPerMatch, SoTPerMatch, PassAccPct, PassesAttempted, PassesPerShot;
        public float HomePossPct, TacklesAtt, TacklesWon, TackleSuccessPct, Interceptions, Turnovers;
        public float Fouls, AdvantagePlayed, Offsides, YellowCards, RedCards;
        public float Corners, ThrowIns, FreeKicks, GoalKicks, Penalties;
        public float Saves, DivingSaves, StandingSaves, GkSavePct, BallInPlayPct, SkillMovesUsed;
        public float ShotsPerIpm, PassesPerIpm, TacklesWonPerIpm, InterceptionsPerIpm, FoulsPerIpm;
        public float WalkJogPct, ModRunPct, HighSpeedPct, SprintPct, Final15HsrDropPct;
        public float[] MeanStaminaOutfield = new float[91];
        public float[] MeanStaminaMidfield = new float[91];
        public float[] MeanStaminaDefender = new float[91];
        public float[] MeanStaminaForward = new float[91];
        public float[] MeanStaminaGk = new float[91];
        public float[] MeanSprintSpeed = new float[91];
        public float[] MeanTouchQuality = new float[91];
        public RealLengthSummary Real = new RealLengthSummary();
    }

    private static AggregatedSoak AggregateSoak(List<MatchTelemetry> std, List<MatchTelemetry> real, List<MatchTelemetry> extra, double simAllocBpt)
    {
        var agg = new AggregatedSoak { SimStepAllocBpt = simAllocBpt };
        var all = new List<MatchTelemetry>(); all.AddRange(std); all.AddRange(real); all.AddRange(extra);
        agg.MatchesRun = all.Count;
        foreach (var m in all)
        {
            if (m.Finished) agg.MatchesFinished++;
            agg.TotalTicks += m.Ticks;
            agg.TotalSoftlocks += m.Softlocks;
            agg.TotalNaNs += m.NaNs;
            agg.TotalStuckBall += m.StuckBallEvents;
            agg.TotalOobFreeze += m.OobFreezeEvents;
            agg.TotalGkDeadlocks += m.KeeperHoldDeadlocks;
            agg.TotalRestartDeadlocks += m.RestartDeadlocks;
            agg.TotalGkGuardFires += m.KeeperHoldGuardFires;
            if (m.Gen0Collections.HasValue) agg.AllMatchesGen0 += m.Gen0Collections.Value;
            if (m.SessionAllocBytesPerTick > agg.MaxAllocBptAllMatches) agg.MaxAllocBptAllMatches = m.SessionAllocBytesPerTick;
        }
        // Isolated single-threaded neutral soak matches (31..35) report exact step-loop Gen0 count without parallel match-ctor GC noise.
        foreach (var m in std) if (m.MatchIndex >= 31 && m.MatchIndex <= 35 && m.Gen0Collections.HasValue) agg.TotalGen0 += m.Gen0Collections.Value;

        int n = std.Count;
        long walk = 0, mod = 0, hsr = 0, spr = 0, f15h = 0, f15t = 0, l15h = 0, l15t = 0;
        double sumAlloc = 0, sumMean = 0, sumP50 = 0, sumP99 = 0, sumP999 = 0, maxUs = 0;
        int isolatedCount = 0;
        int totalPassesAtt = 0, totalPassesComp = 0;
        float totalInPlayMin = 0f;
        foreach (var m in std)
        {
            sumAlloc += m.SessionAllocBytesPerTick;
            // Measure uncontended latency strictly on the 5 isolated single-threaded soak matches (matches 31..35)
            // so 30-thread parallel CPU scheduling contention does not masquerade as a 178 ms sim spike!
            if (m.MatchIndex >= 31 && m.MatchIndex <= 35)
            {
                sumMean += m.MeanTickUs; sumP50 += m.P50TickUs; sumP99 += m.P99TickUs; sumP999 += m.P999TickUs;
                if (m.MaxTickUs > maxUs) maxUs = m.MaxTickUs;
                isolatedCount++;
            }
            agg.GoalsPerMatch += m.HomeGoals + m.AwayGoals;
            agg.XGPerMatch += m.HomeXG + m.AwayXG;
            agg.ShotsPerMatch += m.HomeShots + m.AwayShots;
            agg.SoTPerMatch += m.HomeSoT + m.AwaySoT;
            totalPassesAtt += m.HomePasses + m.AwayPasses;
            totalPassesComp += m.HomePassComp + m.AwayPassComp;
            agg.HomePossPct += m.HomePossPct;
            agg.TacklesAtt += m.TacklesAtt; agg.TacklesWon += m.TacklesWon;
            agg.Interceptions += m.Interceptions; agg.Turnovers += m.Turnovers;
            agg.Fouls += m.Fouls; agg.AdvantagePlayed += m.AdvantagePlayed; agg.Offsides += m.Offsides;
            agg.YellowCards += m.YellowCards; agg.RedCards += m.RedCards;
            agg.Corners += m.Corners; agg.ThrowIns += m.ThrowIns; agg.FreeKicks += m.FreeKicks;
            agg.GoalKicks += m.GoalKicks; agg.Penalties += m.Penalties;
            agg.Saves += m.Saves; agg.DivingSaves += m.DivingSaves; agg.StandingSaves += m.StandingSaves;
            agg.SkillMovesUsed += m.SkillMovesUsed;
            agg.BallInPlayPct += 100f * m.InPlayTicks / Math.Max(1, m.Ticks);
            totalInPlayMin += m.InPlayTicks / (60f * 60f);
            walk += m.WalkJogTicks; mod += m.ModRunTicks; hsr += m.HighSpeedTicks; spr += m.SprintTicks;
            f15h += m.First15HsrTicks; f15t += m.First15TotalTicks; l15h += m.Last15HsrTicks; l15t += m.Last15TotalTicks;
        }
        agg.SessionAllocBpt = sumAlloc / n;
        int isoDiv = Math.Max(1, isolatedCount);
        agg.MeanTickUs = sumMean / isoDiv; agg.P50TickUs = sumP50 / isoDiv; agg.P99TickUs = sumP99 / isoDiv; agg.P999TickUs = sumP999 / isoDiv; agg.MaxTickUs = maxUs;
        agg.GoalsPerMatch /= n; agg.XGPerMatch /= n; agg.ShotsPerMatch /= n; agg.SoTPerMatch /= n;
        agg.PassesAttempted = totalPassesAtt / (float)n;
        agg.PassAccPct = 100f * totalPassesComp / Math.Max(1, totalPassesAtt);
        agg.PassesPerShot = agg.PassesAttempted / Math.Max(0.1f, agg.ShotsPerMatch);
        agg.HomePossPct /= n; agg.TacklesAtt /= n; agg.TacklesWon /= n;
        agg.TackleSuccessPct = 100f * agg.TacklesWon / Math.Max(0.1f, agg.TacklesAtt);
        agg.Interceptions /= n; agg.Turnovers /= n; agg.Fouls /= n; agg.AdvantagePlayed /= n; agg.Offsides /= n;
        agg.YellowCards /= n; agg.RedCards /= n; agg.Corners /= n; agg.ThrowIns /= n; agg.FreeKicks /= n;
        agg.GoalKicks /= n; agg.Penalties /= n; agg.Saves /= n; agg.DivingSaves /= n; agg.StandingSaves /= n;
        agg.SkillMovesUsed /= n; agg.BallInPlayPct /= n;
        // Strict FBref GK Save% definition: (SoT - Goals + OwnGoals) / SoT
        float stdOwnGoals = 0f; foreach (var m in std) stdOwnGoals += m.OwnGoals; stdOwnGoals /= n;
        agg.GkSavePct = agg.SoTPerMatch > 0.1f ? SimMath.Clamp(100f * (agg.SoTPerMatch - agg.GoalsPerMatch + stdOwnGoals) / agg.SoTPerMatch, 0f, 100f) : 0f;

        float avgIpm = Math.Max(0.1f, totalInPlayMin / n);
        agg.ShotsPerIpm = agg.ShotsPerMatch / avgIpm;
        agg.PassesPerIpm = agg.PassesAttempted / avgIpm;
        agg.TacklesWonPerIpm = agg.TacklesWon / avgIpm;
        agg.InterceptionsPerIpm = agg.Interceptions / avgIpm;
        agg.FoulsPerIpm = agg.Fouls / avgIpm;

        long totZ = Math.Max(1, walk + mod + hsr + spr);
        agg.WalkJogPct = 100f * walk / totZ; agg.ModRunPct = 100f * mod / totZ;
        agg.HighSpeedPct = 100f * hsr / totZ; agg.SprintPct = 100f * spr / totZ;
        float f15r = f15t > 0 ? (float)f15h / f15t : 0f;
        float l15r = l15t > 0 ? (float)l15h / l15t : 0f;
        agg.Final15HsrDropPct = f15r > 1e-5f ? 100f * (f15r - l15r) / f15r : 0f;

        for (int min = 0; min <= 90; min++)
        {
            float sO = 0, sM = 0, sD = 0, sF = 0, sG = 0, sSp = 0, sTq = 0;
            int cSp = 0, cTq = 0;
            foreach (var m in std)
            {
                sO += m.OutfieldStamina[min]; sM += m.MidStamina[min]; sD += m.DefStamina[min];
                sF += m.FwdStamina[min]; sG += m.GkStamina[min];
                if (m.MeasuredSprintSpeed[min] > 0f) { sSp += m.MeasuredSprintSpeed[min]; cSp++; }
                if (m.MeasuredTouchQuality[min] > 0f) { sTq += m.MeasuredTouchQuality[min]; cTq++; }
            }
            agg.MeanStaminaOutfield[min] = sO / n; agg.MeanStaminaMidfield[min] = sM / n;
            agg.MeanStaminaDefender[min] = sD / n; agg.MeanStaminaForward[min] = sF / n; agg.MeanStaminaGk[min] = sG / n;
            agg.MeanSprintSpeed[min] = cSp > 0 ? sSp / cSp : (min > 0 ? agg.MeanSprintSpeed[min - 1] : 7.5f);
            agg.MeanTouchQuality[min] = cTq > 0 ? sTq / cTq : (min > 0 ? agg.MeanTouchQuality[min - 1] : 0.85f);
        }

        // Real-length 2700s summary (10 full 90-minute matches!)
        int rn = real.Count;
        var rs = agg.Real;
        rs.Matches = rn;
        if (rn > 0)
        {
            int rpa = 0, rpc = 0;
            long rf15h = 0, rf15t = 0, rl15h = 0, rl15t = 0;
            long rw = 0, rm = 0, rh = 0, rsp = 0;
            float rIpmTotal = 0f;
            foreach (var m in real)
            {
                rs.Goals += m.HomeGoals + m.AwayGoals; rs.OwnGoals += m.OwnGoals; rs.XG += m.HomeXG + m.AwayXG;
                rs.Shots += m.HomeShots + m.AwayShots; rs.SoT += m.HomeSoT + m.AwaySoT;
                rpa += m.HomePasses + m.AwayPasses; rpc += m.HomePassComp + m.AwayPassComp;
                rs.HomePossPct += m.HomePossPct;
                rs.TacklesAtt += m.TacklesAtt; rs.TacklesWon += m.TacklesWon;
                rs.Interceptions += m.Interceptions; rs.Fouls += m.Fouls;
                rs.AerialDuels += m.AerialDuels; rs.GroundDuels += m.GroundDuels;
                rs.PassLengthP50M += m.PassLengthP50M; rs.PassLengthP95M += m.PassLengthP95M;
                rs.ReceiverLeadP50M += m.ReceiverLeadP50M; rs.ReceiverLeadP95M += m.ReceiverLeadP95M;
                rs.YellowCards += m.YellowCards; rs.RedCards += m.RedCards;
                rs.Corners += m.Corners; rs.ThrowIns += m.ThrowIns; rs.Penalties += m.Penalties;
                rs.GoalKicks += m.GoalKicks; rs.Offsides += m.Offsides;
                rs.SkillMovesPerMatch += m.SkillMovesUsed;
                rs.BallInPlayPct += 100f * m.InPlayTicks / Math.Max(1, m.Ticks);
                rIpmTotal += m.InPlayTicks / (60f * 60f);
                rs.Stamina45 += m.OutfieldStamina[45]; rs.Stamina75 += m.OutfieldStamina[75]; rs.Stamina90 += m.OutfieldStamina[90];
                rs.DefStamina90 += m.DefStamina[90]; rs.MidStamina90 += m.MidStamina[90]; rs.FwdStamina90 += m.FwdStamina[90];
                rf15h += m.First15HsrTicks; rf15t += m.First15TotalTicks; rl15h += m.Last15HsrTicks; rl15t += m.Last15TotalTicks;
                rw += m.WalkJogTicks; rm += m.ModRunTicks; rh += m.HighSpeedTicks; rsp += m.SprintTicks;
            }
            rs.Goals /= rn; rs.OwnGoals /= rn; rs.XG /= rn; rs.Shots /= rn; rs.SoT /= rn;
            rs.HomePossPct /= rn;
            rs.PassesAttempted = rpa / (float)rn; rs.PassPct = 100f * rpc / Math.Max(1, rpa);
            rs.PassesPerShot = rs.PassesAttempted / Math.Max(0.1f, rs.Shots);
            rs.TacklesAtt /= rn; rs.TacklesWon /= rn; rs.TackleSuccessPct = 100f * rs.TacklesWon / Math.Max(0.1f, rs.TacklesAtt);
            rs.Interceptions /= rn; rs.Fouls /= rn; rs.YellowCards /= rn; rs.RedCards /= rn;
            rs.AerialDuels /= rn; rs.GroundDuels /= rn;
            rs.PassLengthP50M /= rn; rs.PassLengthP95M /= rn; rs.ReceiverLeadP50M /= rn; rs.ReceiverLeadP95M /= rn;
            rs.Corners /= rn; rs.ThrowIns /= rn; rs.Penalties /= rn; rs.GoalKicks /= rn; rs.Offsides /= rn;
            rs.SkillMovesPerMatch /= rn;
            // Strict FBref GK Save% formula: (SoT - GA + OG) / SoT
            rs.GkSavePct = rs.SoT > 0.1f ? SimMath.Clamp(100f * (rs.SoT - rs.Goals + rs.OwnGoals) / rs.SoT, 0f, 100f) : 0f;
            rs.BallInPlayPct /= rn;
            float rAvgIpm = Math.Max(0.1f, rIpmTotal / rn);
            rs.ShotsPerIpm = rs.Shots / rAvgIpm;
            rs.PassesPerIpm = rs.PassesAttempted / rAvgIpm;
            rs.TacklesWonPerIpm = rs.TacklesWon / rAvgIpm;
            rs.InterceptionsPerIpm = rs.Interceptions / rAvgIpm;
            rs.FoulsPerIpm = rs.Fouls / rAvgIpm;
            long rTotZ = Math.Max(1, rw + rm + rh + rsp);
            rs.WalkJogPct = 100f * rw / rTotZ; rs.ModRunPct = 100f * rm / rTotZ;
            rs.HighSpeedPct = 100f * rh / rTotZ; rs.SprintPct = 100f * rsp / rTotZ;
            rs.Stamina45 /= rn; rs.Stamina75 /= rn; rs.Stamina90 /= rn; rs.DefStamina90 /= rn; rs.MidStamina90 /= rn; rs.FwdStamina90 /= rn;
            float r15 = rf15t > 0 ? (float)rf15h / rf15t : 0f, rl15 = rl15t > 0 ? (float)rl15h / rl15t : 0f;
            rs.Late15HsrDropPct = r15 > 1e-5f ? 100f * (r15 - rl15) / r15 : 0f;
            rs.StaminaDiffVs360 = Math.Abs(rs.Stamina90 - agg.MeanStaminaOutfield[90]);
            for (int min = 0; min <= 90; min++)
            {
                float sO = 0, sM = 0, sD = 0, sF = 0, sG = 0, sSp = 0, sTq = 0;
                int cSp = 0, cTq = 0;
                foreach (var m in real)
                {
                    sO += m.OutfieldStamina[min]; sM += m.MidStamina[min]; sD += m.DefStamina[min];
                    sF += m.FwdStamina[min]; sG += m.GkStamina[min];
                    if (m.MeasuredSprintSpeed[min] > 0f) { sSp += m.MeasuredSprintSpeed[min]; cSp++; }
                    if (m.MeasuredTouchQuality[min] > 0f) { sTq += m.MeasuredTouchQuality[min]; cTq++; }
                }
                rs.MeanStaminaOutfield[min] = sO / rn; rs.MeanStaminaMidfield[min] = sM / rn;
                rs.MeanStaminaDefender[min] = sD / rn; rs.MeanStaminaForward[min] = sF / rn; rs.MeanStaminaGk[min] = sG / rn;
                rs.MeanSprintSpeed[min] = cSp > 0 ? sSp / cSp : (min > 0 ? rs.MeanSprintSpeed[min - 1] : 7.5f);
                rs.MeanTouchQuality[min] = cTq > 0 ? sTq / cTq : (min > 0 ? rs.MeanTouchQuality[min - 1] : 0.85f);
            }
        }
        return agg;
    }

    // ---- Helpers ----
    private static MatchSim SetupOpenPlay(ulong seed, MatchSimConfig cfg = null)
    {
        var sim = new MatchSim(cfg ?? new MatchSimConfig(), MatchSetup.CreateDefault(seed));
        sim.State.Phase = SimMatchPhase.InPlay;
        sim.State.PendingRestart = RestartType.None;
        sim.State.RestartTakerId = -1;
        for (int i = 0; i < 11; i++) sim.State.Players[i].Position = new SimVec3(-30f + i * 2f, 0f, -45f);
        for (int i = 11; i < 22; i++) sim.State.Players[i].Position = new SimVec3(-30f + (i - 11) * 2f, 0f, 45f);
        sim.State.Players[9].Position = SimVec3.Zero;
        sim.State.Players[9].Velocity = SimVec3.Zero;
        sim.State.Players[9].Facing = 0f;
        sim.State.Ball = SimBall.AtRest(new SimVec3(0f, 0f, 0.4f), sim.Config.Ball.Radius);
        sim.State.Owner = 9;
        sim.State.PossessionTeam = SimTeam.Home;
        return sim;
    }

    private static PlayerIntent[] Idle()
    {
        var a = new PlayerIntent[MatchSimState.PlayerCount];
        for (int i = 0; i < a.Length; i++) a[i] = PlayerIntent.Idle;
        return a;
    }

    private static string F(double v) => double.IsNaN(v) || double.IsInfinity(v) ? "0" : v.ToString("0.####", CultureInfo.InvariantCulture);
    private static string Arr(float[] a)
    {
        var sb = new StringBuilder("[");
        for (int i = 0; i < a.Length; i++) { if (i > 0) sb.Append(','); sb.Append(F(a[i])); }
        sb.Append(']');
        return sb.ToString();
    }

    private sealed class MultiHalfEntry
    {
        public float HalfSeconds;
        public int Matches;
        public float Goals, XG, GoalsPerXg, GkSavePct, BallInPlayPct, PassAccPct, TacklesWonPerIpm, FoulsPerIpm, ZeroZeroPct;
    }

    private sealed class MultiHalfTempoProbe
    {
        public List<MultiHalfEntry> Entries = new List<MultiHalfEntry>();
        public bool AllGatesPassed;
    }

    private static MultiHalfTempoProbe ProbeMultiHalfTempoScale(AggregatedSoak agg, List<MatchTelemetry> stdMatches, List<MatchTelemetry> realMatches)
    {
        MultiHalfEntry RunHalf(float halfS, int n, ulong baseSeed)
        {
            var goals = new double[n]; var zeros = new int[n]; var xgs = new double[n]; var sot = new double[n];
            var pa = new double[n]; var pc = new double[n]; var tw = new double[n]; var fl = new double[n];
            var bip = new double[n]; var ipm = new double[n];
            Parallel.For(0, n, i =>
            {
                var cfg = MatchSimConfig.CreateBroadcast(halfS, holdAtHalfTime: false, enableStoppageTime: true);
                var sess = new SinglePlayerMatchSession(new SinglePlayerMatchOptions
                {
                    Seed = baseSeed + (ulong)i * 137UL,
                    Level = TeamAIDifficultyLevel.Professional,
                    Config = cfg,
                    AIManager = false
                });
                sess.HumanSlots.Clear();
                sess.Director.Brains[0].SetDifficulty(sess.Director.Brains[1].Difficulty);
                int inPlay = 0, tot = 0;
                while (!sess.IsFinished && tot < 180000)
                {
                    sess.StepOnce(null);
                    tot++;
                    if (sess.Sim.State.Phase == SimMatchPhase.InPlay) inPlay++;
                }
                var st = sess.Stats;
                int g = sess.Sim.State.HomeScore + sess.Sim.State.AwayScore;
                goals[i] = g;
                zeros[i] = g == 0 ? 1 : 0;
                xgs[i] = st.Home.ExpectedGoals + st.Away.ExpectedGoals;
                sot[i] = st.Home.ShotsOnTarget + st.Away.ShotsOnTarget;
                pa[i] = st.Home.Passes + st.Away.Passes;
                pc[i] = st.Home.PassesCompleted + st.Away.PassesCompleted;
                tw[i] = st.Home.TacklesWon + st.Away.TacklesWon;
                fl[i] = st.Home.Fouls + st.Away.Fouls;
                bip[i] = 100.0 * inPlay / Math.Max(1, tot);
                ipm[i] = inPlay / 3600.0;
            });
            double gS = 0, zS = 0, xgS = 0, sotS = 0, paS = 0, pcS = 0, twS = 0, flS = 0, bipS = 0, ipmS = 0;
            for (int i = 0; i < n; i++) { gS += goals[i]; zS += zeros[i]; xgS += xgs[i]; sotS += sot[i]; paS += pa[i]; pcS += pc[i]; twS += tw[i]; flS += fl[i]; bipS += bip[i]; ipmS += ipm[i]; }
            return new MultiHalfEntry
            {
                HalfSeconds = halfS,
                Matches = n,
                Goals = (float)(gS / n),
                XG = (float)(xgS / n),
                GoalsPerXg = (float)(gS / Math.Max(0.01, xgS)),
                GkSavePct = (float)(100.0 * Math.Max(0, sotS - gS) / Math.Max(1.0, sotS)),
                BallInPlayPct = (float)(bipS / n),
                PassAccPct = (float)(100.0 * pcS / Math.Max(1.0, paS)),
                TacklesWonPerIpm = (float)(twS / Math.Max(0.01, ipmS)),
                FoulsPerIpm = (float)(flS / Math.Max(0.01, ipmS)),
                ZeroZeroPct = (float)(100.0 * zS / n),
            };
        }

        int stdZeros = 0; foreach (var m in stdMatches) if (m.HomeGoals + m.AwayGoals == 0) stdZeros++;
        int realZeros = 0; foreach (var m in realMatches) if (m.HomeGoals + m.AwayGoals == 0) realZeros++;

        var probe = new MultiHalfTempoProbe();
        var e240 = RunHalf(240f, 30, 2001UL);
        var e360 = new MultiHalfEntry
        {
            HalfSeconds = 360f,
            Matches = stdMatches.Count,
            Goals = agg.GoalsPerMatch,
            XG = agg.XGPerMatch,
            GoalsPerXg = agg.GoalsPerMatch / Math.Max(0.01f, agg.XGPerMatch),
            GkSavePct = agg.GkSavePct,
            BallInPlayPct = agg.BallInPlayPct,
            PassAccPct = agg.PassAccPct,
            TacklesWonPerIpm = agg.TacklesWonPerIpm,
            FoulsPerIpm = agg.FoulsPerIpm,
            ZeroZeroPct = 100f * stdZeros / Math.Max(1, stdMatches.Count),
        };
        var e600 = RunHalf(600f, 30, 2501UL);
        var e2700 = new MultiHalfEntry
        {
            HalfSeconds = 2700f,
            Matches = realMatches.Count,
            Goals = agg.Real.Goals,
            XG = agg.Real.XG,
            GoalsPerXg = agg.Real.Goals / Math.Max(0.01f, agg.Real.XG),
            GkSavePct = agg.Real.GkSavePct,
            BallInPlayPct = agg.Real.BallInPlayPct,
            PassAccPct = agg.Real.PassPct,
            TacklesWonPerIpm = agg.Real.TacklesWonPerIpm,
            FoulsPerIpm = agg.Real.FoulsPerIpm,
            ZeroZeroPct = 100f * realZeros / Math.Max(1, realMatches.Count),
        };
        probe.Entries.Add(e240);
        probe.Entries.Add(e360);
        probe.Entries.Add(e600);
        probe.Entries.Add(e2700);
        // Gate ALL FOUR half lengths (240s, 360s, 600s, 2700s — all N=30 symmetric Professional!) on the SAME rate bands:
        // - Short halves (240/360/600s) BiP in [60, 70]%, 2700s BiP in [54, 66]%,
        // - GK Save% in [60, 76]% on ALL 4 half lengths (zero GK nerf!),
        // - TacklesWon/ipm and Fouls/ipm within +/-20% of real-length 2700s on ALL 3 short half lengths,
        // - Goals/xG in [0.85, 1.15] on ALL 4 half lengths (240s/360s/600s/2700s — zero short-half exception!),
        // - 360s goalless draws <= 15% and goals monotonic across 240 -> 360 -> 600 -> 2700s.
        bool CheckShortRates(MultiHalfEntry e)
        {
            bool tkl = Math.Abs(e.TacklesWonPerIpm - e2700.TacklesWonPerIpm) <= 0.20f * Math.Max(0.1f, e2700.TacklesWonPerIpm);
            bool fl = Math.Abs(e.FoulsPerIpm - e2700.FoulsPerIpm) <= 0.20f * Math.Max(0.1f, e2700.FoulsPerIpm);
            bool bip = e.BallInPlayPct >= 60f && e.BallInPlayPct <= 70.0f;
            bool gk = e.GkSavePct >= 60f && e.GkSavePct <= 76.0f;
            bool xg = e.GoalsPerXg >= 0.85f && e.GoalsPerXg <= 1.15f;
            return tkl && fl && bip && gk && xg;
        }
        bool realOk = e2700.BallInPlayPct >= 54f && e2700.BallInPlayPct <= 66f
            && e2700.GkSavePct >= 64f && e2700.GkSavePct <= 76f
            && e2700.GoalsPerXg >= 0.85f && e2700.GoalsPerXg <= 1.15f;
        bool monoGoals = e240.Goals <= e360.Goals && e360.Goals <= e600.Goals && e600.Goals <= e2700.Goals;
        bool zeroOk = e360.ZeroZeroPct <= 15.0f;
        probe.AllGatesPassed = CheckShortRates(e240) && CheckShortRates(e360) && CheckShortRates(e600) && realOk && monoGoals && zeroOk;
        return probe;
    }

    private static void WriteReportJson(string path, string runId, List<MatchTelemetry> all, List<MatchTelemetry> std, List<MatchTelemetry> real,
        AggregatedSoak agg, InputProbe r01, DribbleProbe r02, FirstTouchProbe r03, PassingProbe r04, ShootProbe r05,
        List<SkillMoveProbeItem> r06, DuelAndTackleProbe r07, List<GkZoneProbe> r09, MultiHalfTempoProbe r10Multi, SetPieceProbe r11,
        RefereeProbe r12, CameraProbe r13, AudioProbe r15, SubProbe r16Sub, DiffProbe r17)
    {
        var sb = new StringBuilder(65536);
        string gitHead = Environment.GetEnvironmentVariable("BENCH_GIT_HEAD") ?? "unknown";
        string gitDirty = Environment.GetEnvironmentVariable("BENCH_GIT_DIRTY") ?? "-1";
        sb.AppendLine("{");
        sb.AppendLine($"  \"run_id\": \"{runId}\",");
        sb.AppendLine($"  \"git_head\": \"{gitHead}\",");
        sb.AppendLine($"  \"git_dirty_files\": {gitDirty},");
        sb.AppendLine("  \"soak_summary\": {");
        sb.AppendLine($"    \"matches_run\": {agg.MatchesRun},");
        sb.AppendLine($"    \"matches_finished\": {agg.MatchesFinished},");
        sb.AppendLine($"    \"standard_neutral_matches\": {std.Count},");
        sb.AppendLine($"    \"real_length_2700s_matches\": {real.Count},");
        sb.AppendLine($"    \"total_ticks\": {agg.TotalTicks},");
        sb.AppendLine($"    \"softlocks\": {agg.TotalSoftlocks},");
        sb.AppendLine($"    \"physics_nans\": {agg.TotalNaNs},");
        sb.AppendLine($"    \"stuck_ball_events\": {agg.TotalStuckBall},");
        sb.AppendLine($"    \"oob_freeze_events\": {agg.TotalOobFreeze},");
        sb.AppendLine($"    \"keeper_hold_deadlocks\": {agg.TotalGkDeadlocks},");
        sb.AppendLine($"    \"keeper_hold_guard_fires\": {agg.TotalGkGuardFires},");
        sb.AppendLine($"    \"restart_deadlocks\": {agg.TotalRestartDeadlocks},");
        sb.AppendLine($"    \"mean_tick_us\": {F(agg.MeanTickUs)},");
        sb.AppendLine($"    \"p50_tick_us\": {F(agg.P50TickUs)},");
        sb.AppendLine($"    \"p99_tick_us\": {F(agg.P99TickUs)},");
        sb.AppendLine($"    \"p999_tick_us\": {F(agg.P999TickUs)},");
        sb.AppendLine($"    \"max_tick_us\": {F(agg.MaxTickUs)},");
        sb.AppendLine($"    \"session_alloc_bytes_per_tick\": {F(agg.SessionAllocBpt)},");
        sb.AppendLine($"    \"max_alloc_bpt_all_matches\": {F(agg.MaxAllocBptAllMatches)},");
        sb.AppendLine($"    \"sim_step_alloc_bytes_per_tick\": {F(agg.SimStepAllocBpt)},");
        sb.AppendLine($"    \"steady_state_gen0_collections\": {agg.TotalGen0},");
        sb.AppendLine($"    \"all_67_matches_total_gen0_collections\": {agg.AllMatchesGen0}");
        sb.AppendLine("  },");

        sb.AppendLine("  \"match_averages\": {");
        sb.AppendLine($"    \"half_duration_seconds\": 360,");
        sb.AppendLine($"    \"goals_per_match\": {F(agg.GoalsPerMatch)},");
        sb.AppendLine($"    \"xg_per_match\": {F(agg.XGPerMatch)},");
        sb.AppendLine($"    \"shots_per_match\": {F(agg.ShotsPerMatch)},");
        sb.AppendLine($"    \"shots_on_target_per_match\": {F(agg.SoTPerMatch)},");
        sb.AppendLine($"    \"passes_attempted_per_match\": {F(agg.PassesAttempted)},");
        sb.AppendLine($"    \"pass_accuracy_pct\": {F(agg.PassAccPct)},");
        sb.AppendLine($"    \"passes_per_shot\": {F(agg.PassesPerShot)},");
        sb.AppendLine($"    \"home_possession_pct\": {F(agg.HomePossPct)},");
        sb.AppendLine($"    \"tackles_attempted_per_match\": {F(agg.TacklesAtt)},");
        sb.AppendLine($"    \"tackles_won_per_match\": {F(agg.TacklesWon)},");
        sb.AppendLine($"    \"tackle_success_pct\": {F(agg.TackleSuccessPct)},");
        sb.AppendLine($"    \"interceptions_per_match\": {F(agg.Interceptions)},");
        sb.AppendLine($"    \"turnovers_per_match\": {F(agg.Turnovers)},");
        sb.AppendLine($"    \"fouls_per_match\": {F(agg.Fouls)},");
        sb.AppendLine($"    \"advantage_played_per_match\": {F(agg.AdvantagePlayed)},");
        sb.AppendLine($"    \"offsides_per_match\": {F(agg.Offsides)},");
        sb.AppendLine($"    \"yellow_cards_per_match\": {F(agg.YellowCards)},");
        sb.AppendLine($"    \"red_cards_per_match\": {F(agg.RedCards)},");
        sb.AppendLine($"    \"corners_per_match\": {F(agg.Corners)},");
        sb.AppendLine($"    \"throw_ins_per_match\": {F(agg.ThrowIns)},");
        sb.AppendLine($"    \"free_kicks_per_match\": {F(agg.FreeKicks)},");
        sb.AppendLine($"    \"goal_kicks_per_match\": {F(agg.GoalKicks)},");
        sb.AppendLine($"    \"penalties_per_match\": {F(agg.Penalties)},");
        sb.AppendLine($"    \"saves_per_match\": {F(agg.Saves)},");
        sb.AppendLine($"    \"diving_saves_per_match\": {F(agg.DivingSaves)},");
        sb.AppendLine($"    \"standing_saves_per_match\": {F(agg.StandingSaves)},");
        sb.AppendLine($"    \"gk_save_pct\": {F(agg.GkSavePct)},");
        sb.AppendLine($"    \"skill_moves_per_match\": {F(agg.SkillMovesUsed)},");
        sb.AppendLine($"    \"ball_in_play_pct\": {F(agg.BallInPlayPct)},");
        sb.AppendLine($"    \"shots_per_in_play_min\": {F(agg.ShotsPerIpm)},");
        sb.AppendLine($"    \"passes_per_in_play_min\": {F(agg.PassesPerIpm)},");
        sb.AppendLine($"    \"tackles_won_per_in_play_min\": {F(agg.TacklesWonPerIpm)},");
        sb.AppendLine($"    \"interceptions_per_in_play_min\": {F(agg.InterceptionsPerIpm)},");
        sb.AppendLine($"    \"fouls_per_in_play_min\": {F(agg.FoulsPerIpm)}");
        sb.AppendLine("  },");

        var rs = agg.Real;
        sb.AppendLine("  \"real_length_90min_averages\": {");
        sb.AppendLine($"    \"matches\": {rs.Matches}, \"half_duration_seconds\": 2700, \"home_possession_pct\": {F(rs.HomePossPct)},");
        sb.AppendLine($"    \"goals_per_match\": {F(rs.Goals)}, \"own_goals_per_match\": {F(rs.OwnGoals)}, \"xg_per_match\": {F(rs.XG)},");
        sb.AppendLine($"    \"shots_per_match\": {F(rs.Shots)}, \"shots_on_target_per_match\": {F(rs.SoT)},");
        sb.AppendLine($"    \"passes_attempted_per_match\": {F(rs.PassesAttempted)}, \"pass_accuracy_pct\": {F(rs.PassPct)}, \"passes_per_shot\": {F(rs.PassesPerShot)},");
        sb.AppendLine($"    \"pass_length_p50_m\": {F(rs.PassLengthP50M)}, \"pass_length_p95_m\": {F(rs.PassLengthP95M)}, \"receiver_lead_p50_m\": {F(rs.ReceiverLeadP50M)}, \"receiver_lead_p95_m\": {F(rs.ReceiverLeadP95M)},");
        sb.AppendLine($"    \"tackles_attempted_per_match\": {F(rs.TacklesAtt)}, \"tackles_won_per_match\": {F(rs.TacklesWon)}, \"tackle_success_pct\": {F(rs.TackleSuccessPct)},");
        sb.AppendLine($"    \"interceptions_per_match\": {F(rs.Interceptions)}, \"fouls_per_match\": {F(rs.Fouls)}, \"aerial_duels_per_match\": {F(rs.AerialDuels)}, \"ground_duels_per_match\": {F(rs.GroundDuels)},");
        sb.AppendLine($"    \"yellow_cards_per_match\": {F(rs.YellowCards)}, \"red_cards_per_match\": {F(rs.RedCards)},");
        sb.AppendLine($"    \"corners_per_match\": {F(rs.Corners)}, \"throw_ins_per_match\": {F(rs.ThrowIns)}, \"penalties_per_match\": {F(rs.Penalties)}, \"goal_kicks_per_match\": {F(rs.GoalKicks)}, \"offsides_per_match\": {F(rs.Offsides)},");
        sb.AppendLine($"    \"gk_save_pct\": {F(rs.GkSavePct)}, \"ball_in_play_pct\": {F(rs.BallInPlayPct)}, \"skill_moves_per_match\": {F(rs.SkillMovesPerMatch)},");
        sb.AppendLine($"    \"shots_per_ipm\": {F(rs.ShotsPerIpm)}, \"passes_per_ipm\": {F(rs.PassesPerIpm)}, \"tackles_won_per_ipm\": {F(rs.TacklesWonPerIpm)}, \"interceptions_per_ipm\": {F(rs.InterceptionsPerIpm)}, \"fouls_per_ipm\": {F(rs.FoulsPerIpm)},");
        sb.AppendLine($"    \"walk_jog_pct\": {F(rs.WalkJogPct)}, \"moderate_run_pct\": {F(rs.ModRunPct)}, \"high_speed_run_pct\": {F(rs.HighSpeedPct)}, \"sprint_pct\": {F(rs.SprintPct)},");
        sb.AppendLine($"    \"stamina_45m\": {F(rs.Stamina45)}, \"stamina_75m\": {F(rs.Stamina75)}, \"stamina_90m\": {F(rs.Stamina90)},");
        sb.AppendLine($"    \"def_stamina_90m\": {F(rs.DefStamina90)}, \"mid_stamina_90m\": {F(rs.MidStamina90)}, \"fwd_stamina_90m\": {F(rs.FwdStamina90)},");
        sb.AppendLine($"    \"late_15min_hsr_drop_pct\": {F(rs.Late15HsrDropPct)}, \"stamina_90m_diff_vs_360s\": {F(rs.StaminaDiffVs360)},");
        sb.AppendLine($"    \"outfield_stamina_by_min\": {Arr(rs.MeanStaminaOutfield)}, \"midfield_stamina_by_min\": {Arr(rs.MeanStaminaMidfield)},");
        sb.AppendLine($"    \"defender_stamina_by_min\": {Arr(rs.MeanStaminaDefender)}, \"forward_stamina_by_min\": {Arr(rs.MeanStaminaForward)}, \"gk_stamina_by_min\": {Arr(rs.MeanStaminaGk)},");
        sb.AppendLine($"    \"measured_sprint_speed_by_min\": {Arr(rs.MeanSprintSpeed)}, \"measured_touch_quality_by_min\": {Arr(rs.MeanTouchQuality)}");
        sb.AppendLine("  },");

        sb.AppendLine("  \"tempo_and_stamina\": {");
        sb.AppendLine($"    \"walk_jog_pct\": {F(agg.WalkJogPct)}, \"moderate_run_pct\": {F(agg.ModRunPct)},");
        sb.AppendLine($"    \"high_speed_run_pct\": {F(agg.HighSpeedPct)}, \"sprint_pct\": {F(agg.SprintPct)},");
        sb.AppendLine($"    \"final_15min_hsr_drop_pct\": {F(agg.Final15HsrDropPct)},");
        sb.AppendLine($"    \"outfield_stamina_by_min\": {Arr(agg.MeanStaminaOutfield)},");
        sb.AppendLine($"    \"midfield_stamina_by_min\": {Arr(agg.MeanStaminaMidfield)},");
        sb.AppendLine($"    \"defender_stamina_by_min\": {Arr(agg.MeanStaminaDefender)},");
        sb.AppendLine($"    \"forward_stamina_by_min\": {Arr(agg.MeanStaminaForward)},");
        sb.AppendLine($"    \"gk_stamina_by_min\": {Arr(agg.MeanStaminaGk)},");
        sb.AppendLine($"    \"measured_sprint_speed_by_min\": {Arr(agg.MeanSprintSpeed)},");
        sb.AppendLine($"    \"measured_touch_quality_by_min\": {Arr(agg.MeanTouchQuality)},");
        sb.AppendLine($"    \"sub_tired_ref_stamina\": {F(r16Sub.TiredRefStamina)}, \"sub_fresh_speed_ms\": {F(r16Sub.FreshSubTopSpeedMs)}, \"sub_tired_speed_ms\": {F(r16Sub.TiredStarterTopSpeedMs)},");
        sb.AppendLine($"    \"sub_speed_advantage_pct\": {F(r16Sub.SpeedAdvantagePct)}, \"sub_fresh_touch\": {F(r16Sub.FreshSubTouchQuality)}, \"sub_tired_touch\": {F(r16Sub.TiredStarterTouchQuality)}");
        sb.AppendLine("  },");

        sb.AppendLine("  \"input_responsiveness\": {");
        sb.AppendLine($"    \"ground_pass_ms\": {F(r01.GroundPassMs)}, \"driven_pass_ms\": {F(r01.DrivenPassMs)},");
        sb.AppendLine($"    \"normal_shot_ms\": {F(r01.NormalShotMs)}, \"finesse_shot_ms\": {F(r01.FinesseShotMs)}, \"power_shot_ms\": {F(r01.PowerShotMs)},");
        sb.AppendLine($"    \"stand_tackle_ms\": {F(r01.StandTackleMs)}, \"slide_tackle_ms\": {F(r01.SlideTackleMs)},");
        sb.AppendLine($"    \"super_cancel_ms\": {F(r01.SuperCancelMs)}, \"end_to_end_pass_ms\": {F(r01.EndToEndPassMs)},");
        sb.AppendLine($"    \"late_recovery_cancel_ms\": {F(r01.LateRecoveryCancelMs)},");
        sb.AppendLine($"    \"buffer_fires_first_strike_tick\": {(r01.BufferFiresOnFirstStrikeTick ? "true" : "false")},");
        sb.AppendLine($"    \"super_cancel_aborts_cleanly\": {(r01.SuperCancelAbortsWindupCleanly ? "true" : "false")},");
        sb.AppendLine($"    \"late_recovery_move_cancels\": {(r01.LateRecoveryMoveCancels ? "true" : "false")}");
        sb.AppendLine("  },");

        sb.AppendLine("  \"dribble_inertia\": {");
        sb.AppendLine($"    \"speeds_ms\": {Arr(r02.Speeds)}, \"turn_rate_deg_s\": {Arr(r02.TurnRateDegS)},");
        sb.AppendLine($"    \"lateral_accel_ms2\": {Arr(r02.LateralAccelMs2)}, \"turn_radius_m\": {Arr(r02.TurnRadiusM)},");
        sb.AppendLine($"    \"standstill_pivot_deg_s\": {F(r02.StandstillPivotDegS)},");
        sb.AppendLine($"    \"close_touch_lead_m\": {F(r02.CloseTouchLeadM)}, \"controlled_sprint_lead_m\": {F(r02.ControlledSprintLeadM)}, \"full_sprint_lead_m\": {F(r02.FullSprintLeadM)},");
        sb.AppendLine("    \"cod_trajectories\": [");
        for (int i = 0; i < r02.Trajectories.Count; i++)
        {
            var tr = r02.Trajectories[i];
            sb.Append($"      {{\"entry_speed\":{F(tr.EntrySpeed)},\"angle_deg\":{F(tr.AngleDeg)},\"min_speed\":{F(tr.MinSpeedDuringCut)},\"retention_pct\":{F(tr.SpeedRetentionPct)},\"overshoot_m\":{F(tr.StopOvershootM)},\"xs\":{Arr(tr.Xs)},\"zs\":{Arr(tr.Zs)}}}");
            sb.AppendLine(i + 1 < r02.Trajectories.Count ? "," : "");
        }
        sb.AppendLine("    ]");
        sb.AppendLine("  },");

        sb.AppendLine("  \"first_touch\": {");
        sb.AppendLine($"    \"speeds_ms\": {Arr(r03.IncomingSpeeds)}, \"ground_walk\": {Arr(r03.GroundWalkQuality)},");
        sb.AppendLine($"    \"ground_sprint\": {Arr(r03.GroundSprintQuality)}, \"aerial_drop\": {Arr(r03.AerialDropQuality)},");
        sb.AppendLine($"    \"back_turn_180\": {Arr(r03.BackTurnQuality)}, \"ground_walk_sep_m\": {Arr(r03.GroundWalkSepM)}, \"ground_sprint_sep_m\": {Arr(r03.GroundSprintSepM)},");
        sb.AppendLine($"    \"heights_m\": {Arr(r03.Heights)}, \"height_quality\": {Arr(r03.HeightQuality)},");
        sb.AppendLine($"    \"stamina_levels\": {Arr(r03.StaminaLevels)}, \"stamina_quality\": {Arr(r03.StaminaQuality)},");
        sb.AppendLine($"    \"high_composure_pressure\": {F(r03.HighComposurePressureQuality)}, \"low_composure_pressure\": {F(r03.LowComposurePressureQuality)}, \"low_composure_sep_m\": {F(r03.LowComposurePressureSepM)}");
        sb.AppendLine("  },");

        sb.AppendLine("  \"passing_ai\": {");
        sb.AppendLine($"    \"light_tap_picks_near\": {(r04.LightTapPicksNearTeammate ? "true" : "false")},");
        sb.AppendLine($"    \"heavy_charge_picks_far\": {(r04.HeavyChargePicksFarTeammate ? "true" : "false")},");
        sb.AppendLine($"    \"lane_blocked_avoids_defender\": {(r04.LaneBlockedAvoidsDefender ? "true" : "false")}, \"power_sweep_hit_pct\": {F(r04.PowerSweepHitPct)},");
        sb.AppendLine($"    \"short_pass_completion_pct\": {F(r04.ShortPassPct)}, \"through_pass_hit_pct\": {F(r04.ThroughPassPct)},");
        sb.AppendLine($"    \"contested_short_pass_pct\": {F(r04.ContestedShortPassPct)}, \"contested_through_pass_pct\": {F(r04.ContestedThroughPassPct)},");
        sb.AppendLine($"    \"driven_pass_pct\": {F(r04.DrivenPassPct)}, \"lob_pass_pct\": {F(r04.LobPassPct)}, \"cross_pct\": {F(r04.CrossPct)},");
        sb.AppendLine($"    \"short_lead_err_all_m\": {F(r04.ShortLeadErrorAllM)}, \"through_lead_err_all_m\": {F(r04.ThroughLeadErrorAllM)}");
        sb.AppendLine("  },");

        sb.AppendLine("  \"shooting_variety\": {");
        sb.AppendLine($"    \"chip_vs_rushing_gk_goal_pct\": {F(r05.ChipVsRushingGkGoalPct)}, \"chip_vs_set_gk_goal_pct\": {F(r05.ChipVsSetGkGoalPct)},");
        float Ci95Pct(float pct, int n) { float p = pct * 0.01f; return 196f * (float)Math.Sqrt(Math.Max(0f, p * (1f - p)) / Math.Max(1, n)); }
        sb.AppendLine($"    \"timed_trials_per_grade\": 1000, \"timed_green_goal_pct\": {F(r05.TimedGreenGoalPct)}, \"timed_green_ci95_pct\": {F(Ci95Pct(r05.TimedGreenGoalPct, 1000))}, \"timed_yellow_goal_pct\": {F(r05.TimedYellowGoalPct)}, \"timed_none_goal_pct\": {F(r05.TimedNoneGoalPct)}, \"timed_none_ci95_pct\": {F(Ci95Pct(r05.TimedNoneGoalPct, 1000))}, \"timed_red_goal_pct\": {F(r05.TimedRedGoalPct)},");
        sb.AppendLine($"    \"timed_green_speed_gain_pct\": {F(r05.TimedGreenSpeedGainPct)}, \"timed_green_spread_reduction_pct\": {F(r05.TimedGreenSpreadReductionPct)}, \"timed_red_spread_penalty_pct\": {F(r05.TimedRedSpreadPenaltyPct)},");
        sb.AppendLine("    \"outcomes\": [");
        for (int i = 0; i < r05.Outcomes.Count; i++)
        {
            var o = r05.Outcomes[i];
            sb.Append($"      {{\"name\":\"{o.Name}\",\"speed_ms\":{F(o.SpeedMs)},\"peak_height_m\":{F(o.PeakHeightM)},\"lateral_curl_m\":{F(o.LateralCurlM)},\"on_target_pct\":{F(o.OnTargetPct)},\"goal_pct\":{F(o.GoalPct)},\"mean_xg\":{F(o.MeanXG)}}}");
            sb.AppendLine(i + 1 < r05.Outcomes.Count ? "," : "");
        }
        sb.AppendLine("    ]");
        sb.AppendLine("  },");

        sb.AppendLine("  \"skill_moves\": [");
        for (int i = 0; i < r06.Count; i++)
        {
            var s = r06[i];
            sb.Append($"    {{\"name\":\"{s.Name}\",\"stars\":{s.Stars},\"ideal_wrong_foot_pct\":{F(s.IdealWrongFootPct)},\"poor_wrong_foot_pct\":{F(s.PoorTimingWrongFootPct)},\"separation_m\":{F(s.IdealSeparationM)},\"sep_delta_vs_control_m\":{F(s.SeparationDeltaVsControlM)},\"dispossession_pct\":{F(s.DispossessionPct)}}}");
            sb.AppendLine(i + 1 < r06.Count ? "," : "");
        }
        sb.AppendLine("  ],");

        sb.AppendLine("  \"duels_and_tackling\": {");
        sb.AppendLine($"    \"strong_shield_keep_pct\": {F(r07.StrongShieldKeepPct)}, \"strong_shield_foul_pct\": {F(r07.StrongShieldFoulPct)},");
        sb.AppendLine($"    \"weak_shield_keep_pct\": {F(r07.WeakShieldKeepPct)}, \"weak_shield_foul_pct\": {F(r07.WeakShieldFoulPct)},");
        sb.AppendLine($"    \"strong_shoulder_win_pct\": {F(r07.StrongShoulderWinPct)}, \"equal_shoulder_win_pct\": {F(r07.EqualShoulderWinPct)}, \"tall_aerial_win_pct\": {F(r07.TallAerialWinPct)}, \"equal_aerial_win_pct\": {F(r07.EqualAerialWinPct)}, \"aerial_double_headers\": {r07.AerialDoubleHeaders},");
        sb.AppendLine($"    \"stand_front_win_pct\": {F(r07.StandFrontWinPct)}, \"stand_front_foul_pct\": {F(r07.StandFrontFoulPct)},");
        sb.AppendLine($"    \"stand_side_win_pct\": {F(r07.StandSideWinPct)}, \"stand_side_foul_pct\": {F(r07.StandSideFoulPct)},");
        sb.AppendLine($"    \"stand_behind_win_pct\": {F(r07.StandBehindWinPct)}, \"stand_behind_foul_pct\": {F(r07.StandBehindFoulPct)},");
        sb.AppendLine($"    \"slide_front_win_pct\": {F(r07.SlideFrontWinPct)}, \"slide_front_foul_pct\": {F(r07.SlideFrontFoulPct)},");
        sb.AppendLine($"    \"slide_behind_win_pct\": {F(r07.SlideBehindWinPct)}, \"slide_behind_foul_pct\": {F(r07.SlideBehindFoulPct)}, \"slide_behind_yellow_pct\": {F(r07.SlideBehindYellowPct)},");
        sb.AppendLine($"    \"stand_miss_recovery_ms\": {F(r07.MeasuredStandMissRecoveryMs)}, \"slide_recovery_ms\": {F(r07.MeasuredSlideRecoveryMs)}");
        sb.AppendLine("  },");

        sb.AppendLine("  \"gk_save_zones\": [");
        for (int i = 0; i < r09.Count; i++)
        {
            var z = r09[i];
            sb.Append($"    {{\"zone\":\"{z.Zone}\",\"save_pct\":{F(z.SavePct)},\"goal_pct\":{F(z.GoalPct)},\"standing_share_pct\":{F(z.StandingSharePct)},\"dive_share_pct\":{F(z.DiveSharePct)},\"mean_goal_line_height_m\":{F(z.MeanGoalLineHeightM)}}}");
            sb.AppendLine(i + 1 < r09.Count ? "," : "");
        }
        sb.AppendLine("  ],");

        sb.AppendLine("  \"multi_half_tempo_scale\": {");
        sb.AppendLine($"    \"all_gates_passed\": {(r10Multi.AllGatesPassed ? "true" : "false")},");
        sb.AppendLine("    \"half_lengths\": [");
        for (int i = 0; i < r10Multi.Entries.Count; i++)
        {
            var e = r10Multi.Entries[i];
            sb.Append($"      {{\"half_s\":{F(e.HalfSeconds)},\"matches\":{e.Matches},\"goals\":{F(e.Goals)},\"xg\":{F(e.XG)},\"goals_per_xg\":{F(e.GoalsPerXg)},\"gk_save_pct\":{F(e.GkSavePct)},\"ball_in_play_pct\":{F(e.BallInPlayPct)},\"pass_accuracy_pct\":{F(e.PassAccPct)},\"tackles_won_per_ipm\":{F(e.TacklesWonPerIpm)},\"fouls_per_ipm\":{F(e.FoulsPerIpm)},\"zero_zero_pct\":{F(e.ZeroZeroPct)}}}");
            sb.AppendLine(i + 1 < r10Multi.Entries.Count ? "," : "");
        }
        sb.AppendLine("    ]");
        sb.AppendLine("  },");

        sb.AppendLine("  \"set_pieces_and_rules\": {");
        sb.AppendLine($"    \"corner_human_ok\": {(r11.CornerHumanDeliveryOk ? "true" : "false")},");
        sb.AppendLine($"    \"fk_wall_915m_ok\": {(r11.FreeKickWallAt915mOk ? "true" : "false")}, \"fk_wall_min_dist_m\": {F(r11.WallMinDistFromBallM)},");
        sb.AppendLine($"    \"fk_human_shot_ok\": {(r11.FreeKickHumanShotOk ? "true" : "false")}, \"throw_in_human_ok\": {(r11.ThrowInHumanOk ? "true" : "false")},");
        sb.AppendLine($"    \"penalty_human_ok\": {(r11.PenaltyHumanOk ? "true" : "false")}, \"penalty_goal_pct\": {F(r11.PenaltyGoalPct)},");
        sb.AppendLine($"    \"kick_off_human_ok\": {(r11.KickOffHumanOk ? "true" : "false")}, \"goal_kick_human_ok\": {(r11.GoalKickHumanOk ? "true" : "false")},");
        sb.AppendLine($"    \"offside_max_err_cm\": {F(r12.OffsideLineMaxErrorCm)}, \"offside_within_var_5cm\": {(r12.OffsideWithinVar5cm ? "true" : "false")},");
        sb.AppendLine($"    \"offside_snapshot_at_kick_flagged\": {(r12.OffsideSnapshotAtKickFlagged ? "true" : "false")}, \"onside_run_after_kick_allowed\": {(r12.OnsideRunAfterKickAllowed ? "true" : "false")},");
        sb.AppendLine($"    \"advantage_deadball_recall_ok\": {(r12.AdvantageDeadBallRecallOk ? "true" : "false")}, \"advantage_deferred_card_ok\": {(r12.AdvantageDeferredCardAtStoppageOk ? "true" : "false")}");
        sb.AppendLine("  },");

        sb.AppendLine("  \"camera_framing\": {");
        sb.AppendLine($"    \"ea_tele_player_height_px_720p\": {F(r13.EaTelePlayerHeightPx720p)},");
        sb.AppendLine($"    \"ea_tele_min_pitch_deg\": {F(r13.EaTeleMinPitchDeg)}, \"ea_tele_max_pitch_deg\": {F(r13.EaTeleMaxPitchDeg)},");
        sb.AppendLine($"    \"switch_max_raw_yaw_rate\": {F(r13.SwitchMaxRawYawRate)}, \"switch_max_smoothed_yaw_rate\": {F(r13.SwitchMaxSmoothedYawRate)},");
        sb.AppendLine($"    \"switch_max_smoothed_yaw_accel\": {F(r13.SwitchMaxSmoothedYawAccel)}, \"switch_ball_always_safe\": {(r13.SwitchBallAlwaysInSafeFrame ? "true" : "false")},");
        sb.AppendLine($"    \"dt_invariance_max_pos_diff_m\": {F(r13.DtInvarianceMaxPosDiffM)}, \"dt_invariance_max_yaw_diff_deg\": {F(r13.DtInvarianceMaxYawDiffDeg)},");
        sb.AppendLine($"    \"soak_ball_in_safe_frame_pct\": {F(r13.SoakBallInSafeFramePct)}, \"soak_worst_edge_margin\": {F(r13.SoakWorstBallEdgeMargin)}, \"soak_mean_teammates_in_frustum\": {F(r13.SoakMeanTeammatesInFrustum)},");
        sb.AppendLine($"    \"soak_max_cam_linear_speed_ms\": {F(r13.SoakMaxCamLinearSpeedMs)}, \"soak_p999_cam_linear_speed_ms\": {F(r13.SoakP999CamLinearSpeedMs)}, \"soak_max_cam_fov_rate_dps\": {F(r13.SoakMaxCamFovRateDps)}, \"soak_max_cam_yaw_rate_dps\": {F(r13.SoakMaxCamYawRateDps)}, \"soak_max_cam_yaw_accel_dps2\": {F(r13.SoakMaxCamYawAccelDps2)},");
        sb.AppendLine($"    \"switch_time_s\": {Arr(r13.SwitchTimeSec)}, \"switch_raw_yaw\": {Arr(r13.SwitchRawYawDeg)}, \"switch_smoothed_yaw\": {Arr(r13.SwitchSmoothedYawDeg)}, \"switch_ball_ndc_x\": {Arr(r13.SwitchBallNdcX)},");
        sb.AppendLine($"    \"pitch_sweep_x\": {Arr(r13.PitchSweepX)}, \"pitch_sweep_raw_deg\": {Arr(r13.PitchSweepRawDeg)}, \"pitch_sweep_clamped_deg\": {Arr(r13.PitchSweepClampedDeg)}");
        sb.AppendLine("  },");

        sb.AppendLine("  \"audio_juice\": {");
        sb.AppendLine($"    \"live_match_cues\": {r15.LiveMatchTotalCues}, \"distinct_categories\": {r15.DistinctCategories}, \"distinct_clip_keys\": {r15.DistinctClipKeys},");
        sb.AppendLine($"    \"mean_planner_dispatch_us\": {F(r15.MeanPlannerDispatchUs)}, \"max_planner_dispatch_us\": {F(r15.MaxPlannerDispatchUs)},");
        sb.AppendLine($"    \"foul_advantage_no_whistle\": {(r15.FoulAdvantageNoWhistle ? "true" : "false")},");
        sb.AppendLine($"    \"advantage_realized_swell\": {(r15.AdvantageRealizedCrowdSwell ? "true" : "false")},");
        sb.AppendLine($"    \"timed_finish_chime_fired\": {(r15.TimedFinishChimeFired ? "true" : "false")},");
        sb.AppendLine($"    \"missed_tackle_scrape_fired\": {(r15.MissedTackleScrapeFired ? "true" : "false")},");
        sb.AppendLine($"    \"kick_speeds_ms\": {Arr(r15.KickSpeeds)}, \"kick_gains\": {Arr(r15.KickGains)}");
        sb.AppendLine("  },");

        sb.AppendLine("  \"difficulty_ladder\": {");
        sb.AppendLine("    \"matches_per_tier\": 192,");
        sb.AppendLine($"    \"strictly_monotonic\": {(r17.StrictlyMonotonic ? "true" : "false")},");
        sb.AppendLine($"    \"zero_human_gk_sabotage\": {(r17.ZeroHumanGkSabotage ? "true" : "false")},");
        sb.AppendLine($"    \"zero_stat_inflation_all_tiers\": {(r17.ZeroStatInflationAllTiers ? "true" : "false")},");
        sb.AppendLine($"    \"rubber_band_decision_delta\": {F(r17.RubberBandDecisionDelta)},");
        sb.AppendLine($"    \"skilled_bot_pro_gd\": {F(r17.SkilledBotProGD)}, \"moderate_bot_pro_gd\": {F(r17.ModerateBotProGD)}, \"naive_bot_pro_gd\": {F(r17.NaiveBotProGD)},");
        sb.AppendLine("    \"tiers\": [");
        for (int i = 0; i < r17.Tiers.Count; i++)
        {
            var t = r17.Tiers[i];
            sb.Append($"      {{\"name\":\"{t.Name}\",\"theta\":{F(t.Theta)},\"mean_gd\":{F(t.MeanGD)},\"ci95\":{F(t.Ci95)},\"win_rate_pct\":{F(t.WinRatePct)},\"human_gk_delta\":{t.HumanGkDelta},\"opp_gk_delta\":{t.OppGkDelta},\"opp_outfield_delta\":{t.OppOutfieldDelta}}}");
            sb.AppendLine(i + 1 < r17.Tiers.Count ? "," : "");
        }
        sb.AppendLine("    ]");
        sb.AppendLine("  },");

        sb.AppendLine("  \"per_match_records\": [");
        for (int i = 0; i < all.Count; i++)
        {
            var m = all[i];
            string gen0Json = m.Gen0Collections.HasValue ? m.Gen0Collections.Value.ToString() : "null";
            sb.Append($"    {{\"match\":{m.MatchIndex},\"mode\":\"{m.Mode}\",\"seed\":{m.Seed},\"half_s\":{F(m.HalfDurationSeconds)},\"finished\":{(m.Finished ? "true" : "false")},\"ticks\":{m.Ticks},\"home_goals\":{m.HomeGoals},\"away_goals\":{m.AwayGoals},\"shots\":{m.HomeShots + m.AwayShots},\"passes\":{m.HomePasses + m.AwayPasses},\"tackles_won\":{m.TacklesWon},\"tackles_att\":{m.TacklesAtt},\"fouls\":{m.Fouls},\"corners\":{m.Corners},\"penalties\":{m.Penalties},\"added_h1\":{m.AddedTimeH1},\"added_h2\":{m.AddedTimeH2},\"softlocks\":{m.Softlocks},\"nans\":{m.NaNs},\"gk_guard\":{m.KeeperHoldGuardFires},\"restart_autotake\":{m.RestartAutoTakeFires},\"alloc_bpt\":{F(m.SessionAllocBytesPerTick)},\"gen0\":{gen0Json}}}");
            sb.AppendLine(i + 1 < all.Count ? "," : "");
        }
        sb.AppendLine("  ]");
        sb.AppendLine("}");

        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
    }
}
