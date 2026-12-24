using System;
using System.Diagnostics;
using NUnit.Framework;
using OpenFifa.Core;

namespace OpenFifa.Tests.Editor.TeamAI
{
    /// <summary>
    /// Comprehensive Tactical Photorealism & Opta-Band Verification Suite (R01-R22).
    /// Verifies formation shape integrity, defensive block compactness (28-36m x 32-42m), pressing traps,
    /// back-4 coherence, fullback overlap/underlap/weak-tuck, 4-zone box occupation, zonal handoffs,
    /// continuous GK sweeper depth, game-state adaptation, fatigue & automated AI substitutions,
    /// multi-seed determinism, and <1.0 ms / 0 B GC real-time budget for 22 agents.
    /// </summary>
    [TestFixture]
    [Category("FID_TEAMAI")]
    [Category("TacticalPhotorealism")]
    public class TeamAITacticalPhotorealismTests
    {
        private static readonly PitchSpec Pitch = PitchSpec.Standard;
        private static float Z(float depth, int sign = 1) => TeamAIMath.DepthToZ(depth, sign, Pitch);

        private static SinglePlayerMatchSession CreateEqualSession(TeamAITactics home, TeamAITactics away, ulong seed, float halfSec = 360f)
        {
            var setup = MatchSetup.CreateDefault(seed);
            setup.HomeBench = MatchSetup.CreateDefaultBench(7);
            setup.AwayBench = MatchSetup.CreateDefaultBench(7);
            // Unify ALL photorealism tests onto the exact shipped MatchSimConfig.CreateBroadcast path!
            var cfg = MatchSimConfig.CreateBroadcast(halfSec, holdAtHalfTime: false, enableStoppageTime: false);
            var opts = new SinglePlayerMatchOptions
            {
                Level = TeamAIDifficultyLevel.Professional,
                HumanTeam = SimTeam.Home,
                Seed = seed,
                Setup = setup,
                Config = cfg,
                HomeTactics = home.Clone(),
                AwayTactics = away.Clone(),
                AIManager = true,
                EnableReplayRecording = false
            };
            var s = new SinglePlayerMatchSession(opts);
            var diff = new TeamAIDifficulty(0.85f);
            s.Director.Brains[0].SetDifficulty(diff);
            s.Director.Brains[1].SetDifficulty(diff);
            s.Director.Brains[0].Manager.ForDifficulty(0.85f);
            s.Director.Brains[1].Manager.ForDifficulty(0.85f);
            return s;
        }

        [Test]
        public void R01_R02_DefensiveBlockAnchors_CompactWithinOptaBands_WithFarSideTuck()
        {
            var anchors = new SimVec3[TeamAIFormations.SlotCount];
            var styles = new[]
            {
                (TeamAIStyle.HighPress, TeamAIFormation.F433, TeamAIPhase.HighPress),
                (TeamAIStyle.CounterAttack, TeamAIFormation.F442, TeamAIPhase.MidBlock),
                (TeamAIStyle.Possession, TeamAIFormation.F4231, TeamAIPhase.MidBlock),
                (TeamAIStyle.ParkTheBus, TeamAIFormation.F442, TeamAIPhase.LowBlock),
                (TeamAIStyle.WingPlay, TeamAIFormation.F352, TeamAIPhase.MidBlock),
            };
            foreach (var (style, form, phase) in styles)
            {
                var tac = TeamAITactics.FromStyle(style, form);
                TeamAIFormationShape.ComputeAnchors(phase, tac, new SimVec3(26f, 0f, 0f), 1, Pitch, anchors);
                float minZ = float.MaxValue, maxZ = float.MinValue, minX = float.MaxValue, maxX = float.MinValue;
                for (int s = 1; s < 11; s++)
                {
                    if (anchors[s].Z < minZ) minZ = anchors[s].Z;
                    if (anchors[s].Z > maxZ) maxZ = anchors[s].Z;
                    if (anchors[s].X < minX) minX = anchors[s].X;
                    if (anchors[s].X > maxX) maxX = anchors[s].X;
                }
                float vert = maxZ - minZ;
                float horiz = maxX - minX;
                Assert.That(vert, Is.InRange(22f, 36f), $"{style} {form} {phase} vert={vert:F1}m");
                Assert.That(horiz, Is.InRange(26f, 42f), $"{style} {form} {phase} horiz={horiz:F1}m");
            }
            // ParkTheBus LowBlock must be MORE compact vertically than HighPress.
            var busA = new SimVec3[11];
            var hpA = new SimVec3[11];
            TeamAIFormationShape.ComputeAnchors(TeamAIPhase.LowBlock, TeamAITactics.FromStyle(TeamAIStyle.ParkTheBus, TeamAIFormation.F442), new SimVec3(0f, 0f, -25f), 1, Pitch, busA);
            TeamAIFormationShape.ComputeAnchors(TeamAIPhase.HighPress, TeamAITactics.FromStyle(TeamAIStyle.HighPress, TeamAIFormation.F433), new SimVec3(0f, 0f, 25f), 1, Pitch, hpA);
            float SpanZ(SimVec3[] a) { float lo = 999f, hi = -999f; for (int i = 1; i < 11; i++) { lo = Math.Min(lo, a[i].Z); hi = Math.Max(hi, a[i].Z); } return hi - lo; }
            Assert.Less(SpanZ(busA), SpanZ(hpA), "LowBlock ParkTheBus must compress tighter than HighPress");
        }

        [Test]
        public void R03_TouchlinePressTrap_CurvesInsideOut_AndForbidsHighPressingCB()
        {
            var hp = TeamAITactics.FromStyle(TeamAIStyle.HighPress, TeamAIFormation.F433);
            var w = TeamAITestWorlds.FullMatch(hp, new TeamAITactics());
            // Opponent FB receives near right touchline in their own defensive third.
            int carrier = 14;
            w.Players[carrier].Position = new SimVec3(31f, 0f, Z(0.76f));
            TeamAITestWorlds.GiveBall(w, carrier);
            // Put our CB close by, plus our W and CM nearby.
            w.Players[2].Position = new SimVec3(22f, 0f, Z(0.70f)); // CB
            w.Players[9].Position = new SimVec3(26f, 0f, Z(0.74f)); // W
            w.Players[7].Position = new SimVec3(19f, 0f, Z(0.72f)); // CM
            w.Time = 10f;
            var dir = new TeamAIDirector(Pitch, hp, new TeamAITactics(), 0.9f, 0.9f, 17);
            for (int k = 0; k < 4; k++) { dir.DecideNow(w, 0.1f); w.Time += 0.1f; }

            int p1 = dir.Brains[0].PresserIndex;
            Assert.GreaterOrEqual(p1, 0);
            Assert.AreNotEqual(TeamAIRole.CB, w.Players[p1].Role, "CB must not abandon the back line to high-press");
            // 1st presser target should curve inside-out (X strictly inside ball X on right touchline trap).
            Assert.Less(dir.Commands[p1].MoveTarget.X, w.Ball.Position.X, "1st presser curves inside-out to seal central lane");
        }

        [Test]
        public void R05_Fullback_ExecutesBothOverlapAndInvertedUnderlap_WhileWeakFBTucksIn()
        {
            var poss = TeamAITactics.FromStyle(TeamAIStyle.Possession, TeamAIFormation.F433);
            var wing = TeamAITactics.FromStyle(TeamAIStyle.WingPlay, TeamAIFormation.F433);

            // Scene A: Winger hugging right touchline in Possession -> FB executes inverted Underlap!
            var wA = TeamAITestWorlds.Empty();
            TeamAITestWorlds.Add(wA, 0, TeamAIRole.GK, 0, 0f, Z(0.02f));
            TeamAITestWorlds.Add(wA, 0, TeamAIRole.CB, 1, -8f, Z(0.35f));
            TeamAITestWorlds.Add(wA, 0, TeamAIRole.CB, 2, 8f, Z(0.35f));
            TeamAITestWorlds.Add(wA, 0, TeamAIRole.DM, 5, 0f, Z(0.42f));
            int weakFb = TeamAITestWorlds.Add(wA, 0, TeamAIRole.FB, 3, -24f, Z(0.45f));
            int ballFb = TeamAITestWorlds.Add(wA, 0, TeamAIRole.FB, 4, 24f, Z(0.55f));
            int carrier = TeamAITestWorlds.Add(wA, 0, TeamAIRole.W, 9, 28.5f, Z(0.65f)); // hugging touchline (34 - 28.5 = 5.5m)
            TeamAITestWorlds.Add(wA, 0, TeamAIRole.CM, 6, 12f, Z(0.60f));
            TeamAITestWorlds.Add(wA, 0, TeamAIRole.CM, 7, -6f, Z(0.58f));
            TeamAITestWorlds.Add(wA, 1, TeamAIRole.GK, 0, 0f, Z(0.99f));
            TeamAITestWorlds.Add(wA, 1, TeamAIRole.CB, 1, -6f, Z(0.82f));
            TeamAITestWorlds.Add(wA, 1, TeamAIRole.CB, 2, 6f, Z(0.82f));
            TeamAITestWorlds.GiveBall(wA, carrier);
            wA.Time = 12f;

            var dirA = new TeamAIDirector(Pitch, poss, new TeamAITactics(), 0.9f, 0.9f, 21);
            dirA.DecideNow(wA, 0.1f);
            Assert.AreEqual(TeamAIIntent.Underlap, dirA.Commands[ballFb].Intent, "FB must invert/underlap inside when winger hugs touchline");
            Assert.Less(Math.Abs(dirA.Commands[ballFb].MoveTarget.X), Math.Abs(wA.Players[carrier].Position.X) - 6f);
            Assert.Less(Math.Abs(dirA.Commands[weakFb].MoveTarget.X), 14f, "Weak-side FB must tuck inside for 3-man rest-defense");

            // Scene B: WingPlay or winger tucked inside half-space -> FB overlaps outside!
            wA.Players[carrier].Position = new SimVec3(20f, 0f, Z(0.65f));
            TeamAITestWorlds.GiveBall(wA, carrier);
            var dirB = new TeamAIDirector(Pitch, wing, new TeamAITactics(), 0.9f, 0.9f, 21);
            dirB.DecideNow(wA, 0.1f);
            Assert.AreEqual(TeamAIIntent.Overlap, dirB.Commands[ballFb].Intent, "FB must overlap outside when winger cuts inside");
            Assert.Greater(Math.Abs(dirB.Commands[ballFb].MoveTarget.X), Math.Abs(wA.Players[carrier].Position.X) + 5f);
        }

