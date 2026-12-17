using System;
using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenFifa.Core;

namespace OpenFifa.Tests.Editor
{
    [TestFixture]
    [Category("MatchAudio")]
    public class MatchAudioPlannerTests
    {
        private static string AudioResourcesRoot =>
            Path.GetFullPath(Path.Combine(RosterTestData.StreamingAssets, "..", "Resources", "Audio"));

        private static SimBall GroundedBall(float x = 0f, float z = 0f) => new SimBall
        {
            Position = new SimVec3(x, 0.11f, z),
            Velocity = SimVec3.Zero,
            Grounded = true,
        };

        private static AudioCueCommand FindKind(IReadOnlyList<AudioCueCommand> cues, AudioCueKind kind)
        {
            for (int i = 0; i < cues.Count; i++)
                if (cues[i].Kind == kind) return cues[i];
            Assert.Fail($"Expected cue of kind {kind}");
            return default;
        }

        private static bool HasKeyPrefix(IReadOnlyList<AudioCueCommand> cues, string prefix)
        {
            for (int i = 0; i < cues.Count; i++)
                if (cues[i].ClipKey != null && cues[i].ClipKey.StartsWith(prefix, StringComparison.Ordinal))
                    return true;
            return false;
        }

        [Test]
        public void StereoPan_DerivedFromPitchXOver34_ClampedToMinusOnePlusOne()
        {
            var p = new MatchAudioPlanner(7u);
            Assert.AreEqual(0f, p.ComputeStereoPan(0f), 1e-5f);
            Assert.AreEqual(0.5f, p.ComputeStereoPan(17f), 1e-5f);
            Assert.AreEqual(-1f, p.ComputeStereoPan(-34f), 1e-5f);
            Assert.AreEqual(1f, p.ComputeStereoPan(34f), 1e-5f);
            Assert.AreEqual(1f, p.ComputeStereoPan(60f), 1e-5f);
            Assert.AreEqual(-1f, p.ComputeStereoPan(-60f), 1e-5f);

            var ball = GroundedBall(17f, 0f);
            var cues = p.Plan(
                new[] { new MatchEvent { Type = MatchEventType.Pass, Speed = 18f, Position = new SimVec3(-17f, 0f, 10f) } },
                ball, WeatherType.Clear, 0.2f, 0f, 1.0);
            var sfx = FindKind(cues, AudioCueKind.OneShotSfx);
            Assert.AreEqual(-0.5f, sfx.StereoPan, 1e-5f);
        }

        [Test]
        public void KickEvents_MapToPassShotPowerHeaderAndSoft()
        {
            var p = new MatchAudioPlanner(3u);
            var ball = GroundedBall();

            var passCues = p.Plan(new[] { new MatchEvent { Type = MatchEventType.Pass, Speed = 16f } }, ball, WeatherType.Clear, 0.2f, 0f, 1.0);
            Assert.IsTrue(HasKeyPrefix(passCues, "SFX/kick_pass_"));

            var headerCues = p.Plan(new[] { new MatchEvent { Type = MatchEventType.Pass, Speed = 14f, Detail = 1 } }, ball, WeatherType.Clear, 0.2f, 0f, 2.0);
            Assert.IsTrue(HasKeyPrefix(headerCues, "SFX/kick_header_"));

            var shotCues = p.Plan(new[] { new MatchEvent { Type = MatchEventType.Shot, Speed = 21f } }, ball, WeatherType.Clear, 0.5f, 0f, 3.0);
            Assert.IsTrue(HasKeyPrefix(shotCues, "SFX/kick_shot_"));

            var powerCues = p.Plan(new[] { new MatchEvent { Type = MatchEventType.Shot, Speed = 27f } }, ball, WeatherType.Clear, 0.6f, 0f, 4.0);
            Assert.IsTrue(HasKeyPrefix(powerCues, "SFX/kick_power_"));
        }

