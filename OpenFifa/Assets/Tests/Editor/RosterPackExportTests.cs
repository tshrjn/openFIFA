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