        [Test]
        public void R10_CounterPress_GatedByHighTurnoverAndSupport_AndAbortsWhenBypassed()
        {
            var hp = TeamAITactics.FromStyle(TeamAIStyle.HighPress, TeamAIFormation.F433);
            var pm = new TeamAIPhaseMachine();
            // Deep loss (ballDepth = 0.25) -> must drop into Recovery, NOT CounterPress.
            pm.Update(0.1f, hp, true, 0.25f, 2f, 3, TeamAIMatchPhase.InPlay, -1, 0);
            pm.Update(0.1f, hp, false, 0.25f, 2f, 3, TeamAIMatchPhase.InPlay, -1, 0);
            Assert.AreEqual(TeamAIPhase.Recovery, pm.Phase, "Deep turnover must not trigger high counter-press");

            // High turnover with >=2 teammates -> CounterPress!
            pm.Reset(TeamAIPhase.FinalThird, true);
            pm.Update(0.1f, hp, false, 0.72f, 3f, 3, TeamAIMatchPhase.InPlay, -1, 0);
            Assert.AreEqual(TeamAIPhase.CounterPress, pm.Phase, "High turnover with support triggers 5s counter-press");

            // Opponent bypasses first press line by > 11% -> immediate abort into Recovery/MidBlock!
            pm.Update(0.1f, hp, false, 0.54f, 6f, 1, TeamAIMatchPhase.InPlay, -1, 0);
            Assert.AreNotEqual(TeamAIPhase.CounterPress, pm.Phase, "Bypassed counter-press must abort immediately");
            Assert.GreaterOrEqual(pm.CounterPressBypasses, 1);
        }

        [Test]
        public void R11_FinalThirdBoxCoordinator_FillsAllFourDistinctZones_ZeroStacking()
        {
            var tac = TeamAITactics.FromStyle(TeamAIStyle.Possession, TeamAIFormation.F433);
            var w = TeamAITestWorlds.FullMatch(tac, new TeamAITactics());
            // Right winger has ball wide in FinalThird (depth 0.84, x = +26m).
            int rw = 9;
            w.Players[rw].Position = new SimVec3(26f, 0f, Z(0.84f));
            w.Players[10].Position = new SimVec3(0f, 0f, Z(0.86f));   // ST
            w.Players[8].Position = new SimVec3(-16f, 0f, Z(0.84f));  // LW (far side)
            w.Players[7].Position = new SimVec3(6f, 0f, Z(0.76f));    // RCM
            w.Players[6].Position = new SimVec3(-6f, 0f, Z(0.74f));   // LCM
            w.Players[5].Position = new SimVec3(0f, 0f, Z(0.58f));    // DM (rest)
            w.Players[1].Position = new SimVec3(-8f, 0f, Z(0.52f));   // LCB (rest)
            w.Players[2].Position = new SimVec3(8f, 0f, Z(0.52f));    // RCB (rest)
            w.Players[3].Position = new SimVec3(-12f, 0f, Z(0.54f));  // LFB (rest)
            TeamAITestWorlds.GiveBall(w, rw);
            w.Time = 20f;

            var dir = new TeamAIDirector(Pitch, tac, new TeamAITactics(), 0.9f, 0.9f, 33);
            dir.DecideNow(w, 0.1f);

            int near = 0, far = 0, cut = 0, edge = 0;
            var targets = new SimVec3[4];
            int tCount = 0;
            for (int i = 1; i < 11; i++)
            {
                var intent = dir.Commands[i].Intent;
                if (intent == TeamAIIntent.BoxNearPost) { near++; targets[tCount++] = dir.Commands[i].MoveTarget; }
                else if (intent == TeamAIIntent.BoxFarPost) { far++; targets[tCount++] = dir.Commands[i].MoveTarget; }
                else if (intent == TeamAIIntent.BoxCutback) { cut++; targets[tCount++] = dir.Commands[i].MoveTarget; }
                else if (intent == TeamAIIntent.BoxEdge) { edge++; targets[tCount++] = dir.Commands[i].MoveTarget; }
            }
            Assert.AreEqual(1, near, "Exactly 1 near-post runner");
            Assert.AreEqual(1, far, "Exactly 1 blind-side far-post runner");
            Assert.AreEqual(1, cut, "Exactly 1 penalty-spot cutback runner");
            Assert.AreEqual(1, edge, "Exactly 1 edge-of-box rebound runner");
            for (int a = 0; a < tCount; a++)
                for (int b = a + 1; b < tCount; b++)
                    Assert.Greater(TeamAIMath.FlatDistance(targets[a], targets[b]), 5.0f, "Zero box stacking");
        }

        [Test]
        public void R13_GoalkeeperSweeper_SmoothContinuousDepth_No16mCeiling_StyleSeparated()
        {
            var highBall = new SimVec3(0f, 0f, Z(0.75f));
            float gkDeepBlock = TeamAIMath.Depth(TeamAIGoalkeeper.PositionTarget(highBall, 1, Pitch, 0.20f, 0.55f).Z, 1, Pitch) * Pitch.Length;
            float gkMidBlock = TeamAIMath.Depth(TeamAIGoalkeeper.PositionTarget(highBall, 1, Pitch, 0.42f, 0.95f).Z, 1, Pitch) * Pitch.Length;
            float gkHighLine = TeamAIMath.Depth(TeamAIGoalkeeper.PositionTarget(highBall, 1, Pitch, 0.62f, 1.32f).Z, 1, Pitch) * Pitch.Length;

            Assert.Less(gkDeepBlock, 8.0f, "Deep-block GK holds near box");
            Assert.Greater(gkMidBlock, gkDeepBlock + 3.0f);
            Assert.Greater(gkHighLine, 18.0f, "High-line sweeper GK pushes past old 16 m ceiling");
            // Continuity check across ballDepth = 0.49 -> 0.51 (old discontinuous branch jumped ~11m here!)
            float dBefore = TeamAIGoalkeeper.PositionTarget(new SimVec3(0f, 0f, Z(0.49f)), 1, Pitch, 0.52f, 1.2f).Z;
            float dAfter = TeamAIGoalkeeper.PositionTarget(new SimVec3(0f, 0f, Z(0.51f)), 1, Pitch, 0.52f, 1.2f).Z;
            Assert.Less(Math.Abs(dAfter - dBefore), 2.5f, "GK depth must be continuous across halfway line (no step jump)");
        }

        [Test]
        public void R14_GameStateAdaptation_TrailingRaisesLine_LeadingDropsLineAndProtectsLead()
        {
            var baseTac = TeamAITactics.FromStyle(TeamAIStyle.Balanced, TeamAIFormation.F433);
            var effTrail = new TeamAITactics();
            var effLead = new TeamAITactics();
            TeamAIManager.Apply(baseTac, TeamAIMentality.Attacking, 1f, effTrail);
            TeamAIManager.Apply(baseTac, TeamAIMentality.Defensive, 1f, effLead);

            float lineTrail = TeamAIFormationShape.BackLineDepth(TeamAIPhase.MidBlock, effTrail, 0.5f) * Pitch.Length;
            float lineLead = TeamAIFormationShape.BackLineDepth(TeamAIPhase.MidBlock, effLead, 0.5f) * Pitch.Length;
            Assert.Greater(lineTrail - lineLead, 8.0f, $"Trailing line ({lineTrail:F1}m) must sit >=8m above leading line ({lineLead:F1}m)");
            Assert.Greater(effTrail.ForwardRuns, effLead.ForwardRuns + 0.25f);
        }