        [Test]
        public void AntiRepeat_PassShotPostTackleAndBounce_NeverRepeatConsecutively()
        {
            var p = new MatchAudioPlanner(19u);
            var ball = GroundedBall();
            string prevPass = null, prevShot = null, prevPost = null, prevTackle = null, prevBounce = null;

            for (int i = 0; i < 12; i++)
            {
                double t = i * 1.0;
                var c1 = FindKind(p.Plan(new[] { new MatchEvent { Type = MatchEventType.Pass, Speed = 18f } }, ball, WeatherType.Clear, 0.2f, 0f, t), AudioCueKind.OneShotSfx);
                Assert.AreNotEqual(prevPass, c1.ClipKey, "pass repeated at " + i);
                prevPass = c1.ClipKey;

                var c2 = FindKind(p.Plan(new[] { new MatchEvent { Type = MatchEventType.Shot, Speed = 20f } }, ball, WeatherType.Clear, 0.5f, 0f, t + 0.1), AudioCueKind.OneShotSfx);
                Assert.AreNotEqual(prevShot, c2.ClipKey, "shot repeated at " + i);
                prevShot = c2.ClipKey;

                var c3 = FindKind(p.Plan(new[] { new MatchEvent { Type = MatchEventType.PostHit, Speed = 22f } }, ball, WeatherType.Clear, 0.7f, 0f, t + 0.2), AudioCueKind.OneShotSfx);
                Assert.AreNotEqual(prevPost, c3.ClipKey, "post repeated at " + i);
                prevPost = c3.ClipKey;

                var c4 = FindKind(p.Plan(new[] { new MatchEvent { Type = MatchEventType.Tackle, Detail = 1, Action = IntentAction.SlideTackle } }, ball, WeatherType.Clear, 0.4f, 0f, t + 0.3), AudioCueKind.OneShotSfx);
                Assert.AreNotEqual(prevTackle, c4.ClipKey, "tackle repeated at " + i);
                prevTackle = c4.ClipKey;

                // Bounce transition: airborne then grounded
                p.Plan(null, new SimBall { Position = new SimVec3(0f, 1.0f, 0f), Velocity = new SimVec3(0f, -4.5f, 0f), Grounded = false }, WeatherType.Clear, 0.2f, 0f, t + 0.4);
                var c5 = FindKind(p.Plan(null, new SimBall { Position = new SimVec3(0f, 0.11f, 0f), Velocity = new SimVec3(0f, 2.2f, 0f), Grounded = true }, WeatherType.Clear, 0.2f, 0f, t + 0.55), AudioCueKind.OneShotSfx);
                Assert.AreNotEqual(prevBounce, c5.ClipKey, "bounce repeated at " + i);
                prevBounce = c5.ClipKey;
            }
        }

        [Test]
        public void RateLimiting_DribbleTouch140Ms_And_Bounce80Ms()
        {
            var p = new MatchAudioPlanner(5u);
            var ball = GroundedBall();

            var d1 = p.Plan(new[] { new MatchEvent { Type = MatchEventType.DribbleTouch, Speed = 6f } }, ball, WeatherType.Clear, 0.2f, 0f, 1.00);
            Assert.IsTrue(HasKeyPrefix(d1, "SFX/kick_soft_"));

            var d2 = p.Plan(new[] { new MatchEvent { Type = MatchEventType.DribbleTouch, Speed = 6f } }, ball, WeatherType.Clear, 0.2f, 0f, 1.15);
            Assert.IsFalse(HasKeyPrefix(d2, "SFX/kick_soft_"), "dribble inside 0.22s must be suppressed");

            var d3 = p.Plan(new[] { new MatchEvent { Type = MatchEventType.DribbleTouch, Speed = 6f } }, ball, WeatherType.Clear, 0.2f, 0f, 1.24);
            Assert.IsTrue(HasKeyPrefix(d3, "SFX/kick_soft_"), "dribble after 0.22s should play");

            // Bounce rate limit (min 0.08s apart)
            var air = new SimBall { Position = new SimVec3(0f, 0.9f, 0f), Velocity = new SimVec3(0f, -4f, 0f), Grounded = false };
            var gnd = new SimBall { Position = new SimVec3(0f, 0.11f, 0f), Velocity = new SimVec3(0f, 2.5f, 0f), Grounded = true };

            p.Plan(null, air, WeatherType.Clear, 0.2f, 0f, 2.00);
            Assert.IsTrue(HasKeyPrefix(p.Plan(null, gnd, WeatherType.Clear, 0.2f, 0f, 2.02), "SFX/ball_bounce_grass_"));

            p.Plan(null, air, WeatherType.Clear, 0.2f, 0f, 2.05);
            Assert.IsFalse(HasKeyPrefix(p.Plan(null, gnd, WeatherType.Clear, 0.2f, 0f, 2.08), "SFX/ball_bounce_grass_"),
                "bounce within 0.08s must be suppressed");

            p.Plan(null, air, WeatherType.Clear, 0.2f, 0f, 2.10);
            Assert.IsTrue(HasKeyPrefix(p.Plan(null, gnd, WeatherType.Clear, 0.2f, 0f, 2.12), "SFX/ball_bounce_grass_"),
                "bounce after 0.08s should play");
        }

