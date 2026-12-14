using System;
using System.Collections.Generic;
using NUnit.Framework;
using OpenFifa.Core;

namespace OpenFifa.Tests.Editor.Presentation
{
    [TestFixture]
    [Category("FID_PRESENTATION")]
    public class MatchReplayBufferTests
    {
        [Test]
        public void Record_RingBufferCapacity360_WrapsCleanlyWithZeroAllocations()
        {
            var sim = new MatchSim(new MatchSimConfig(), MatchSetup.CreateDefault(4));
            var anim = new SimAnimActionTracker();
            var buf = new MatchReplayBuffer();
            Assert.AreEqual(360, buf.Capacity);

            var empty = Array.Empty<MatchEvent>();
            // Warm up sim, anim (including loose-ball path buffer), and ring buffer
            sim.State.Phase = SimMatchPhase.InPlay;
            sim.State.Owner = -1;
            for (int i = 0; i < 10; i++)
            {
                sim.Step(null);
                anim.Update(sim, empty);
                buf.Record(sim, anim, empty);
            }

            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 420; i++)
            {
                sim.State.Tick++;
                buf.Record(sim, anim, empty);
            }
            long alloc = GC.GetAllocatedBytesForCurrentThread() - before;

            Assert.AreEqual(0L, alloc, "MatchReplayBuffer.Record must allocate 0 bytes per tick");
            Assert.AreEqual(360, buf.Count);
            Assert.GreaterOrEqual(buf.EarliestTime, 0f);
            Assert.Greater(buf.LatestTime, buf.EarliestTime);
        }

        [Test]
        public void SampleFrame_InterpolatesBallPlayersAndWrappedYawAccurately()
        {
            var sim = new MatchSim(new MatchSimConfig(), MatchSetup.CreateDefault(8));
            sim.State.Phase = SimMatchPhase.InPlay;
            var buf = new MatchReplayBuffer(16);

            // Frame 1 at tick 10: ball at X=0, player 9 at (0,0,0), yaw = Pi - 0.1
            sim.State.Tick = 10;
            sim.State.Ball.Position = new SimVec3(0f, 0.2f, 0f);
            sim.State.Ball.Velocity = new SimVec3(10f, 0f, 0f);
            sim.State.Players[9].Position = new SimVec3(0f, 0f, 0f);
            sim.State.Players[9].Facing = SimMath.Pi - 0.1f;
            buf.Record(sim, null, null);

            // Frame 2 at tick 11: ball at X=6, player 9 at (4,0,2), yaw = -Pi + 0.1 (short turn of +0.2 rad across +-Pi!)
            sim.State.Tick = 11;
            sim.State.Ball.Position = new SimVec3(6f, 0.6f, 0f);
            sim.State.Ball.Velocity = new SimVec3(20f, 0f, 0f);
            sim.State.Players[9].Position = new SimVec3(4f, 0f, 2f);
            sim.State.Players[9].Facing = -SimMath.Pi + 0.1f;
            buf.Record(sim, null, null);

            float midTime = 0.5f * (buf.EarliestTime + buf.LatestTime);
            var dst = ReplayTickFrame.Create();
            buf.SampleFrame(midTime, ref dst); // warm up

            long before = GC.GetAllocatedBytesForCurrentThread();
            bool sampled = buf.SampleFrame(midTime, ref dst);
            long alloc = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.IsTrue(sampled);
            Assert.AreEqual(0L, alloc, "SampleFrame(time, ref dst) must be zero-allocation");

            Assert.AreEqual(3f, dst.BallPosition.X, 1e-3f);
            Assert.AreEqual(0.4f, dst.BallPosition.Y, 1e-3f);
            Assert.AreEqual(15f, dst.BallVelocity.X, 1e-3f);
            Assert.AreEqual(2f, dst.Players[9].Position.X, 1e-3f);
            Assert.AreEqual(1f, dst.Players[9].Position.Z, 1e-3f);
            // Shortest angle interpolation between Pi-0.1 and -Pi+0.1 lands right at Pi (or -Pi)!
            Assert.AreEqual(SimMath.Pi, Math.Abs(dst.Players[9].Yaw), 1e-3f);

            // Convenience allocating overload returns independent copy
            var fCopy = buf.SampleFrame(midTime);
            Assert.AreEqual(3f, fCopy.BallPosition.X, 1e-3f);
        }