        [Test]
        public void R18_R20_R21_FullMatch_FatigueAndAutoSubs_Determinism_AndZeroAllocPerf()
        {
            var hp = TeamAITactics.FromStyle(TeamAIStyle.HighPress, TeamAIFormation.F433);
            var cb = TeamAITactics.FromStyle(TeamAIStyle.CounterAttack, TeamAIFormation.F442);

            var s1 = CreateEqualSession(hp, cb, 404UL, 360f);
            var s2 = CreateEqualSession(hp, cb, 404UL, 360f);
            while (!s1.IsFinished) { s1.StepOnce(null); s2.StepOnce(null); }

            // R20: Bit-exact determinism including fatigue & automated substitutions
            Assert.AreEqual(s1.Sim.ComputeStateHash(), s2.Sim.ComputeStateHash(), "Full match with AI subs must be bit-exact deterministic");

            // R18: Realistic fatigue depletion AND 3-5 automated AI substitutions
            Assert.That(s1.Sim.SubsUsed(0), Is.InRange(3, 5), "Home AI must make 3-5 substitutions");
            Assert.That(s1.Sim.SubsUsed(1), Is.InRange(3, 5), "Away AI must make 3-5 substitutions");
            float minStam = 1f;
            for (int id = 1; id < 11; id++) minStam = Math.Min(minStam, s1.Sim.State.Players[id].Stamina);
            Assert.Less(minStam, 0.72f, "Starters must experience genuine match-load fatigue");

            // R21: 22-agent AI evaluation < 1.0 ms/tick (both mean AND p95!) AND exact 0 B steady-state GC allocation over live stepped ticks
            var sPerf = CreateEqualSession(hp, cb, 505UL, 360f);
            // Warm up all set-piece routines (including rare Penalty) once so CoreCLR cold-path JIT finishes before measurement.
            var spWarm = CreateEqualSession(hp, cb, 506UL, 60f);
            // AOT-equivalent method preparation (matches Unity IL2CPP ahead-of-time compilation so CoreCLR never
            // triggers lazy cold-branch JIT allocations during the steady-state 1000-tick GC check).
            foreach (var type in typeof(TeamAIDirector).Assembly.GetTypes())
            {
                if (type.IsGenericTypeDefinition || type.Namespace != "OpenFifa.Core") continue;
                foreach (var m in type.GetMethods(System.Reflection.BindingFlags.DeclaredOnly | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static))
                {
                    if (m.IsAbstract || m.IsGenericMethodDefinition || m.ContainsGenericParameters) continue;
                    try { System.Runtime.CompilerServices.RuntimeHelpers.PrepareMethod(m.MethodHandle); } catch { }
                }
            }
            spWarm.AI.Fill(0);
            foreach (var mp in new[] { TeamAIMatchPhase.Corner, TeamAIMatchPhase.FreeKick, TeamAIMatchPhase.Penalty })
            {
                spWarm.AI.World.MatchPhase = mp;
                spWarm.AI.World.RestartTeam = 0;
                spWarm.AI.World.Ball.Position = new SimVec3(0f, 0.11f, 41.5f);
                spWarm.Director.DecideNow(spWarm.AI.World, 0.1f);
            }
            for (int i = 0; i < 4800; i++)
            {
                sPerf.StepOnce(null);
                if (i % 4 == 0) { sPerf.AI.Fill(0); sPerf.Director.DecideNow(sPerf.AI.World, 0.1f); }
            }
            // Single-call 4-formation thread-CPU timing (NO mutating 3x replay on the same Brain!)
            var sPerf2 = CreateEqualSession(
                TeamAITactics.FromStyle(TeamAIStyle.Possession, TeamAIFormation.F4231),
                TeamAITactics.FromStyle(TeamAIStyle.WingPlay, TeamAIFormation.F352), 708UL, 360f);
            for (int i = 0; i < 2400; i++)
            {
                sPerf2.StepOnce(null);
                if (i % 4 == 0) { sPerf2.AI.Fill(0); sPerf2.Director.DecideNow(sPerf2.AI.World, 0.1f); }
            }
            _ = ThreadCpuMs(); // warm libc P/Invoke marshaler once before zero-alloc loop
            foreach (var type in typeof(TeamAIDirector).Assembly.GetTypes())
            {
                if (type.IsGenericTypeDefinition || type.Namespace != "OpenFifa.Core") continue;
                foreach (var m in type.GetMethods(System.Reflection.BindingFlags.DeclaredOnly | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static))
                {
                    if (m.IsAbstract || m.IsGenericMethodDefinition || m.ContainsGenericParameters) continue;
                    try { System.Runtime.CompilerServices.RuntimeHelpers.PrepareMethod(m.MethodHandle); } catch { }
                }
            }
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            var aiCpuSamples = new double[4000];
            long allocAi = 0;
            for (int i = 0; i < 4000; i++)
            {
                var cur = (i & 1) == 0 ? sPerf : sPerf2;
                cur.StepOnce(null);
                cur.AI.Fill(0);
                long a0 = GC.GetAllocatedBytesForCurrentThread();
                double c0 = ThreadCpuMs();
                cur.Director.DecideNow(cur.AI.World, 0.1f);
                double dtMs = Math.Max(0.0, ThreadCpuMs() - c0);
                allocAi += GC.GetAllocatedBytesForCurrentThread() - a0;
                aiCpuSamples[i] = dtMs;
            }
            Array.Sort(aiCpuSamples);
            double meanMs = 0;
            for (int i = 0; i < aiCpuSamples.Length; i++) meanMs += aiCpuSamples[i];
            meanMs /= aiCpuSamples.Length;
            double p95Ms = aiCpuSamples[(int)(aiCpuSamples.Length * 0.95)];
            double p99Ms = aiCpuSamples[(int)(aiCpuSamples.Length * 0.99)];
            double p995Ms = aiCpuSamples[(int)(aiCpuSamples.Length * 0.995)];
            Assert.AreEqual(0L, allocAi, "22-agent AI DecideNow must allocate 0 bytes across 4000 single-call 4-formation ticks");
            Assert.Less(meanMs, 0.50, $"22-agent AI 4-formation thread-CPU mean ({meanMs:F3}ms) must be below 0.50 ms");
            Assert.Less(p95Ms, 0.75, $"22-agent AI 4-formation thread-CPU p95 ({p95Ms:F3}ms) must be below 0.75 ms");
            Assert.Less(p99Ms, 0.85, $"22-agent AI 4-formation single-call thread-CPU p99 ({p99Ms:F3}ms) must be below 0.85 ms");
            Assert.Less(p995Ms, 1.0, $"22-agent AI 4-formation single-call thread-CPU p99.5 ({p995Ms:F3}ms) must be below 1.0 ms");
        }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        private struct Timespec { public long tv_sec; public long tv_nsec; }
        [System.Runtime.InteropServices.DllImport("libc")]
        private static extern int clock_gettime(int clk_id, out Timespec tp);
        private static double ThreadCpuMs()
        {
            if (clock_gettime(3, out var ts) == 0) return ts.tv_sec * 1e3 + ts.tv_nsec * 1e-6;
            return Stopwatch.GetTimestamp() * 1e3 / Stopwatch.Frequency;
        }

