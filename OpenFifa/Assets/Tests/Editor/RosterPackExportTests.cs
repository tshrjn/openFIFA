using System.IO;
using NUnit.Framework;
using OpenFifa.Core;
using OpenFifa.Editor;

namespace OpenFifa.Tests.Editor
{
    [TestFixture]
    [Category("RosterPackExport")]
    public class RosterPackExportTests
    {
        private string _root;

        [SetUp]
        public void SetUp()
        {
            _root = Path.Combine(Path.GetTempPath(), "rosterpack-" + System.Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(_root, "Rosters", "Packs"));
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, true);
        }

        /// <summary>Copies the real shipped roster files into the fake export folder.</summary>
        private void CopyShippedRosters()
        {
            var src = Path.Combine(RosterTestData.StreamingAssets, "Rosters");
            File.Copy(Path.Combine(src, "default_league.json"), Path.Combine(_root, "Rosters", "default_league.json"));
            foreach (var pack in Directory.GetFiles(Path.Combine(src, "Packs"), "*.roster.json"))
            {
                File.Copy(pack, Path.Combine(_root, "Rosters", "Packs", Path.GetFileName(pack)));
            }
        }

        [TestCase(null, false)]
        [TestCase("", false)]
        [TestCase("include", false)]
        [TestCase(" Exclude ", true)]
        public void TryParseExclude_KnownValues_Parse(string value, bool expected)
        {
            Assert.IsTrue(RosterPackExport.TryParseExclude(value, out var exclude));
            Assert.AreEqual(expected, exclude);
        }

        [Test]
        public void TryParseExclude_UnknownValue_ReturnsFalse()
        {
            Assert.IsFalse(RosterPackExport.TryParseExclude("none", out _));
        }

        [Test]
        public void StripPacks_ShippedRosters_FictionalLeagueBecomesTheOnlyLeague()
        {
            CopyShippedRosters();
            int packsBefore = Directory.GetFiles(Path.Combine(_root, "Rosters", "Packs"), "*.roster.json").Length;

            var removed = RosterPackExport.StripPacks(_root, out var error);

            Assert.IsNull(error, error);
            Assert.AreEqual(packsBefore, removed);
            Assert.IsFalse(Directory.Exists(Path.Combine(_root, "Rosters", "Packs")));
            var problems = new System.Collections.Generic.List<string>();
            var leagues = RosterMatchBuilder.LoadLeagues(_root, null, problems);
            Assert.AreEqual(1, leagues.Count, string.Join("; ", problems));
            Assert.AreEqual("opd", leagues[0].Id, "the fictional league must be the default");
        }

        [Test]
        public void StripPacks_NoFictionalLeague_RefusesAndKeepsPacks()
        {
            File.WriteAllText(Path.Combine(_root, "Rosters", "Packs", "x.roster.json"), "{}");

            var removed = RosterPackExport.StripPacks(_root, out var error);

            Assert.AreEqual(-1, removed);
            Assert.IsNotNull(error);
            Assert.IsTrue(File.Exists(Path.Combine(_root, "Rosters", "Packs", "x.roster.json")));
        }

        /// <summary>Copies the shipped commentary index and creates an empty .ogg per clip, like tools/commentary/fetch_clips.sh.</summary>
        private CommentaryAudioIndex CopyShippedCommentary()
        {
            var lang = Path.Combine(_root, "Commentary", "audio", "en");
            Directory.CreateDirectory(lang);
            File.Copy(Path.Combine(RosterTestData.StreamingAssets, "Commentary", "audio", "en", "index.json"), Path.Combine(lang, "index.json"));
            var index = ReadIndex();
            foreach (var voice in Voices)
            {
                Directory.CreateDirectory(Path.Combine(lang, CommentaryAudioIndex.VoiceFolder(voice)));
                foreach (var id in index.ClipIds(voice))
                {
                    File.WriteAllBytes(Path.Combine(lang, CommentaryAudioIndex.RelativePath(voice, id)), new byte[0]);
                }
            }
            return index;
        }

        private static readonly CommentaryVoice[] Voices =
            { CommentaryVoice.PlayByPlay, CommentaryVoice.Analyst, CommentaryVoice.StadiumPA };

        private CommentaryAudioIndex ReadIndex()
        {
            var index = CommentaryAudioIndex.Parse(File.ReadAllText(Path.Combine(_root, "Commentary", "audio", "en", "index.json")), out var error);
            Assert.IsNotNull(index, error);
            return index;
        }

        private bool ClipExists(CommentaryVoice voice, string id) =>
            File.Exists(Path.Combine(_root, "Commentary", "audio", "en", CommentaryAudioIndex.RelativePath(voice, id)));