        [Test]
        public void BallBounce_UsesWetClipsInRain_AndGrassClipsInClear()
        {
            var p = new MatchAudioPlanner(11u);
            var air = new SimBall { Position = new SimVec3(0f, 1.0f, 0f), Velocity = new SimVec3(0f, -5f, 0f), Grounded = false };
            var gnd = new SimBall { Position = new SimVec3(0f, 0.11f, 0f), Velocity = new SimVec3(0f, 2.8f, 0f), Grounded = true };

            p.Plan(null, air, WeatherType.HeavyRain, 0.2f, 0f, 1.0);
            var wet = p.Plan(null, gnd, WeatherType.HeavyRain, 0.2f, 0f, 1.2);
            Assert.IsTrue(HasKeyPrefix(wet, "SFX/ball_bounce_wet_"));

            p.Plan(null, air, WeatherType.Clear, 0.2f, 0f, 2.0);
            var dry = p.Plan(null, gnd, WeatherType.Clear, 0.2f, 0f, 2.2);
            Assert.IsTrue(HasKeyPrefix(dry, "SFX/ball_bounce_grass_"));
        }

        [Test]
        public void GoalSavePostFoulWhistles_TriggerExpectedSfxCrowdAndStingers()
        {
            var p = new MatchAudioPlanner(9u);
            var ball = GroundedBall();

            var goal = p.Plan(new[] { new MatchEvent { Type = MatchEventType.Goal, Position = new SimVec3(1f, 1f, 52.5f) } },
                ball, WeatherType.Clear, 0.95f, 0f, 10.0);
            Assert.IsTrue(HasKeyPrefix(goal, "SFX/net_swish_"));
            Assert.IsTrue(HasKeyPrefix(goal, "Crowd/crowd_roar_goal_"));
            Assert.IsTrue(HasKeyPrefix(goal, "UI/stinger_goal"));

            var catchCues = p.Plan(new[] { new MatchEvent { Type = MatchEventType.Save, Detail = 1, Speed = 20f } },
                ball, WeatherType.Clear, 0.6f, 0f, 15.0);
            Assert.IsTrue(HasKeyPrefix(catchCues, "SFX/gk_catch_"));
            Assert.IsTrue(HasKeyPrefix(catchCues, "Crowd/crowd_applause_"));

            var parryCues = p.Plan(new[] { new MatchEvent { Type = MatchEventType.Save, Detail = 0, Speed = 24f } },
                ball, WeatherType.Clear, 0.6f, 0f, 20.0);
            Assert.IsTrue(HasKeyPrefix(parryCues, "SFX/gk_parry_"));

            var postCues = p.Plan(new[] { new MatchEvent { Type = MatchEventType.CrossbarHit, Speed = 22f } },
                ball, WeatherType.Clear, 0.7f, 0f, 25.0);
            Assert.IsTrue(HasKeyPrefix(postCues, "SFX/post_clang_"));
            Assert.IsTrue(HasKeyPrefix(postCues, "Crowd/crowd_groan_miss_"));

            var foulCues = p.Plan(new[] { new MatchEvent { Type = MatchEventType.Foul } },
                ball, WeatherType.Clear, 0.4f, 0f, 30.0);
            Assert.IsTrue(HasKeyPrefix(foulCues, "SFX/whistle_foul"));
            Assert.IsTrue(HasKeyPrefix(foulCues, "Crowd/crowd_boo_foul"));

            Assert.IsTrue(HasKeyPrefix(p.Plan(new[] { new MatchEvent { Type = MatchEventType.Offside } }, ball, WeatherType.Clear, 0.3f, 0f, 35.0), "SFX/whistle_offside"));
            Assert.IsTrue(HasKeyPrefix(p.Plan(new[] { new MatchEvent { Type = MatchEventType.HalfTime } }, ball, WeatherType.Clear, 0.3f, 0f, 40.0), "SFX/whistle_halftime"));
            Assert.IsTrue(HasKeyPrefix(p.Plan(new[] { new MatchEvent { Type = MatchEventType.FullTime } }, ball, WeatherType.Clear, 0.6f, 0f, 45.0), "SFX/whistle_fulltime"));
        }