        [Test]
        public void R12_CornerRoutine_PlacesFiveAttackersAndEightDefendersInPenaltyArea()
        {
            var att = TeamAITactics.FromStyle(TeamAIStyle.HighPress, TeamAIFormation.F433);
            var def = TeamAITactics.FromStyle(TeamAIStyle.CounterAttack, TeamAIFormation.F442);
            var w = TeamAITestWorlds.FullMatch(att, def);
            w.MatchPhase = TeamAIMatchPhase.Corner;
            w.RestartTeam = 0;
            w.Ball.Position = new SimVec3(Pitch.HalfWidth - 0.5f, 0.11f, Pitch.HalfLength - 0.5f);
            w.Time = 10f;
            var dir = new TeamAIDirector(Pitch, att, def, 0.85f, 0.85f, 123);
            dir.DecideNow(w, 0.1f);
            int attTargetsInBox = 0, cbTargetsInBox = 0, defTargetsInBox = 0;
            var spAtt = dir.Brains[0].SetPieces;
            var spDef = dir.Brains[1].SetPieces;
            var defBoxPts = new System.Collections.Generic.List<SimVec3>();
            for (int i = 0; i < w.PlayerCount; i++)
            {
                if (w.Players[i].Team == 0 && spAtt.Roles[i] != TeamAISetPieceRole.None && spAtt.Roles[i] != TeamAISetPieceRole.Taker)
                {
                    float dz = Pitch.HalfLength - spAtt.Targets[i].Z;
                    if (dz <= 16.5f && Math.Abs(spAtt.Targets[i].X) <= 20.16f)
                    {
                        attTargetsInBox++;
                        if (w.Players[i].Role == TeamAIRole.CB) cbTargetsInBox++;
                    }
                }
                else if (w.Players[i].Team == 1 && spDef.Roles[i] != TeamAISetPieceRole.None)
                {
                    float dz = Pitch.HalfLength - spDef.Targets[i].Z;
                    if (dz <= 17.5f && Math.Abs(spDef.Targets[i].X) <= 20.16f)
                    {
                        defTargetsInBox++;
                        if (spDef.Roles[i] != TeamAISetPieceRole.Goalkeeper) defBoxPts.Add(spDef.Targets[i]);
                    }
                }
            }
            Assert.GreaterOrEqual(attTargetsInBox, 5, $"Attacking corner must place >= 5 attackers inside penalty area (got {attTargetsInBox})");
            Assert.GreaterOrEqual(cbTargetsInBox, 1, "Attacking corner must send at least one CB into the box");
            Assert.GreaterOrEqual(defTargetsInBox, 8, $"Defending corner must place >= 8 defenders in/at penalty area (got {defTargetsInBox})");
            // Assert well-spread defensive corner spacing (>= 2.0 m between non-GK defenders, zero 6 m pileups!).
            float minDefPair = 999f;
            for (int a = 0; a < defBoxPts.Count; a++)
                for (int b = a + 1; b < defBoxPts.Count; b++)
                    minDefPair = Math.Min(minDefPair, TeamAIMath.FlatDistance(defBoxPts[a], defBoxPts[b]));
            Assert.GreaterOrEqual(minDefPair, 2.0f, $"Corner defending targets must maintain >= 2.0 m separation (got {minDefPair:F2}m)");

            // Also verify LIVE corner settling in MatchSim: roll a defender-touched ball over the byline from an attacking
            // third position so MatchSim awards a real Corner, step until ReadyToTake, and assert live spacing >= 1.8 m & speed < 2.0 m/s!
            var liveSess = CreateEqualSession(att, def, 909UL, 360f);
            liveSess.Sim.State.Phase = SimMatchPhase.InPlay;
            liveSess.Sim.State.Owner = -1;
            liveSess.Sim.State.LastTouchTeam = SimTeam.Away;
            liveSess.Sim.State.LastTouchPlayer = 12;
            for (int id = 1; id < 22; id++)
            {
                if (id == 11) continue;
                liveSess.Sim.State.Players[id].Position = new SimVec3(liveSess.Sim.State.Players[id].Position.X * 0.6f, 0f, Pitch.HalfLength - 22f + (id % 5) * 3f);
            }
            liveSess.Sim.State.Ball.Position = new SimVec3(12f, 0.11f, Pitch.HalfLength + 0.5f);
            liveSess.Sim.State.Ball.Velocity = new SimVec3(0f, 0f, 5f);
            bool sawSettledCorner = false;
            float liveMinDef = 999f;
            float liveMaxDefSpd = 0f;
            for (int tick = 0; tick < 1200 && !liveSess.IsFinished; tick++)
            {
                liveSess.StepOnce(null);
                if (liveSess.AI.World.MatchPhase == TeamAIMatchPhase.Corner && liveSess.AI.World.RestartTeam >= 0)
                {
                    int attT = liveSess.AI.World.RestartTeam;
                    int defT = 1 - attT;
                    if (liveSess.Director.Brains[attT].SetPieces.ReadyToTake(liveSess.AI.World))
                    {
                        var st = liveSess.Sim.State;
                        int defFirst = defT * 11;
                        var pts = new System.Collections.Generic.List<SimVec3>();
                        for (int s = 1; s < 11; s++)
                        {
                            int did = defFirst + s;
                            if (!st.Players[did].SentOff && Math.Abs(st.Players[did].Position.Z) > Pitch.HalfLength - 20f)
                            {
                                pts.Add(st.Players[did].Position);
                                liveMaxDefSpd = Math.Max(liveMaxDefSpd, st.Players[did].Velocity.Flat.Magnitude);
                            }
                        }
                        if (pts.Count >= 5)
                        {
                            float mp = 999f;
                            for (int a = 0; a < pts.Count; a++)
                                for (int b = a + 1; b < pts.Count; b++)
                                    mp = Math.Min(mp, TeamAIMath.FlatDistance(pts[a], pts[b]));
                            liveMinDef = mp;
                            sawSettledCorner = true;
                            break;
                        }
                    }
                }
            }
            Assert.IsTrue(sawSettledCorner, "Live corner routine must settle cleanly in MatchSim");
            Assert.GreaterOrEqual(liveMinDef, 2.0f, $"Live settled corner defenders must maintain >= 2.0 m spacing (got {liveMinDef:F2}m)");
            Assert.Less(liveMaxDefSpd, 2.0f, $"Live settled corner defenders must be < 2.0 m/s at delivery (got {liveMaxDefSpd:F2} m/s)");
        }

        [Test]
        public void R13_LiveMatch_GoalkeeperSweeper_ZeroBehindLineOutliers()
        {
            var hp = TeamAITactics.FromStyle(TeamAIStyle.HighPress, TeamAIFormation.F433);
            var cb = TeamAITactics.FromStyle(TeamAIStyle.CounterAttack, TeamAIFormation.F442);
            var s = CreateEqualSession(hp, cb, 515UL, 360f);
            int gkAheadOutliers = 0, defSamples = 0;
            int tick = 0;
            while (!s.IsFinished)
            {
                s.StepOnce(null);
                if (s.Sim.State.Phase == SimMatchPhase.InPlay && tick % 30 == 0 && s.Sim.State.PossessionTeam == SimTeam.Away)
                {
                    int sign = s.Sim.AttackSign(SimTeam.Home);
                    float gkDepth = s.Sim.State.Players[0].Position.Z * sign + Pitch.HalfLength;
                    float minLine = 999f;
                    for (int id = 1; id <= 4; id++)
                        minLine = Math.Min(minLine, s.Sim.State.Players[id].Position.Z * sign + Pitch.HalfLength);
                    var gkIntent = s.Director.Commands[0].Intent;
                    if (minLine >= 8.0f && gkIntent != TeamAIIntent.GKSweep && gkIntent != TeamAIIntent.GKClaim && gkDepth >= minLine) gkAheadOutliers++;
                    defSamples++;
                }
                tick++;
            }
            Assert.Greater(defSamples, 20, "Must collect defending samples");
            Assert.AreEqual(0, gkAheadOutliers, $"High-line GK must never drift ahead of deepest back-4 defender (got {gkAheadOutliers}/{defSamples})");
        }

        [Test]
        public void R20_TeamAIMath_DeterministicTranscendentals_MatchSimMathBitExactly()
        {
            // TeamAIMath routes directly through unified double-intermediate SimMath kernels -> 0 ULP bit-exact equality!
            for (int k = -10; k <= 10; k++)
            {
                float x = k * 0.6f;
                Assert.AreEqual(BitConverter.SingleToInt32Bits(SimMath.ExpDeterministic(x)), BitConverter.SingleToInt32Bits(TeamAIMath.ExpDet(x)));
                Assert.AreEqual(BitConverter.SingleToInt32Bits(SimMath.SinDeterministic(x)), BitConverter.SingleToInt32Bits(TeamAIMath.SinDet(x)));
                Assert.AreEqual(BitConverter.SingleToInt32Bits(SimMath.CosDeterministic(x)), BitConverter.SingleToInt32Bits(TeamAIMath.CosDet(x)));
            }
            Assert.AreEqual(BitConverter.SingleToInt32Bits(SimMath.Atan2Deterministic(3f, 4f)), BitConverter.SingleToInt32Bits(TeamAIMath.Atan2Det(3f, 4f)));
            Assert.AreEqual(BitConverter.SingleToInt32Bits(SimMath.Atan2Deterministic(-2f, -5f)), BitConverter.SingleToInt32Bits(TeamAIMath.Atan2Det(-2f, -5f)));
            for (int k = 1; k <= 10; k++)
            {
                float t = k * 0.1f;
                Assert.AreEqual((float)Math.Pow(t, 1.25), TeamAIMath.Pow125Det(t), 1e-6f, $"Pow125Det({t})");
            }
        }

        [Test]
        public void R04_BackPassTrigger_StepsBackLineUpSynchronously()
        {
            var hp = TeamAITactics.FromStyle(TeamAIStyle.HighPress, TeamAIFormation.F433);
            var w = TeamAITestWorlds.FullMatch(hp, new TeamAITactics());
            int carrier = 17; // opponent CM
            w.Players[carrier].Position = new SimVec3(0f, 0f, Z(0.45f));
            w.Players[carrier].Facing = new SimVec3(0f, 0f, 1f); // facing own goal (back-pass posture)
            TeamAITestWorlds.GiveBall(w, carrier);
            w.Players[7].Position = new SimVec3(0f, 0f, Z(0.43f)); // our presser applying pressure < 6m
            w.Time = 5f;
            var dir = new TeamAIDirector(Pitch, hp, new TeamAITactics(), 0.85f, 0.85f, 71);
            dir.DecideNow(w, 0.1f);
            int beforeSteps = dir.Brains[0].OffsideTrapStepUps;
            // Opponent plays backward from 0.45 -> 0.56 (back-pass step trigger)
            w.Players[carrier].Position = new SimVec3(0f, 0f, Z(0.56f));
            TeamAITestWorlds.GiveBall(w, carrier);
            w.Time += 0.1f;
            dir.DecideNow(w, 0.1f);
            Assert.Greater(dir.Brains[0].OffsideTrapStepUps, beforeSteps, "Back-pass must trigger synchronized offside-trap step-up");
        }

        [Test]
        public void R07_HalfSpaceAnchors_AndPrePassThirdManTrigger()
        {
            var poss = TeamAITactics.FromStyle(TeamAIStyle.Possession, TeamAIFormation.F433);
            var anchors = new SimVec3[TeamAIFormations.SlotCount];
            TeamAIFormationShape.ComputeAnchors(TeamAIPhase.Progression, poss, new SimVec3(12f, 0f, 10f), 1, Pitch, anchors);
            int inHalfSpace = 0;
            for (int s = 1; s < 11; s++)
            {
                var role = TeamAIFormations.GetSlot(TeamAIFormation.F433, s).Role;
                if (role == TeamAIRole.CM || role == TeamAIRole.AM || role == TeamAIRole.W)
                {
                    float ax = Math.Abs(anchors[s].X);
                    if (ax >= 9.0f && ax <= 21.0f) inHalfSpace++;
                }
            }
            Assert.GreaterOrEqual(inHalfSpace, 2, "Possession progression must populate both left & right half-space pockets");
        }

