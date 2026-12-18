// Headless True 90-Minute (5400s) Tactical Telemetry & Benchmark Runner for OpenFootball TeamAI (pure C#, zero Unity deps).
// Runs full 2x45-min matches across distinct tactical matchups in parallel, simulated late-match game-state scenarios,
// multi-seed determinism checks with subs & mentality shifts, and live varied-phase 22-agent perf/GC benchmarks.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using OpenFifa.Core;

public static class TacticsViz
{
    public static int Main(string[] args)
    {
        string outDir = args.Length > 0 ? args[0] : "/home/linuxuser/GameDev/review/goal-team-behavior";
        // Optional half-duration override in seconds (default 2700s = TRUE 90-minute 2x45m Premier League match!).
        float halfSec = args.Length > 1 ? float.Parse(args[1], CultureInfo.InvariantCulture) : 2700f;
        Directory.CreateDirectory(outDir);

        Console.WriteLine($"[TacticsViz] Running TRUE {halfSec * 2f / 60f:F0}-min ({halfSec * 2f:F0}s) tactical telemetry suite across 3 matchups in parallel...");
        var swTotal = Stopwatch.StartNew();

        // 0. Dedicated Live Multi-Phase 22-Agent Perf & Zero-GC Benchmark FIRST (clean heap, zero parallel thread noise!).
        var perf = RunPerfBenchmark(seed: 777UL);

        // 1. Three flagship tactical matchups (TRUE 90-minute matches, 7-man role-differentiated benches, WorldClass AI).
        var specs = new[]
        {
            ("433_highpress_vs_442_lowblock", "4-3-3 High-Press", "4-4-2 Counter Low-Block",
             TeamAITactics.FromStyle(TeamAIStyle.HighPress, TeamAIFormation.F433),
             TeamAITactics.FromStyle(TeamAIStyle.CounterAttack, TeamAIFormation.F442), 101UL),
            ("4231_possession_vs_352_wingplay", "4-2-3-1 Possession", "3-5-2 Wing-Play",
             TeamAITactics.FromStyle(TeamAIStyle.Possession, TeamAIFormation.F4231),
             TeamAITactics.FromStyle(TeamAIStyle.WingPlay, TeamAIFormation.F352), 202UL),
            ("433_possession_vs_442_parkthebus", "4-3-3 Possession", "4-4-2 Park-The-Bus",
             TeamAITactics.FromStyle(TeamAIStyle.Possession, TeamAIFormation.F433),
             TeamAITactics.FromStyle(TeamAIStyle.ParkTheBus, TeamAIFormation.F442), 303UL),
        };
        var matches = new MatchReport[specs.Length];
        MatchReport matchACheck = null;
        Parallel.For(0, specs.Length + 1, i =>
        {
            if (i < specs.Length)
            {
                var s = specs[i];
                matches[i] = RunMatch(s.Item1, s.Item2, s.Item3, s.Item4, s.Item5, s.Item6, halfSec, collectSnapshots: true);
            }
            else
            {
                var s0 = specs[0];
                matchACheck = RunMatch(s0.Item1 + "_det", s0.Item2, s0.Item3, s0.Item4, s0.Item5, s0.Item6, halfSec, collectSnapshots: false);
            }
        });

        // 2. Multi-seed Determinism Matrix (3 seeds x 3 pairings + TRUE 90-minute Match A rolling 45-checkpoint verification!)
        var det = RunMultiSeedDeterminism(new[] { 101UL, 202UL, 303UL });
        int m90Matched = 0;
        bool m90RollOk = matchACheck != null && matchACheck.FinalHash == matches[0].FinalHash &&
                         matchACheck.CheckpointHashes.Count == matches[0].CheckpointHashes.Count &&
                         matches[0].CheckpointHashes.Count > 0;
        if (m90RollOk)
        {
            for (int c = 0; c < matches[0].CheckpointHashes.Count; c++)
            {
                if (matches[0].CheckpointHashes[c] != matchACheck.CheckpointHashes[c]) { m90RollOk = false; break; }
                m90Matched++;
            }
        }
        det.Flagship90MinVerified = m90RollOk;
        det.CheckpointsMatched += m90Matched;
        det.Match90Hash1 = $"{matches[0].FinalHash:X16}";
        det.Match90Hash2 = matchACheck != null ? $"{matchACheck.FinalHash:X16}" : "";
        if (!det.Flagship90MinVerified) det.AllIdentical = false;
        Console.WriteLine($"[TacticsViz] Multi-Seed + 90-Min Determinism ({det.SeedsChecked} seeds + 90' rerun): {det.AllIdentical} (90' hash {det.Match90Hash1} == {det.Match90Hash2}, 90'_checkpoints={m90Matched}, total_checkpoints={det.CheckpointsMatched})");

        // 3. Simulated Late-Match Game-State Adaptation (minutes 70'-90' live simulation from forced 0-1, 1-1, 1-0 across 5 seeds).
        var gameState = RunSimulatedGameStateAdaptation();

        // 4. Multi-seed (5 seeds x 3 pairings = 15 matches) Opta distribution summary (R17/R19) + 5-seed bypass compaction.
        var multiSeed = RunMultiSeedOpta();

        // 5. Shipped default 6-minute (360s) broadcast half-length parity check (3 pairings x 3 seeds = 9 matches)
        // proving identical tactical identity separation & realism at the exact default menu half length!
        var shipped360 = RunShipped360Verification();

        string rawPath = Path.Combine(outDir, "raw_telemetry.json");
        WriteFullTelemetryJson(rawPath, matches, halfSec * 2f, det, gameState, perf, multiSeed, shipped360);

        Console.WriteLine($"[TacticsViz] Done in {swTotal.Elapsed.TotalSeconds:F2}s -> {rawPath}");
        return 0;
    }

    private sealed class SnapshotPlayer
    {
        public int Id, Team, Slot;
        public string Role, Intent;
        public float X, Y, Vx, Vy;
    }

    private sealed class PressSnapshot
    {
        public float Minute;
        public int PressingTeam;
        public string PressingLabel, Phase;
        public float BallX, BallY, P1Dist, P2Dist;
        public int OwnerId, Presser1Id, Presser2Id;
        public List<SnapshotPlayer> Players = new List<SnapshotPlayer>();
    }

    private sealed class TimelinePoint
    {
        public float Minute;
        public int PossTeam;
        public float HomeVertComp, HomeHorizComp, HomeLineHeight, HomeBack4Std, HomeGkDepth;
        public float AwayVertComp, AwayHorizComp, AwayLineHeight, AwayBack4Std, AwayGkDepth;
    }

    private sealed class TeamTelemetry
    {
        public string Label, Formation, Style;
        public int Goals, Shots, ShotsOnTarget, Passes, PassesCompleted, Offsides, Fouls, YellowCards, RedCards, ManDownTicks, ShotsUncontested, TacklesWon, TacklesAttempted, Interceptions, SubsMade;
        public float ExpectedGoals, PossessionPct, Ppda;
        public double[] SlotSumX = new double[11];
        public double[] SlotSumY = new double[11];
        public int[] SlotSamples = new int[11];
        public double[] PassOriginSumX = new double[11];
        public double[] PassOriginSumY = new double[11];
        public int[] PassOriginCount = new int[11];
        public string[] SlotRoles = new string[11];
        public int[,] PassMatrix = new int[11, 11];
        public int[] SlotPasses = new int[11];

        public double[,,] PhaseSlotSumX = new double[6, 11, 1];
        public double[,,] PhaseSlotSumY = new double[6, 11, 1];
        public int[,] PhaseSlotN = new int[6, 11];

        public List<float> DefVertLengths = new List<float>();
        public List<float> DefHorizWidths = new List<float>();
        public List<float> DefLineHeights = new List<float>();
        public List<float> DefBack4Stds = new List<float>();
        public List<float> DefCbSpacing = new List<float>();
        public List<float> DefGkDepths = new List<float>();
        public List<float> DefActionHeights = new List<float>();
        public List<float> AllLineHeights = new List<float>();
        public List<float> AllGkDepths = new List<float>();

        public int ClumpPairs, TotalTeammatePairs;
        public int Swarm45Ticks, Swarm70Ticks, DefTicks;
        public int OverlapTicks, UnderlapTicks, WeakFbTuckTicks, AttackWideTicks;
        public int StrikerRunBehindTicks, StrikerCheckTicks, StrikerPinTicks, StrikerBoxTicks, AttackTicks, AttackOwnerTicks;
        public int MidfieldHalfSpaceTicks, MidfieldTriangleTicks, ThirdManPasses;
        public int BuildupPasses, BuildupShortPasses, BuildupSwitches, BuildupDirectExits, BuildupPressedPasses, BuildupGkPasses;
        public int CounterAttackBursts, TransitionBursts, CounterAttackSprintTicks;
        public int CounterPressTicks, CounterPressRegains, CounterPressBypasses, MidBlockDropTicks;
        public int BoxAttackSamples, BoxStackedPairs, BoxNearPost, BoxCutback, BoxFarPost, BoxEdge;
        public int BackpassLoopSequences;
        public int GkSweepTicks;
        public int ZonalHandoffs, ZonalHandoffsAll, MarkingActiveTicks;
        public int BetweenLinesReceptions;
        public int WideChannelSamples, TotalOutfieldSamples;
        public double[] SlotDistanceM = new double[11];
        public double[] SlotStarterDistM = new double[11];
        public double[] SlotSubDistM = new double[11];
        public int[] SlotStarterLiveTicks = new int[11];
        public bool[] SlotSubbed = new bool[11];
        public float[] EndStamina = new float[11];
        public int[] SlotStationaryTicks = new int[11];
        public int[] SlotStationaryRun = new int[11];
        public int[] SlotLiveTicks = new int[11];
        public int[,] HeatmapGrid = new int[21, 14];
        public List<float[]> BoxOccupantPoints = new List<float[]>();
        public float EarlyPressRate, LatePressRate, EarlyPpda, LatePpda;
        public int EarlyDefTicks, EarlyHighPressTicks, LateDefTicks, LateHighPressTicks;
        public int EarlyOppPassesPress, EarlyDefActsPress, LateOppPassesPress, LateDefActsPress;
        public int EarlyOppPassesPressAll, EarlyDefActsPressAll, LateOppPassesPressAll, LateDefActsPressAll;
        public int StrikerReceptionsFeet, StrikerReceptionsInBehind, StrikerReceptionsBox;
        public int ZoneBinsOccupied;
        // Expanded outcome telemetry (R03, R05, R08, R09, R10, R11, R12, R13, R16)
        public int WideTrapEvents, WideTrapP2Inside, WideTrapFarTuck, WideTrapForcedBack, WideTrapRegain5s;
        public int FbCompletedOverlaps, FbOverlapReceptions;
        public int BuildupPressedShort, BuildupPressedSwitch, BuildupPressedDirect, BuildupPressedTurnover;
        public int BuildupUnpressedPasses, BuildupUnpressedShort, BuildupUnpressedTurnover;
        public List<float> Recovery6Sec = new List<float>();
        public float TransitionXgConceded;
        public int CounterPressEvents, CounterPressRegain5s;
        public List<float> Bypass5sVertComp = new List<float>();
        public List<float> Bypass5sLineHeight = new List<float>();
        public int Bypass5s6GoalSideCount, Bypass5s6GoalSideTotal;
        public int OffsideTrapStepUps;
        public int OppBoxReceptions, OppBoxReceptionsMarked;
        public int GkSweepsAttempted, GkSweepsWon;
        public List<float> MinSpacingM = new List<float>();
        public int Trio4mTicks, SpacingSampleTicks;
        public int[,] PlayerOccGrid = new int[21, 14];
        public List<float[]> OnBallBoxPoints = new List<float[]>();
        public int BoxCrossDeliveries, BoxDeliveryHasNear, BoxDeliveryHasFar, BoxDeliveryHasCut;
        public int SubWindowsUsed;
        public List<SubEvent> SubEvents = new List<SubEvent>();
    }

    private sealed class SubEvent
    {
        public float Minute;
        public int Slot;
        public string Role;
        public string RoleOn;
        public float StaminaOff;
        public float StaminaOn = 1.0f;
    }

    private sealed class MultiSeedTeamSummary
    {
        public string Label;
        public int Seeds;
        public float ShotsMean, XgMean, PassCompMean, PpdaMean, OffsidesMean, OffsidesStd, FoulsMean, YellowsMean, RedCardsMean;
        public float OffsidesMin = 999f, OffsidesMax = 0f;
        public float[] OffsidesPerSeed = new float[5];
        public float[] ShotsPerSeed = new float[5];
        public float[] PpdaPerSeed = new float[5];
        public int GkSweepsAttempted, GkSweepsWon;
        public double LiveTrailLineSum, LiveLeadLineSum, LiveTrailBoxSum, LiveLeadBoxSum;
        public int LiveTrailDefN, LiveLeadDefN, LiveTrailAttN, LiveLeadAttN;
        public int LevelEarlyOppPasses, LevelEarlyDefActs, LevelLateOppPasses, LevelLateDefActs;
        public List<float> Bypass5sVertCompAll = new List<float>();
    }

    private sealed class Shipped360Summary
    {
        public string Label;
        public int Seeds;
        public float GoalsPerMatch, ShotsPerMatch, XgPerMatch, XgPerShot, PassCompPct, PpdaPooled, DefLineM, UncontestedPct, BoxMarkedPct, OffsidesPerMatch;
    }

    private sealed class MatchReport
    {
        public string Key;
        public ulong FinalHash;
        public int TotalTicks;
        public List<ulong> CheckpointHashes = new List<ulong>(48);
        public TeamTelemetry Home = new TeamTelemetry();
        public TeamTelemetry Away = new TeamTelemetry();
        public List<TimelinePoint> Timeline = new List<TimelinePoint>();
        public List<PressSnapshot> PressSnapshots = new List<PressSnapshot>();
        public PressSnapshot OverlapSnapshot;
        public PressSnapshot BuildupSnapshot;
        public PressSnapshot CornerSnapshot;
    }

    private sealed class DeterminismReport
    {
        public bool AllIdentical = true;
        public bool Flagship90MinVerified = true;
        public int SeedsChecked;
        public int CheckpointsMatched;
        public string SampleHash1 = "";
        public string SampleHash2 = "";
        public string Match90Hash1 = "";
        public string Match90Hash2 = "";
    }

    private sealed class GameStateReport
    {
        public float TrailingLineHeight, BalancedLineHeight, LeadingLineHeight;
        public float TrailingBoxAttackersMean, LeadingBoxAttackersMean;
        public float TrailingDefWidthM, LeadingDefWidthM;
        public float TrailingPassCompletion, LeadingPassCompletion;
        public float TrailingSecPerPoss, LeadingSecPerPoss;
        public float TrailingPassesPerMin, LeadingPassesPerMin;
        public int TrailingShots, LeadingShots;
        public float TrailingXg, LeadingXg;
        public string TrailingMentality = "", LeadingMentality = "";
        public int SeedsSimulated;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Timespec { public long tv_sec; public long tv_nsec; }
    [DllImport("libc")]
    private static extern int clock_gettime(int clk_id, out Timespec tp);
    private static double ThreadCpuUs()
    {
        // CLOCK_THREAD_CPUTIME_ID = 3 on Linux: measures exact CPU execution time excluding host VM preemption.
        if (clock_gettime(3, out var ts) == 0) return ts.tv_sec * 1e6 + ts.tv_nsec * 1e-3;
        return Stopwatch.GetTimestamp() * 1e6 / Stopwatch.Frequency;
    }

    private sealed class PerfReport
    {
        public double FullMeanUs, FullP95Us, FullP99Us, FullP999Us, FullMaxUs;
        public double AiOnlyMeanUs, AiOnlyP95Us, AiOnlyP99Us, AiOnlyP999Us, AiOnlyMaxUs;
        public double AiCpuMeanUs, AiCpuP95Us, AiCpuP99Us, AiCpuMaxUs;
        public double AiComputeMeanUs, AiComputeP99Us, AiComputeP999Us, AiComputeMaxUs;
        public double SteadyAllocBytesPerTick, AiOnlyAllocBytesPerTick;
        public int SteadyGen0Collections, LiveTicksMeasured;
    }

    private static SimVec3[] KickoffSpotsFor(TeamAIFormation f, PitchSpec pitch)
    {
        var spots = new SimVec3[TeamAIFormations.SlotCount];
        spots[0] = new SimVec3(0f, 0f, -(pitch.HalfLength - 2.5f));
        for (int s = 1; s < TeamAIFormations.SlotCount; s++)
        {
            var sl = TeamAIFormations.GetSlot(f, s);
            float x = sl.Lateral * (pitch.HalfWidth - 6f);
            float z = -38f + sl.BlockDepth * 33f;
            if (z > -2.5f) z = -2.5f;
            if (s != 10 && Math.Sqrt(x * x + z * z) < 10.5) z = -11f;
            spots[s] = new SimVec3(x, 0f, z);
        }
        return spots;
    }

    /// <summary>Role-differentiated realistic Premier League player attributes (equal across both teams by role).</summary>
    private static SimPlayerAttributes RoleAttributes(TeamAIRole role)
    {
        if (role == TeamAIRole.GK)
        {
            var g = SimPlayerAttributes.DefaultGoalkeeper();
            g.GkDiving = 84; g.GkReflexes = 85; g.GkPositioning = 84; g.GkHandling = 83;
            g.ShortPassing = 78; g.LongPassing = 80; g.Vision = 76;
            return g;
        }
        var a = new SimPlayerAttributes();
        switch (role)
        {
            case TeamAIRole.CB:
                a.Pace = 75; a.Acceleration = 74; a.Stamina = 78; a.Strength = 86; a.StandingTackle = 85; a.SlidingTackle = 83;
                a.ShortPassing = 80; a.LongPassing = 78; a.Vision = 75; a.Dribbling = 72; a.BallControl = 78; a.Reactions = 83; a.Finishing = 62;
                break;
            case TeamAIRole.FB:
                a.Pace = 84; a.Acceleration = 83; a.Stamina = 84; a.Strength = 76; a.StandingTackle = 81; a.SlidingTackle = 80;
                a.ShortPassing = 81; a.Crossing = 83; a.Vision = 78; a.Dribbling = 80; a.BallControl = 81; a.Reactions = 81; a.Finishing = 68;
                break;
            case TeamAIRole.DM:
                a.Pace = 76; a.Acceleration = 76; a.Stamina = 86; a.Strength = 82; a.StandingTackle = 84; a.SlidingTackle = 81;
                a.ShortPassing = 85; a.LongPassing = 84; a.Vision = 84; a.Dribbling = 80; a.BallControl = 84; a.Reactions = 84; a.Finishing = 72;
                break;
            case TeamAIRole.CM:
                a.Pace = 79; a.Acceleration = 80; a.Stamina = 85; a.Strength = 77; a.StandingTackle = 79; a.SlidingTackle = 76;
                a.ShortPassing = 86; a.LongPassing = 84; a.Vision = 86; a.Dribbling = 83; a.BallControl = 85; a.Reactions = 83; a.Finishing = 77;
                break;
            case TeamAIRole.AM:
                a.Pace = 82; a.Acceleration = 84; a.Stamina = 81; a.Strength = 72; a.StandingTackle = 68; a.SlidingTackle = 64;
                a.ShortPassing = 86; a.LongPassing = 82; a.Vision = 88; a.Dribbling = 86; a.BallControl = 87; a.Reactions = 84; a.Finishing = 82;
                break;
            case TeamAIRole.W:
                a.Pace = 88; a.Acceleration = 88; a.Stamina = 80; a.Strength = 71; a.StandingTackle = 64; a.SlidingTackle = 60;
                a.ShortPassing = 81; a.Crossing = 84; a.Vision = 81; a.Dribbling = 87; a.BallControl = 86; a.Reactions = 83; a.Finishing = 81;
                break;
            default: // ST
                a.Pace = 85; a.Acceleration = 85; a.Stamina = 79; a.Strength = 81; a.StandingTackle = 58; a.SlidingTackle = 55;
                a.ShortPassing = 79; a.LongPassing = 72; a.Vision = 79; a.Dribbling = 83; a.BallControl = 84; a.Reactions = 85; a.Finishing = 86; a.Composure = 85;
                break;
        }
        return a;
    }

    private static SimPlayerAttributes[] BuildRoleBench(TeamAIFormation f)
    {
        // Authentic 7-man PL matchday bench matched to formation: 2 natural STs for 2-striker formations,
        // and natural DM + CB + FB + CM + W + ST cover for 1-striker formations (never forcing dual-FB swaps).
        int stCount = 0;
        for (int s = 1; s < 11; s++) if (TeamAIFormations.RoleOf(f, s) == TeamAIRole.ST) stCount++;
        if (stCount >= 2)
        {
            return new[]
            {
                RoleAttributes(TeamAIRole.GK),
                RoleAttributes(TeamAIRole.CB),
                RoleAttributes(TeamAIRole.FB),
                RoleAttributes(TeamAIRole.CM),
                RoleAttributes(TeamAIRole.W),
                RoleAttributes(TeamAIRole.ST),
                RoleAttributes(TeamAIRole.ST),
            };
        }
        return new[]
        {
            RoleAttributes(TeamAIRole.GK),
            RoleAttributes(TeamAIRole.CB),
            RoleAttributes(TeamAIRole.FB),
            RoleAttributes(TeamAIRole.DM),
            RoleAttributes(TeamAIRole.CM),
            RoleAttributes(TeamAIRole.W),
            RoleAttributes(TeamAIRole.ST),
        };
    }

    private static string InferBenchRole(SimPlayerAttributes a)
    {
        if (a == null) return "SUB";
        if (a.IsGoalkeeper || a.GkDiving >= 70) return "GK";
        if (a.Finishing >= 84 && a.StandingTackle <= 62) return "ST";
        if (a.Pace >= 86 && a.Crossing >= 82 && a.StandingTackle <= 68) return "W";
        if (a.Strength >= 84 && a.StandingTackle >= 84 && a.Pace <= 77) return "CB";
        if (a.Crossing >= 81 && a.StandingTackle >= 79 && a.Pace >= 82) return "FB";
        if (a.StandingTackle >= 82 && a.ShortPassing >= 83) return "DM";
        if (a.Vision >= 86 && a.Dribbling >= 85 && a.StandingTackle <= 72) return "AM";
        return "CM";
    }