        [Test]
        public void StripPackNameClips_ShippedCommentary_KeepsOnlyFictionalNames()
        {
            CopyShippedRosters();
            var before = CopyShippedCommentary();
            var problems = new System.Collections.Generic.List<string>();
            var leagues = RosterMatchBuilder.LoadLeagues(_root, null, problems);
            Assert.AreEqual(2, leagues.Count, string.Join("; ", problems));

            var removed = RosterPackExport.StripPackNameClips(_root, out var error);

            Assert.IsNull(error, error);
            var after = ReadIndex();
            Assert.Greater(removed, 0);
            Assert.AreEqual(before.Count - after.Count, removed);
            Assert.AreEqual(before.SampleRate, after.SampleRate);
            foreach (var league in leagues)
            {
                bool fictional = league.Id == "opd";
                foreach (var club in league.Clubs)
                {
                    var teamClip = CommentaryClip.TeamClipId(club.Name, CommentaryIntonation.Excited);
                    Assert.AreEqual(fictional, after.Has(CommentaryVoice.PlayByPlay, teamClip), teamClip);
                    Assert.AreEqual(fictional, ClipExists(CommentaryVoice.Analyst, teamClip), teamClip);
                    foreach (var player in club.Players)
                    {
                        var nameClip = CommentaryClip.NameClipId(player.KnownAs, CommentaryIntonation.Neutral);
                        Assert.AreEqual(fictional, after.Has(CommentaryVoice.PlayByPlay, nameClip), nameClip);
                        Assert.AreEqual(fictional, ClipExists(CommentaryVoice.PlayByPlay, nameClip), nameClip);
                    }
                }
            }
            foreach (var voice in Voices)
            {
                foreach (var id in before.ClipIds(voice))
                {
                    if (id.StartsWith("line.")) Assert.IsTrue(after.Has(voice, id) && ClipExists(voice, id), id);
                    if (after.Has(voice, id)) Assert.AreEqual(before.Duration(voice, id), after.Duration(voice, id), id);
                    Assert.AreEqual(after.Has(voice, id), ClipExists(voice, id), "index and files must agree: " + id);
                }
            }
        }

        [Test]
        public void StripPackNameClips_IndexWithoutClips_StillStripsTheNames()
        {
            CopyShippedRosters();
            var before = CopyShippedCommentary();
            foreach (var ogg in Directory.GetFiles(_root, "*.ogg", SearchOption.AllDirectories)) File.Delete(ogg);

            var removed = RosterPackExport.StripPackNameClips(_root, out var error);

            Assert.IsNull(error, error);
            Assert.AreEqual(before.Count - ReadIndex().Count, removed);
            Assert.AreEqual(0, RosterPackExport.StripPackNameClips(_root, out _), "a second run has nothing left to remove");
        }

        [TestCase("name.some_real_player.excited")]
        [TestCase("stadium.some_real_ground.neutral", TestName = "StripPackNameClips_NewKindOfNameClip_IsStillDeleted")]
        public void StripPackNameClips_ClipMissingFromIndex_IsStillDeleted(string clipId)
        {
            CopyShippedRosters();
            CopyShippedCommentary();
            RosterPackExport.StripPackNameClips(_root, out _);
            var stray = Path.Combine(_root, "Commentary", "audio", "en", "lead", clipId + ".ogg");
            File.WriteAllBytes(stray, new byte[0]);

            Assert.AreEqual(1, RosterPackExport.StripPackNameClips(_root, out var error), error);
            Assert.IsFalse(File.Exists(stray));
        }

        [Test]
        public void StripPackNameClips_NoCommentaryAudio_RemovesNothing()
        {
            CopyShippedRosters();
            Assert.AreEqual(0, RosterPackExport.StripPackNameClips(_root, out var error));
            Assert.IsNull(error, error);
        }

        [Test]
        public void StripPackNameClips_NoFictionalLeague_FailsAndKeepsClips()
        {
            var before = CopyShippedCommentary();

            Assert.AreEqual(-1, RosterPackExport.StripPackNameClips(_root, out var error));
            Assert.IsNotNull(error);
            Assert.AreEqual(before.Count, ReadIndex().Count);
        }

        [Test]
        public void StripPackNameClips_BrokenIndex_Fails()
        {
            CopyShippedRosters();
            CopyShippedCommentary();
            File.WriteAllText(Path.Combine(_root, "Commentary", "audio", "en", "index.json"), "{\"voices\": 1}");

            Assert.AreEqual(-1, RosterPackExport.StripPackNameClips(_root, out var error));
            StringAssert.Contains("voices", error);
        }

        [Test]
        public void StripPacks_MissingRoot_Fails()
        {
            Assert.AreEqual(-1, RosterPackExport.StripPacks(Path.Combine(_root, "nope"), out var error));
            Assert.IsNotNull(error);
        }

        [Test]
        public void IosDevicesOption_ParsesIpadAndUniversal()
        {
            Assert.IsTrue(IosBuild.TryParseUniversal("", out var u) && !u);
            Assert.IsTrue(IosBuild.TryParseUniversal("ipad", out u) && !u);
            Assert.IsTrue(IosBuild.TryParseUniversal(" Universal ", out u) && u);
            Assert.IsFalse(IosBuild.TryParseUniversal("iphone", out _));
        }

        [Test]
        public void IosDevicesOption_UniversalTargetsIphoneAndIpadInXcode()
        {
            Assert.AreEqual("2", IosBuild.TargetedDeviceFamily(false));
            Assert.AreEqual("1,2", IosBuild.TargetedDeviceFamily(true));
        }
    }
}