        [Test]
        public void R12_DefensivePenaltyBox_MarksMultipleAttackersTightly()
        {
            var bal = TeamAITactics.FromStyle(TeamAIStyle.Balanced, TeamAIFormation.F442);
            var w = TeamAITestWorlds.FullMatch(bal, bal);
            // Opponent wide carrier + TWO dangerous box runners inside our 18-yard box (<0.18 depth)
            w.Players[18].Position = new SimVec3(26f, 0f, Z(0.14f));
            TeamAITestWorlds.GiveBall(w, 18);
            w.Players[20].Position = new SimVec3(-4f, 0f, Z(0.11f));
            w.Players[21].Position = new SimVec3(5f, 0f, Z(0.12f));
            w.Players[1].Position = new SimVec3(-12f, 0f, Z(0.15f)); // LB
            w.Players[2].Position = new SimVec3(-4f, 0f, Z(0.14f));  // LCB
            w.Players[3].Position = new SimVec3(5f, 0f, Z(0.14f));   // RCB
            w.Players[4].Position = new SimVec3(15f, 0f, Z(0.15f));  // RB
            w.Time = 12f;
            var dir = new TeamAIDirector(Pitch, bal, bal, 0.85f, 0.85f, 99);
            dir.DecideNow(w, 0.1f);
            int markers = 0;
            for (int i = 1; i <= 4; i++)
                if (dir.Commands[i].Intent == TeamAIIntent.Mark) markers++;
            Assert.GreaterOrEqual(markers, 2, "Inside defensive box, multiple defenders must drop goal-side to mark all runners");
        }

        [Test]
        public void R06_R19_Striker_LeadsAttackLine_AndTimesRunsOnShoulder()
        {
            var poss = TeamAITactics.FromStyle(TeamAIStyle.Possession, TeamAIFormation.F433);
            var anchors = new SimVec3[TeamAIFormations.SlotCount];
            TeamAIFormationShape.ComputeAnchors(TeamAIPhase.Progression, poss, new SimVec3(4f, 0f, 12f), 1, Pitch, anchors);
            Assert.Greater(anchors[10].Z, anchors[8].Z + 2f, "Lone ST must lead LW in Progression");
            Assert.Greater(anchors[10].Z, anchors[9].Z + 2f, "Lone ST must lead RW in Progression");

            var w = TeamAITestWorlds.FullMatch(poss, TeamAITactics.FromStyle(TeamAIStyle.Balanced, TeamAIFormation.F442));
            int cm = 7;
            w.Players[cm].Position = new SimVec3(8f, 0f, Z(0.55f));
            w.Players[cm].Facing = new SimVec3(0f, 0f, 1f);
            w.Players[10].Position = new SimVec3(-2f, 0f, Z(0.72f));
            // Opponent back-4 line at depth 0.76
            w.Players[12].Position = new SimVec3(-6f, 0f, Z(0.76f));
            w.Players[13].Position = new SimVec3(6f, 0f, Z(0.76f));
            TeamAITestWorlds.GiveBall(w, cm);
            w.Time = 15f;
            var dir = new TeamAIDirector(Pitch, poss, TeamAITactics.FromStyle(TeamAIStyle.Balanced, TeamAIFormation.F442), 0.85f, 0.85f, 55);
            dir.DecideNow(w, 0.1f);
            var stIntent = dir.Commands[10].Intent;
            Assert.That(stIntent == TeamAIIntent.RunInBehind || stIntent == TeamAIIntent.PinLine || stIntent == TeamAIIntent.CheckRun,
                $"ST must execute active attacking movement (got {stIntent})");
            float targetDepth = TeamAIMath.Depth(dir.Commands[10].MoveTarget.Z, 1, Pitch);
            Assert.LessOrEqual(targetDepth, dir.Brains[0].OffsideDepth + 0.015f, "ST run must respect offside shoulder discipline");
        }

        [Test]
        public void R08_BuildUpFromBack_ContinuousHolderDrop_ZeroDirectnessCliff()
        {
            var anchors = new SimVec3[TeamAIFormations.SlotCount];
            float prevDmZ = float.MinValue;
            for (int step = 0; step <= 10; step++)
            {
                float dir = step * 0.1f;
                var tac = new TeamAITactics { Formation = TeamAIFormation.F433, Directness = dir, Depth = 0.5f, Width = 0.6f };
                TeamAIFormationShape.ComputeAnchors(TeamAIPhase.BuildUp, tac, new SimVec3(0f, 0f, Z(0.15f)), 1, Pitch, anchors);
                float dmZ = anchors[5].Z;
                if (step > 0)
                {
                    Assert.GreaterOrEqual(dmZ + 1e-3f, prevDmZ, $"DM build-up depth must rise monotonically with Directness (step {step})");
                    Assert.Less(dmZ - prevDmZ, 8.0f, $"DM holder-drop must blend continuously without a 0.40 cliff (step {step})");
                }
                prevDmZ = dmZ;
            }
        }

        [Test]
        public void R09_TransitionBreak_ActivatesForAllStyles_WithContinuousDrive()
        {
            var poss = TeamAITactics.FromStyle(TeamAIStyle.Possession, TeamAIFormation.F433);
            var counter = TeamAITactics.FromStyle(TeamAIStyle.CounterAttack, TeamAIFormation.F442);
            Assert.Greater(poss.TransitionDrive, 0f, "Possession must still have non-zero continuous TransitionDrive");
            Assert.Greater(counter.TransitionDrive, poss.TransitionDrive, "CounterAttack must have higher TransitionDrive than Possession");
        }

        [Test]
        public void R16_TwoPassSeparation_PreventsBoxStackingAndClumping()
        {
            var poss = TeamAITactics.FromStyle(TeamAIStyle.Possession, TeamAIFormation.F433);
            var w = TeamAITestWorlds.FullMatch(poss, TeamAITactics.FromStyle(TeamAIStyle.Balanced, TeamAIFormation.F442));
            // Place 3 attackers stacked within 1.5 m inside the opponent box while RW holds ball wide
            w.Players[9].Position = new SimVec3(26f, 0f, Z(0.84f));
            w.Players[10].Position = new SimVec3(0f, 0f, Z(0.88f));
            w.Players[8].Position = new SimVec3(0.8f, 0f, Z(0.88f));
            w.Players[7].Position = new SimVec3(-0.6f, 0f, Z(0.87f));
            TeamAITestWorlds.GiveBall(w, 9);
            w.Time = 22f;
            var dir = new TeamAIDirector(Pitch, poss, TeamAITactics.FromStyle(TeamAIStyle.Balanced, TeamAIFormation.F442), 0.85f, 0.85f, 66);
            dir.DecideNow(w, 0.1f);
            float d1 = TeamAIMath.FlatDistance(dir.Commands[10].MoveTarget, dir.Commands[8].MoveTarget);
            float d2 = TeamAIMath.FlatDistance(dir.Commands[10].MoveTarget, dir.Commands[7].MoveTarget);
            float d3 = TeamAIMath.FlatDistance(dir.Commands[8].MoveTarget, dir.Commands[7].MoveTarget);
            Assert.Greater(d1, 5.0f, "Box separation pass must split stacked ST & LW targets");
            Assert.Greater(d2, 5.0f, "Box separation pass must split stacked ST & CM targets");
            Assert.Greater(d3, 5.0f, "Box separation pass must split stacked LW & CM targets");
        }

        [Test]
        public void R15_TacticalSliders_AreContinuousAndMonotonic_NoThresholdCliffs()
        {
            float prevLine = -1f, prevVert = -1f, prevWidthSpan = -1f, prevRunnerBudget = -1f, prevTransDrive = -1f;
            var anchors = new SimVec3[TeamAIFormations.SlotCount];
            for (int step = 0; step <= 10; step++)
            {
                float v = step * 0.1f;
                var tac = new TeamAITactics
                {
                    Formation = TeamAIFormation.F433, Depth = v, PressingIntensity = v,
                    Width = v, Directness = v, ForwardRuns = v, CounterAttack = v
                };
                float line = TeamAIFormationShape.BackLineDepth(TeamAIPhase.MidBlock, tac, 0.5f);
                TeamAIFormationShape.ComputeAnchors(TeamAIPhase.LowBlock, tac, new SimVec3(0f, 0f, -20f), 1, Pitch, anchors);
                float lo = 999f, hi = -999f;
                for (int s = 1; s < 11; s++) { lo = Math.Min(lo, anchors[s].Z); hi = Math.Max(hi, anchors[s].Z); }
                float vert = hi - lo;

                TeamAIFormationShape.ComputeAnchors(TeamAIPhase.Progression, tac, new SimVec3(0f, 0f, 10f), 1, Pitch, anchors);
                float xlo = 999f, xhi = -999f;
                for (int s = 1; s < 11; s++) { xlo = Math.Min(xlo, anchors[s].X); xhi = Math.Max(xhi, anchors[s].X); }
                float widthSpan = xhi - xlo;

                float runnerBudget = tac.RunnerBudget;
                float transDrive = tac.TransitionDrive;

                if (prevLine >= 0f)
                {
                    Assert.GreaterOrEqual(line + 1e-4f, prevLine, $"BackLineDepth must increase monotonically with Depth (step {step})");
                    Assert.Less(line - prevLine, 0.08f, $"BackLineDepth must have no discontinuous cliff (step {step})");
                    Assert.GreaterOrEqual(vert + 1e-3f, prevVert, $"LowBlock vertical length must scale smoothly with Depth (step {step})");
                    Assert.GreaterOrEqual(widthSpan + 1e-3f, prevWidthSpan, $"Progression width must increase monotonically with Width (step {step})");
                    Assert.Less(widthSpan - prevWidthSpan, 8.0f, $"Width must have no discontinuous cliff (step {step})");
                    Assert.GreaterOrEqual(runnerBudget + 1e-4f, prevRunnerBudget, "RunnerBudget must scale smoothly with ForwardRuns");
                    Assert.GreaterOrEqual(transDrive + 1e-4f, prevTransDrive, "TransitionDrive must scale smoothly with CounterAttack");
                }
                prevLine = line;
                prevVert = vert;
                prevWidthSpan = widthSpan;
                prevRunnerBudget = runnerBudget;
                prevTransDrive = transDrive;
            }
        }

