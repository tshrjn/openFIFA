using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using OpenFifa.Core;

namespace OpenFifa.Tests.Editor
{
    [TestFixture]
    [Category("FID_COMMENTARY")]
    public class BroadcastExpansionTests
    {
        private static CommentaryLineBank Shipped()
        {
            var bank = CommentaryLineBank.Load(File.ReadAllText(RosterTestData.LinesPath), out var errors);
            Assert.IsNotNull(bank, string.Join("\n", errors.ToArray()));
            return bank;
        }

        private static string[] Names()
        {
            var n = new string[MatchSimState.PlayerCount];
            for (int i = 0; i < n.Length; i++) n[i] = "Player" + i;
            return n;
        }

        [Test]
        public void Adapter_SkillMove_And_PowerShot_MapCorrectly()
        {
            var sim = new MatchSim(new MatchSimConfig(), MatchSetup.CreateDefault(1));
            var adapter = new SimCommentaryAdapter(sim, Names(), null, new[] { "Homeside", "Awayside" });

            var skill = adapter.Convert(new List<MatchEvent>
            {
                new MatchEvent { Type = MatchEventType.SkillMove, PlayerId = 8, Team = SimTeam.Home, Value = 0.8f }
            }, 5.0);
            Assert.AreEqual(1, skill.Count);
            Assert.AreEqual(CommentaryEventType.SkillMove, skill[0].Type);
            Assert.AreEqual("Player8", skill[0].PlayerName);

            var power = adapter.Convert(new List<MatchEvent>
            {
                new MatchEvent { Type = MatchEventType.Shot, PlayerId = 9, Team = SimTeam.Home, Speed = 28.5f, Position = new SimVec3(0f, 0.2f, 26f), Value = 0.2f }
            }, 6.0);
            Assert.AreEqual(1, power.Count);
            Assert.AreEqual(CommentaryEventType.PowerShot, power[0].Type);

            var normalShot = adapter.Convert(new List<MatchEvent>
            {
                new MatchEvent { Type = MatchEventType.Shot, PlayerId = 9, Team = SimTeam.Home, Speed = 18.0f, Position = new SimVec3(0f, 0.2f, 36f), Value = 0.35f }
            }, 10.0);
            Assert.AreEqual(1, normalShot.Count);
            Assert.AreEqual(CommentaryEventType.ShotTaken, normalShot[0].Type);
        }

        [Test]
        public void AdapterAndEngine_EmitPreMatchIntro_And_EmitTacticShift_WorkWithoutModifyingMatchEventType()
        {
            var sim = new MatchSim(new MatchSimConfig(), MatchSetup.CreateDefault(1));
            var adapter = new SimCommentaryAdapter(sim, Names(), null, new[] { "Homeside", "Awayside" });
            var engine = new CommentaryEngine(Shipped(), new CommentaryConfig { AnalystChance = 0, LullSeconds = 0 }, 3u);

            var introEv = adapter.EmitPreMatchIntro(0.5);
            Assert.AreEqual(CommentaryEventType.PreMatchIntro, introEv.Type);
            var introCues = engine.Push(introEv);
            Assert.AreEqual(1, introCues.Count);
            Assert.AreEqual("pre_match_intro", introCues[0].Utterance.Category.Id);

            // Direct engine helpers
            var directIntro = new CommentaryEngine(Shipped(), new CommentaryConfig { AnalystChance = 0, LullSeconds = 0 }, 5u);
            var directCues = directIntro.EmitPreMatchIntro(0.5, 0, "Homeside");
            Assert.AreEqual(1, directCues.Count);
            Assert.AreEqual(CommentaryEventType.PreMatchIntro, directCues[0].Utterance.Category.Event);

            engine.Push(new CommentaryEvent { Type = CommentaryEventType.KickOff, Time = 10.0, TeamName = "Homeside" });
            var tacticEv = adapter.EmitTacticShift(SimTeam.Away, 25.0);
            Assert.AreEqual(CommentaryEventType.TacticShift, tacticEv.Type);
            var tacticCues = engine.Push(tacticEv);
            Assert.AreEqual(1, tacticCues.Count);
            Assert.AreEqual("tactic_shift", tacticCues[0].Utterance.Category.Id);

            var directTactic = directIntro.EmitTacticShift(30.0, 1, "Awayside", 35, 1, 0);
            Assert.AreEqual(1, directTactic.Count);
            Assert.AreEqual(CommentaryEventType.TacticShift, directTactic[0].Utterance.Category.Event);
        }