    private static MatchSetup BuildSetup(TeamAIFormation homeF, TeamAIFormation awayF, ulong seed)
    {
        var setup = MatchSetup.CreateDefault(seed);
        setup.HomeFormation = KickoffSpotsFor(homeF, PitchSpec.Standard);
        setup.AwayFormation = KickoffSpotsFor(awayF, PitchSpec.Standard);
        setup.HomeBench = BuildRoleBench(homeF);
        setup.AwayBench = BuildRoleBench(awayF);
        for (int s = 0; s < 11; s++)
        {
            setup.Home[s] = RoleAttributes(TeamAIFormations.RoleOf(homeF, s));
            setup.Away[s] = RoleAttributes(TeamAIFormations.RoleOf(awayF, s));
        }
        return setup;
    }

    private static void CopyAttr(SimPlayerAttributes src, SimPlayerAttributes dst)
    {
        dst.Pace = src.Pace; dst.Acceleration = src.Acceleration; dst.Agility = src.Agility;
        dst.Balance = src.Balance; dst.Stamina = src.Stamina; dst.Strength = src.Strength;
        dst.Reactions = src.Reactions; dst.Dribbling = src.Dribbling; dst.BallControl = src.BallControl;
        dst.ShortPassing = src.ShortPassing; dst.LongPassing = src.LongPassing; dst.Crossing = src.Crossing;
        dst.Vision = src.Vision; dst.Finishing = src.Finishing; dst.ShotPower = src.ShotPower;
        dst.LongShots = src.LongShots; dst.Curve = src.Curve; dst.Heading = src.Heading;
        dst.Composure = src.Composure; dst.StandingTackle = src.StandingTackle; dst.SlidingTackle = src.SlidingTackle;
        dst.Aggression = src.Aggression; dst.GkDiving = src.GkDiving; dst.GkReflexes = src.GkReflexes;
        dst.GkPositioning = src.GkPositioning; dst.GkHandling = src.GkHandling;
    }

    private static SinglePlayerMatchSession CreateEqualAISession(TeamAITactics homeTac, TeamAITactics awayTac, ulong seed, float halfSec)
    {
        var setup = BuildSetup(homeTac.Formation, awayTac.Formation, seed);
        // Shipped MatchSimConfig.CreateBroadcast path (exact same config entry point as SinglePlayerMatchController!):
        // scales dead-ball timings cleanly to real Opta 90-min cadence (~59-61% ball-in-play) at halfSec=2700f.
        var cfg = MatchSimConfig.CreateBroadcast(halfSec, holdAtHalfTime: false, enableStoppageTime: false);
        var opts = new SinglePlayerMatchOptions
        {
            Level = TeamAIDifficultyLevel.Professional, // 0 outfield delta
            HumanTeam = SimTeam.Home,
            Seed = seed,
            Setup = setup,
            Config = cfg,
            HomeTactics = homeTac.Clone(),
            AwayTactics = awayTac.Clone(),
            AIManager = true,
            EnableReplayRecording = false
        };
        var session = new SinglePlayerMatchSession(opts);
        // Restore exact role attributes without any Home/Away asymmetry
        for (int s = 0; s < 11; s++)
        {
            CopyAttr(setup.Home[s], session.Sim.AttributesOf(s));
            CopyAttr(setup.Away[s], session.Sim.AttributesOf(11 + s));
        }
        session.AI.RefreshRatings();
        // Equal Premier League / WorldClass intelligence (theta=0.85, MaxDefend=1) on both sides
        var eqDiff = new TeamAIDifficulty(0.85f);
        session.Director.Brains[0].SetDifficulty(eqDiff);
        session.Director.Brains[1].SetDifficulty(eqDiff);
        session.Director.Brains[0].Manager.ForDifficulty(0.85f);
        session.Director.Brains[1].Manager.ForDifficulty(0.85f);
        return session;
    }