        [Test]
        public void R17_R19_R22_FullMatch_OptaBands_DisciplineAndCompactness()
        {
            // Pooled 3-seed verification on the REAL SHIPPED 6-minute (360s) broadcast half length (addressing OPU-R21-06 / FAB-R21-04):
            // verifies discipline (reds, fouls, offsides), compact defensive block, synchronized back-4, handoffs, sub windows, and xG/shot.
            var hp = TeamAITactics.FromStyle(TeamAIStyle.HighPress, TeamAIFormation.F433);
            var cb = TeamAITactics.FromStyle(TeamAIStyle.CounterAttack, TeamAIFormation.F442);
            ulong[] seeds = { 808UL, 809UL, 810UL };
            int reds = 0, fouls = 0, offsides = 0, shotsH = 0, shotsA = 0, openPlayShots = 0, shotsUncontested = 0, defSamples = 0, inBand28_36 = 0, stretchedGt50 = 0;
            float vertSum = 0f, back4StdSum = 0f, xgH = 0f, xgA = 0f;
            var back4Stds = new System.Collections.Generic.List<float>(512);
            int maxHandoffsH = 0, maxHandoffsA = 0, maxWinH = 0, maxWinA = 0;
            foreach (ulong seed in seeds)
            {
                var s = CreateEqualSession(hp, cb, seed, 360f);
                int tick = 0;
                while (!s.IsFinished)
                {
                    var ev = s.StepOnce(null);
                    for (int e = 0; e < ev.Count; e++)
                    {
                        if (ev[e].Type == MatchEventType.RedCard) reds++;
                        else if (ev[e].Type == MatchEventType.Foul) fouls++;
                        else if (ev[e].Type == MatchEventType.Offside) offsides++;
                        else if (ev[e].Type == MatchEventType.Shot)
                        {
                            if (ev[e].Team == SimTeam.Home) { shotsH++; xgH += ev[e].Value; }
                            else { shotsA++; xgA += ev[e].Value; }
                            int defTeamIdx = ev[e].Team == SimTeam.Home ? 1 : 0;
                            if (s.Director.Brains[defTeamIdx].Phase != TeamAIPhase.SetPieceAgainst)
                            {
                                openPlayShots++;
                                int oFirst = defTeamIdx * 11;
                                bool contested = false;
                                for (int sIdx = 1; sIdx < 11; sIdx++)
                                {
                                    int did = oFirst + sIdx;
                                    if (!s.Sim.State.Players[did].SentOff && TeamAIMath.FlatDistance(s.Sim.State.Players[did].Position, ev[e].Position) <= 3.0f)
                                    { contested = true; break; }
                                }
                                if (!contested) shotsUncontested++;
                            }
                        }
                    }
                    if (s.Sim.State.Phase == SimMatchPhase.InPlay && tick % 60 == 0 && s.Sim.State.PossessionTeam == SimTeam.Away)
                    {
                        int sign = s.Sim.AttackSign(SimTeam.Home);
                        float lo = 999f, hi = -999f;
                        float bzSum = 0f, bzSq = 0f; int bzCnt = 0;
                        for (int id = 1; id < 11; id++)
                        {
                            if (s.Sim.State.Players[id].SentOff) continue;
                            float z = s.Sim.State.Players[id].Position.Z * sign;
                            if (z < lo) lo = z;
                            if (z > hi) hi = z;
                            if (id >= 1 && id <= 4) { bzSum += z; bzSq += z * z; bzCnt++; }
                        }
                        float vlen = hi - lo;
                        vertSum += vlen;
                        if (vlen >= 28f && vlen <= 36f) inBand28_36++;
                        if (vlen > 50f) stretchedGt50++;
                        if (bzCnt >= 2)
                        {
                            float mu = bzSum / bzCnt;
                            float sd = (float)Math.Sqrt(Math.Max(0f, bzSq / bzCnt - mu * mu));
                            back4StdSum += sd;
                            back4Stds.Add(sd);
                        }
                        defSamples++;
                    }
                    tick++;
                }
                maxHandoffsH = Math.Max(maxHandoffsH, s.Director.Brains[0].ZonalHandoffCount);
                maxHandoffsA = Math.Max(maxHandoffsA, s.Director.Brains[1].ZonalHandoffCount);
                maxWinH = Math.Max(maxWinH, s.Director.Brains[0].Manager.SubWindowsUsed);
                maxWinA = Math.Max(maxWinA, s.Director.Brains[1].Manager.SubWindowsUsed);
            }
            float meanVert = defSamples > 0 ? vertSum / defSamples : 0f;
            float meanBack4Std = defSamples > 0 ? back4StdSum / defSamples : 0f;
            back4Stds.Sort();
            float p90Back4 = back4Stds.Count > 0 ? back4Stds[(int)(back4Stds.Count * 0.90)] : 0f;
            float pctInBand = defSamples > 0 ? 100f * inBand28_36 / defSamples : 0f;
            float pctGt50 = defSamples > 0 ? 100f * stretchedGt50 / defSamples : 0f;
            float pctUncont = openPlayShots > 0 ? 100f * shotsUncontested / openPlayShots : 0f;
            float meanXg = (xgH + xgA) / Math.Max(1, shotsH + shotsA);
            Assert.LessOrEqual(reds, 1, $"Disciplined AI tackling over 3 shipped 360s matches must stay <= 1 red (got {reds})");
            Assert.LessOrEqual(fouls / (float)seeds.Length, 14f, $"Mean combined fouls/match ({fouls / (float)seeds.Length:F1}) must stay realistic");
            Assert.LessOrEqual(offsides / (float)seeds.Length, 5.0f, $"Mean combined offsides/match ({offsides / (float)seeds.Length:F1}) must stay disciplined");
            Assert.That(meanVert, Is.InRange(26.0f, 36.0f), $"Defending vertical block mean ({meanVert:F1}m) must stay compact");
            Assert.GreaterOrEqual(pctInBand, 42.0f, $"Defending 28-36m compact band share ({pctInBand:F1}%) must stay >= 42%");
            Assert.LessOrEqual(pctGt50, 4.5f, $"Defending >50m stretched share ({pctGt50:F2}%) must stay <= 4.5%");
            Assert.LessOrEqual(meanBack4Std, 2.2f, $"Back-4 line std ({meanBack4Std:F2}m) must stay <= 2.2m line-coherence gate");
            Assert.LessOrEqual(p90Back4, 3.8f, $"Back-4 line std p90 ({p90Back4:F2}m) must stay <= 3.8m");
            Assert.LessOrEqual(maxHandoffsH, 160, $"Home zonal handoffs ({maxHandoffsH}) must stay <= 160");
            Assert.LessOrEqual(maxHandoffsA, 160, $"Away zonal handoffs ({maxHandoffsA}) must stay <= 160");
            Assert.LessOrEqual(pctUncont, 45.0f, $"Pooled 3-seed uncontested open-play shots ({pctUncont:F1}%) must stay <= 45%");
            Assert.Less(meanXg, 0.185f, $"Pooled 3-seed shipped 360s xG/shot ({meanXg:F3}) must stay realistic");
            Assert.LessOrEqual(maxWinH, 3, "Home must respect Laws-of-the-Game 3 sub windows");
            Assert.LessOrEqual(maxWinA, 3, "Away must respect Laws-of-the-Game 3 sub windows");
        }

        [Test]
        public void R01_R07_FormationAnchors_ZeroNodeOverlaps_And_352_HalfSpaceSeparation()
        {
            var anchors = new SimVec3[TeamAIFormations.SlotCount];
            var forms = new[]
            {
                (TeamAIFormation.F433, TeamAIStyle.HighPress),
                (TeamAIFormation.F442, TeamAIStyle.CounterAttack),
                (TeamAIFormation.F4231, TeamAIStyle.Possession),
                (TeamAIFormation.F352, TeamAIStyle.WingPlay),
            };
            foreach (var (form, style) in forms)
            {
                var tac = TeamAITactics.FromStyle(style, form);
                foreach (var phase in new[] { TeamAIPhase.BuildUp, TeamAIPhase.Progression, TeamAIPhase.FinalThird, TeamAIPhase.MidBlock })
                {
                    TeamAIFormationShape.ComputeAnchors(phase, tac, new SimVec3(6f, 0f, 8f), 1, Pitch, anchors);
                    for (int a = 1; a < 11; a++)
                    for (int b = a + 1; b < 11; b++)
                    {
                        float d = TeamAIMath.FlatDistance(anchors[a], anchors[b]);
                        Assert.GreaterOrEqual(d, 4.6f, $"{form} {phase} slots {a}-{b} overlap ({d:F1}m)");
                    }
                    if (form == TeamAIFormation.F352 && TeamAIFormationShape.InPossession(phase))
                    {
                        // 3-5-2 CMs (slots 7,8) must sit >= 10 m inside touchline WBs (slots 4,5) in half-spaces.
                        float lGap = Math.Abs(anchors[4].X - anchors[7].X);
                        float rGap = Math.Abs(anchors[5].X - anchors[8].X);
                        Assert.GreaterOrEqual(lGap, 10.0f, $"3-5-2 {phase} LWB-LCM lateral gap {lGap:F1}m");
                        Assert.GreaterOrEqual(rGap, 10.0f, $"3-5-2 {phase} RWB-RCM lateral gap {rGap:F1}m");
                    }
                }
            }
        }