        [Test]
        public void LineBank_StadiumPA_RejectsTokens_And_HasAllFiveCategories()
        {
            var bank = Shipped();
            Assert.GreaterOrEqual(bank.LineCount, 1038, "Expected 220+ lines added over baseline 818");

            foreach (var paId in new[] { "pa_goal", "pa_halftime", "pa_added_time", "pa_yellow_card", "pa_red_card" })
            {
                var cat = bank.Find(paId);
                Assert.IsNotNull(cat, "Missing PA category: " + paId);
                Assert.AreEqual(CommentaryVoice.StadiumPA, cat.Voice, paId);
                Assert.GreaterOrEqual(cat.Lines.Count, 10, paId);
                Assert.LessOrEqual(cat.Lines.Count, 20, paId);
            }

            const string badPa = "{\"format\":\"openfootball-commentary-lines\",\"schemaVersion\":1,\"categories\":[" +
                "{\"id\":\"pa_bad\",\"event\":\"Goal\",\"voice\":\"pa\",\"lines\":[\"{name} scores!\"]}]}";
            Assert.IsNull(CommentaryLineBank.Load(badPa, out var errors));
            Assert.Greater(errors.Count, 0);
        }

        [Test]
        public void Engine_StadiumPA_PicksClipsWithoutInterferingWithLeadOrAnalystVoices()
        {
            var engine = new CommentaryEngine(Shipped(), new CommentaryConfig { AnalystChance = 1, LullSeconds = 0 }, 13u);
            var goalCues = engine.Push(new CommentaryEvent
            {
                Type = CommentaryEventType.Goal, Time = 20.0, Minute = 18, HomeScore = 1, AwayScore = 0,
                PlayerName = "Okafor", PlayerId = "p9", TeamName = "Homeside", CrowdIntensity = 0.9f
            });
            foreach (var cue in goalCues)
                Assert.AreNotEqual(CommentaryVoice.StadiumPA, cue.Utterance.Voice);

            var seen = new HashSet<string>();
            for (int i = 0; i < 12; i++)
            {
                Assert.IsTrue(engine.TryPickStadiumPa("pa_goal", 22.0 + i * 5.0, out var clip, out double dur));
                Assert.AreEqual(CommentaryVoice.StadiumPA, clip.Voice);
                Assert.Greater(dur, 0.4);
                Assert.IsTrue(seen.Add(clip.ClipId), "PA clip repeated before exhausting bank: " + clip.ClipId);
            }

            foreach (var paId in new[] { "pa_halftime", "pa_added_time", "pa_yellow_card", "pa_red_card" })
            {
                Assert.IsTrue(engine.TryPickStadiumPa(paId, 100.0, out var clip, out _), paId);
                Assert.IsTrue(clip.ClipId.StartsWith("line." + paId + "."), clip.ClipId);
            }
        }

        [Test]
        public void AudioIndex_Parse_SupportsOptionalPaVoice()
        {
            const string json = "{\"format\": \"openfootball-commentary-audio\", \"schemaVersion\": 1, \"sampleRate\": 24000, \"voices\": {" +
                "\"lead\": {\"line.goal.open_play.01\": [1.25, \"abc\"]}," +
                "\"analyst\": {\"line.analyst.save.01\": [2.5, \"123\"]}," +
                "\"pa\": {\"line.pa_goal.01\": [2.1, \"xyz\"]}}}";
            var idx = CommentaryAudioIndex.Parse(json, out var error);
            Assert.IsNotNull(idx, error);
            Assert.AreEqual(3, idx.Count);
            Assert.AreEqual(1, idx.CountFor(CommentaryVoice.StadiumPA));
            Assert.IsTrue(idx.Has(CommentaryVoice.StadiumPA, "line.pa_goal.01"));
            Assert.AreEqual(2.1, idx.Duration(CommentaryVoice.StadiumPA, "line.pa_goal.01"), 1e-9);
            Assert.AreEqual("pa/line.pa_goal.01.ogg", CommentaryAudioIndex.RelativePath(CommentaryVoice.StadiumPA, "line.pa_goal.01"));
        }

        [Test]
        public void ShippedAudioIndex_WhenPresent_CoversAllExpandedAndPaClips()
        {
            string path = Path.Combine(RosterTestData.StreamingAssets, "Commentary", "audio", "en", "index.json");
            if (!File.Exists(path)) Assert.Ignore("no rendered audio in this checkout");
            var idx = CommentaryAudioIndex.Parse(File.ReadAllText(path), out var error);
            Assert.IsNotNull(idx, error);
            Assert.GreaterOrEqual(idx.CountFor(CommentaryVoice.StadiumPA), 52);

            var bank = Shipped();
            var missing = new List<string>();
            foreach (var cat in bank.Categories)
            {
                foreach (var line in cat.Lines)
                {
                    if (line.NameOnly) continue;
                    if (!idx.Has(cat.Voice, line.ClipId))
                        missing.Add(cat.Voice + "/" + line.ClipId);
                }
            }
            Assert.IsEmpty(missing, "missing rendered clips: " + string.Join(", ", missing.ToArray()));
        }
    }
}