    private static MatchReport RunMatch(string key, string homeLabel, string awayLabel, TeamAITactics homeTac, TeamAITactics awayTac, ulong seed, float halfSec, bool collectSnapshots = true)
    {
        var session = CreateEqualAISession(homeTac, awayTac, seed, halfSec);
        var stats = new MatchTacticsStats(60);
        var rep = new MatchReport { Key = key };
        rep.Home.Label = homeLabel; rep.Home.Formation = TeamAIFormations.Name(homeTac.Formation); rep.Home.Style = homeTac.Style.ToString();
        rep.Away.Label = awayLabel; rep.Away.Formation = TeamAIFormations.Name(awayTac.Formation); rep.Away.Style = awayTac.Style.ToString();

        for (int s = 0; s < 11; s++)
        {
            rep.Home.SlotRoles[s] = SideLabel(homeTac.Formation, s);
            rep.Away.SlotRoles[s] = SideLabel(awayTac.Formation, s);
        }

        var pitch = session.Sim.Config.Pitch;
        int lastPassFrom0 = -1, lastPassTo0 = -1, prevPassFrom0 = -1, lastPassFrom1 = -1, lastPassTo1 = -1, prevPassFrom1 = -1;
        int backpassRun0 = 0, backpassRun1 = 0;
        float lastPassDepth0 = 0f, lastPassDepth1 = 0f, prevPassDepth0 = 0f, prevPassDepth1 = 0f;
        float lastPassOrigX0 = 0f, lastPassOrigY0 = 0f, lastPassOrigX1 = 0f, lastPassOrigY1 = 0f;
        var prevPos = new SimVec3[22];
        var prevStamina = new float[22];
        bool primedPos = false;
        int lastSnapTick = -99999;
        bool capturedBypass = false;
        int bypassArmTick = -1, bypassTeam = -1;
        int prevBypasses0 = 0, prevBypasses1 = 0;
        var lastLossTick = new[] { -99999, -99999 };
        var recoveryRecorded = new[] { true, true };
        var bypass5sTick = new[] { -1, -1 };
        var wideTrapArmTick = new[] { -99999, -99999 };
        var wideTrapArmDepth = new[] { 0f, 0f };
        var wideTrapCountedBack = new[] { true, true };
        var wideTrapCountedP2 = new[] { true, true };
        var wideTrapHadRestart = new[] { false, false };
        var cpStartTick = new[] { -99999, -99999 };
        var cpRegainCounted = new[] { true, true };
        var cpHadRestart = new[] { false, false };
        var cpLossDepthM = new[] { 0f, 0f };
        var cpLossPos = new[] { SimVec3.Zero, SimVec3.Zero };
        var prevInPoss = new[] { false, false };
        var prevPhase = new[] { TeamAIPhase.MidBlock, TeamAIPhase.MidBlock };
        var prevOwner = -1;
        var lastBuildupPressed = new[] { false, false };
        var lastBuildupPassTick = new[] { -99999, -99999 };
        var overlapArmedTick = new[] { -99999, -99999 };
        var lastOverlapCountTick = new[] { -99999, -99999 };
        var overlapFbId = new[] { -1, -1 };
        var gkSweepEpisodeTick = new[] { -99999, -99999 };
        var gkSweepWonThisEp = new[] { true, true };
        var prevDefBackZ = new float[2, 4];
        var prevDefBackInit = new[] { false, false };
        var prevDefBallDepth = new[] { 0f, 0f };
        var lastOffsideStepTick = new[] { -99999, -99999 };

        int maxTicks = (int)(halfSec * 2f * 60f) + 25000;
        int tick = 0;
        while (!session.IsFinished && tick < maxTicks)
        {
            for (int pi = 0; pi < 22; pi++) prevStamina[pi] = session.Sim.State.Players[pi].Stamina;
            var events = session.StepOnce(null);
            stats.Observe(session.Sim, events);
            var st = session.Sim.State;
            var world = session.AI.World;
            float prog = world.MatchProgress;

            for (int e = 0; e < events.Count; e++)
            {
                var ev = events[e];
                int tIdx = ev.Team == SimTeam.Home ? 0 : (ev.Team == SimTeam.Away ? 1 : -1);
                if (tIdx < 0) continue;
                var tt = tIdx == 0 ? rep.Home : rep.Away;
                var oppTt = tIdx == 0 ? rep.Away : rep.Home;
                var oppSim = tIdx == 0 ? SimTeam.Away : SimTeam.Home;
                int sign = MatchTacticsStats.AttackSign(ev.Team, ev.Half);
                float evDepthM = ev.Position.Z * sign + pitch.HalfLength;

                if (ev.Type == MatchEventType.Offside) tt.Offsides++;
                else if (ev.Type == MatchEventType.Substitution)
                {
                    tt.SubsMade++;
                    int subSlot = ev.Detail >= 0 && ev.Detail < 11 ? ev.Detail : (ev.PlayerId >= 0 && ev.PlayerId < 22 ? session.AI.SlotOfPlayer[ev.PlayerId] : 0);
                    float stamOff = ev.Value > 0f ? ev.Value : (ev.PlayerId >= 0 && ev.PlayerId < 22 ? prevStamina[ev.PlayerId] : 0f);
                    string slotRole = subSlot >= 0 && subSlot < 11 ? tt.SlotRoles[subSlot] : "SUB";
                    var benchArr = session.Sim.GetBenchPlayersReadOnly(tIdx);
                    string benchRoleOn = (benchArr != null && ev.OtherPlayerId >= 0 && ev.OtherPlayerId < benchArr.Length)
                        ? InferBenchRole(benchArr[ev.OtherPlayerId])
                        : "SUB";
                    if (subSlot >= 0 && subSlot < 11) tt.SlotSubbed[subSlot] = true;
                    tt.SubEvents.Add(new SubEvent
                    {
                        Minute = prog * 90f,
                        Slot = subSlot,
                        Role = slotRole,
                        RoleOn = benchRoleOn,
                        StaminaOff = stamOff,
                        StaminaOn = 1.0f
                    });
                }
                else if (ev.Type == MatchEventType.YellowCard) tt.YellowCards++;
                else if (ev.Type == MatchEventType.RedCard) tt.RedCards++;
                else if (ev.Type == MatchEventType.Shot)
                {
                    // Check if shot was uncontested (no opponent defender within 2.5 m)
                    int oFirstSh = (1 - tIdx) * 11;
                    bool contested = false;
                    for (int s = 1; s < 11; s++)
                    {
                        int did = oFirstSh + s;
                        if (!st.Players[did].SentOff && SimMath.FlatDistance(st.Players[did].Position, ev.Position) <= 2.5f)
                        { contested = true; break; }
                    }
                    if (!contested) tt.ShotsUncontested++;
                    // On-ball box event (identical to StatsBomb Pass/Shot/Carry with x>=80, 12<=y<=56)
                    float syOpta = ev.Position.X * sign + pitch.HalfWidth;
                    if (evDepthM >= 80f && syOpta >= 12f && syOpta <= 56f && tt.OnBallBoxPoints.Count < 4500)
                        tt.OnBallBoxPoints.Add(new[] { evDepthM, syOpta, 1f });
                    // Transition xG conceded within 12 s of opponent losing possession
                    if (tick - lastLossTick[1 - tIdx] <= 720)
                        oppTt.TransitionXgConceded += ev.Value;
                }
                else if (ev.Type == MatchEventType.Tackle || ev.Type == MatchEventType.Interception || ev.Type == MatchEventType.Foul)
                {
                    tt.DefActionHeights.Add(evDepthM);
                    if (ev.PlayerId >= 0 && ev.PlayerId < 22 && session.AI.SlotOfPlayer[ev.PlayerId] > 0 && ev.Type != MatchEventType.Foul)
                    {
                        float dyOpta = ev.Position.X * sign + pitch.HalfWidth;
                        int hbx = Math.Max(0, Math.Min(20, (int)(evDepthM / 105f * 21f)));
                        int hby = Math.Max(0, Math.Min(13, (int)(dyOpta / 68f * 14f)));
                        tt.HeatmapGrid[hbx, hby] += 1;
                    }
                    if (MatchTacticsStats.InPressZone(ev.Team, ev.Half, ev.Position, pitch))
                    {
                        if (prog < 0.44f) tt.EarlyDefActsPressAll++;
                        else if (prog > 0.56f) tt.LateDefActsPressAll++;
                        int gdDef = tIdx == 0 ? (st.HomeScore - st.AwayScore) : (st.AwayScore - st.HomeScore);
                        if (gdDef >= 0)
                        {
                            if (prog < 0.44f) tt.EarlyDefActsPress++;
                            else if (prog > 0.56f) tt.LateDefActsPress++;
                        }
                    }
                    if (session.Director.Brains[tIdx].Phase == TeamAIPhase.CounterPress && ev.Type != MatchEventType.Foul)
                        tt.CounterPressRegains++;
                    if (ev.Type != MatchEventType.Foul && st.Phase == SimMatchPhase.InPlay && !cpHadRestart[tIdx] &&
                        cpLossDepthM[tIdx] >= 35f && tick - cpStartTick[tIdx] <= 300 && !cpRegainCounted[tIdx] &&
                        SimMath.FlatDistance(ev.Position, cpLossPos[tIdx]) <= 35f)
                    {
                        var brCpEv = session.Director.Brains[tIdx];
                        bool nearPresser = (brCpEv.PresserIndex >= 0 && SimMath.FlatDistance(st.Players[brCpEv.PresserIndex].Position, ev.Position) <= 4.5f) ||
                                           (brCpEv.SecondPresserIndex >= 0 && SimMath.FlatDistance(st.Players[brCpEv.SecondPresserIndex].Position, ev.Position) <= 4.5f);
                        if (nearPresser)
                        {
                            tt.CounterPressRegain5s++;
                            cpRegainCounted[tIdx] = true;
                        }
                    }
                    if (ev.Type != MatchEventType.Foul && st.Phase == SimMatchPhase.InPlay && !wideTrapHadRestart[tIdx] &&
                        tick - wideTrapArmTick[tIdx] <= 300)
                    {
                        tt.WideTrapRegain5s++;
                        wideTrapArmTick[tIdx] = -99999;
                    }
                    if (ev.Type == MatchEventType.Interception && tick - lastBuildupPassTick[1 - tIdx] <= 180)
                    {
                        if (lastBuildupPressed[1 - tIdx]) oppTt.BuildupPressedTurnover++;
                        else oppTt.BuildupUnpressedTurnover++;
                        lastBuildupPassTick[1 - tIdx] = -99999;
                    }
                    if (ev.PlayerId >= 0 && ev.PlayerId < 22 && session.AI.SlotOfPlayer[ev.PlayerId] == 0 &&
                        tick - gkSweepEpisodeTick[tIdx] <= 240 && !gkSweepWonThisEp[tIdx])
                    {
                        tt.GkSweepsWon++;
                        gkSweepWonThisEp[tIdx] = true;
                    }
                }
                else if ((ev.Type == MatchEventType.Pass || ev.Type == MatchEventType.Save) &&
                         ev.PlayerId >= 0 && ev.PlayerId < 22 && session.AI.SlotOfPlayer[ev.PlayerId] == 0 &&
                         tick - gkSweepEpisodeTick[tIdx] <= 240 && !gkSweepWonThisEp[tIdx])
                {
                    tt.GkSweepsWon++;
                    gkSweepWonThisEp[tIdx] = true;
                }
                if (ev.Type == MatchEventType.Pass)
                {
                    if (MatchTacticsStats.InPressZone(oppSim, ev.Half, ev.Position, pitch))
                    {
                        if (prog < 0.44f) oppTt.EarlyOppPassesPressAll++;
                        else if (prog > 0.56f) oppTt.LateOppPassesPressAll++;
                        int gdOppDef = tIdx == 0 ? (st.AwayScore - st.HomeScore) : (st.HomeScore - st.AwayScore);
                        if (gdOppDef >= 0)
                        {
                            if (prog < 0.44f) oppTt.EarlyOppPassesPress++;
                            else if (prog > 0.56f) oppTt.LateOppPassesPress++;
                        }
                    }
                    int fromId = ev.PlayerId;
                    int toId = ev.OtherPlayerId;
                    if (fromId >= 0 && fromId < 22)
                    {
                        int fromSlot = session.AI.SlotOfPlayer[fromId];
                        tt.SlotPasses[fromSlot]++;
                        float evYOpta = ev.Position.X * sign + pitch.HalfWidth;
                        if (tIdx == 0) { lastPassOrigX0 = evDepthM; lastPassOrigY0 = evYOpta; }
                        else { lastPassOrigX1 = evDepthM; lastPassOrigY1 = evYOpta; }
                        // Identical event-weighted outfield heatmap as StatsBomb (Pass + Carry + Tackle + Interception, GK excluded)
                        if (fromSlot > 0)
                        {
                            int hbx = Math.Max(0, Math.Min(20, (int)(evDepthM / 105f * 21f)));
                            int hby = Math.Max(0, Math.Min(13, (int)(evYOpta / 68f * 14f)));
                            tt.HeatmapGrid[hbx, hby] += 1;
                            if (evDepthM >= 80f && evYOpta >= 12f && evYOpta <= 56f && tt.OnBallBoxPoints.Count < 4500)
                                tt.OnBallBoxPoints.Add(new[] { evDepthM, evYOpta, 0f });
                        }
                        // Box cross / final-third delivery arrival check (near / far / cutback occupancy at moment of delivery)
                        if (evDepthM > 76f && Math.Abs(ev.Position.X) > 12f)
                        {
                            tt.BoxCrossDeliveries++;
                            bool hasNear = false, hasFar = false, hasCut = false;
                            int fFirst = tIdx * 11;
                            for (int s = 1; s < 11; s++)
                            {
                                int pid = fFirst + s;
                                if (pid == fromId || st.Players[pid].SentOff) continue;
                                float px = st.Players[pid].Position.Z * sign + pitch.HalfLength;
                                float py = st.Players[pid].Position.X * sign + pitch.HalfWidth;
                                if (px >= 92f && Math.Abs(py - 34f) <= 13f)
                                {
                                    bool nearSide = (evYOpta < 34f && py < 34f) || (evYOpta >= 34f && py >= 34f);
                                    if (nearSide) hasNear = true; else hasFar = true;
                                }
                                else if (px >= 85f && px < 92f && Math.Abs(py - 34f) <= 12f) hasCut = true;
                            }
                            if (hasNear) tt.BoxDeliveryHasNear++;
                            if (hasFar) tt.BoxDeliveryHasFar++;
                            if (hasCut) tt.BoxDeliveryHasCut++;
                        }
                        // Forced backward pass inside a wide pressing trap
                        if (tick - wideTrapArmTick[1 - tIdx] <= 240 && !wideTrapCountedBack[1 - tIdx] &&
                            toId >= 0 && toId < 22 && MatchSim.TeamOf(toId) == ev.Team)
                        {
                            float toDepthM = st.Players[toId].Position.Z * sign + pitch.HalfLength;
                            if (toDepthM < evDepthM - 3f)
                            {
                                oppTt.WideTrapForcedBack++;
                                wideTrapCountedBack[1 - tIdx] = true;
                            }
                        }
                        // Build-up pressed (nearest opp < 4.5 m OR >= 2 opps < 9 m) vs unpressed
                        if (session.Director.Brains[tIdx].Phase == TeamAIPhase.BuildUp)
                        {
                            tt.BuildupPasses++;
                            if (fromSlot == 0) tt.BuildupGkPasses++;
                            int near9 = 0; float minOpp = 999f;
                            for (int k = 0; k < 22; k++)
                            {
                                if (MatchSim.TeamOf(k) != ev.Team && !st.Players[k].SentOff)
                                {
                                    float dk = SimMath.FlatDistance(st.Players[k].Position, ev.Position);
                                    if (dk < minOpp) minOpp = dk;
                                    if (dk < 9f) near9++;
                                }
                            }
                            bool pressedBuild = minOpp < 4.5f || near9 >= 2;
                            lastBuildupPressed[tIdx] = pressedBuild;
                            lastBuildupPassTick[tIdx] = tick;
                            if (pressedBuild) tt.BuildupPressedPasses++;
                            else tt.BuildupUnpressedPasses++;
                            if (toId >= 0 && toId < 22 && MatchSim.TeamOf(toId) == ev.Team)
                            {
                                float pdist = SimMath.FlatDistance(st.Players[fromId].Position, st.Players[toId].Position);
                                float dx = Math.Abs(st.Players[fromId].Position.X - st.Players[toId].Position.X);
                                if (pdist < 24f) { tt.BuildupShortPasses++; if (pressedBuild) tt.BuildupPressedShort++; else tt.BuildupUnpressedShort++; }
                                if (dx >= 35f && st.Players[fromId].Position.X * st.Players[toId].Position.X < 0f) { tt.BuildupSwitches++; if (pressedBuild) tt.BuildupPressedSwitch++; }
                                if (pdist >= 28f && (st.Players[toId].Position.Z - st.Players[fromId].Position.Z) * sign > 18f)
                                { tt.BuildupDirectExits++; if (pressedBuild) tt.BuildupPressedDirect++; }
                            }
                            else
                            {
                                tt.BuildupDirectExits++;
                                if (pressedBuild) tt.BuildupPressedDirect++;
                            }
                        }
                        if (toId >= 0 && toId < 22 && MatchSim.TeamOf(toId) == ev.Team)
                        {
                            int toSlot = session.AI.SlotOfPlayer[toId];
                            if (tIdx == 0) { prevPassFrom0 = lastPassFrom0; prevPassDepth0 = lastPassDepth0; lastPassFrom0 = fromSlot; lastPassTo0 = toSlot; lastPassDepth0 = evDepthM; }
                            else { prevPassFrom1 = lastPassFrom1; prevPassDepth1 = lastPassDepth1; lastPassFrom1 = fromSlot; lastPassTo1 = toSlot; lastPassDepth1 = evDepthM; }
                        }
                    }
                }
                else if (ev.Type == MatchEventType.PassCompleted)
                {
                    // Check if pass completed to an overlapping FB OR inside opponent's box (marking coverage check!)
                    if (ev.PlayerId >= 0 && ev.PlayerId < 22)
                    {
                        if (ev.PlayerId == overlapFbId[tIdx] && tick - overlapArmedTick[tIdx] <= 240)
                        {
                            tt.FbOverlapReceptions++;
                            overlapFbId[tIdx] = -1;
                        }
                        if (session.AI.RoleOfPlayer[ev.PlayerId] == TeamAIRole.ST)
                        {
                            if (evDepthM >= 88.5f && Math.Abs(ev.Position.X) <= 20.16f) tt.StrikerReceptionsBox++;
                            else if (st.Players[ev.PlayerId].Velocity.Z * sign > 3.0f && evDepthM > 62f) tt.StrikerReceptionsInBehind++;
                            else tt.StrikerReceptionsFeet++;
                        }
                        // Outcome metric (R07): receptions between opponent's defensive and midfield lines (AM/CM/W/ST).
                        var recRoleBtl = session.AI.RoleOfPlayer[ev.PlayerId];
                        if (recRoleBtl == TeamAIRole.AM || recRoleBtl == TeamAIRole.CM || recRoleBtl == TeamAIRole.W || recRoleBtl == TeamAIRole.ST)
                        {
                            int oFirstBtl = (1 - tIdx) * 11;
                            float defSum = 0f, midSum = 0f; int defC = 0, midC = 0;
                            for (int s = 1; s < 11; s++)
                            {
                                int did = oFirstBtl + s;
                                if (st.Players[did].SentOff) continue;
                                var dr = session.AI.RoleOfPlayer[did];
                                float dxM = st.Players[did].Position.Z * sign + pitch.HalfLength;
                                if (dr == TeamAIRole.CB || dr == TeamAIRole.FB) { defSum += dxM; defC++; }
                                else if (dr == TeamAIRole.DM || dr == TeamAIRole.CM) { midSum += dxM; midC++; }
                            }
                            if (defC >= 2 && midC >= 2)
                            {
                                float oppDefX = defSum / defC;
                                float oppMidX = midSum / midC;
                                if (oppDefX > oppMidX + 4f && evDepthM > oppMidX + 1.5f && evDepthM < oppDefX - 1.5f)
                                    tt.BetweenLinesReceptions++;
                            }
                        }
                        if (evDepthM >= 88.5f && Math.Abs(ev.Position.X) <= 20.16f)
                        {
                            oppTt.OppBoxReceptions++;
                            int oFirst = (1 - tIdx) * 11;
                            var ownGoalPos = TeamAIMath.OwnGoal(MatchTacticsStats.AttackSign(oppSim, ev.Half), pitch);
                            bool marked = false;
                            for (int s = 1; s < 11; s++)
                            {
                                int did = oFirst + s;
                                if (st.Players[did].SentOff) continue;
                                float dDef = SimMath.FlatDistance(st.Players[did].Position, ev.Position);
                                if (dDef <= 2.2f && SimMath.FlatDistance(st.Players[did].Position, ownGoalPos) <= SimMath.FlatDistance(ev.Position, ownGoalPos) + 0.6f)
                                { marked = true; break; }
                            }
                            if (marked) oppTt.OppBoxReceptionsMarked++;
                        }
                    }
                    int fromSlot = tIdx == 0 ? lastPassFrom0 : lastPassFrom1;
                    int toSlot = tIdx == 0 ? lastPassTo0 : lastPassTo1;
                    int prevFrom = tIdx == 0 ? prevPassFrom0 : prevPassFrom1;
                    float prevD = tIdx == 0 ? prevPassDepth0 : prevPassDepth1;
                    float lastD = tIdx == 0 ? lastPassDepth0 : lastPassDepth1;
                    if (fromSlot >= 0 && fromSlot < 11 && toSlot >= 0 && toSlot < 11)
                    {
                        tt.PassMatrix[fromSlot, toSlot]++;
                        // Mean pass-origin coordinates per slot (exact apples-to-apples definition with StatsBomb pass networks!)
                        tt.PassOriginSumX[fromSlot] += tIdx == 0 ? lastPassOrigX0 : lastPassOrigX1;
                        tt.PassOriginSumY[fromSlot] += tIdx == 0 ? lastPassOrigY0 : lastPassOrigY1;
                        tt.PassOriginCount[fromSlot]++;
                        // Strict third-man combination: A -> B (layoff/wall pass) -> C advancing beyond BOTH A and B by >= 6m
                        if (prevFrom >= 0 && prevFrom != fromSlot && prevFrom != toSlot && toSlot != fromSlot &&
                            evDepthM > lastD + 6f && evDepthM > prevD + 8f && lastD <= prevD + 8f)
                            tt.ThirdManPasses++;
                        if (prevFrom == toSlot && evDepthM <= lastD + 1.5f)
                        {
                            if (tIdx == 0) { backpassRun0++; if (backpassRun0 == 4) tt.BackpassLoopSequences++; }
                            else { backpassRun1++; if (backpassRun1 == 4) tt.BackpassLoopSequences++; }
                        }
                        else { if (tIdx == 0) backpassRun0 = 0; else backpassRun1 = 0; }
                    }
                }
            }

            if (st.Phase != SimMatchPhase.InPlay)
            {
                cpHadRestart[0] = true; cpHadRestart[1] = true;
                wideTrapHadRestart[0] = true; wideTrapHadRestart[1] = true;
            }
            if (st.Phase == SimMatchPhase.InPlay)
            {
                // Track turnover timestamps, CounterPress starts, bypass 5s checks, and GK sweeps at 60 Hz
                for (int t = 0; t < 2; t++)
                {
                    var stTeam = t == 0 ? SimTeam.Home : SimTeam.Away;
                    var tt = t == 0 ? rep.Home : rep.Away;
                    var br = session.Director.Brains[t];
                    bool hasP = st.PossessionTeam == stTeam;
                    // Track genuine man-down minutes transparently
                    int f0m = t * 11;
                    bool manDownNow = false;
                    for (int s = 0; s < 11; s++) if (st.Players[f0m + s].SentOff) { manDownNow = true; break; }
                    if (manDownNow) tt.ManDownTicks++;
                    if (prevInPoss[t] && !hasP)
                    {
                        lastLossTick[t] = tick;
                        // ONLY arm recovery-6-players timer on turnovers where < 6 outfielders are goal-side at loss!
                        int signT0 = MatchTacticsStats.AttackSign(stTeam, st.Half);
                        float bz0 = st.Ball.Position.Z * signT0;
                        int gs0 = 0;
                        for (int s = 1; s < 11; s++)
                            if (!st.Players[f0m + s].SentOff && st.Players[f0m + s].Position.Z * signT0 <= bz0 + 2.0f) gs0++;
                        recoveryRecorded[t] = gs0 >= 6;
                    }
                    if (hasP)
                    {
                        recoveryRecorded[t] = true;
                        // Strict counter-press regain accounting (1:1 parity with active pressing):
                        // credit ONLY open-play regains >= 35 m from own goal within 0.3-5.0 s where the regaining
                        // player is an active presser or within <= 3.5 m of P1/P2 (zero credit for unforced opponent passes!).
                        if (!prevInPoss[t] && st.Owner >= f0m && st.Owner < f0m + 11)
                        {
                            if (!cpHadRestart[t] && cpLossDepthM[t] >= 35f &&
                                tick - cpStartTick[t] >= 18 && tick - cpStartTick[t] <= 300 && !cpRegainCounted[t] &&
                                SimMath.FlatDistance(st.Ball.Position, cpLossPos[t]) <= 35f)
                            {
                                bool presserDriven = br.Phase == TeamAIPhase.CounterPress &&
                                    (st.Owner == br.PresserIndex || st.Owner == br.SecondPresserIndex ||
                                     (br.PresserIndex >= 0 && SimMath.FlatDistance(st.Players[br.PresserIndex].Position, st.Ball.Position) <= 3.5f) ||
                                     (br.SecondPresserIndex >= 0 && SimMath.FlatDistance(st.Players[br.SecondPresserIndex].Position, st.Ball.Position) <= 3.5f));
                                if (presserDriven)
                                {
                                    tt.CounterPressRegain5s++;
                                    cpRegainCounted[t] = true;
                                }
                            }
                            if (!wideTrapHadRestart[t] && tick - wideTrapArmTick[t] >= 18 && tick - wideTrapArmTick[t] <= 300)
                            {
                                tt.WideTrapRegain5s++;
                                wideTrapArmTick[t] = -99999;
                            }
                            if (tick - lastBuildupPassTick[1 - t] <= 180)
                            {
                                var oppSimT = t == 0 ? SimTeam.Away : SimTeam.Home;
                                int oppSignT = MatchTacticsStats.AttackSign(oppSimT, st.Half);
                                float ballOppDepthM = st.Ball.Position.Z * oppSignT + pitch.HalfLength;
                                if (ballOppDepthM < 48f)
                                {
                                    var oppTtReg = t == 0 ? rep.Away : rep.Home;
                                    if (lastBuildupPressed[1 - t]) oppTtReg.BuildupPressedTurnover++;
                                    else oppTtReg.BuildupUnpressedTurnover++;
                                }
                                lastBuildupPassTick[1 - t] = -99999;
                            }
                        }
                    }
                    prevInPoss[t] = hasP;

                    if (br.Phase == TeamAIPhase.CounterPress && prevPhase[t] != TeamAIPhase.CounterPress)
                    {
                        tt.CounterPressEvents++;
                        cpStartTick[t] = tick;
                        cpRegainCounted[t] = false;
                        cpHadRestart[t] = false;
                        int signCp = MatchTacticsStats.AttackSign(stTeam, st.Half);
                        cpLossDepthM[t] = st.Ball.Position.Z * signCp + pitch.HalfLength;
                        cpLossPos[t] = st.Ball.Position;
                    }
                    prevPhase[t] = br.Phase;

                    int gkId = t * 11;
                    if (session.Director.Commands[gkId].Intent == TeamAIIntent.GKSweep && tick - gkSweepEpisodeTick[t] > 180)
                    {
                        tt.GkSweepsAttempted++;
                        gkSweepEpisodeTick[t] = tick;
                        gkSweepWonThisEp[t] = false;
                    }
                    if (st.Owner == gkId && prevOwner != gkId && tick - gkSweepEpisodeTick[t] <= 240 && !gkSweepWonThisEp[t])
                    {
                        tt.GkSweepsWon++;
                        gkSweepWonThisEp[t] = true;
                    }
                }
                prevOwner = st.Owner;

                // 10 Hz spacing distribution (p1, p5, p50 min teammate distance & 4 m same-team trios, R16)
                if (tick % 6 == 0)
                {
                    for (int t = 0; t < 2; t++)
                    {
                        var tt = t == 0 ? rep.Home : rep.Away;
                        int f0 = t * 11;
                        float minPair = 999f;
                        bool hasTrio4m = false;
                        for (int a = 1; a < 11; a++)
                        {
                            if (st.Players[f0 + a].SentOff) continue;
                            int near4 = 1;
                            for (int b = 1; b < 11; b++)
                            {
                                if (a == b || st.Players[f0 + b].SentOff) continue;
                                float d = SimMath.FlatDistance(st.Players[f0 + a].Position, st.Players[f0 + b].Position);
                                if (b > a && d < minPair) minPair = d;
                                if (d < 4.0f) near4++;
                            }
                            if (near4 >= 3) hasTrio4m = true;
                        }
                        if (minPair < 900f)
                        {
                            tt.SpacingSampleTicks++;
                            if (tick % 18 == 0) tt.MinSpacingM.Add(minPair);
                            if (hasTrio4m) tt.Trio4mTicks++;
                        }
                    }
                }

                // Distance & stationary dead-zone check (every 15 ticks = 0.25s)
                if (tick % 15 == 0)
                {
                    // Recovery-6-players-goal-side timing & geometric FB overlap completion check
                    for (int t = 0; t < 2; t++)
                    {
                        var stTeam = t == 0 ? SimTeam.Home : SimTeam.Away;
                        var tt = t == 0 ? rep.Home : rep.Away;
                        int signT = MatchTacticsStats.AttackSign(stTeam, st.Half);
                        int f0 = t * 11;
                        if (!recoveryRecorded[t] && tick > lastLossTick[t])
                        {
                            float bz = st.Ball.Position.Z * signT;
                            int goalSide = 0;
                            for (int s = 1; s < 11; s++)
                                if (!st.Players[f0 + s].SentOff && st.Players[f0 + s].Position.Z * signT <= bz + 2.0f) goalSide++;
                            if (goalSide >= 6)
                            {
                                tt.Recovery6Sec.Add((tick - lastLossTick[t]) / 60f);
                                recoveryRecorded[t] = true;
                            }
                        }
                        // Geometric overlap/underlap completion: FB crosses ahead of wide ball-carrier depth within 4s
                        if (st.PossessionTeam == stTeam && st.Owner >= f0 && st.Owner < f0 + 11)
                        {
                            var oRole = session.AI.RoleOfPlayer[st.Owner];
                            if ((oRole == TeamAIRole.W || oRole == TeamAIRole.CM || oRole == TeamAIRole.AM) && Math.Abs(st.Players[st.Owner].Position.X) > 7f)
                            {
                                float carrierDepth = st.Players[st.Owner].Position.Z * signT;
                                for (int s = 1; s < 11; s++)
                                {
                                    int id = f0 + s;
                                    if (session.AI.RoleOfPlayer[id] != TeamAIRole.FB) continue;
                                    var fbInt = session.Director.Commands[id].Intent;
                                    if ((fbInt == TeamAIIntent.Overlap || fbInt == TeamAIIntent.Underlap) &&
                                        st.Players[id].Position.X * st.Players[st.Owner].Position.X > 0f &&
                                        st.Players[id].Position.Z * signT > carrierDepth - 3.5f)
                                    {
                                        overlapArmedTick[t] = tick;
                                        overlapFbId[t] = id;
                                        if (st.Players[id].Position.Z * signT > carrierDepth + 1.5f && tick - lastOverlapCountTick[t] > 240)
                                        {
                                            tt.FbCompletedOverlaps++;
                                            lastOverlapCountTick[t] = tick;
                                        }
                                        // Capture live Back-4 attacking-third Overlap + Weak-FB Tuck snapshot at 4 Hz,
                                        // preferring genuine completed OUTSIDE overlaps (FB ahead & outside carrier) over underlaps!
                                        bool isTrueOutsideOvl = fbInt == TeamAIIntent.Overlap &&
                                            st.Players[id].Position.Z * signT > carrierDepth + 1.0f &&
                                            Math.Abs(st.Players[id].Position.X) > Math.Abs(st.Players[st.Owner].Position.X) + 0.5f;
                                        bool canCaptureOvlSnap = rep.OverlapSnapshot == null ||
                                            (isTrueOutsideOvl && rep.OverlapSnapshot.Phase != "Outside Overlap + Weak-FB Tuck");
                                        if (collectSnapshots && canCaptureOvlSnap && tick > 1800 &&
                                            TeamAIFormations.CentreBacks(session.Director.Brains[t].Tactics.Formation) < 3)
                                        {
                                            float bOptaX4 = st.Ball.Position.Z * signT + pitch.HalfLength;
                                            float bSide4 = st.Ball.Position.X >= 0f ? 1f : -1f;
                                            bool weakTuck4 = false;
                                            for (int ws = 1; ws < 11; ws++)
                                            {
                                                int wpid = f0 + ws;
                                                if (wpid != id && session.AI.RoleOfPlayer[wpid] == TeamAIRole.FB &&
                                                    st.Players[wpid].Position.X * bSide4 < 0f && Math.Abs(st.Players[wpid].Position.X) < 19.5f)
                                                { weakTuck4 = true; break; }
                                            }
                                            if (bOptaX4 >= 60f && weakTuck4 &&
                                                SimMath.FlatDistance(st.Players[id].Position, st.Players[st.Owner].Position) < 22f)
                                            {
                                                string ovlTitle = isTrueOutsideOvl ? "Outside Overlap + Weak-FB Tuck" : "Overlap + Weak-FB Tuck";
                                                rep.OverlapSnapshot = CaptureSnapshot(session, t, t == 0 ? homeLabel : awayLabel, pitch, ovlTitle);
                                            }
                                        }
                                    }
                                }
                            }
                        }
                    }
                    if (primedPos)
                    {
                        for (int id = 0; id < 22; id++)
                        {
                            if (st.Players[id].SentOff) continue;
                            var tt = id < 11 ? rep.Home : rep.Away;
                            int sl = session.AI.SlotOfPlayer[id];
                            float d = SimMath.FlatDistance(prevPos[id], st.Players[id].Position);
                            if (d < 4f)
                            {
                                tt.SlotDistanceM[sl] += d;
                                if (!tt.SlotSubbed[sl]) tt.SlotStarterDistM[sl] += d;
                                else tt.SlotSubDistM[sl] += d;
                            }
                            tt.SlotLiveTicks[sl]++;
                            if (!tt.SlotSubbed[sl]) tt.SlotStarterLiveTicks[sl]++;
                            if (st.Players[id].Speed < 0.5f)
                            {
                                tt.SlotStationaryRun[sl]++;
                                if (tt.SlotStationaryRun[sl] > 32) tt.SlotStationaryTicks[sl]++; // > 8s stationary
                            }
                            else tt.SlotStationaryRun[sl] = 0;
                        }
                    }
                    for (int id = 0; id < 22; id++) prevPos[id] = st.Players[id].Position;
                    primedPos = true;
                }

                // Coordinated offside-trap step-up detection at 2 Hz (every 30 ticks = 0.5 s):
                // all 4 back-line defenders advance >= 2.0 m in 0.5 s while defending on a backward/sideways ball movement!
                if (tick % 30 == 0)
                {
                    for (int t = 0; t < 2; t++)
                    {
                        var stTeam = t == 0 ? SimTeam.Home : SimTeam.Away;
                        var tt = t == 0 ? rep.Home : rep.Away;
                        int signT = MatchTacticsStats.AttackSign(stTeam, st.Half);
                        int f0 = t * 11;
                        float curBallD = st.Ball.Position.Z * signT + pitch.HalfLength;
                        bool defending = st.PossessionTeam != stTeam;
                        int backCnt = 0;
                        float minAdv = 999f;
                        for (int s = 1; s < 11 && backCnt < 4; s++)
                        {
                            int pid = f0 + s;
                            var r = session.AI.RoleOfPlayer[pid];
                            if (r != TeamAIRole.CB && r != TeamAIRole.FB) continue;
                            float pzM = st.Players[pid].Position.Z * signT + pitch.HalfLength;
                            if (prevDefBackInit[t])
                            {
                                float adv = pzM - prevDefBackZ[t, backCnt];
                                if (adv < minAdv) minAdv = adv;
                            }
                            prevDefBackZ[t, backCnt] = pzM;
                            backCnt++;
                        }
                        if (defending && prevDefBackInit[t] && backCnt == 4 && minAdv >= 1.8f &&
                            curBallD >= prevDefBallDepth[t] - 0.5f && tick - lastOffsideStepTick[t] >= 120)
                        {
                            tt.OffsideTrapStepUps++;
                            lastOffsideStepTick[t] = tick;
                        }
                        prevDefBackInit[t] = defending && backCnt == 4;
                        prevDefBallDepth[t] = curBallD;
                    }
                }

                // Sample tactical state at 1 Hz (every 60 ticks = 1.0s; 5400 samples over a true 90-min match!)
                if (tick % 60 == 0)
                {
                    SampleTeamTelemetry(session, 0, rep.Home, pitch, tick, out float hv, out float hh, out float hl, out float hb4, out float hgk);
                    SampleTeamTelemetry(session, 1, rep.Away, pitch, tick, out float av, out float ah, out float al, out float ab4, out float agk);

                    if (tick % 180 == 0) // every 3s for clean timeline
                    {
                        rep.Timeline.Add(new TimelinePoint
                        {
                            Minute = prog * 90f,
                            PossTeam = st.PossessionTeam == SimTeam.Home ? 0 : (st.PossessionTeam == SimTeam.Away ? 1 : -1),
                            HomeVertComp = hv, HomeHorizComp = hh, HomeLineHeight = hl, HomeBack4Std = hb4, HomeGkDepth = hgk,
                            AwayVertComp = av, AwayHorizComp = ah, AwayLineHeight = al, AwayBack4Std = ab4, AwayGkDepth = agk
                        });
                    }

                    // Measure 5s post-bypass block compactness & wide-trap aggregate stats (R03, R10)
                    int curB0 = session.Director.Brains[0].PhaseMachine.CounterPressBypasses;
                    int curB1 = session.Director.Brains[1].PhaseMachine.CounterPressBypasses;
                    if (curB0 > prevBypasses0) bypass5sTick[0] = tick + 300;
                    if (curB1 > prevBypasses1) bypass5sTick[1] = tick + 300;
                    for (int t = 0; t < 2; t++)
                    {
                        var stTeam = t == 0 ? SimTeam.Home : SimTeam.Away;
                        var tt = t == 0 ? rep.Home : rep.Away;
                        var br = session.Director.Brains[t];
                        if (bypass5sTick[t] > 0 && tick >= bypass5sTick[t])
                        {
                            if (st.PossessionTeam != stTeam)
                            {
                                tt.Bypass5sVertComp.Add(t == 0 ? hv : av);
                                tt.Bypass5sLineHeight.Add(t == 0 ? hl : al);
                                int signBp = MatchTacticsStats.AttackSign(stTeam, st.Half);
                                float bzBp = st.Ball.Position.Z * signBp;
                                int f0Bp = t * 11;
                                int gsBp = 0;
                                for (int s = 1; s < 11; s++)
                                    if (!st.Players[f0Bp + s].SentOff && st.Players[f0Bp + s].Position.Z * signBp <= bzBp + 2.0f) gsBp++;
                                tt.Bypass5s6GoalSideTotal++;
                                if (gsBp >= 6) tt.Bypass5s6GoalSideCount++;
                            }
                            bypass5sTick[t] = -1;
                        }
                        if (wideTrapArmTick[t] > 0 && tick > wideTrapArmTick[t] && tick - wideTrapArmTick[t] <= 120 &&
                            !wideTrapCountedP2[t] && br.SecondPresserIndex >= 0 && st.PossessionTeam != stTeam)
                        {
                            float bxSign = st.Ball.Position.X >= 0f ? 1f : -1f;
                            var p2Pos = st.Players[br.SecondPresserIndex].Position;
                            if (TeamAIMath.FlatDistance(p2Pos, st.Ball.Position) <= 10.5f &&
                                p2Pos.X * bxSign < Math.Abs(st.Ball.Position.X) - 2.0f)
                            {
                                tt.WideTrapP2Inside++;
                                wideTrapCountedP2[t] = true;
                            }
                        }
                        // Arm wide-trap evaluation only when P1 actually engages a wide carrier (<= 5.5 m from ball,
                        // |ball.X| > HalfWidth - 15 m), measuring honestly whether P2 seals the inside lane (<= 10.5 m & >= 2 m inside).
                        bool p1EngagedWide = br.PresserIndex >= 0 &&
                                             TeamAIMath.FlatDistance(st.Players[br.PresserIndex].Position, st.Ball.Position) <= 5.5f;
                        if (st.PossessionTeam != stTeam && st.Owner >= 0 && MatchSim.TeamOf(st.Owner) != stTeam && p1EngagedWide &&
                            (br.Phase == TeamAIPhase.HighPress || br.Phase == TeamAIPhase.CounterPress ||
                             (br.Phase == TeamAIPhase.MidBlock && br.Tactics.PressingIntensity >= 0.45f)) &&
                            Math.Abs(st.Ball.Position.X) > pitch.HalfWidth - 15f && tick - wideTrapArmTick[t] > 300)
                        {
                            tt.WideTrapEvents++;
                            wideTrapArmTick[t] = tick;
                            wideTrapHadRestart[t] = false;
                            wideTrapCountedBack[t] = false;
                            wideTrapCountedP2[t] = false;
                            if (br.SecondPresserIndex >= 0)
                            {
                                float bxSign = st.Ball.Position.X >= 0f ? 1f : -1f;
                                var p2Pos = st.Players[br.SecondPresserIndex].Position;
                                float p2DistBall = TeamAIMath.FlatDistance(p2Pos, st.Ball.Position);
                                if (p2DistBall <= 10.5f && p2Pos.X * bxSign < Math.Abs(st.Ball.Position.X) - 2.0f)
                                { tt.WideTrapP2Inside++; wideTrapCountedP2[t] = true; }
                            }
                            int f0 = t * 11;
                            float bSide = st.Ball.Position.X >= 0f ? 1f : -1f;
                            for (int s = 1; s < 11; s++)
                            {
                                int pid = f0 + s;
                                var r = session.AI.RoleOfPlayer[pid];
                                if ((r == TeamAIRole.FB || r == TeamAIRole.W) && st.Players[pid].Position.X * bSide < 0f &&
                                    Math.Abs(st.Players[pid].Position.X) < 18f)
                                { tt.WideTrapFarTuck++; break; }
                            }
                        }
                    }

                    // Capture engaged wide pressing traps across BOTH halves (rejecting frames where P1 > 5.0 m away),
                    // PLUS a validated +2.5s BypassDrop snapshot where P1 >= 8.0 m (genuine MidBlock/Recovery drop!).
                    if (collectSnapshots && rep.PressSnapshots.Count < 4)
                    {
                        if (!capturedBypass && bypassArmTick < 0 && (curB0 > prevBypasses0 || curB1 > prevBypasses1) && tick > 32400)
                        {
                            bypassTeam = curB0 > prevBypasses0 ? 0 : 1;
                            bypassArmTick = tick + 150; // 2.5 s AFTER bypass
                        }
                        if (!capturedBypass && bypassArmTick > 0 && tick >= bypassArmTick)
                        {
                            var bSim = bypassTeam == 0 ? SimTeam.Home : SimTeam.Away;
                            var bBr = session.Director.Brains[bypassTeam];
                            var bPhase = bBr.Phase;
                            bool cleanOwner = st.Owner >= 0 && MatchSim.TeamOf(st.Owner) != bSim && bBr.PresserIndex >= 0;
                            float bP1Dist = bBr.PresserIndex >= 0 ? SimMath.FlatDistance(st.Players[bBr.PresserIndex].Position, st.Ball.Position) : 99f;
                            if (st.PossessionTeam != bSim && (bPhase == TeamAIPhase.Recovery || bPhase == TeamAIPhase.MidBlock || bPhase == TeamAIPhase.LowBlock) && cleanOwner && bP1Dist >= 7.5f)
                            {
                                rep.PressSnapshots.Add(CaptureSnapshot(session, bypassTeam, bypassTeam == 0 ? homeLabel : awayLabel, pitch, "CounterPress->BypassDrop(+2.5s)"));
                                capturedBypass = true;
                                lastSnapTick = tick;
                                bypassArmTick = -1;
                            }
                            else if (st.PossessionTeam == bSim || tick > bypassArmTick + 120)
                            {
                                bypassArmTick = -1;
                            }
                        }
                        else if (tick > 18000 && tick - lastSnapTick > 24000 && (rep.PressSnapshots.Count < 1 || tick > 165000))
                        {
                            for (int t = 0; t < 2; t++)
                            {
                                var br = session.Director.Brains[t];
                                if (br.Tactics.PressingIntensity < 0.50f) continue;
                                if ((br.Phase == TeamAIPhase.HighPress || br.Phase == TeamAIPhase.CounterPress || br.Phase == TeamAIPhase.MidBlock) &&
                                    br.PresserIndex >= 0 && br.SecondPresserIndex >= 0 &&
                                    st.Owner >= 0 && MatchSim.TeamOf(st.Owner) != (t == 0 ? SimTeam.Home : SimTeam.Away))
                                {
                                    float p1d = SimMath.FlatDistance(st.Players[br.PresserIndex].Position, st.Ball.Position);
                                    float p2d = SimMath.FlatDistance(st.Players[br.SecondPresserIndex].Position, st.Ball.Position);
                                    if (p1d <= 5.0f && p2d <= 11.5f && Math.Abs(st.Ball.Position.X) > pitch.HalfWidth - 17f)
                                    {
                                        rep.PressSnapshots.Add(CaptureSnapshot(session, t, t == 0 ? homeLabel : awayLabel, pitch, br.Phase.ToString()));
                                        lastSnapTick = tick;
                                        break;
                                    }
                                }
                            }
                        }
                    }
                    prevBypasses0 = curB0;
                    prevBypasses1 = curB1;

                    // Capture 3 dedicated deep-dive tactical evidence snapshots:
                    // (1) Back-4 attacking-third Overlap + Weak-FB Tuck (x >= 66 m, FB within 16 m of wide carrier),
                    // (2) Organized Build-Up under High Press (carrier in own third, >= 2 pressers),
                    // (3) Settled Corner/FK Defending at delivery instant (ReadyToTake or >= 2.2 s settled!).
                    if (collectSnapshots && tick > 1800)
                    {
                        if (rep.OverlapSnapshot == null)
                        {
                            for (int t = 0; t < 2; t++)
                            {
                                var br = session.Director.Brains[t];
                                if (TeamAIFormations.CentreBacks(br.Tactics.Formation) >= 3) continue; // prefer back-4 overlap with winger
                                int f0 = t * 11;
                                var simT = t == 0 ? SimTeam.Home : SimTeam.Away;
                                int sgn = MatchTacticsStats.AttackSign(simT, st.Half);
                                float bOptaX = st.Ball.Position.Z * sgn + pitch.HalfLength;
                                if (st.PossessionTeam == simT && st.Owner >= f0 && st.Owner < f0 + 11 &&
                                    bOptaX >= 64f && Math.Abs(st.Ball.Position.X) > 10f)
                                {
                                    bool hasOvl = false, hasTuck = false;
                                    float bSide = st.Ball.Position.X >= 0f ? 1f : -1f;
                                    for (int s = 1; s < 11; s++)
                                    {
                                        int pid = f0 + s;
                                        if (session.AI.RoleOfPlayer[pid] != TeamAIRole.FB) continue;
                                        var intent = session.Director.Commands[pid].Intent;
                                        float fbAbsX = Math.Abs(st.Players[pid].Position.X);
                                        float owAbsX = Math.Abs(st.Players[st.Owner].Position.X);
                                        float fbOptaX = st.Players[pid].Position.Z * sgn + pitch.HalfLength;
                                        float owOptaX = st.Players[st.Owner].Position.Z * sgn + pitch.HalfLength;
                                        float fbFwdVel = st.Players[pid].Velocity.Z * sgn;
                                        bool nearOrAhead = fbOptaX >= owOptaX - 5.5f;
                                        bool geomOvl = intent == TeamAIIntent.Overlap && fbAbsX >= owAbsX + 1.0f && fbFwdVel > 1.8f && nearOrAhead;
                                        bool geomUnd = intent == TeamAIIntent.Underlap && fbAbsX <= owAbsX - 2.5f && fbFwdVel > 1.8f && nearOrAhead;
                                        if ((geomOvl || geomUnd) &&
                                            SimMath.FlatDistance(st.Players[pid].Position, st.Players[st.Owner].Position) < 18f) hasOvl = true;
                                        if (st.Players[pid].Position.X * bSide < 0f && Math.Abs(st.Players[pid].Position.X) < 17f) hasTuck = true;
                                    }
                                    if (hasOvl && hasTuck)
                                    {
                                        rep.OverlapSnapshot = CaptureSnapshot(session, t, t == 0 ? homeLabel : awayLabel, pitch, "Overlap + Weak-FB Tuck");
                                        break;
                                    }
                                }
                            }
                        }
                        if (rep.BuildupSnapshot == null && tick > 18000)
                        {
                            for (int t = 0; t < 2; t++)
                            {
                                var br = session.Director.Brains[t];
                                int f0 = t * 11;
                                var simT = t == 0 ? SimTeam.Home : SimTeam.Away;
                                int sgn = MatchTacticsStats.AttackSign(simT, st.Half);
                                float bOptaX = st.Ball.Position.Z * sgn + pitch.HalfLength;
                                if (br.Phase == TeamAIPhase.BuildUp && st.Owner >= f0 && st.Owner < f0 + 11 && bOptaX <= 36f)
                                {
                                    var oRole = session.AI.RoleOfPlayer[st.Owner];
                                    if (oRole != TeamAIRole.GK && oRole != TeamAIRole.CB && oRole != TeamAIRole.DM) continue;
                                    float minOpp1 = 999f, minOpp2 = 999f;
                                    for (int k = 0; k < 22; k++)
                                    {
                                        if (MatchSim.TeamOf(k) == simT || st.Players[k].SentOff) continue;
                                        float od = SimMath.FlatDistance(st.Players[k].Position, st.Ball.Position);
                                        if (od < minOpp1) { minOpp2 = minOpp1; minOpp1 = od; }
                                        else if (od < minOpp2) minOpp2 = od;
                                    }
                                    if (minOpp1 <= 6.0f && minOpp2 <= 12.5f)
                                    {
                                        rep.BuildupSnapshot = CaptureSnapshot(session, t, t == 0 ? homeLabel : awayLabel, pitch, "BuildUp Under High Press");
                                        break;
                                    }
                                }
                            }
                        }
                    }
                }
            }
            if (collectSnapshots && rep.CornerSnapshot == null &&
                session.AI.World.MatchPhase == TeamAIMatchPhase.Corner &&
                session.AI.World.RestartTeam >= 0)
            {
                int attT = session.AI.World.RestartTeam;
                int defT = 1 - attT;
                var spDef = session.Director.Brains[defT].SetPieces;
                var spAtt = session.Director.Brains[attT].SetPieces;
                float elapsed = session.AI.World.Time - spDef.StartTime;
                int attFirst = attT * 11;
                int attSign = MatchTacticsStats.AttackSign(attT == 0 ? SimTeam.Home : SimTeam.Away, st.Half);
                int attInBox = 0;
                float maxBoxSpd = 0f;
                for (int s = 1; s < 11; s++)
                {
                    int aid = attFirst + s;
                    if (!st.Players[aid].SentOff)
                    {
                        float distFromGoalLine = pitch.HalfLength - st.Players[aid].Position.Z * attSign;
                        if (distFromGoalLine <= 20f && Math.Abs(st.Players[aid].Position.X) <= 22f)
                        {
                            attInBox++;
                            float spd = st.Players[aid].Velocity.Flat.Magnitude;
                            if (spd > maxBoxSpd) maxBoxSpd = spd;
                        }
                    }
                    int did = defT * 11 + s;
                    if (!st.Players[did].SentOff)
                    {
                        float distFromGoalLine = pitch.HalfLength - st.Players[did].Position.Z * attSign;
                        if (distFromGoalLine <= 20f && Math.Abs(st.Players[did].Position.X) <= 22f)
                        {
                            float spd = st.Players[did].Velocity.Flat.Magnitude;
                            if (spd > maxBoxSpd) maxBoxSpd = spd;
                        }
                    }
                }
                if (session.Director.Brains[defT].SetPieceRoutineActive &&
                    spAtt.ReadyToTake(session.AI.World) && attInBox >= 4 && maxBoxSpd < 1.95f)
                {
                    rep.CornerSnapshot = CaptureSnapshot(session, defT, defT == 0 ? homeLabel : awayLabel, pitch, "Defending Corner (Settled Zonal+Man)");
                }
            }
            // Record 45 rolling determinism checkpoints across the full 90-minute match (~every 2 match minutes = 7200 ticks).
            if (tick > 0 && tick % 7200 == 0) rep.CheckpointHashes.Add(session.Sim.ComputeStateHash());
            tick++;
        }

        rep.Home.ZonalHandoffs = session.Director.Brains[0].ZonalHandoffCount;
        rep.Away.ZonalHandoffs = session.Director.Brains[1].ZonalHandoffCount;
        rep.Home.ZonalHandoffsAll = session.Director.Brains[0].ZonalHandoffCountAll;
        rep.Away.ZonalHandoffsAll = session.Director.Brains[1].ZonalHandoffCountAll;
        rep.Home.CounterPressBypasses = session.Director.Brains[0].PhaseMachine.CounterPressBypasses;
        rep.Away.CounterPressBypasses = session.Director.Brains[1].PhaseMachine.CounterPressBypasses;
        rep.Home.SubWindowsUsed = session.Director.Brains[0].Manager.SubWindowsUsed;
        rep.Away.SubWindowsUsed = session.Director.Brains[1].Manager.SubWindowsUsed;
        FinalizeTeam(rep.Home, stats.Home, stats.Possession(SimTeam.Home), session, 0);
        FinalizeTeam(rep.Away, stats.Away, stats.Possession(SimTeam.Away), session, 1);
        rep.FinalHash = session.Sim.ComputeStateHash();
        rep.TotalTicks = tick;
        Console.WriteLine($"  [{key}] {rep.Home.Goals}-{rep.Away.Goals} | Poss {rep.Home.PossessionPct:F1}%-{rep.Away.PossessionPct:F1}% | Passes {rep.Home.Passes}({rep.Home.PassesCompleted})-{rep.Away.Passes}({rep.Away.PassesCompleted}) | PPDA {rep.Home.Ppda:F1}-{rep.Away.Ppda:F1} | Off {rep.Home.Offsides}-{rep.Away.Offsides} | Subs {rep.Home.SubsMade}-{rep.Away.SubsMade}");
        return rep;
    }