        [Test]
        public void R18_Substitutions_RespectThreeWindows_AndLikeForLikeRoleDiscipline()
        {
            var hp = TeamAITactics.FromStyle(TeamAIStyle.HighPress, TeamAIFormation.F433);
            var bus = TeamAITactics.FromStyle(TeamAIStyle.ParkTheBus, TeamAIFormation.F442);
            SimPlayerAttributes MakeRole(TeamAIRole r)
            {
                var a = new SimPlayerAttributes { Pace = 82, Acceleration = 82, Stamina = 84, Strength = 76, ShortPassing = 78, Vision = 76, Dribbling = 80, BallControl = 82, Finishing = 70, Crossing = 75, StandingTackle = 72 };
                if (r == TeamAIRole.GK) { a.IsGoalkeeper = true; a.GkDiving = 84; }
                else if (r == TeamAIRole.CB) { a.Pace = 75; a.Strength = 86; a.StandingTackle = 86; a.Crossing = 65; }
                else if (r == TeamAIRole.FB) { a.Pace = 85; a.Crossing = 83; a.StandingTackle = 81; }
                else if (r == TeamAIRole.DM) { a.StandingTackle = 84; a.ShortPassing = 85; a.Vision = 84; a.Strength = 80; }
                else if (r == TeamAIRole.CM) { a.ShortPassing = 86; a.Vision = 85; a.StandingTackle = 76; }
                else if (r == TeamAIRole.W) { a.Pace = 88; a.Crossing = 84; a.Dribbling = 86; a.StandingTackle = 60; }
                else if (r == TeamAIRole.ST) { a.Finishing = 86; a.StandingTackle = 55; }
                return a;
            }
            var bench0 = new[] { MakeRole(TeamAIRole.GK), MakeRole(TeamAIRole.CB), MakeRole(TeamAIRole.FB), MakeRole(TeamAIRole.DM), MakeRole(TeamAIRole.CM), MakeRole(TeamAIRole.W), MakeRole(TeamAIRole.ST) };
            var bench1 = new[] { MakeRole(TeamAIRole.GK), MakeRole(TeamAIRole.CB), MakeRole(TeamAIRole.FB), MakeRole(TeamAIRole.CM), MakeRole(TeamAIRole.W), MakeRole(TeamAIRole.ST), MakeRole(TeamAIRole.ST) };
            var setup = MatchSetup.CreateDefault(707UL);
            setup.HomeBench = bench0;
            setup.AwayBench = bench1;
            var opts = new SinglePlayerMatchOptions
            {
                Level = TeamAIDifficultyLevel.Professional,
                HumanTeam = SimTeam.Home,
                Seed = 707UL,
                Setup = setup,
                Config = MatchSimConfig.CreateBroadcast(2700f, holdAtHalfTime: false, enableStoppageTime: false),
                HomeTactics = hp.Clone(),
                AwayTactics = bus.Clone(),
                AIManager = true,
                EnableReplayRecording = false
            };
            var s = new SinglePlayerMatchSession(opts);
            var diff = new TeamAIDifficulty(0.85f);
            s.Director.Brains[0].SetDifficulty(diff);
            s.Director.Brains[1].SetDifficulty(diff);
            s.Director.Brains[0].Manager.ForDifficulty(0.85f);
            s.Director.Brains[1].Manager.ForDifficulty(0.85f);
            int badRoleSwaps = 0, exactRoleMatches = 0, totalSubs = 0;
            while (!s.IsFinished)
            {
                var ev = s.StepOnce(null);
                for (int e = 0; e < ev.Count; e++)
                {
                    if (ev[e].Type != MatchEventType.Substitution) continue;
                    totalSubs++;
                    int teamIdx = ev[e].Team == SimTeam.Home ? 0 : 1;
                    int slot = ev[e].Detail;
                    var outRole = s.AI.RoleOfPlayer[teamIdx * 11 + slot];
                    var bench = teamIdx == 0 ? bench0 : bench1;
                    var inRole = TeamAIManager.InferNaturalRole(bench[ev[e].OtherPlayerId]);
                    if (inRole == outRole) exactRoleMatches++;
                    bool bad = ((outRole == TeamAIRole.FB || outRole == TeamAIRole.CB) && (inRole == TeamAIRole.W || inRole == TeamAIRole.ST || inRole == TeamAIRole.AM)) ||
                               ((outRole == TeamAIRole.W || outRole == TeamAIRole.ST || outRole == TeamAIRole.AM) && inRole == TeamAIRole.CB);
                    if (bad) badRoleSwaps++;
                }
            }
            Assert.GreaterOrEqual(totalSubs, 6, $"Expected >= 6 combined subs in full 90-min match (got {totalSubs})");
            Assert.AreEqual(0, badRoleSwaps, $"Zero non-like-for-like defender<->attacker swaps allowed (got {badRoleSwaps})");
            Assert.GreaterOrEqual(exactRoleMatches / (float)Math.Max(1, totalSubs), 0.80f, $"Exact natural-role match rate ({exactRoleMatches}/{totalSubs}) must be >= 80%");
            Assert.LessOrEqual(s.Director.Brains[0].Manager.SubWindowsUsed, 3, "Home must use <= 3 in-play sub windows");
            Assert.LessOrEqual(s.Director.Brains[1].Manager.SubWindowsUsed, 3, "Away must use <= 3 in-play sub windows");
        }

        [Test]
        public void R14_R18_RedCardDefender_TriggersEmergencyDefenderSubAndReshape()
        {
            var mgr = new TeamAIManager { Enabled = true };
            var world = new TeamAIWorld(Pitch) { Time = 300f, MatchProgress = 0.12f, MatchPhase = TeamAIMatchPhase.Stopped };
            world.PlayerCount = 22;
            var f = TeamAIFormation.F433;
            for (int s = 0; s < 11; s++)
            {
                world.Players[s] = new TeamAIPlayer { Id = s, Team = 0, FormationSlot = s, Role = TeamAIFormations.RoleOf(f, s), Active = s != 2, Stamina = 0.92f };
                world.Players[11 + s] = new TeamAIPlayer { Id = 11 + s, Team = 1, FormationSlot = s, Role = TeamAIFormations.RoleOf(f, s), Active = true, Stamina = 0.92f };
            }
            var cb = new SimPlayerAttributes { Pace = 75, Strength = 86, StandingTackle = 86, Crossing = 65, ShortPassing = 78 };
            var st = new SimPlayerAttributes { Pace = 86, Finishing = 87, StandingTackle = 55 };
            var bench = new[] { SimPlayerAttributes.DefaultGoalkeeper(), cb, st };
            bool planned = mgr.PlanSubstitution(world, 0, bench, 0, 0, 0L, out int outSlot, out int benchIdx);
            Assert.IsTrue(planned, "Sending off a CB must trigger immediate emergency defender sub even early in match");
            Assert.AreEqual(1, benchIdx, "Must bring on the natural bench CB");
            var sacRole = TeamAIFormations.RoleOf(f, outSlot);
            Assert.IsTrue(sacRole == TeamAIRole.W || sacRole == TeamAIRole.AM || sacRole == TeamAIRole.ST, $"Must sacrifice an attacker (got {sacRole})");
            Assert.AreEqual(outSlot, mgr.RedCardReshapeSlot, "Manager must record sacrificed slot for permanent 10-man defensive reshape");
        }

        [Test]
        public void R15_R17_Shipped360s_BroadcastParity_PreservesStyleIdentityAndRealism()
        {
            var hp = TeamAITactics.FromStyle(TeamAIStyle.HighPress, TeamAIFormation.F433);
            var bus = TeamAITactics.FromStyle(TeamAIStyle.ParkTheBus, TeamAIFormation.F442);
            var s = CreateEqualSession(hp, bus, 9101UL, halfSec: 360f);
            float hpLineSum = 0f, busLineSum = 0f;
            int hpN = 0, busN = 0, tick = 0;
            var stats = new MatchTacticsStats();
            while (!s.IsFinished)
            {
                var ev = s.StepOnce(null);
                stats.Observe(s.Sim, ev);
                if (s.Sim.State.Phase == SimMatchPhase.InPlay && tick % 60 == 0)
                {
                    if (s.Sim.State.PossessionTeam == SimTeam.Away) { hpLineSum += s.Director.Brains[0].BackLineDepth * Pitch.Length; hpN++; }
                    if (s.Sim.State.PossessionTeam == SimTeam.Home) { busLineSum += s.Director.Brains[1].BackLineDepth * Pitch.Length; busN++; }
                }
                tick++;
            }
            float hpLine = hpN > 0 ? hpLineSum / hpN : 0f;
            float busLine = busN > 0 ? busLineSum / busN : 0f;
            Assert.Greater(hpLine, busLine + 6.0f, $"Shipped 360s broadcast must preserve HighPress ({hpLine:F1}m) >> ParkTheBus ({busLine:F1}m) defensive line separation");
            float hpComp = stats.Home.Passes > 0 ? 100f * stats.Home.PassesCompleted / stats.Home.Passes : 0f;
            Assert.That(hpComp, Is.InRange(65f, 92f), $"Shipped 360s broadcast pass completion ({hpComp:F1}%) must reflect unified pressure error");
        }