        [Test]
        public void Record_HighlightEvents_AutoBookmarksGoalPostCrossbarSaveAndSkillMove()
        {
            var sim = new MatchSim(new MatchSimConfig(), MatchSetup.CreateDefault(5));
            var buf = new MatchReplayBuffer();

            var evs = new[]
            {
                new MatchEvent { Type = MatchEventType.SkillMove, Tick = 10, PlayerId = 9, Team = SimTeam.Home, Position = new SimVec3(1f, 0f, 10f) },
                new MatchEvent { Type = MatchEventType.Save, Tick = 20, PlayerId = 11, OtherPlayerId = 9, Team = SimTeam.Away, Position = new SimVec3(0f, 1f, 51f) },
                new MatchEvent { Type = MatchEventType.PostHit, Tick = 30, PlayerId = 9, Team = SimTeam.Home, Position = new SimVec3(3.66f, 1f, 52.5f) },
                new MatchEvent { Type = MatchEventType.CrossbarHit, Tick = 40, PlayerId = 10, Team = SimTeam.Home, Position = new SimVec3(0f, 2.44f, 52.5f) },
                new MatchEvent { Type = MatchEventType.Goal, Tick = 50, PlayerId = 9, OtherPlayerId = 10, Team = SimTeam.Home, Position = new SimVec3(0f, 1f, 53f) },
            };

            sim.State.Tick = 50;
            buf.Record(sim, null, evs);

            Assert.AreEqual(5, buf.Bookmarks.Count);
            Assert.AreEqual(ReplayHighlightKind.SkillMove, buf.Bookmarks[0].Kind);
            Assert.AreEqual(ReplayHighlightKind.Save, buf.Bookmarks[1].Kind);
            Assert.AreEqual(ReplayHighlightKind.PostHit, buf.Bookmarks[2].Kind);
            Assert.AreEqual(ReplayHighlightKind.CrossbarHit, buf.Bookmarks[3].Kind);
            Assert.AreEqual(ReplayHighlightKind.Goal, buf.Bookmarks[4].Kind);

            Assert.IsTrue(buf.TryGetLatestBookmark(out var latest));
            Assert.AreEqual(ReplayHighlightKind.Goal, latest.Kind);
            Assert.AreEqual(9, latest.PrimaryPlayerId);

            var playable = new List<ReplayHighlightClip>();
            Assert.GreaterOrEqual(buf.GetPlayableBookmarks(playable), 1);
        }

        [Test]
        public void ReplayCameraAngles_AllModes_StayInsideStadiumBoundsAndMoveSmoothly()
        {
            var pitch = PitchSpec.Standard;
            var layout = StadiumLayout.Create(pitch);
            var frame = ReplayTickFrame.Create();
            frame.BallPosition = new SimVec3(5f, 0.5f, 44f);
            frame.Players[9].Position = new SimVec3(3f, 0f, 40f);
            frame.Players[9].Yaw = 0.2f;

            foreach (ReplayCameraMode mode in Enum.GetValues(typeof(ReplayCameraMode)))
            {
                var pStart = ReplayCameraAngles.ComputePose(mode, frame, 9, 0.0f, pitch, layout);
                var pEnd = ReplayCameraAngles.ComputePose(mode, frame, 9, 1.0f, pitch, layout);

                Assert.IsFalse(float.IsNaN(pStart.Position.X) || float.IsNaN(pStart.Position.Y) || float.IsNaN(pStart.Position.Z), mode.ToString());
                Assert.IsFalse(StadiumSkyline.InsideSolid(layout, pStart.Position.X, pStart.Position.Y, pStart.Position.Z), mode + " start inside solid");
                Assert.IsFalse(StadiumSkyline.InsideSolid(layout, pEnd.Position.X, pEnd.Position.Y, pEnd.Position.Z), mode + " end inside solid");
                Assert.GreaterOrEqual(pStart.Position.Y, ReplayCameraAngles.MinHeight);
                Assert.Greater(pStart.FieldOfView, 15f);
                Assert.Less(pStart.FieldOfView, 70f);
                Assert.Greater(SimVec3.Distance(pStart.Position, pEnd.Position), 0.1f, mode + " should pan smoothly");
            }

            // Extreme out-of-stadium position gets clamped inside stands
            var clamped = ReplayCameraAngles.ClampToStadiumBounds(new SimVec3(500f, -5f, -500f), pitch, layout, false);
            Assert.LessOrEqual(Math.Abs(clamped.X), pitch.HalfWidth + layout.Spec.SideSetback);
            Assert.LessOrEqual(Math.Abs(clamped.Z), pitch.HalfLength + layout.Spec.EndSetback);
            Assert.GreaterOrEqual(clamped.Y, ReplayCameraAngles.MinHeight);
            Assert.IsFalse(StadiumSkyline.InsideSolid(layout, clamped.X, clamped.Y, clamped.Z));
        }
    }
}