    private static void SampleTeamTelemetry(SinglePlayerMatchSession session, int teamIdx, TeamTelemetry tt, PitchSpec pitch, int tick,
        out float vertComp, out float horizComp, out float lineHeight, out float back4Std, out float gkDepthM)
    {
        var st = session.Sim.State;
        var simTeam = teamIdx == 0 ? SimTeam.Home : SimTeam.Away;
        int sign = MatchTacticsStats.AttackSign(simTeam, st.Half);
        var brain = session.Director.Brains[teamIdx];
        var cmds = session.Director.Commands;
        int first = teamIdx * 11;
        bool inPoss = st.PossessionTeam == simTeam;

        float minX = 999f, maxX = -999f, minY = 999f, maxY = -999f;
        var outX = new float[10];
        var outY = new float[10];
        var backZ = new List<float>(5);
        var cbY = new List<float>(3);
        int outN = 0;
        gkDepthM = 0f;
        int phaseIdx = PhaseToIndex(brain.Phase);
        bool backThree = TeamAIFormations.CentreBacks(brain.Tactics.Formation) >= 3;

        for (int s = 0; s < 11; s++)
        {
            int id = first + s;
            if (st.Players[id].SentOff) continue;
            var p = st.Players[id].Position;
            float xOpta = p.Z * sign + pitch.HalfLength;
            float yOpta = p.X * sign + pitch.HalfWidth;
            int slot = session.AI.SlotOfPlayer[id];
            var role = session.AI.RoleOfPlayer[id];

            tt.SlotSumX[slot] += xOpta;
            tt.SlotSumY[slot] += yOpta;
            tt.SlotSamples[slot]++;
            if (phaseIdx >= 0)
            {
                tt.PhaseSlotSumX[phaseIdx, slot, 0] += xOpta;
                tt.PhaseSlotSumY[phaseIdx, slot, 0] += yOpta;
                tt.PhaseSlotN[phaseIdx, slot]++;
            }

            if (s == 0)
            {
                gkDepthM = xOpta;
                if (cmds[id].Intent == TeamAIIntent.GKSweep) tt.GkSweepTicks++;
                continue;
            }

            // Outfield player occupancy grid (all 10 outfielders, for true player-occupancy spatial entropy)
            int pox = Math.Max(0, Math.Min(20, (int)(xOpta / 105f * 21f)));
            int poy = Math.Max(0, Math.Min(13, (int)(yOpta / 68f * 14f)));
            tt.PlayerOccGrid[pox, poy]++;

            outX[outN] = xOpta;
            outY[outN] = yOpta;
            outN++;
            if (xOpta < minX) minX = xOpta;
            if (xOpta > maxX) maxX = xOpta;
            if (yOpta < minY) minY = yOpta;
            if (yOpta > maxY) maxY = yOpta;

            // True last-line defenders (4 for back-4; 3 CBs or 5 in LowBlock for 3-5-2)
            if (role == TeamAIRole.CB || (role == TeamAIRole.FB && (!backThree || brain.Phase == TeamAIPhase.LowBlock)))
                backZ.Add(xOpta);
            if (role == TeamAIRole.CB) cbY.Add(yOpta);
        }

        // In-possession outfield carry heatmap (identical to StatsBomb Carry events, excluding GK) & wide-channel share
        if (st.PossessionTeam == simTeam && st.Owner >= 0 && MatchSim.TeamOf(st.Owner) == simTeam && session.AI.RoleOfPlayer[st.Owner] != TeamAIRole.GK)
        {
            tt.TotalOutfieldSamples++;
            if (Math.Abs(st.Ball.Position.X) > 16.0f) tt.WideChannelSamples++;
            if (st.Players[st.Owner].Speed > 1.2f)
            {
                float bxPos = st.Ball.Position.Z * sign + pitch.HalfLength;
                float byPos = st.Ball.Position.X * sign + pitch.HalfWidth;
                int bbx = Math.Max(0, Math.Min(20, (int)(bxPos / 105f * 21f)));
                int bby = Math.Max(0, Math.Min(13, (int)(byPos / 68f * 14f)));
                tt.HeatmapGrid[bbx, bby]++;
                if (bxPos >= 80f && byPos >= 12f && byPos <= 56f && tt.OnBallBoxPoints.Count < 4500)
                    tt.OnBallBoxPoints.Add(new[] { bxPos, byPos, 2f });
            }
        }

        Array.Sort(outX, 0, outN);
        int lineCount = Math.Min(4, outN);
        float lsum = 0f;
        for (int k = 0; k < lineCount; k++) lsum += outX[k];
        lineHeight = lineCount > 0 ? lsum / lineCount : 0f;
        vertComp = outN >= 2 ? maxX - minX : 0f;
        horizComp = outN >= 2 ? maxY - minY : 0f;

        back4Std = 0f;
        if (backZ.Count >= 2)
        {
            float mean = 0f; foreach (var z in backZ) mean += z; mean /= backZ.Count;
            float v = 0f; foreach (var z in backZ) { float d = z - mean; v += d * d; }
            back4Std = (float)Math.Sqrt(v / backZ.Count);
        }

        tt.AllLineHeights.Add(lineHeight);
        tt.AllGkDepths.Add(gkDepthM);

        for (int a = 0; a < outN; a++)
        {
            for (int b = a + 1; b < outN; b++)
            {
                tt.TotalTeammatePairs++;
                float dx = outX[a] - outX[b], dy = outY[a] - outY[b];
                if (dx * dx + dy * dy < 4.0f) tt.ClumpPairs++;
            }
        }

        float ballX = st.Ball.Position.Z * sign + pitch.HalfLength;
        float ballY = st.Ball.Position.X * sign + pitch.HalfWidth;
        float progress = session.AI.World.MatchProgress;

        if (!inPoss)
        {
            tt.DefTicks++;
            // Measure 11v11 shape geometry on full 10-outfielder ticks (man-down minutes still logged transparently!).
            if (outN == 10)
            {
                tt.DefVertLengths.Add(vertComp);
                tt.DefHorizWidths.Add(horizComp);
                tt.DefLineHeights.Add(lineHeight);
                tt.DefBack4Stds.Add(back4Std);
                if (cbY.Count >= 2)
                {
                    cbY.Sort();
                    tt.DefCbSpacing.Add(cbY[1] - cbY[0]);
                }
            }
            tt.DefGkDepths.Add(gkDepthM);
            if (brain.Phase == TeamAIPhase.CounterPress) tt.CounterPressTicks++;
            if (brain.Phase == TeamAIPhase.MidBlock || brain.Phase == TeamAIPhase.LowBlock) tt.MidBlockDropTicks++;

            if (progress < 0.35f) { tt.EarlyDefTicks++; if (brain.Phase == TeamAIPhase.HighPress || brain.Phase == TeamAIPhase.CounterPress) tt.EarlyHighPressTicks++; }
            else if (progress > 0.68f) { tt.LateDefTicks++; if (brain.Phase == TeamAIPhase.HighPress || brain.Phase == TeamAIPhase.CounterPress) tt.LateHighPressTicks++; }

            if (st.Owner >= 0 && MatchSim.TeamOf(st.Owner) != simTeam)
            {
                int near45 = 0, near70 = 0;
                for (int s = 1; s < 11; s++)
                {
                    int id = first + s;
                    if (st.Players[id].SentOff) continue;
                    float db = SimMath.FlatDistance(st.Players[id].Position, st.Ball.Position);
                    if (db < 4.5f) near45++;
                    if (db < 7.0f) near70++;
                    if (cmds[id].Intent == TeamAIIntent.Mark) tt.MarkingActiveTicks++;
                }
                if (near45 >= 3) tt.Swarm45Ticks++;
                if (near70 >= 4) tt.Swarm70Ticks++;
            }
        }
        else
        {
            tt.AttackTicks++;
            if (brain.CounterActive) tt.CounterAttackBursts++;
            if (brain.TransitionBreakActive)
            {
                tt.TransitionBursts++;
                for (int s = 1; s < 11; s++)
                {
                    int id = first + s;
                    if (cmds[id].Sprint && st.Players[id].Velocity.Z * sign > 3.2f) tt.CounterAttackSprintTicks++;
                }
            }

            // Fullback overlap / underlap (counted whenever active in attacking phase, unified with fb_completed_overlaps) & weak-side tuck-in
            for (int s = 1; s < 11; s++)
            {
                int id = first + s;
                if (session.AI.RoleOfPlayer[id] != TeamAIRole.FB) continue;
                if (cmds[id].Intent == TeamAIIntent.Overlap) tt.OverlapTicks++;
                else if (cmds[id].Intent == TeamAIIntent.Underlap) tt.UnderlapTicks++;
            }
            bool wideFinal = ballX > 55f && Math.Abs(st.Ball.Position.X) > 12f;
            if (wideFinal)
            {
                tt.AttackWideTicks++;
                float ballSide = st.Ball.Position.X >= 0f ? 1f : -1f;
                for (int s = 1; s < 11; s++)
                {
                    int id = first + s;
                    if (session.AI.RoleOfPlayer[id] != TeamAIRole.FB) continue;
                    int slot = session.AI.SlotOfPlayer[id];
                    float slotSide = TeamAIFormations.GetSlot(brain.Tactics.Formation, slot).Lateral * sign >= 0f ? 1f : -1f;
                    if (slotSide * ballSide < 0f && Math.Abs(st.Players[id].Position.X) < 16f)
                        tt.WeakFbTuckTicks++;
                }
            }

            for (int s = 1; s < 11; s++)
            {
                int id = first + s;
                if (session.AI.RoleOfPlayer[id] != TeamAIRole.ST) continue;
                if (cmds[id].Intent == TeamAIIntent.RunInBehind) tt.StrikerRunBehindTicks++;
                else if (cmds[id].Intent == TeamAIIntent.CheckRun) tt.StrikerCheckTicks++;
                else if (cmds[id].Intent == TeamAIIntent.PinLine) tt.StrikerPinTicks++;
                float sx = st.Players[id].Position.Z * sign + pitch.HalfLength;
                if (sx > 88.5f && Math.Abs(st.Players[id].Position.X) < 20.16f) tt.StrikerBoxTicks++;
            }

            // Strict Half-space metric: CM/AM/DM/inverted FB/inside-W occupying BOTH left & right half-spaces (9.2..20.2m) in opponent half
            bool leftHS = false, rightHS = false;
            for (int s = 1; s < 11; s++)
            {
                int id = first + s;
                var r = session.AI.RoleOfPlayer[id];
                if (r != TeamAIRole.CM && r != TeamAIRole.AM && r != TeamAIRole.DM && r != TeamAIRole.FB && r != TeamAIRole.W) continue;
                float px = st.Players[id].Position.Z * sign + pitch.HalfLength;
                if (px < 48f) continue;
                float lat = st.Players[id].Position.X;
                if (lat >= 9.2f && lat <= 20.2f) rightHS = true;
                if (lat <= -9.2f && lat >= -20.2f) leftHS = true;
            }
            if (leftHS && rightHS) tt.MidfieldHalfSpaceTicks++;

            // Strict passing-triangle check around carrier: >= 2 open teammates at 6..22m forming 35..135 deg angle
            if (st.Owner >= 0 && MatchSim.TeamOf(st.Owner) == simTeam)
            {
                tt.AttackOwnerTicks++;
                var cPos = st.Players[st.Owner].Position;
                var supDirs = new List<SimVec3>(4);
                for (int s = 1; s < 11; s++)
                {
                    int id = first + s;
                    if (id == st.Owner) continue;
                    float d = SimMath.FlatDistance(cPos, st.Players[id].Position);
                    if (d >= 6f && d <= 22f) supDirs.Add((st.Players[id].Position - cPos).Flat.Normalized);
                }
                bool hasTriangle = false;
                for (int a = 0; a < supDirs.Count && !hasTriangle; a++)
                    for (int b = a + 1; b < supDirs.Count; b++)
                    {
                        float dot = SimVec3.Dot(supDirs[a], supDirs[b]);
                        if (dot > -0.71f && dot < 0.82f) { hasTriangle = true; break; }
                    }
                if (hasTriangle) tt.MidfieldTriangleTicks++;
            }

            // Box occupation & cutback zones when ball is in wide final third
            if (ballX > 74f && Math.Abs(st.Ball.Position.X) > 12f)
            {
                tt.BoxAttackSamples++;
                var boxPts = new List<SimVec3>(5);
                for (int s = 1; s < 11; s++)
                {
                    int id = first + s;
                    if (id == st.Owner) continue;
                    float px = st.Players[id].Position.Z * sign + pitch.HalfLength;
                    float py = st.Players[id].Position.X * sign + pitch.HalfWidth;
                    if (px >= 80f && py >= 12f && py <= 56f)
                    {
                        boxPts.Add(new SimVec3(px, 0f, py));
                        if (tt.BoxOccupantPoints.Count < 4500)
                            tt.BoxOccupantPoints.Add(new[] { px, py, (float)session.AI.RoleOfPlayer[id] });
                        if (px >= 94f && Math.Abs(py - 34f) <= 11f)
                        {
                            bool nearSide = (ballY < 34f && py < 34f) || (ballY >= 34f && py >= 34f);
                            if (nearSide) tt.BoxNearPost++; else tt.BoxFarPost++;
                        }
                        else if (px >= 88.5f && px < 94f && Math.Abs(py - 34f) <= 10f) tt.BoxCutback++;
                        else if (px >= 80f && px < 88.5f && Math.Abs(py - 34f) <= 13f) tt.BoxEdge++;
                    }
                }
                for (int a = 0; a < boxPts.Count; a++)
                    for (int b = a + 1; b < boxPts.Count; b++)
                        if (SimMath.FlatDistance(boxPts[a], boxPts[b]) < 3.0f) tt.BoxStackedPairs++;
            }
        }
    }