        [Test]
        public void BedsAndAmbience_RespondToExcitementWeatherAndCommentaryDucking()
        {
            var p = new MatchAudioPlanner(1u);
            var ball = GroundedBall();

            p.Plan(null, ball, WeatherType.Clear, 0.05f, 0f, 1.0);
            var calmUnducked = p.CurrentMix;
            Assert.Greater(calmUnducked.CalmBedWeight, 0.8f);
            Assert.Less(calmUnducked.TenseBedWeight, 0.1f);
            Assert.AreEqual(0f, calmUnducked.RainAmbienceLevel, 1e-6f);

            p.Plan(null, ball, WeatherType.HeavyRain, 0.90f, 0f, 2.0);
            var tenseRainUnducked = p.CurrentMix;
            Assert.Greater(tenseRainUnducked.TenseBedWeight, 0.9f);
            Assert.Less(tenseRainUnducked.CalmBedWeight, calmUnducked.CalmBedWeight);
            Assert.Greater(tenseRainUnducked.RainAmbienceLevel, 0.8f);
            Assert.Greater(tenseRainUnducked.WindAmbienceLevel, calmUnducked.WindAmbienceLevel);

            p.Plan(null, ball, WeatherType.HeavyRain, 0.90f, 1.0f, 3.0);
            var tenseRainDucked = p.CurrentMix;
            Assert.Less(tenseRainDucked.CrowdBedDuckedVolume, tenseRainUnducked.CrowdBedDuckedVolume);
            Assert.Less(tenseRainDucked.RainAmbienceLevel, tenseRainUnducked.RainAmbienceLevel);
            Assert.Less(tenseRainDucked.WindAmbienceLevel, tenseRainUnducked.WindAmbienceLevel);
        }

        [Test]
        public void UiCues_And_GeneratedWavFiles_MatchOneToOneOnDisk()
        {
            if (!Directory.Exists(AudioResourcesRoot))
                Assert.Ignore("Resources/Audio not present");

            var p = new MatchAudioPlanner(1u);
            var expectedKeys = new List<string>
            {
                "SFX/kick_pass_01", "SFX/kick_pass_02", "SFX/kick_pass_03",
                "SFX/kick_shot_01", "SFX/kick_shot_02", "SFX/kick_shot_03",
                "SFX/kick_power_01", "SFX/kick_power_02",
                "SFX/kick_soft_01", "SFX/kick_soft_02",
                "SFX/kick_header_01", "SFX/kick_header_02",
                "SFX/post_clang_01", "SFX/post_clang_02",
                "SFX/net_swish_01", "SFX/net_swish_02",
                "SFX/gk_catch_01", "SFX/gk_catch_02",
                "SFX/gk_parry_01", "SFX/gk_parry_02",
                "SFX/tackle_slide_01", "SFX/tackle_slide_02",
                "SFX/tackle_stand_01", "SFX/tackle_stand_02",
                "SFX/ball_bounce_grass_01", "SFX/ball_bounce_grass_02",
                "SFX/ball_bounce_wet_01", "SFX/ball_bounce_wet_02",
                "SFX/whistle_kickoff", "SFX/whistle_foul", "SFX/whistle_offside",
                "SFX/whistle_halftime", "SFX/whistle_fulltime",
                "Crowd/crowd_bed_calm", "Crowd/crowd_bed_tense",
                "Crowd/crowd_roar_goal_01", "Crowd/crowd_roar_goal_02",
                "Crowd/crowd_groan_miss_01", "Crowd/crowd_groan_miss_02",
                "Crowd/crowd_applause_01", "Crowd/crowd_applause_02",
                "Crowd/crowd_boo_foul",
                "Crowd/crowd_chant_01", "Crowd/crowd_chant_02",
                "Ambient/ambient_rain", "Ambient/ambient_wind",
            };
            foreach (UiAudioCueType u in Enum.GetValues(typeof(UiAudioCueType)))
            {
                var cmd = p.PlanUi(u, 1.0);
                Assert.AreEqual("Audio/" + cmd.ClipKey, cmd.ResourcesPath);
                expectedKeys.Add(cmd.ClipKey);
            }

            foreach (var key in expectedKeys)
            {
                string wavPath = Path.Combine(AudioResourcesRoot, key + ".wav");
                Assert.IsTrue(File.Exists(wavPath), "Missing WAV file for key: " + wavPath);
            }
        }