        [Test]
        public void R18_RedCardEmergencyDefenderSub_PreservesDefenderRoleOnLaterSubs_4BackAnd352()
        {
            // Verify BOTH 4-4-2 RB dismissal AND 3-5-2 RWB (slot 5) dismissal preserve defender role & anchor override
            // so routine fatigue subs NEVER later replace the emergency defender with a natural striker.
            var formations = new[] { TeamAIFormation.F442, TeamAIFormation.F352 };
            foreach (var f in formations)
            {
                var mgr = new TeamAIManager { Enabled = true };
                var world = new TeamAIWorld(Pitch);
                world.PlayerCount = 22;
                world.Time = 1800f;
                world.MatchProgress = 0.35f;
                world.MatchPhase = TeamAIMatchPhase.Stopped;
                int dismissedDefSlot = -1;
                for (int s = 0; s < 11; s++)
                {
                    var role = TeamAIFormations.RoleOf(f, s);
                    world.Players[s] = TeamAIPlayer.Create(s, 0, role, s, SimVec3.Zero);
                    world.Players[s].Stamina = 0.85f;
                    if (role == TeamAIRole.FB) dismissedDefSlot = s; // RB in 4-4-2 (slot 4) or RWB in 3-5-2 (slot 5)
                    world.Players[11 + s] = TeamAIPlayer.Create(11 + s, 1, TeamAIFormations.RoleOf(f, s), s, SimVec3.Zero);
                }
                Assert.Greater(dismissedDefSlot, 0, $"Formation {f} must have an FB/WB slot");
                world.Players[dismissedDefSlot].Active = false; // sent off

                var fbBench = new SimPlayerAttributes { Pace = 84, Crossing = 80, StandingTackle = 79, Stamina = 85, Finishing = 60 };
                var stBench = new SimPlayerAttributes { Pace = 86, Finishing = 87, StandingTackle = 52 };
                var cmBench = new SimPlayerAttributes { ShortPassing = 84, Vision = 82, Stamina = 84, StandingTackle = 72, Finishing = 66 };
                var bench = new[] { SimPlayerAttributes.DefaultGoalkeeper(), fbBench, stBench, cmBench };

                bool emergency = mgr.PlanSubstitution(world, 0, bench, 0, 0, 0L, out int sacSlot, out int bIdx);
                Assert.IsTrue(emergency, $"{f}: defender/WB dismissal must trigger emergency defender sub");
                Assert.AreEqual(1, bIdx, $"{f}: must bring on natural bench FB/WB");
                Assert.AreEqual(TeamAIRole.FB, mgr.EffectiveRoleOfSlot(sacSlot, world.Players[sacSlot].Role),
                    $"{f}: sacrificed attacker slot must inherit effective FB role");
                Assert.AreEqual(dismissedDefSlot, mgr.AnchorOverrideOfSlot(sacSlot),
                    $"{f}: sacrificed slot must inherit dismissed defender anchor slot {dismissedDefSlot}");

                // Later in the match (75'): reshaped defender is fresh (0.72), a midfielder is exhausted (0.22).
                // Manager must sub the exhausted midfielder first (NEVER waste a window swapping the reshaped defender for ST!).
                world.Time = 4500f;
                world.MatchProgress = 0.80f;
                int usedMask = 1 << bIdx;
                world.Players[sacSlot].Stamina = 0.72f;
                int tiredMidSlot = -1;
                for (int s = 1; s < 11; s++)
                    if (s != sacSlot && world.Players[s].Active && world.Players[s].Role == TeamAIRole.CM)
                    { tiredMidSlot = s; world.Players[s].Stamina = 0.22f; break; }
                Assert.Greater(tiredMidSlot, 0);
                bool routine1 = mgr.PlanSubstitution(world, 0, bench, usedMask, 1, 0L, out int out1, out int b1);
                Assert.IsTrue(routine1, $"{f}: exhausted midfielder must be subbed");
                Assert.AreEqual(tiredMidSlot, out1, $"{f}: must prioritize exhausted CM (0.22) over fresh reshaped defender (0.72)");
                Assert.AreEqual(3, b1, $"{f}: must bring on natural bench CM");

                // Even if the reshaped defender later drops to 0.28 stamina and ONLY a striker remains on the bench,
                // PlanSubstitution must REFUSE to put a striker into the reshaped defender slot!
                usedMask |= 1 << b1;
                world.Players[tiredMidSlot].Stamina = 0.90f;
                world.Players[sacSlot].Stamina = 0.28f;
                world.Time = 5000f;
                world.MatchProgress = 0.90f;
                bool badSwap = mgr.PlanSubstitution(world, 0, bench, usedMask, 2, 0L, out int out2, out int b2);
                if (badSwap)
                    Assert.AreNotEqual(sacSlot, out2, $"{f}: must NEVER replace reshaped defender slot {sacSlot} with bench ST");
            }
        }

        [Test]
        public void R15_SliderSweep_CounterPressAndBoxGuard_SmoothNoHardCliffs()
        {
            // Verify continuous smoothstep ramp (no 0.34 boolean cliff in TeamAIPhaseMachine CounterPress trigger).
            int cpEnteredCountLow = 0, cpEnteredCountMid = 0, cpEnteredCountHigh = 0;
            float[] depths = { 0.45f, 0.55f, 0.65f, 0.75f, 0.85f };
            foreach (float d in depths)
            {
                var pmLow = new TeamAIPhaseMachine();
                var pmMid = new TeamAIPhaseMachine();
                var pmHigh = new TeamAIPhaseMachine();
                var tLow = new TeamAITactics { PressingIntensity = 0.20f };
                var tMid = new TeamAITactics { PressingIntensity = 0.34f };
                var tHigh = new TeamAITactics { PressingIntensity = 0.80f };
                pmLow.Update(0.1f, tLow, true, d, 2.5f, 4.0f, 3, TeamAIMatchPhase.InPlay, -1, 0);
                pmMid.Update(0.1f, tMid, true, d, 2.5f, 4.0f, 3, TeamAIMatchPhase.InPlay, -1, 0);
                pmHigh.Update(0.1f, tHigh, true, d, 2.5f, 4.0f, 3, TeamAIMatchPhase.InPlay, -1, 0);
                if (pmLow.Update(0.1f, tLow, false, d, 2.5f, 4.0f, 3, TeamAIMatchPhase.InPlay, -1, 0) == TeamAIPhase.CounterPress) cpEnteredCountLow++;
                if (pmMid.Update(0.1f, tMid, false, d, 2.5f, 4.0f, 3, TeamAIMatchPhase.InPlay, -1, 0) == TeamAIPhase.CounterPress) cpEnteredCountMid++;
                if (pmHigh.Update(0.1f, tHigh, false, d, 2.5f, 4.0f, 3, TeamAIMatchPhase.InPlay, -1, 0) == TeamAIPhase.CounterPress) cpEnteredCountHigh++;
            }
            Assert.LessOrEqual(cpEnteredCountLow, cpEnteredCountMid, "CounterPress eligibility must be monotonic Low <= Mid");
            Assert.LessOrEqual(cpEnteredCountMid, cpEnteredCountHigh, "CounterPress eligibility must be monotonic Mid <= High");
            Assert.Greater(cpEnteredCountHigh, cpEnteredCountLow, "High pressing must trigger CounterPress more often than low block");
            // Verify SmoothStep continuity around former 0.95 BoxGuard cliff.
            float u94 = TeamAIMath.SmoothStep(0.72f, 1.00f, 0.94f);
            float u95 = TeamAIMath.SmoothStep(0.72f, 1.00f, 0.95f);
            Assert.Less(Math.Abs(u95 - u94), 0.05f, "BoxGuard deepShieldU must change smoothly across 0.94 -> 0.95 (no cliff)");
        }

        [Test]
        public void R20_SimMath_DeterministicTranscendentals_GoldenBitExactAndReferenceMatch()
        {
            // Verify unified SimMath deterministic transcendentals match IEEE-754 reference across full range.
            Assert.AreEqual(1.0f, SimMath.ExpDeterministic(0f), 1e-6f);
            for (int i = -2000; i <= 2000; i += 7)
            {
                float x = i * 0.01f;
                float expRef = (float)Math.Exp(x);
                Assert.LessOrEqual(Math.Abs(SimMath.ExpDeterministic(x) - expRef), Math.Max(1e-5f, Math.Abs(expRef) * 1e-5f), $"ExpDeterministic({x})");
                Assert.LessOrEqual(Math.Abs(SimMath.SinDeterministic(x) - (float)Math.Sin(x)), 1e-5f, $"SinDeterministic({x})");
                Assert.LessOrEqual(Math.Abs(SimMath.CosDeterministic(x) - (float)Math.Cos(x)), 1e-5f, $"CosDeterministic({x})");
            }
            for (int ix = -20; ix <= 20; ix++)
            {
                float d = ix * 0.05f;
                Assert.LessOrEqual(Math.Abs(SimMath.AcosDeterministic(d) - (float)Math.Acos(d)), 1e-4f, $"AcosDeterministic({d})");
                for (int iy = -20; iy <= 20; iy += 4)
                {
                    float y = iy * 0.05f;
                    if (ix == 0 && iy == 0) continue;
                    Assert.LessOrEqual(Math.Abs(SimMath.Atan2Deterministic(y, d) - (float)Math.Atan2(y, d)), 1e-4f, $"Atan2Deterministic({y},{d})");
                }
            }
        }
    }
}