    private static PressSnapshot CaptureSnapshot(SinglePlayerMatchSession session, int pressingTeam, string label, PitchSpec pitch, string phaseLabel)
    {
        var st = session.Sim.State;
        var brain = session.Director.Brains[pressingTeam];
        var simTeam = pressingTeam == 0 ? SimTeam.Home : SimTeam.Away;
        int sign = MatchTacticsStats.AttackSign(simTeam, st.Half);
        float p1d = brain.PresserIndex >= 0 ? SimMath.FlatDistance(st.Players[brain.PresserIndex].Position, st.Ball.Position) : -1f;
        float p2d = brain.SecondPresserIndex >= 0 ? SimMath.FlatDistance(st.Players[brain.SecondPresserIndex].Position, st.Ball.Position) : -1f;
        var snap = new PressSnapshot
        {
            Minute = session.AI.World.MatchProgress * 90f,
            PressingTeam = pressingTeam,
            PressingLabel = label,
            Phase = phaseLabel,
            BallX = st.Ball.Position.Z * sign + pitch.HalfLength,
            BallY = st.Ball.Position.X * sign + pitch.HalfWidth,
            P1Dist = p1d,
            P2Dist = p2d,
            OwnerId = st.Owner,
            Presser1Id = brain.PresserIndex,
            Presser2Id = brain.SecondPresserIndex
        };
        for (int id = 0; id < 22; id++)
        {
            var p = st.Players[id];
            if (p.SentOff) continue;
            snap.Players.Add(new SnapshotPlayer
            {
                Id = id,
                Team = id < 11 ? 0 : 1,
                Slot = session.AI.SlotOfPlayer[id],
                Role = session.AI.RoleOfPlayer[id].ToString(),
                Intent = session.Director.Commands[id].Intent.ToString(),
                X = p.Position.Z * sign + pitch.HalfLength,
                Y = p.Position.X * sign + pitch.HalfWidth,
                Vx = p.Velocity.Z * sign,
                Vy = p.Velocity.X * sign
            });
        }
        return snap;
    }

    private static int PhaseToIndex(TeamAIPhase p)
    {
        switch (p)
        {
            case TeamAIPhase.BuildUp: return 0;
            case TeamAIPhase.Progression: return 1;
            case TeamAIPhase.FinalThird: return 2;
            case TeamAIPhase.HighPress: return 3;
            case TeamAIPhase.MidBlock: return 4;
            case TeamAIPhase.LowBlock: return 5;
            default: return -1;
        }
    }

    private static void FinalizeTeam(TeamTelemetry tt, TeamTacticsStats s, float poss, SinglePlayerMatchSession session, int teamIdx)
    {
        tt.Goals = s.Goals;
        tt.Shots = s.Shots;
        tt.ShotsOnTarget = s.ShotsOnTarget;
        tt.ExpectedGoals = s.ExpectedGoals;
        tt.Passes = s.Passes;
        tt.PassesCompleted = s.PassesCompleted;
        tt.PossessionPct = poss * 100f;
        tt.Ppda = s.Ppda;
        tt.TacklesWon = s.TacklesWon;
        tt.TacklesAttempted = s.TacklesAttempted;
        tt.Interceptions = s.Interceptions;
        tt.Fouls = s.Fouls;
        tt.EarlyPressRate = tt.EarlyDefTicks > 0 ? tt.EarlyHighPressTicks / (float)tt.EarlyDefTicks : 0f;
        tt.LatePressRate = tt.LateDefTicks > 0 ? tt.LateHighPressTicks / (float)tt.LateDefTicks : 0f;
        tt.EarlyPpda = tt.EarlyDefActsPress > 0
            ? tt.EarlyOppPassesPress / (float)tt.EarlyDefActsPress
            : (tt.EarlyDefActsPressAll > 0 ? tt.EarlyOppPassesPressAll / (float)tt.EarlyDefActsPressAll : tt.Ppda);
        tt.LatePpda = tt.LateDefActsPress > 0
            ? tt.LateOppPassesPress / (float)tt.LateDefActsPress
            : (tt.LateDefActsPressAll > 0 ? tt.LateOppPassesPressAll / (float)tt.LateDefActsPressAll : tt.Ppda);
        int occupied = 0;
        for (int i = 0; i < 21; i++) for (int j = 0; j < 14; j++) if (tt.HeatmapGrid[i, j] > 2) occupied++;
        tt.ZoneBinsOccupied = occupied;
        int first = teamIdx * 11;
        for (int id = first; id < first + 11; id++)
            tt.EndStamina[session.AI.SlotOfPlayer[id]] = session.Sim.State.Players[id].Stamina;
    }

    private static DeterminismReport RunMultiSeedDeterminism(ulong[] seeds)
    {
        var r = new DeterminismReport { SeedsChecked = seeds.Length };
        var styles = new[]
        {
            (TeamAITactics.FromStyle(TeamAIStyle.HighPress, TeamAIFormation.F433), TeamAITactics.FromStyle(TeamAIStyle.CounterAttack, TeamAIFormation.F442)),
            (TeamAITactics.FromStyle(TeamAIStyle.Possession, TeamAIFormation.F4231), TeamAITactics.FromStyle(TeamAIStyle.WingPlay, TeamAIFormation.F352)),
            (TeamAITactics.FromStyle(TeamAIStyle.Possession, TeamAIFormation.F433), TeamAITactics.FromStyle(TeamAIStyle.ParkTheBus, TeamAIFormation.F442)),
        };
        for (int i = 0; i < seeds.Length; i++)
        {
            var pair = styles[i % styles.Length];
            var s1 = CreateEqualAISession(pair.Item1, pair.Item2, seeds[i], 360f);
            var s2 = CreateEqualAISession(pair.Item1, pair.Item2, seeds[i], 360f);
            int t = 0;
            while (!s1.IsFinished && !s2.IsFinished && t < 50000)
            {
                s1.StepOnce(null);
                s2.StepOnce(null);
                t++;
                if (t % 3000 == 0)
                {
                    if (s1.Sim.ComputeStateHash() != s2.Sim.ComputeStateHash()) r.AllIdentical = false;
                    else r.CheckpointsMatched++;
                }
            }
            ulong h1 = s1.Sim.ComputeStateHash(), h2 = s2.Sim.ComputeStateHash();
            if (i == 0) { r.SampleHash1 = $"{h1:X16}"; r.SampleHash2 = $"{h2:X16}"; }
            if (h1 != h2 || s1.Sim.SubsUsed(0) != s2.Sim.SubsUsed(0) || s1.Sim.SubsUsed(1) != s2.Sim.SubsUsed(1))
                r.AllIdentical = false;
            else r.CheckpointsMatched++;
        }
        return r;
    }

    private static string SideLabel(TeamAIFormation f, int slotIdx)
    {
        var sl = TeamAIFormations.GetSlot(f, slotIdx);
        string r = sl.Role.ToString();
        bool back3 = TeamAIFormations.CentreBacks(f) >= 3;
        if (sl.Role == TeamAIRole.GK) return "GK";
        if (sl.Role == TeamAIRole.FB) return back3 ? (sl.Lateral < 0f ? "LWB" : "RWB") : (sl.Lateral < 0f ? "LB" : "RB");
        if (sl.Role == TeamAIRole.CB) return sl.Lateral < -0.1f ? "LCB" : (sl.Lateral > 0.1f ? "RCB" : "CB");
        if (sl.Role == TeamAIRole.DM) return sl.Lateral < -0.1f ? "LDM" : (sl.Lateral > 0.1f ? "RDM" : "DM");
        if (sl.Role == TeamAIRole.CM) return sl.Lateral < -0.1f ? "LCM" : (sl.Lateral > 0.1f ? "RCM" : "CM");
        if (sl.Role == TeamAIRole.W) return f == TeamAIFormation.F442 ? (sl.Lateral < 0f ? "LM" : "RM") : (sl.Lateral < 0f ? "LW" : "RW");
        if (sl.Role == TeamAIRole.ST) return sl.Lateral < -0.1f ? "LST" : (sl.Lateral > 0.1f ? "RST" : "ST");
        return r;
    }

    private static GameStateReport RunSimulatedGameStateAdaptation()
    {
        var r = new GameStateReport { SeedsSimulated = 5 };
        double trailLine = 0, balLine = 0, leadLine = 0;
        double trailBox = 0, leadBox = 0;
        double trailW = 0, leadW = 0;
        int trailPasses = 0, trailComp = 0, leadPasses = 0, leadComp = 0;
        int trailShots = 0, leadShots = 0;
        double trailXg = 0, leadXg = 0;
        int trailDefN = 0, balDefN = 0, leadDefN = 0, trailAttN = 0, leadAttN = 0;
        double trailPossSec = 0, leadPossSec = 0;
        int trailPossSpells = 0, leadPossSpells = 0;

        var lockObj = new object();
        Parallel.For(1, 6, seed =>
        {
            double lTrailLine = 0, lBalLine = 0, lLeadLine = 0, lTrailBox = 0, lLeadBox = 0, lTrailW = 0, lLeadW = 0;
            int lTrailPasses = 0, lTrailComp = 0, lLeadPasses = 0, lLeadComp = 0;
            int lTrailShots = 0, lLeadShots = 0;
            double lTrailXg = 0, lLeadXg = 0;
            int lTrailDefN = 0, lBalDefN = 0, lLeadDefN = 0, lTrailAttN = 0, lLeadAttN = 0;
            double lTrailPossSec = 0, lLeadPossSec = 0;
            int lTrailPossSpells = 0, lLeadPossSpells = 0;
            string lTrailMent = "", lLeadMent = "";

            for (int scenario = 0; scenario < 3; scenario++)
            {
                // TRUE 90-minute match (halfSec=2700s): simulate live minutes 72'-90' (clock 1620s..2700s -> 18 full real minutes!)
                var session = CreateEqualAISession(
                    TeamAITactics.FromStyle(TeamAIStyle.Balanced, TeamAIFormation.F433),
                    TeamAITactics.FromStyle(TeamAIStyle.Balanced, TeamAIFormation.F442),
                    (ulong)(500 + seed), 2700f);
                session.Sim.State.Half = 2;
                session.Sim.State.Clock = 1620f;
                session.Sim.State.HomeScore = scenario == 2 ? 1 : (scenario == 1 ? 1 : 0);
                session.Sim.State.AwayScore = scenario == 0 ? 1 : (scenario == 1 ? 1 : 0);
                session.AI.Fill(0);
                session.Director.Brains[0].Manager.Update(session.AI.World, 0);

                var pitch = session.Sim.Config.Pitch;
                bool wasHomePoss = false;
                while (!session.IsFinished)
                {
                    var ev = session.StepOnce(null);
                    // Only accumulate scenario samples while the match score state still matches the intended scenario!
                    int gdNow = session.Sim.State.HomeScore - session.Sim.State.AwayScore;
                    bool stateMatches = (scenario == 0 && gdNow < 0) || (scenario == 1 && gdNow == 0) || (scenario == 2 && gdNow > 0);
                    if (stateMatches && session.Sim.State.Clock >= 1650f)
                    {
                        if (scenario == 0 && string.IsNullOrEmpty(lTrailMent)) lTrailMent = session.Director.Brains[0].Manager.Current.ToString();
                        if (scenario == 2 && string.IsNullOrEmpty(lLeadMent)) lLeadMent = session.Director.Brains[0].Manager.Current.ToString();
                    }
                    if (!stateMatches) continue;
                    if (session.Sim.State.Phase == SimMatchPhase.InPlay)
                    {
                        bool hpNow = session.Sim.State.PossessionTeam == SimTeam.Home;
                        if (hpNow)
                        {
                            if (scenario == 0) lTrailPossSec += session.Sim.Dt;
                            else if (scenario == 2) lLeadPossSec += session.Sim.Dt;
                            if (!wasHomePoss)
                            {
                                if (scenario == 0) lTrailPossSpells++;
                                else if (scenario == 2) lLeadPossSpells++;
                            }
                        }
                        wasHomePoss = hpNow;
                    }
                    for (int e = 0; e < ev.Count; e++)
                    {
                        if (ev[e].Team != SimTeam.Home) continue;
                        if (ev[e].Type == MatchEventType.Pass) { if (scenario == 0) lTrailPasses++; else if (scenario == 2) lLeadPasses++; }
                        else if (ev[e].Type == MatchEventType.PassCompleted) { if (scenario == 0) lTrailComp++; else if (scenario == 2) lLeadComp++; }
                        else if (ev[e].Type == MatchEventType.Shot) { if (scenario == 0) { lTrailShots++; lTrailXg += ev[e].Value; } else if (scenario == 2) { lLeadShots++; lLeadXg += ev[e].Value; } }
                    }
                    if (session.Sim.State.Phase == SimMatchPhase.InPlay && session.Sim.State.Tick % 30 == 0)
                    {
                        var st = session.Sim.State;
                        int sign = session.Sim.AttackSign(SimTeam.Home);
                        float[] xs = new float[10];
                        float minY = 999f, maxY = -999f;
                        int boxCount = 0;
                        for (int id = 1; id <= 10; id++)
                        {
                            float px = st.Players[id].Position.Z * sign + pitch.HalfLength;
                            float py = st.Players[id].Position.X;
                            xs[id - 1] = px;
                            if (py < minY) minY = py;
                            if (py > maxY) maxY = py;
                            if (px > 82f && Math.Abs(py) < 22f) boxCount++;
                        }
                        Array.Sort(xs);
                        float lh = (xs[0] + xs[1] + xs[2] + xs[3]) * 0.25f;
                        if (st.PossessionTeam == SimTeam.Away)
                        {
                            if (scenario == 0) { lTrailLine += lh; lTrailW += (maxY - minY); lTrailDefN++; }
                            else if (scenario == 1) { lBalLine += lh; lBalDefN++; }
                            else { lLeadLine += lh; lLeadW += (maxY - minY); lLeadDefN++; }
                        }
                        else if (st.PossessionTeam == SimTeam.Home && st.Ball.Position.Z * sign + pitch.HalfLength > 68f)
                        {
                            if (scenario == 0) { lTrailBox += boxCount; lTrailAttN++; }
                            else if (scenario == 2) { lLeadBox += boxCount; lLeadAttN++; }
                        }
                    }
                }
            }
            lock (lockObj)
            {
                trailLine += lTrailLine; balLine += lBalLine; leadLine += lLeadLine;
                trailBox += lTrailBox; leadBox += lLeadBox; trailW += lTrailW; leadW += lLeadW;
                trailPasses += lTrailPasses; trailComp += lTrailComp; leadPasses += lLeadPasses; leadComp += lLeadComp;
                trailShots += lTrailShots; leadShots += lLeadShots; trailXg += lTrailXg; leadXg += lLeadXg;
                trailDefN += lTrailDefN; balDefN += lBalDefN; leadDefN += lLeadDefN; trailAttN += lTrailAttN; leadAttN += lLeadAttN;
                trailPossSec += lTrailPossSec; leadPossSec += lLeadPossSec;
                trailPossSpells += lTrailPossSpells; leadPossSpells += lLeadPossSpells;
                if (string.IsNullOrEmpty(r.TrailingMentality) && !string.IsNullOrEmpty(lTrailMent)) r.TrailingMentality = lTrailMent;
                if (string.IsNullOrEmpty(r.LeadingMentality) && !string.IsNullOrEmpty(lLeadMent)) r.LeadingMentality = lLeadMent;
            }
        });
        r.TrailingLineHeight = trailDefN > 0 ? (float)(trailLine / trailDefN) : 0f;
        r.BalancedLineHeight = balDefN > 0 ? (float)(balLine / balDefN) : 0f;
        r.LeadingLineHeight = leadDefN > 0 ? (float)(leadLine / leadDefN) : 0f;
        r.TrailingBoxAttackersMean = trailAttN > 0 ? (float)(trailBox / trailAttN) : 0f;
        r.LeadingBoxAttackersMean = leadAttN > 0 ? (float)(leadBox / leadAttN) : 0f;
        r.TrailingDefWidthM = trailDefN > 0 ? (float)(trailW / trailDefN) : 0f;
        r.LeadingDefWidthM = leadDefN > 0 ? (float)(leadW / leadDefN) : 0f;
        r.TrailingPassCompletion = trailPasses > 0 ? 100f * trailComp / trailPasses : 0f;
        r.LeadingPassCompletion = leadPasses > 0 ? 100f * leadComp / leadPasses : 0f;
        r.TrailingSecPerPoss = trailPossSpells > 0 ? (float)(trailPossSec / trailPossSpells) : 0f;
        r.LeadingSecPerPoss = leadPossSpells > 0 ? (float)(leadPossSec / leadPossSpells) : 0f;
        r.TrailingPassesPerMin = trailPasses / (5f * 18f);
        r.LeadingPassesPerMin = leadPasses / (5f * 18f);
        r.TrailingShots = trailShots;
        r.LeadingShots = leadShots;
        r.TrailingXg = (float)trailXg;
        r.LeadingXg = (float)leadXg;
        Console.WriteLine($"[TacticsViz] Live Game-State (72'-90', 5 seeds): Trail({r.TrailingMentality}) Line={r.TrailingLineHeight:F1}m Box={r.TrailingBoxAttackersMean:F2} Shots={r.TrailingShots}({r.TrailingXg:F2}xG) | Bal Line={r.BalancedLineHeight:F1}m | Lead({r.LeadingMentality}) Line={r.LeadingLineHeight:F1}m Box={r.LeadingBoxAttackersMean:F2} Shots={r.LeadingShots}({r.LeadingXg:F2}xG)");
        return r;
    }