        [Test]
        public void Determinism_SameSeedAndEvents_ProducesIdenticalCommands()
        {
            string Run()
            {
                var p = new MatchAudioPlanner(77u);
                var sb = new System.Text.StringBuilder();
                var evs = new[]
                {
                    new MatchEvent { Type = MatchEventType.KickOff },
                    new MatchEvent { Type = MatchEventType.Pass, Speed = 15f, Position = new SimVec3(-10f, 0f, 5f) },
                    new MatchEvent { Type = MatchEventType.Shot, Speed = 26f, Position = new SimVec3(5f, 0f, 35f) },
                    new MatchEvent { Type = MatchEventType.Save, Detail = 0, Speed = 22f, Position = new SimVec3(1f, 1f, 50f) },
                    new MatchEvent { Type = MatchEventType.Goal, Position = new SimVec3(2f, 1f, 52.5f) },
                };
                var ball = GroundedBall(5f, 10f);
                for (int i = 0; i < evs.Length; i++)
                {
                    foreach (var c in p.Plan(new[] { evs[i] }, ball, WeatherType.LightRain, 0.2f * i, 0.1f * i, i * 2.0))
                        sb.Append(c).Append('\n');
                }
                return sb.ToString();
            }
            Assert.AreEqual(Run(), Run());
        }

        [Test]
        public void AdvantageRecall_EmitsFoulWhistle_WhileAdvantageRealized_EmitsApplause()
        {
            var p = new MatchAudioPlanner(19u);
            var ball = GroundedBall(8f, 12f);
            // Foul with Value > 0.5 plays advantage: boo only, no whistle.
            var foulAdv = p.Plan(new[] { new MatchEvent { Type = MatchEventType.Foul, Value = 1f, Position = new SimVec3(8f, 0f, 12f) } },
                ball, WeatherType.Clear, 0.4f, 0f, 2.0);
            Assert.IsFalse(HasKeyPrefix(foulAdv, "SFX/whistle_"), "no whistle when advantage is initially played");

            // Advantage started (Detail == 0): play-on continues with ZERO whistle!
            var started = p.Plan(new[] { new MatchEvent { Type = MatchEventType.Advantage, Detail = 0, Position = new SimVec3(8f, 0f, 12f) } },
                ball, WeatherType.Clear, 0.4f, 0f, 2.5);
            Assert.IsFalse(HasKeyPrefix(started, "SFX/whistle_"), "advantage start (Detail=0) must NOT blow whistle");

            // Advantage recalled (Detail == 2): referee blows whistle_foul immediately!
            var recalled = p.Plan(new[] { new MatchEvent { Type = MatchEventType.Advantage, Detail = 2, Position = new SimVec3(8f, 0f, 12f) } },
                ball, WeatherType.Clear, 0.4f, 0f, 3.5);
            Assert.IsTrue(HasKeyPrefix(recalled, "SFX/whistle_foul"), "recalled advantage (Detail=2) must blow foul whistle");

            // Advantage realized (Detail == 1): crowd applause, no whistle!
            var realized = p.Plan(new[] { new MatchEvent { Type = MatchEventType.Advantage, Detail = 1, Position = new SimVec3(8f, 0f, 24f) } },
                ball, WeatherType.Clear, 0.6f, 0f, 6.0);
            Assert.IsFalse(HasKeyPrefix(realized, "SFX/whistle_"), "realized advantage (Detail=1) must not blow whistle");
        }

        [Test]
        public void BroadcastScreenPan_FarTouchlineAtScreenCentre_PansToZero()
        {
            var p = new MatchAudioPlanner(23u);
            p.UseBroadcastScreenPan = true;
            p.CameraFocusZ = 14f;
            p.VisibleHalfWidth = 26f;
            // Far touchline (X = -34 m) directly at screen centre (Z = CameraFocusZ) MUST pan to 0.0!
            Assert.AreEqual(0f, p.ComputeBroadcastPan(new SimVec3(-34f, 0f, 14f)), 1e-5f);
            Assert.AreEqual(0f, p.ComputeBroadcastPan(new SimVec3(34f, 0f, 14f)), 1e-5f);
            // Screen-right (+Z) pans positive, screen-left (-Z) pans negative, both clamped cleanly to [-0.55, +0.55].
            Assert.AreEqual(0.55f, p.ComputeBroadcastPan(new SimVec3(-30f, 0f, 48f)), 1e-5f);
            Assert.AreEqual(-0.55f, p.ComputeBroadcastPan(new SimVec3(30f, 0f, -20f)), 1e-5f);
        }
    }
}