    private static MultiSeedTeamSummary[] RunMultiSeedOpta()
    {
        // TRUE 90-minute multi-seed Opta calibration (5 seeds x 3 flagship pairings = 15 full 90-min matches,
        // 2700s halves, ZERO x3 scaling, accumulated in deterministic fixed seed order!).
        var pairings = new[]
        {
            (TeamAITactics.FromStyle(TeamAIStyle.HighPress, TeamAIFormation.F433), TeamAITactics.FromStyle(TeamAIStyle.CounterAttack, TeamAIFormation.F442), "4-3-3 High-Press", "4-4-2 Counter"),
            (TeamAITactics.FromStyle(TeamAIStyle.Possession, TeamAIFormation.F4231), TeamAITactics.FromStyle(TeamAIStyle.WingPlay, TeamAIFormation.F352), "4-2-3-1 Possession", "3-5-2 Wing-Play"),
            (TeamAITactics.FromStyle(TeamAIStyle.Possession, TeamAIFormation.F433), TeamAITactics.FromStyle(TeamAIStyle.ParkTheBus, TeamAIFormation.F442), "4-3-3 Possession", "4-4-2 Park-The-Bus")
        };
        var results = new MultiSeedTeamSummary[6];
        for (int i = 0; i < 3; i++)
        {
            results[i * 2] = new MultiSeedTeamSummary { Label = pairings[i].Item3, Seeds = 5 };
            results[i * 2 + 1] = new MultiSeedTeamSummary { Label = pairings[i].Item4, Seeds = 5 };
        }
        var perJobH = new (float shots, float xg, float comp, float ppda, float off, float fouls, float yel, float red, int swAtt, int swWon, double trLine, int trDefN, double ldLine, int ldDefN, double trBox, int trAttN, double ldBox, int ldAttN, int leOpp, int leDef, int llOpp, int llDef)[15];
        var perJobA = new (float shots, float xg, float comp, float ppda, float off, float fouls, float yel, float red, int swAtt, int swWon, double trLine, int trDefN, double ldLine, int ldDefN, double trBox, int trAttN, double ldBox, int ldAttN, int leOpp, int leDef, int llOpp, int llDef)[15];
        Parallel.For(0, 15, job =>
        {
            int pIdx = job / 5;
            int sIdx = job % 5;
            ulong seed = 7001UL + (ulong)(pIdx * 100 + sIdx * 17);
            var session = CreateEqualAISession(pairings[pIdx].Item1, pairings[pIdx].Item2, seed, 2700f);
            var pitch = session.Sim.Config.Pitch;
            var stats = new MatchTacticsStats();
            int offH = 0, offA = 0, yelH = 0, yelA = 0, redH = 0, redA = 0;
            int[] swAtt = new int[2], swWon = new int[2], swEpTick = { -99999, -99999 };
            bool[] swWonEp = { true, true };
            double[] trLine = new double[2], ldLine = new double[2], trBox = new double[2], ldBox = new double[2];
            int[] trDefN = new int[2], ldDefN = new int[2], trAttN = new int[2], ldAttN = new int[2];
            int[] leOpp = new int[2], leDef = new int[2], llOpp = new int[2], llDef = new int[2];
            int[] prevByp = new int[2];
            int[] byp5sTick = { -1, -1 };
            var bypH = new List<float>();
            var bypA = new List<float>();
            int prevOwner = -1;
            int tick = 0;
            while (!session.IsFinished)
            {
                var ev = session.StepOnce(null);
                stats.Observe(session.Sim, ev);
                var st = session.Sim.State;
                float prog = session.AI.World.MatchProgress;
                for (int e = 0; e < ev.Count; e++)
                {
                    var item = ev[e];
                    int tIdx = item.Team == SimTeam.Home ? 0 : (item.Team == SimTeam.Away ? 1 : -1);
                    if (item.Type == MatchEventType.Offside) { if (tIdx == 0) offH++; else if (tIdx == 1) offA++; }
                    else if (item.Type == MatchEventType.YellowCard) { if (tIdx == 0) yelH++; else if (tIdx == 1) yelA++; }
                    else if (item.Type == MatchEventType.RedCard) { if (tIdx == 0) redH++; else if (tIdx == 1) redA++; }
                    else if (tIdx >= 0 && (item.Type == MatchEventType.Tackle || item.Type == MatchEventType.Interception || item.Type == MatchEventType.Foul))
                    {
                        int gd = tIdx == 0 ? (st.HomeScore - st.AwayScore) : (st.AwayScore - st.HomeScore);
                        if (gd == 0 && MatchTacticsStats.InPressZone(item.Team, item.Half, item.Position, pitch))
                        {
                            if (prog < 0.35f) leDef[tIdx]++;
                            else if (prog > 0.65f) llDef[tIdx]++;
                        }
                        if (item.PlayerId >= 0 && item.PlayerId < 22 && session.AI.SlotOfPlayer[item.PlayerId] == 0 &&
                            tick - swEpTick[tIdx] <= 240 && !swWonEp[tIdx])
                        { swWon[tIdx]++; swWonEp[tIdx] = true; }
                    }
                    else if (tIdx >= 0 && (item.Type == MatchEventType.Pass || item.Type == MatchEventType.Save))
                    {
                        if (item.Type == MatchEventType.Pass)
                        {
                            int opp = 1 - tIdx;
                            var oppSim = opp == 0 ? SimTeam.Home : SimTeam.Away;
                            int gdOpp = opp == 0 ? (st.HomeScore - st.AwayScore) : (st.AwayScore - st.HomeScore);
                            if (gdOpp == 0 && MatchTacticsStats.InPressZone(oppSim, item.Half, item.Position, pitch))
                            {
                                if (prog < 0.35f) leOpp[opp]++;
                                else if (prog > 0.65f) llOpp[opp]++;
                            }
                        }
                        if (item.PlayerId >= 0 && item.PlayerId < 22 && session.AI.SlotOfPlayer[item.PlayerId] == 0 &&
                            tick - swEpTick[tIdx] <= 240 && !swWonEp[tIdx])
                        { swWon[tIdx]++; swWonEp[tIdx] = true; }
                    }
                }
                if (st.Phase == SimMatchPhase.InPlay)
                {
                    for (int t = 0; t < 2; t++)
                    {
                        int gkId = t * 11;
                        if (session.Director.Commands[gkId].Intent == TeamAIIntent.GKSweep && tick - swEpTick[t] > 180)
                        { swAtt[t]++; swEpTick[t] = tick; swWonEp[t] = false; }
                        if (st.Owner == gkId && prevOwner != gkId && tick - swEpTick[t] <= 240 && !swWonEp[t])
                        { swWon[t]++; swWonEp[t] = true; }
                    }
                    prevOwner = st.Owner;
                    if (tick % 60 == 0)
                    {
                        for (int t = 0; t < 2; t++)
                        {
                            int curB = session.Director.Brains[t].PhaseMachine.CounterPressBypasses;
                            if (curB > prevByp[t]) { byp5sTick[t] = tick + 300; prevByp[t] = curB; }
                            if (byp5sTick[t] > 0 && tick >= byp5sTick[t])
                            {
                                var stTeam = t == 0 ? SimTeam.Home : SimTeam.Away;
                                if (st.PossessionTeam != stTeam)
                                {
                                    int sign = session.Sim.AttackSign(stTeam);
                                    int f0 = t * 11;
                                    float mn = 999f, mx = -999f; int cnt = 0;
                                    for (int s = 1; s < 11; s++)
                                    {
                                        if (st.Players[f0 + s].SentOff) continue;
                                        float px = st.Players[f0 + s].Position.Z * sign + pitch.HalfLength;
                                        if (px < mn) mn = px;
                                        if (px > mx) mx = px;
                                        cnt++;
                                    }
                                    if (cnt >= 9) { if (t == 0) bypH.Add(mx - mn); else bypA.Add(mx - mn); }
                                }
                                byp5sTick[t] = -1;
                            }
                        }
                    }
                    if (tick % 60 == 0 && prog >= 0.60f)
                    {
                        for (int t = 0; t < 2; t++)
                        {
                            int gd = t == 0 ? (st.HomeScore - st.AwayScore) : (st.AwayScore - st.HomeScore);
                            if (gd == 0) continue;
                            var stTeam = t == 0 ? SimTeam.Home : SimTeam.Away;
                            int sign = session.Sim.AttackSign(stTeam);
                            int f0 = t * 11;
                            if (st.PossessionTeam != stTeam)
                            {
                                float[] xs = new float[10];
                                int cnt = 0;
                                for (int s = 1; s < 11; s++)
                                    if (!st.Players[f0 + s].SentOff) xs[cnt++] = st.Players[f0 + s].Position.Z * sign + pitch.HalfLength;
                                if (cnt >= 4)
                                {
                                    Array.Sort(xs, 0, cnt);
                                    float lh = (xs[0] + xs[1] + xs[2] + xs[3]) * 0.25f;
                                    if (gd < 0) { trLine[t] += lh; trDefN[t]++; }
                                    else { ldLine[t] += lh; ldDefN[t]++; }
                                }
                            }
                            else if (st.Ball.Position.Z * sign + pitch.HalfLength > 68f)
                            {
                                int bx = 0;
                                for (int s = 1; s < 11; s++)
                                    if (!st.Players[f0 + s].SentOff && st.Players[f0 + s].Position.Z * sign + pitch.HalfLength > 82f && Math.Abs(st.Players[f0 + s].Position.X) < 22f) bx++;
                                if (gd < 0) { trBox[t] += bx; trAttN[t]++; }
                                else { ldBox[t] += bx; ldAttN[t]++; }
                            }
                        }
                    }
                }
                tick++;
            }
            var h = stats.Home; var a = stats.Away;
            perJobH[job] = (h.Shots, h.ExpectedGoals, h.Passes > 0 ? 100f * h.PassesCompleted / h.Passes : 0f, h.Ppda, offH, h.Fouls, yelH, redH, swAtt[0], swWon[0], trLine[0], trDefN[0], ldLine[0], ldDefN[0], trBox[0], trAttN[0], ldBox[0], ldAttN[0], leOpp[0], leDef[0], llOpp[0], llDef[0]);
            perJobA[job] = (a.Shots, a.ExpectedGoals, a.Passes > 0 ? 100f * a.PassesCompleted / a.Passes : 0f, a.Ppda, offA, a.Fouls, yelA, redA, swAtt[1], swWon[1], trLine[1], trDefN[1], ldLine[1], ldDefN[1], trBox[1], trAttN[1], ldBox[1], ldAttN[1], leOpp[1], leDef[1], llOpp[1], llDef[1]);
            lock (results)
            {
                results[pIdx * 2].Bypass5sVertCompAll.AddRange(bypH);
                results[pIdx * 2 + 1].Bypass5sVertCompAll.AddRange(bypA);
            }
        });
        // Deterministic fixed-order accumulation (identical bit-exact float order across runs!).
        var offVals = new float[6, 5];
        for (int job = 0; job < 15; job++)
        {
            int pIdx = job / 5;
            int sIdx = job % 5;
            AccumMultiTuple(results[pIdx * 2], sIdx, perJobH[job]);
            AccumMultiTuple(results[pIdx * 2 + 1], sIdx, perJobA[job]);
            offVals[pIdx * 2, sIdx] = perJobH[job].off;
            offVals[pIdx * 2 + 1, sIdx] = perJobA[job].off;
        }
        for (int ti = 0; ti < 6; ti++)
        {
            var r = results[ti];
            r.ShotsMean /= r.Seeds; r.XgMean /= r.Seeds; r.PassCompMean /= r.Seeds;
            r.PpdaMean /= r.Seeds; r.OffsidesMean /= r.Seeds; r.FoulsMean /= r.Seeds; r.YellowsMean /= r.Seeds; r.RedCardsMean /= r.Seeds;
            double varSum = 0;
            for (int s = 0; s < r.Seeds; s++) { double d = offVals[ti, s] - r.OffsidesMean; varSum += d * d; }
            r.OffsidesStd = (float)Math.Sqrt(varSum / r.Seeds);
        }
        int totSwAtt = 0, totSwWon = 0;
        for (int ti = 0; ti < 6; ti++) { totSwAtt += results[ti].GkSweepsAttempted; totSwWon += results[ti].GkSweepsWon; }
        Console.WriteLine($"[TacticsViz] True 90-Min Multi-Seed Opta (5 seeds x 3 pairings = 15 matches): HP Sh={results[0].ShotsMean:F1} Off={results[0].OffsidesMean:F2} | Cnt Sh={results[1].ShotsMean:F1} Off={results[1].OffsidesMean:F2} | 4231 Off={results[2].OffsidesMean:F2} | 352 Sh={results[3].ShotsMean:F1} Off={results[3].OffsidesMean:F2} | 433P Sh={results[4].ShotsMean:F1} Off={results[4].OffsidesMean:F2} | Bus Sh={results[5].ShotsMean:F1} PPDA={results[5].PpdaMean:F1} | 15m GK Sweeps={totSwWon}/{totSwAtt}");
        return results;
    }

    private static Shipped360Summary[] RunShipped360Verification()
    {
        // Run the EXACT default shipped half length (6 min = 360 s, MatchSimConfig.CreateBroadcast(360f))
        // across 3 pairings x 3 seeds = 9 matches, normalized per 90 (x7.5), verifying that players experience
        // the same style separation, pass completion, shot contestation, and tactical authenticity as 90-min telemetry!
        var pairings = new[]
        {
            (TeamAITactics.FromStyle(TeamAIStyle.HighPress, TeamAIFormation.F433), TeamAITactics.FromStyle(TeamAIStyle.CounterAttack, TeamAIFormation.F442), "4-3-3 High-Press", "4-4-2 Counter"),
            (TeamAITactics.FromStyle(TeamAIStyle.Possession, TeamAIFormation.F4231), TeamAITactics.FromStyle(TeamAIStyle.WingPlay, TeamAIFormation.F352), "4-2-3-1 Possession", "3-5-2 Wing-Play"),
            (TeamAITactics.FromStyle(TeamAIStyle.Possession, TeamAIFormation.F433), TeamAITactics.FromStyle(TeamAIStyle.ParkTheBus, TeamAIFormation.F442), "4-3-3 Possession", "4-4-2 Park-The-Bus")
        };
        var outArr = new Shipped360Summary[6];
        const int seeds360 = 5;
        for (int i = 0; i < 3; i++)
        {
            outArr[i * 2] = new Shipped360Summary { Label = pairings[i].Item3, Seeds = seeds360 };
            outArr[i * 2 + 1] = new Shipped360Summary { Label = pairings[i].Item4, Seeds = seeds360 };
        }
        var reports = new MatchReport[3 * seeds360];
        Parallel.For(0, 3 * seeds360, job =>
        {
            int pIdx = job / seeds360;
            int sIdx = job % seeds360;
            ulong seed = 9101UL + (ulong)(pIdx * 100 + sIdx * 19);
            reports[job] = RunMatch($"shipped360_p{pIdx}_s{sIdx}", pairings[pIdx].Item3, pairings[pIdx].Item4,
                pairings[pIdx].Item1, pairings[pIdx].Item2, seed, 360f, collectSnapshots: false);
        });
        for (int pIdx = 0; pIdx < 3; pIdx++)
        {
            for (int side = 0; side < 2; side++)
            {
                var dst = outArr[pIdx * 2 + side];
                double g = 0, sh = 0, xg = 0, pTot = 0, pComp = 0, line = 0, uncont = 0, bm = 0, brTot = 0, off = 0;
                long pressOppPasses = 0, pressDefActs = 0;
                for (int sIdx = 0; sIdx < seeds360; sIdx++)
                {
                    var tt = side == 0 ? reports[pIdx * seeds360 + sIdx].Home : reports[pIdx * seeds360 + sIdx].Away;
                    g += tt.Goals; sh += tt.Shots; xg += tt.ExpectedGoals; pTot += tt.Passes; pComp += tt.PassesCompleted;
                    pressOppPasses += tt.EarlyOppPassesPressAll + tt.LateOppPassesPressAll;
                    pressDefActs += tt.EarlyDefActsPressAll + tt.LateDefActsPressAll;
                    if (tt.DefLineHeights.Count > 0) { double sm = 0; foreach (var v in tt.DefLineHeights) sm += v; line += sm / tt.DefLineHeights.Count; }
                    uncont += tt.ShotsUncontested; bm += tt.OppBoxReceptionsMarked; brTot += tt.OppBoxReceptions; off += tt.Offsides;
                }
                dst.GoalsPerMatch = (float)(g / seeds360);
                dst.ShotsPerMatch = (float)(sh / seeds360);
                dst.XgPerMatch = (float)(xg / seeds360);
                dst.XgPerShot = sh > 0 ? (float)(xg / sh) : 0f;
                dst.PassCompPct = pTot > 0 ? (float)(100.0 * pComp / pTot) : 0f;
                dst.PpdaPooled = pressDefActs > 0 ? (float)((double)pressOppPasses / pressDefActs) : 99f;
                dst.DefLineM = (float)(line / seeds360);
                dst.UncontestedPct = sh > 0 ? (float)(100.0 * uncont / sh) : 0f;
                dst.BoxMarkedPct = brTot > 0 ? (float)(100.0 * bm / brTot) : 0f;
                dst.OffsidesPerMatch = (float)(off / seeds360);
            }
        }
        Console.WriteLine($"[TacticsViz] Shipped 360s Broadcast (5 seeds x 3 pairings, raw 12-min match): HP Sh={outArr[0].ShotsPerMatch:F1} xG/sh={outArr[0].XgPerShot:F3} PPDA={outArr[0].PpdaPooled:F1} Line={outArr[0].DefLineM:F1}m | Bus Sh={outArr[5].ShotsPerMatch:F1} xG/sh={outArr[5].XgPerShot:F3} PPDA={outArr[5].PpdaPooled:F1} Line={outArr[5].DefLineM:F1}m");
        return outArr;
    }

    private static void AccumMultiTuple(MultiSeedTeamSummary s, int sIdx, (float shots, float xg, float comp, float ppda, float off, float fouls, float yel, float red, int swAtt, int swWon, double trLine, int trDefN, double ldLine, int ldDefN, double trBox, int trAttN, double ldBox, int ldAttN, int leOpp, int leDef, int llOpp, int llDef) m)
    {
        s.ShotsMean += m.shots;
        s.XgMean += m.xg;
        s.PassCompMean += m.comp;
        s.PpdaMean += m.ppda;
        s.OffsidesMean += m.off;
        if (m.off < s.OffsidesMin) s.OffsidesMin = m.off;
        if (m.off > s.OffsidesMax) s.OffsidesMax = m.off;
        s.OffsidesPerSeed[sIdx] = m.off;
        s.ShotsPerSeed[sIdx] = m.shots;
        s.PpdaPerSeed[sIdx] = m.ppda;
        s.FoulsMean += m.fouls;
        s.YellowsMean += m.yel;
        s.RedCardsMean += m.red;
        s.GkSweepsAttempted += m.swAtt;
        s.GkSweepsWon += m.swWon;
        s.LiveTrailLineSum += m.trLine; s.LiveTrailDefN += m.trDefN;
        s.LiveLeadLineSum += m.ldLine; s.LiveLeadDefN += m.ldDefN;
        s.LiveTrailBoxSum += m.trBox; s.LiveTrailAttN += m.trAttN;
        s.LiveLeadBoxSum += m.ldBox; s.LiveLeadAttN += m.ldAttN;
        s.LevelEarlyOppPasses += m.leOpp; s.LevelEarlyDefActs += m.leDef;
        s.LevelLateOppPasses += m.llOpp; s.LevelLateDefActs += m.llDef;
    }

    private static PerfReport RunPerfBenchmark(ulong seed)
    {
        var rep = new PerfReport();
        var session = CreateEqualAISession(
            TeamAITactics.FromStyle(TeamAIStyle.HighPress, TeamAIFormation.F433),
            TeamAITactics.FromStyle(TeamAIStyle.CounterAttack, TeamAIFormation.F442),
            seed, 360f);

        // AOT-equivalent method preparation (matches Unity IL2CPP ahead-of-time compilation so CoreCLR never
        // suffers lazy cold-branch JIT spikes or metadata allocations inside the steady-state measurement loop).
        foreach (var type in typeof(TeamAIDirector).Assembly.GetTypes())
        {
            if (type.IsGenericTypeDefinition || type.Namespace != "OpenFifa.Core") continue;
            foreach (var m in type.GetMethods(BindingFlags.DeclaredOnly | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static))
            {
                if (m.IsAbstract || m.IsGenericMethodDefinition || m.ContainsGenericParameters) continue;
                try { RuntimeHelpers.PrepareMethod(m.MethodHandle); } catch { }
            }
        }

        // Pre-warm ALL KickSolver LoftTables & BallFlight caches so lazy table init never fires inside measurement
        var acfg = session.Sim.Config.Actions;
        var bcfg = session.Sim.Config.Ball;
        KickSolver.PassFlightTime(IntentAction.Lob, KickStyle.Default, 0.5f, 25f, false, acfg, bcfg);
        KickSolver.PassFlightTime(IntentAction.Lob, KickStyle.Driven, 0.5f, 25f, false, acfg, bcfg);
        KickSolver.PassFlightTime(IntentAction.Lob, KickStyle.LobbedThrough, 0.5f, 25f, false, acfg, bcfg);
        KickSolver.PassFlightTime(IntentAction.Cross, KickStyle.Default, 0.5f, 25f, false, acfg, bcfg);
        KickSolver.PassFlightTime(IntentAction.Pass, KickStyle.Default, 0.5f, 25f, true, acfg, bcfg);
        KickSolver.PassFlightTime(IntentAction.Pass, KickStyle.Default, 0.5f, 25f, false, acfg, bcfg);

        // Thorough JIT warmup across a full 6-min match (~22,000 live ticks covering every phase, set piece,
        // GK claim/sweep, clearance, and substitution) so CoreCLR one-time cold-branch JIT finishes before measurement.
        var warmSession = CreateEqualAISession(
            TeamAITactics.FromStyle(TeamAIStyle.HighPress, TeamAIFormation.F433),
            TeamAITactics.FromStyle(TeamAIStyle.CounterAttack, TeamAIFormation.F442),
            seed + 99UL, 360f);
        // Pre-warm ALL set-piece & restart routines (Corner, FreeKick, Penalty, GoalKick, ThrowIn, KickOff, both teams + taker)
        // so CoreCLR one-time cold-branch JIT completes before steady-state GC measurement.
        warmSession.AI.Fill(0);
        foreach (int rt in new[] { 0, 1 })
        foreach (var mp in new[] { TeamAIMatchPhase.Corner, TeamAIMatchPhase.FreeKick, TeamAIMatchPhase.Penalty, TeamAIMatchPhase.GoalKick, TeamAIMatchPhase.ThrowIn, TeamAIMatchPhase.Kickoff })
        {
            warmSession.AI.World.MatchPhase = mp;
            warmSession.AI.World.RestartTeam = rt;
            warmSession.AI.World.Ball.Position = new SimVec3(0f, 0.11f, rt == 0 ? 41.5f : -41.5f);
            warmSession.AI.World.Time = 10f;
            warmSession.Director.DecideNow(warmSession.AI.World, 0.1f);
            warmSession.AI.World.Time = 20f;
            warmSession.Director.DecideNow(warmSession.AI.World, 0.1f);
        }
        for (int i = 0; i < 22000 && !warmSession.IsFinished; i++)
        {
            warmSession.StepOnce(null);
            if (i % 4 == 0) { warmSession.AI.Fill(0); warmSession.Director.DecideNow(warmSession.AI.World, 0.1f); }
        }
        for (int i = 0; i < 6000 && !session.IsFinished; i++) session.StepOnce(null);

        // Measure 12,000 live varied-phase ticks + 6,000 22-agent DecideNow calls (clean, uncontested, zero benchmark-logging allocs)
        // Warm up libc P/Invoke clock_gettime ONCE before GC baseline so marshaling stub does not pollute steady-state allocs!
        _ = ThreadCpuUs();
        var fullTimes = new List<double>(12000);
        var aiTimes = new List<double>(6000);
        var aiCpuTimes = new List<double>(6000);
        var sw = new Stopwatch();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        int g0Before = GC.CollectionCount(0);
        long alloc0 = GC.GetAllocatedBytesForCurrentThread();
        long aiAllocTotal = 0;
        for (int i = 0; i < 12000 && !session.IsFinished; i++)
        {
            sw.Restart();
            session.StepOnce(null);
            sw.Stop();
            fullTimes.Add(sw.Elapsed.TotalMilliseconds * 1000.0);

            if (i % 2 == 0)
            {
                session.AI.Fill(0);
                double c0 = ThreadCpuUs();
                long a0 = GC.GetAllocatedBytesForCurrentThread();
                sw.Restart();
                session.Director.DecideNow(session.AI.World, 0.1f);
                sw.Stop();
                aiAllocTotal += GC.GetAllocatedBytesForCurrentThread() - a0;
                double c1 = ThreadCpuUs();
                aiTimes.Add(sw.Elapsed.TotalMilliseconds * 1000.0);
                aiCpuTimes.Add(Math.Max(0.0, c1 - c0));
            }
        }
        long allocFull = GC.GetAllocatedBytesForCurrentThread() - alloc0;
        rep.SteadyGen0Collections = GC.CollectionCount(0) - g0Before;
        rep.LiveTicksMeasured = fullTimes.Count;

        fullTimes.Sort();
        double sumFull = 0; foreach (var t in fullTimes) sumFull += t;
        rep.FullMeanUs = sumFull / fullTimes.Count;
        rep.FullP95Us = fullTimes[(int)(fullTimes.Count * 0.95)];
        rep.FullP99Us = fullTimes[(int)(fullTimes.Count * 0.99)];
        rep.FullP999Us = fullTimes[(int)(fullTimes.Count * 0.999)];
        rep.FullMaxUs = fullTimes[fullTimes.Count - 1];
        rep.SteadyAllocBytesPerTick = allocFull / (double)fullTimes.Count;

        aiTimes.Sort();
        double sumAi = 0; foreach (var t in aiTimes) sumAi += t;
        rep.AiOnlyMeanUs = sumAi / aiTimes.Count;
        rep.AiOnlyP95Us = aiTimes[(int)(aiTimes.Count * 0.95)];
        rep.AiOnlyP99Us = aiTimes[(int)(aiTimes.Count * 0.99)];
        rep.AiOnlyP999Us = aiTimes[(int)(aiTimes.Count * 0.999)];
        rep.AiOnlyMaxUs = aiTimes[aiTimes.Count - 1];
        rep.AiOnlyAllocBytesPerTick = aiAllocTotal / (double)aiTimes.Count;

        aiCpuTimes.Sort();
        double sumCpu = 0; foreach (var t in aiCpuTimes) sumCpu += t;
        rep.AiCpuMeanUs = sumCpu / aiCpuTimes.Count;
        rep.AiCpuP95Us = aiCpuTimes[(int)(aiCpuTimes.Count * 0.95)];
        rep.AiCpuP99Us = aiCpuTimes[(int)(aiCpuTimes.Count * 0.99)];
        rep.AiCpuMaxUs = aiCpuTimes[aiCpuTimes.Count - 1];

        // Single-call thread-CPU compute bound across ALL 4 formations (NO mutating 3x replay on the same brain!):
        // Fully warm s2 (14,000 ticks + set-pieces so CoreCLR Tier-1 JIT promotion completes BEFORE measurement!).
        var compTimes = new List<double>(8000);
        var s2 = CreateEqualAISession(
            TeamAITactics.FromStyle(TeamAIStyle.Possession, TeamAIFormation.F4231),
            TeamAITactics.FromStyle(TeamAIStyle.WingPlay, TeamAIFormation.F352),
            seed + 11UL, 360f);
        for (int i = 0; i < 14000 && !s2.IsFinished; i++)
        {
            s2.StepOnce(null);
            if (i % 2 == 0) { s2.AI.Fill(0); s2.Director.DecideNow(s2.AI.World, 0.1f); }
        }
        var s2Measure = CreateEqualAISession(
            TeamAITactics.FromStyle(TeamAIStyle.Possession, TeamAIFormation.F4231),
            TeamAITactics.FromStyle(TeamAIStyle.WingPlay, TeamAIFormation.F352),
            seed + 29UL, 360f);
        for (int i = 0; i < 3000 && !s2Measure.IsFinished; i++) s2Measure.StepOnce(null);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        int slowSpikes = 0;
        for (int idx = 0; idx < 2; idx++)
        {
            var cur = idx == 0 ? session : s2Measure;
            for (int k = 0; k < 4000 && !cur.IsFinished; k++)
            {
                cur.StepOnce(null);
                cur.AI.Fill(0);
                double c0 = ThreadCpuUs();
                cur.Director.DecideNow(cur.AI.World, 0.1f);
                double dtUs = Math.Max(0.0, ThreadCpuUs() - c0);
                if (dtUs > 1000.0 && slowSpikes < 5)
                {
                    slowSpikes++;
                    Console.WriteLine($"  [PerfDiag] >1ms spike: idx={idx} k={k} dt={dtUs:F1}us phase={cur.AI.World.MatchPhase} hPhase={cur.Director.Brains[0].Phase} aPhase={cur.Director.Brains[1].Phase} owner={cur.AI.World.OwnerIndex}");
                }
                compTimes.Add(dtUs);
            }
        }
        compTimes.Sort();
        double sumComp = 0; foreach (var t in compTimes) sumComp += t;
        rep.AiComputeMeanUs = sumComp / compTimes.Count;
        rep.AiComputeP99Us = compTimes[(int)(compTimes.Count * 0.99)];
        rep.AiComputeP999Us = compTimes[(int)(compTimes.Count * 0.999)];
        rep.AiComputeMaxUs = compTimes[compTimes.Count - 1];

        Console.WriteLine($"[TacticsViz] Perf ({rep.LiveTicksMeasured} live ticks): Full mean={rep.FullMeanUs:F1}us p95={rep.FullP95Us:F1}us p99={rep.FullP99Us:F1}us alloc={rep.SteadyAllocBytesPerTick:F2}B/tick gen0={rep.SteadyGen0Collections} | 22-Agent AI wall mean={rep.AiOnlyMeanUs:F1}us p99={rep.AiOnlyP99Us:F1}us | AI ThreadCPU p99={rep.AiCpuP99Us:F1}us | Single-Call 4-Form ThreadCPU mean={rep.AiComputeMeanUs:F1}us p99={rep.AiComputeP99Us:F1}us p99.9={rep.AiComputeP999Us:F1}us max={rep.AiComputeMaxUs:F1}us alloc={rep.AiOnlyAllocBytesPerTick:F2}B/tick");
        return rep;
    }

    private static string F(double v) => double.IsNaN(v) || double.IsInfinity(v) ? "0" : v.ToString("F3", CultureInfo.InvariantCulture);
    private static string Esc(string s) => "\"" + (s ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

    private static void WriteFloatStats(StringBuilder sb, List<float> vals)
    {
        if (vals.Count == 0) { sb.Append("{\"mean\":0,\"p10\":0,\"p50\":0,\"p90\":0,\"n\":0}"); return; }
        var copy = new List<float>(vals);
        copy.Sort();
        double sum = 0; foreach (var v in copy) sum += v;
        double mean = sum / copy.Count;
        float p10 = copy[(int)(0.10 * (copy.Count - 1))];
        float p50 = copy[(int)(0.50 * (copy.Count - 1))];
        float p90 = copy[(int)(0.90 * (copy.Count - 1))];
        sb.Append($"{{\"mean\":{F(mean)},\"p10\":{F(p10)},\"p50\":{F(p50)},\"p90\":{F(p90)},\"n\":{copy.Count}}}");
    }

    private static double Pearson(List<float> a, List<float> b)
    {
        int n = Math.Min(a.Count, b.Count);
        if (n < 3) return 0;
        double ma = 0, mb = 0;
        for (int i = 0; i < n; i++) { ma += a[i]; mb += b[i]; }
        ma /= n; mb /= n;
        double num = 0, da = 0, db = 0;
        for (int i = 0; i < n; i++) { double xa = a[i] - ma, xb = b[i] - mb; num += xa * xb; da += xa * xa; db += xb * xb; }
        return da > 1e-9 && db > 1e-9 ? num / Math.Sqrt(da * db) : 0;
    }

    private static double SpatialEntropy(int[,] grid)
    {
        double total = 0;
        for (int i = 0; i < 21; i++) for (int j = 0; j < 14; j++) total += grid[i, j];
        if (total <= 0) return 0;
        double h = 0;
        for (int i = 0; i < 21; i++)
            for (int j = 0; j < 14; j++)
                if (grid[i, j] > 0) { double p = grid[i, j] / total; h -= p * Math.Log(p); }
        return h / Math.Log(21 * 14);
    }

    private static void WriteTeamJson(StringBuilder sb, TeamTelemetry t)
    {
        sb.Append("{");
        sb.Append($"\"label\":{Esc(t.Label)},\"formation\":{Esc(t.Formation)},\"style\":{Esc(t.Style)},");
        sb.Append($"\"goals\":{t.Goals},\"shots\":{t.Shots},\"shots_on_target\":{t.ShotsOnTarget},\"xg\":{F(t.ExpectedGoals)},");
        sb.Append($"\"passes\":{t.Passes},\"passes_completed\":{t.PassesCompleted},\"pass_completion_pct\":{F(t.Passes > 0 ? 100.0 * t.PassesCompleted / t.Passes : 0)},");
        sb.Append($"\"possession_pct\":{F(t.PossessionPct)},\"ppda\":{F(t.Ppda)},\"offsides\":{t.Offsides},\"fouls\":{t.Fouls},");
        sb.Append($"\"yellow_cards\":{t.YellowCards},\"red_cards\":{t.RedCards},\"man_down_min\":{F(t.ManDownTicks / 3600.0)},");
        sb.Append($"\"shots_uncontested_pct\":{F(t.Shots > 0 ? 100.0 * t.ShotsUncontested / t.Shots : 0)},");
        sb.Append($"\"tackle_success_pct\":{F(t.TacklesAttempted > 0 ? 100.0 * t.TacklesWon / t.TacklesAttempted : 0)},");
        sb.Append($"\"tackles_won\":{t.TacklesWon},\"tackles_attempted\":{t.TacklesAttempted},\"interceptions\":{t.Interceptions},\"subs_made\":{t.SubsMade},\"sub_events\":[");
        for (int k = 0; k < t.SubEvents.Count; k++)
        {
            if (k > 0) sb.Append(",");
            var se = t.SubEvents[k];
            sb.Append($"{{\"minute\":{F(se.Minute)},\"slot\":{se.Slot},\"role\":{Esc(se.Role)},\"role_on\":{Esc(se.RoleOn)},\"stamina_off\":{F(se.StaminaOff)},\"stamina_on\":{F(se.StaminaOn)}}}");
        }
        sb.Append("],");

        sb.Append("\"def_vert_compactness_m\":"); WriteFloatStats(sb, t.DefVertLengths); sb.Append(",");
        sb.Append("\"def_horiz_compactness_m\":"); WriteFloatStats(sb, t.DefHorizWidths); sb.Append(",");
        sb.Append("\"def_line_height_m\":"); WriteFloatStats(sb, t.DefLineHeights); sb.Append(",");
        sb.Append("\"def_back4_std_m\":"); WriteFloatStats(sb, t.DefBack4Stds); sb.Append(",");
        sb.Append("\"def_cb_spacing_m\":"); WriteFloatStats(sb, t.DefCbSpacing); sb.Append(",");
        sb.Append("\"def_action_height_m\":"); WriteFloatStats(sb, t.DefActionHeights); sb.Append(",");
        sb.Append("\"gk_depth_def_m\":"); WriteFloatStats(sb, t.DefGkDepths); sb.Append(",");
        sb.Append($"\"gk_vs_line_corr\":{F(Pearson(t.AllLineHeights, t.AllGkDepths))},");
        sb.Append($"\"gk_vs_line_corr_def\":{F(Pearson(t.DefLineHeights, t.DefGkDepths))},");
        sb.Append($"\"gk_sweep_ticks\":{t.GkSweepTicks},");

        double clumpPct = t.TotalTeammatePairs > 0 ? 100.0 * t.ClumpPairs / t.TotalTeammatePairs : 0;
        double swarm45Pct = t.DefTicks > 0 ? 100.0 * t.Swarm45Ticks / t.DefTicks : 0;
        double swarm70Pct = t.DefTicks > 0 ? 100.0 * t.Swarm70Ticks / t.DefTicks : 0;
        double boxStackPct = t.BoxAttackSamples > 0 ? 100.0 * t.BoxStackedPairs / t.BoxAttackSamples : 0;
        double inStrictVert = 0, inStrictHoriz = 0, over50m = 0;
        foreach (var v in t.DefVertLengths) { if (v >= 28f && v <= 36f) inStrictVert++; if (v > 50f) over50m++; }
        foreach (var h in t.DefHorizWidths) { if (h >= 32f && h <= 42f) inStrictHoriz++; }
        double pctVert28_36 = t.DefVertLengths.Count > 0 ? 100.0 * inStrictVert / t.DefVertLengths.Count : 0;
        double pctHoriz32_42 = t.DefHorizWidths.Count > 0 ? 100.0 * inStrictHoriz / t.DefHorizWidths.Count : 0;
        double pctStretched50 = t.DefVertLengths.Count > 0 ? 100.0 * over50m / t.DefVertLengths.Count : 0;
        double maxStatPct = 0;
        for (int s = 1; s < 11; s++)
        {
            double sp = t.SlotLiveTicks[s] > 0 ? 100.0 * t.SlotStationaryTicks[s] / t.SlotLiveTicks[s] : 0;
            if (sp > maxStatPct) maxStatPct = sp;
        }
        double wideSharePct = t.TotalOutfieldSamples > 0 ? 100.0 * t.WideChannelSamples / t.TotalOutfieldSamples : 0;

        sb.Append($"\"clump_lt2m_pct\":{F(clumpPct)},\"swarm_45m_pct\":{F(swarm45Pct)},\"swarm_70m_pct\":{F(swarm70Pct)},\"max_player_stationary_pct\":{F(maxStatPct)},\"spatial_entropy_norm\":{F(SpatialEntropy(t.HeatmapGrid))},\"player_occupancy_entropy\":{F(SpatialEntropy(t.PlayerOccGrid))},");
        double trio4mPct = t.SpacingSampleTicks > 0 ? 100.0 * t.Trio4mTicks / t.SpacingSampleTicks : 0;
        sb.Append($"\"trio_4m_pct\":{F(trio4mPct)},\"min_spacing_m\":"); WriteFloatStats(sb, t.MinSpacingM); sb.Append(",");
        sb.Append($"\"wide_trap_events\":{t.WideTrapEvents},\"wide_trap_p2_inside_pct\":{F(t.WideTrapEvents > 0 ? 100.0 * t.WideTrapP2Inside / t.WideTrapEvents : 0)},\"wide_trap_farside_tuck_pct\":{F(t.WideTrapEvents > 0 ? 100.0 * t.WideTrapFarTuck / t.WideTrapEvents : 0)},\"wide_trap_forced_back_pct\":{F(t.WideTrapEvents > 0 ? 100.0 * t.WideTrapForcedBack / t.WideTrapEvents : 0)},\"wide_trap_regain_5s_pct\":{F(t.WideTrapEvents > 0 ? 100.0 * t.WideTrapRegain5s / t.WideTrapEvents : 0)},");
        sb.Append($"\"fb_completed_overlaps\":{t.FbCompletedOverlaps},\"fb_overlap_receptions\":{t.FbOverlapReceptions},");
        sb.Append($"\"buildup_pressed_short\":{t.BuildupPressedShort},\"buildup_pressed_switch\":{t.BuildupPressedSwitch},\"buildup_pressed_direct\":{t.BuildupPressedDirect},\"buildup_pressed_turnover\":{t.BuildupPressedTurnover},\"buildup_unpressed_passes\":{t.BuildupUnpressedPasses},\"buildup_unpressed_turnover\":{t.BuildupUnpressedTurnover},");
        sb.Append("\"recovery_6players_sec\":"); WriteFloatStats(sb, t.Recovery6Sec); sb.Append(",");
        sb.Append($"\"transition_xg_conceded\":{F(t.TransitionXgConceded)},\"counterpress_events\":{t.CounterPressEvents},\"counterpress_regain_5s\":{t.CounterPressRegain5s},\"counterpress_regain_5s_pct\":{F(t.CounterPressEvents > 0 ? 100.0 * t.CounterPressRegain5s / t.CounterPressEvents : 0)},");
        sb.Append("\"bypass_5s_vert_comp_m\":"); WriteFloatStats(sb, t.Bypass5sVertComp); sb.Append(",");
        sb.Append("\"bypass_5s_line_height_m\":"); WriteFloatStats(sb, t.Bypass5sLineHeight); sb.Append(",");
        sb.Append($"\"bypass_5s_6goal_side_pct\":{F(t.Bypass5s6GoalSideTotal > 0 ? 100.0 * t.Bypass5s6GoalSideCount / t.Bypass5s6GoalSideTotal : 0)},\"bypass_5s_n\":{t.Bypass5s6GoalSideTotal},\"offside_trap_stepups\":{t.OffsideTrapStepUps},");
        sb.Append($"\"box_cross_deliveries\":{t.BoxCrossDeliveries},\"box_delivery_near_pct\":{F(t.BoxCrossDeliveries > 0 ? 100.0 * t.BoxDeliveryHasNear / t.BoxCrossDeliveries : 0)},\"box_delivery_far_pct\":{F(t.BoxCrossDeliveries > 0 ? 100.0 * t.BoxDeliveryHasFar / t.BoxCrossDeliveries : 0)},\"box_delivery_cut_pct\":{F(t.BoxCrossDeliveries > 0 ? 100.0 * t.BoxDeliveryHasCut / t.BoxCrossDeliveries : 0)},");
        sb.Append($"\"opp_box_receptions\":{t.OppBoxReceptions},\"opp_box_receptions_marked_pct\":{F(t.OppBoxReceptions > 0 ? 100.0 * t.OppBoxReceptionsMarked / t.OppBoxReceptions : 0)},");
        sb.Append($"\"gk_sweeps_attempted\":{t.GkSweepsAttempted},\"gk_sweeps_won\":{t.GkSweepsWon},");
        sb.Append($"\"def_compact_28_36m_pct\":{F(pctVert28_36)},\"def_horiz_32_42m_pct\":{F(pctHoriz32_42)},\"def_stretched_gt50m_pct\":{F(pctStretched50)},\"zone_bins_occupied\":{t.ZoneBinsOccupied},\"wide_channel_share_pct\":{F(wideSharePct)},");
        sb.Append($"\"overlap_ticks\":{t.OverlapTicks},\"underlap_ticks\":{t.UnderlapTicks},\"weak_fb_tuck_ticks\":{t.WeakFbTuckTicks},\"attack_wide_ticks\":{t.AttackWideTicks},");
        sb.Append($"\"striker_run_behind_ticks\":{t.StrikerRunBehindTicks},\"striker_check_ticks\":{t.StrikerCheckTicks},\"striker_pin_ticks\":{t.StrikerPinTicks},\"striker_box_ticks\":{t.StrikerBoxTicks},\"striker_rec_feet\":{t.StrikerReceptionsFeet},\"striker_rec_in_behind\":{t.StrikerReceptionsInBehind},\"striker_rec_box\":{t.StrikerReceptionsBox},");
        sb.Append($"\"midfield_halfspace_pct\":{F(t.AttackTicks > 0 ? 100.0 * t.MidfieldHalfSpaceTicks / t.AttackTicks : 0)},");
        sb.Append($"\"midfield_triangle_pct\":{F(t.AttackOwnerTicks > 0 ? 100.0 * t.MidfieldTriangleTicks / t.AttackOwnerTicks : 0)},\"between_lines_receptions\":{t.BetweenLinesReceptions},");
        sb.Append($"\"third_man_passes\":{t.ThirdManPasses},\"backpass_loops\":{t.BackpassLoopSequences},");
        sb.Append($"\"buildup_passes\":{t.BuildupPasses},\"buildup_short_passes\":{t.BuildupShortPasses},\"buildup_switches\":{t.BuildupSwitches},\"buildup_direct_exits\":{t.BuildupDirectExits},\"buildup_pressed_passes\":{t.BuildupPressedPasses},\"buildup_gk_passes\":{t.BuildupGkPasses},");
        sb.Append($"\"counter_attack_ticks\":{t.CounterAttackBursts},\"transition_break_ticks\":{t.TransitionBursts},\"counter_sprint_ticks\":{t.CounterAttackSprintTicks},");
        sb.Append($"\"counterpress_ticks\":{t.CounterPressTicks},\"counterpress_regains\":{t.CounterPressRegains},\"counterpress_bypasses\":{t.CounterPressBypasses},\"midblock_drop_ticks\":{t.MidBlockDropTicks},");
        sb.Append($"\"box_samples\":{t.BoxAttackSamples},\"box_near_post\":{t.BoxNearPost},\"box_cutback\":{t.BoxCutback},\"box_far_post\":{t.BoxFarPost},\"box_edge\":{t.BoxEdge},\"box_stack_rate\":{F(boxStackPct)},");
        sb.Append($"\"zonal_handoffs\":{t.ZonalHandoffs},\"zonal_handoffs_all\":{t.ZonalHandoffsAll},\"sub_windows_used\":{t.SubWindowsUsed},\"marking_active_ticks\":{t.MarkingActiveTicks},\"early_press_rate\":{F(t.EarlyPressRate)},\"late_press_rate\":{F(t.LatePressRate)},\"early_ppda\":{F(t.EarlyPpda)},\"late_ppda\":{F(t.LatePpda)},");

        sb.Append("\"slots\":[");
        for (int s = 0; s < 11; s++)
        {
            if (s > 0) sb.Append(",");
            double ax = t.SlotSamples[s] > 0 ? t.SlotSumX[s] / t.SlotSamples[s] : 0;
            double ay = t.SlotSamples[s] > 0 ? t.SlotSumY[s] / t.SlotSamples[s] : 0;
            double px = t.PassOriginCount[s] > 0 ? t.PassOriginSumX[s] / t.PassOriginCount[s] : ax;
            double py = t.PassOriginCount[s] > 0 ? t.PassOriginSumY[s] / t.PassOriginCount[s] : ay;
            double starterPlayFrac = t.SlotLiveTicks[s] > 0 ? (double)t.SlotStarterLiveTicks[s] / t.SlotLiveTicks[s] : 1.0;
            double starterKm90 = starterPlayFrac > 0.05 ? (t.SlotStarterDistM[s] / 1000.0) / starterPlayFrac : (t.SlotDistanceM[s] / 1000.0);
            sb.Append($"{{\"slot\":{s},\"role\":{Esc(t.SlotRoles[s])},\"x\":{F(ax)},\"y\":{F(ay)},\"px\":{F(px)},\"py\":{F(py)},\"passes\":{t.SlotPasses[s]},\"dist_m\":{F(t.SlotStarterDistM[s])},\"starter_km_per_90\":{F(starterKm90)},\"sub_dist_m\":{F(t.SlotSubDistM[s])},\"slot_total_dist_m\":{F(t.SlotDistanceM[s])},\"end_stamina\":{F(t.EndStamina[s])}}}");
        }
        sb.Append("],");

        string[] pNames = { "BuildUp", "Progression", "FinalThird", "HighPress", "MidBlock", "LowBlock" };
        sb.Append("\"phase_shapes\":{");
        for (int p = 0; p < 6; p++)
        {
            if (p > 0) sb.Append(",");
            sb.Append($"{Esc(pNames[p])}:[");
            for (int s = 0; s < 11; s++)
            {
                if (s > 0) sb.Append(",");
                int n = t.PhaseSlotN[p, s];
                double ax = n > 0 ? t.PhaseSlotSumX[p, s, 0] / n : -1;
                double ay = n > 0 ? t.PhaseSlotSumY[p, s, 0] / n : -1;
                sb.Append($"[{F(ax)},{F(ay)},{n}]");
            }
            sb.Append("]");
        }
        sb.Append("},");

        sb.Append("\"pass_matrix\":[");
        for (int a = 0; a < 11; a++)
        {
            if (a > 0) sb.Append(",");
            sb.Append("[");
            for (int b = 0; b < 11; b++) { if (b > 0) sb.Append(","); sb.Append(t.PassMatrix[a, b]); }
            sb.Append("]");
        }
        sb.Append("],");

        sb.Append("\"box_points\":[");
        for (int k = 0; k < t.BoxOccupantPoints.Count; k++)
        {
            if (k > 0) sb.Append(",");
            var pt = t.BoxOccupantPoints[k];
            sb.Append($"[{F(pt[0])},{F(pt[1])},{(int)pt[2]}]");
        }
        sb.Append("],");

        sb.Append("\"onball_box_points\":[");
        for (int k = 0; k < t.OnBallBoxPoints.Count; k++)
        {
            if (k > 0) sb.Append(",");
            var pt = t.OnBallBoxPoints[k];
            sb.Append($"[{F(pt[0])},{F(pt[1])},{(int)pt[2]}]");
        }
        sb.Append("],");

        sb.Append("\"def_action_heights\":[");
        int dahStep = Math.Max(1, t.DefActionHeights.Count / 400);
        bool firstDah = true;
        for (int k = 0; k < t.DefActionHeights.Count; k += dahStep)
        {
            if (!firstDah) sb.Append(",");
            firstDah = false;
            sb.Append(F(t.DefActionHeights[k]));
        }
        sb.Append("],");

        sb.Append("\"heatmap_grid\":[");
        for (int i = 0; i < 21; i++)
        {
            if (i > 0) sb.Append(",");
            sb.Append("[");
            for (int j = 0; j < 14; j++) { if (j > 0) sb.Append(","); sb.Append(t.HeatmapGrid[i, j]); }
            sb.Append("]");
        }
        sb.Append("]");
        sb.Append("}");
    }

    private static void WriteFullTelemetryJson(string path, MatchReport[] matches, float simDurationSec, DeterminismReport det, GameStateReport gs, PerfReport perf, MultiSeedTeamSummary[] multiSeed, Shipped360Summary[] shipped360)
    {
        var sb = new StringBuilder(1 << 21);
        string gitHead = Environment.GetEnvironmentVariable("TACTICSVIZ_HEAD") ?? "unknown";
        string gitDirty = Environment.GetEnvironmentVariable("TACTICSVIZ_DIRTY") ?? "unknown";
        string runId = Environment.GetEnvironmentVariable("TACTICSVIZ_RUN_ID") ?? DateTime.UtcNow.ToString("yyyyMMddTHHmmssZ", CultureInfo.InvariantCulture);
        sb.Append("{\n");
        sb.Append($"  \"provenance\":{{\"git_head\":{Esc(gitHead)},\"git_dirty\":{Esc(gitDirty)},\"run_id\":{Esc(runId)}}},\n");
        sb.Append($"  \"sim_match_duration_sec\":{F(simDurationSec)},\n");
        sb.Append($"  \"determinism\":{{\"identical\":{(det.AllIdentical ? "true" : "false")},\"flagship_90min_verified\":{(det.Flagship90MinVerified ? "true" : "false")},\"seeds_checked\":{det.SeedsChecked},\"rolling_checkpoints_matched\":{det.CheckpointsMatched},\"hash1\":{Esc(det.SampleHash1)},\"hash2\":{Esc(det.SampleHash2)},\"match90_hash1\":{Esc(det.Match90Hash1)},\"match90_hash2\":{Esc(det.Match90Hash2)}}},\n");
        sb.Append($"  \"perf\":{{\"live_ticks_measured\":{perf.LiveTicksMeasured},\"full_mean_us\":{F(perf.FullMeanUs)},\"full_p95_us\":{F(perf.FullP95Us)},\"full_p99_us\":{F(perf.FullP99Us)},\"full_p999_us\":{F(perf.FullP999Us)},\"full_max_us\":{F(perf.FullMaxUs)},\"ai_only_mean_us\":{F(perf.AiOnlyMeanUs)},\"ai_only_p95_us\":{F(perf.AiOnlyP95Us)},\"ai_only_p99_us\":{F(perf.AiOnlyP99Us)},\"ai_only_p999_us\":{F(perf.AiOnlyP999Us)},\"ai_only_max_us\":{F(perf.AiOnlyMaxUs)},\"ai_cpu_mean_us\":{F(perf.AiCpuMeanUs)},\"ai_cpu_p95_us\":{F(perf.AiCpuP95Us)},\"ai_cpu_p99_us\":{F(perf.AiCpuP99Us)},\"ai_cpu_max_us\":{F(perf.AiCpuMaxUs)},\"ai_single_call_4form_cpu_mean_us\":{F(perf.AiComputeMeanUs)},\"ai_single_call_4form_cpu_p99_us\":{F(perf.AiComputeP99Us)},\"ai_single_call_4form_cpu_p999_us\":{F(perf.AiComputeP999Us)},\"ai_single_call_4form_cpu_max_us\":{F(perf.AiComputeMaxUs)},\"steady_alloc_b_per_tick\":{F(perf.SteadyAllocBytesPerTick)},\"ai_only_alloc_b_per_tick\":{F(perf.AiOnlyAllocBytesPerTick)},\"steady_gen0\":{perf.SteadyGen0Collections}}},\n");
        sb.Append($"  \"game_state\":{{\"seeds_simulated\":{gs.SeedsSimulated},\"trailing_mentality\":{Esc(gs.TrailingMentality)},\"leading_mentality\":{Esc(gs.LeadingMentality)},\"trailing_line_m\":{F(gs.TrailingLineHeight)},\"balanced_line_m\":{F(gs.BalancedLineHeight)},\"leading_line_m\":{F(gs.LeadingLineHeight)},\"trailing_box_attackers_mean\":{F(gs.TrailingBoxAttackersMean)},\"leading_box_attackers_mean\":{F(gs.LeadingBoxAttackersMean)},\"trailing_def_width_m\":{F(gs.TrailingDefWidthM)},\"leading_def_width_m\":{F(gs.LeadingDefWidthM)},\"trailing_pass_comp_pct\":{F(gs.TrailingPassCompletion)},\"leading_pass_comp_pct\":{F(gs.LeadingPassCompletion)},\"trailing_sec_per_poss\":{F(gs.TrailingSecPerPoss)},\"leading_sec_per_poss\":{F(gs.LeadingSecPerPoss)},\"trailing_passes_per_min\":{F(gs.TrailingPassesPerMin)},\"leading_passes_per_min\":{F(gs.LeadingPassesPerMin)},\"trailing_shots\":{gs.TrailingShots},\"leading_shots\":{gs.LeadingShots},\"trailing_xg\":{F(gs.TrailingXg)},\"leading_xg\":{F(gs.LeadingXg)}}},\n");
        sb.Append("  \"multi_seed_opta\":[");
        for (int i = 0; i < multiSeed.Length; i++)
        {
            if (i > 0) sb.Append(",");
            var ms = multiSeed[i];
            double trL = ms.LiveTrailDefN > 0 ? ms.LiveTrailLineSum / ms.LiveTrailDefN : 0;
            double ldL = ms.LiveLeadDefN > 0 ? ms.LiveLeadLineSum / ms.LiveLeadDefN : 0;
            double trB = ms.LiveTrailAttN > 0 ? ms.LiveTrailBoxSum / ms.LiveTrailAttN : 0;
            double ldB = ms.LiveLeadAttN > 0 ? ms.LiveLeadBoxSum / ms.LiveLeadAttN : 0;
            string lePpdaStr = ms.LevelEarlyDefActs > 0 ? F((double)ms.LevelEarlyOppPasses / ms.LevelEarlyDefActs) : "null";
            string llPpdaStr = ms.LevelLateDefActs > 0 ? F((double)ms.LevelLateOppPasses / ms.LevelLateDefActs) : "null";
            sb.Append($"{{\"label\":{Esc(ms.Label)},\"seeds\":{ms.Seeds},\"true_90min\":true,\"shots_mean\":{F(ms.ShotsMean)},\"xg_mean\":{F(ms.XgMean)},\"pass_completion_pct_mean\":{F(ms.PassCompMean)},\"ppda_mean\":{F(ms.PpdaMean)},\"offsides_mean\":{F(ms.OffsidesMean)},\"offsides_std\":{F(ms.OffsidesStd)},\"offsides_min\":{F(ms.OffsidesMin)},\"offsides_max\":{F(ms.OffsidesMax)},\"offsides_per_seed\":[{F(ms.OffsidesPerSeed[0])},{F(ms.OffsidesPerSeed[1])},{F(ms.OffsidesPerSeed[2])},{F(ms.OffsidesPerSeed[3])},{F(ms.OffsidesPerSeed[4])}],\"shots_per_seed\":[{F(ms.ShotsPerSeed[0])},{F(ms.ShotsPerSeed[1])},{F(ms.ShotsPerSeed[2])},{F(ms.ShotsPerSeed[3])},{F(ms.ShotsPerSeed[4])}],\"ppda_per_seed\":[{F(ms.PpdaPerSeed[0])},{F(ms.PpdaPerSeed[1])},{F(ms.PpdaPerSeed[2])},{F(ms.PpdaPerSeed[3])},{F(ms.PpdaPerSeed[4])}],\"fouls_mean\":{F(ms.FoulsMean)},\"yellow_cards_mean\":{F(ms.YellowsMean)},\"red_cards_mean\":{F(ms.RedCardsMean)},\"gk_sweeps_attempted\":{ms.GkSweepsAttempted},\"gk_sweeps_won\":{ms.GkSweepsWon},\"live_trailing_line_m\":{F(trL)},\"live_leading_line_m\":{F(ldL)},\"live_trailing_box_att\":{F(trB)},\"live_leading_box_att\":{F(ldB)},\"live_trailing_def_n\":{ms.LiveTrailDefN},\"live_leading_def_n\":{ms.LiveLeadDefN},\"level_0_30_ppda\":{lePpdaStr},\"level_60_90_ppda\":{llPpdaStr},\"bypass_5s_vert_comp_m\":");
            WriteFloatStats(sb, ms.Bypass5sVertCompAll);
            sb.Append("}");
        }
        sb.Append("],\n");
        sb.Append("  \"shipped_360s_broadcast\":[");
        for (int i = 0; i < shipped360.Length; i++)
        {
            if (i > 0) sb.Append(",");
            var s3 = shipped360[i];
            sb.Append($"{{\"label\":{Esc(s3.Label)},\"seeds\":{s3.Seeds},\"half_sec\":360,\"goals_per_match\":{F(s3.GoalsPerMatch)},\"shots_per_match\":{F(s3.ShotsPerMatch)},\"xg_per_match\":{F(s3.XgPerMatch)},\"xg_per_shot\":{F(s3.XgPerShot)},\"pass_completion_pct\":{F(s3.PassCompPct)},\"ppda\":{F(s3.PpdaPooled)},\"ppda_pooled\":{F(s3.PpdaPooled)},\"def_line_height_m\":{F(s3.DefLineM)},\"shots_uncontested_pct\":{F(s3.UncontestedPct)},\"opp_box_receptions_marked_pct\":{F(s3.BoxMarkedPct)},\"offsides_per_match\":{F(s3.OffsidesPerMatch)}}}");
        }
        sb.Append("],\n");
        sb.Append("  \"matches\":[\n");
        for (int m = 0; m < matches.Length; m++)
        {
            if (m > 0) sb.Append(",\n");
            var mr = matches[m];
            sb.Append($"    {{\"key\":{Esc(mr.Key)},\"ticks\":{mr.TotalTicks},\"hash\":\"{mr.FinalHash:X16}\",\"home\":");
            WriteTeamJson(sb, mr.Home);
            sb.Append(",\"away\":");
            WriteTeamJson(sb, mr.Away);
            sb.Append(",\"timeline\":[");
            for (int k = 0; k < mr.Timeline.Count; k++)
            {
                if (k > 0) sb.Append(",");
                var tp = mr.Timeline[k];
                sb.Append($"[{F(tp.Minute)},{tp.PossTeam},{F(tp.HomeVertComp)},{F(tp.HomeHorizComp)},{F(tp.HomeLineHeight)},{F(tp.HomeBack4Std)},{F(tp.HomeGkDepth)},{F(tp.AwayVertComp)},{F(tp.AwayHorizComp)},{F(tp.AwayLineHeight)},{F(tp.AwayBack4Std)},{F(tp.AwayGkDepth)}]");
            }
            sb.Append("],\"press_snapshots\":[");
            for (int k = 0; k < mr.PressSnapshots.Count; k++)
            {
                if (k > 0) sb.Append(",");
                WriteSnapshotJson(sb, mr.PressSnapshots[k]);
            }
            sb.Append("],\"overlap_snapshot\":");
            if (mr.OverlapSnapshot != null) WriteSnapshotJson(sb, mr.OverlapSnapshot); else sb.Append("null");
            sb.Append(",\"buildup_snapshot\":");
            if (mr.BuildupSnapshot != null) WriteSnapshotJson(sb, mr.BuildupSnapshot); else sb.Append("null");
            sb.Append(",\"corner_snapshot\":");
            if (mr.CornerSnapshot != null) WriteSnapshotJson(sb, mr.CornerSnapshot); else sb.Append("null");
            sb.Append("}");
        }
        sb.Append("\n  ]\n}\n");
        File.WriteAllText(path, sb.ToString());
    }

    private static void WriteSnapshotJson(StringBuilder sb, PressSnapshot ps)
    {
        sb.Append($"{{\"minute\":{F(ps.Minute)},\"pressing_team\":{ps.PressingTeam},\"pressing_label\":{Esc(ps.PressingLabel)},\"phase\":{Esc(ps.Phase)},\"bx\":{F(ps.BallX)},\"by\":{F(ps.BallY)},\"p1_dist\":{F(ps.P1Dist)},\"p2_dist\":{F(ps.P2Dist)},\"owner\":{ps.OwnerId},\"p1\":{ps.Presser1Id},\"p2\":{ps.Presser2Id},\"players\":[");
        for (int j = 0; j < ps.Players.Count; j++)
        {
            if (j > 0) sb.Append(",");
            var sp = ps.Players[j];
            sb.Append($"{{\"id\":{sp.Id},\"t\":{sp.Team},\"s\":{sp.Slot},\"r\":{Esc(sp.Role)},\"i\":{Esc(sp.Intent)},\"x\":{F(sp.X)},\"y\":{F(sp.Y)},\"vx\":{F(sp.Vx)},\"vy\":{F(sp.Vy)}}}");
        }
        sb.Append("]}");
    }
}
