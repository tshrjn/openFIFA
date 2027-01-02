// SPDX-License-Identifier: AGPL-3.0-or-later
using NUnit.Framework;
using OpenFifa.Core;

namespace OpenFifa.Tests.Editor
{
    [Category("FID_CONTROLS")]
    public class HandheldSimulationTests
    {
        [Test]
        public void Parse_NoFlags_IsInactive()
        {
            var s = HandheldSimulation.Parse(new[] { "player", "-spUiShowcase" });
            Assert.IsFalse(s.Active);
            Assert.AreEqual(0f, s.SafeInsetX);
        }

        [Test]
        public void Parse_NullArgs_IsInactive() => Assert.IsFalse(HandheldSimulation.Parse(null).Active);

        [Test]
        public void Parse_DpiAndInset_AreRead()
        {
            var s = HandheldSimulation.Parse(new[] { "-simHandheldDpi", "460", "-simSafeInsetX", "177" });
            Assert.IsTrue(s.Active);
            Assert.AreEqual(460f, s.Dpi, 1e-4f);
            Assert.AreEqual(177f, s.SafeInsetX, 1e-4f);
        }

        [Test]
        public void Parse_InsetWithoutDpi_IsIgnored()
        {
            var s = HandheldSimulation.Parse(new[] { "-simSafeInsetX", "177" });
            Assert.IsFalse(s.Active);
            Assert.AreEqual(0f, s.SafeInsetX);
        }

        [Test]
        public void Parse_BadOrMissingValues_AreInactive()
        {
            Assert.IsFalse(HandheldSimulation.Parse(new[] { "-simHandheldDpi", "abc" }).Active);
            Assert.IsFalse(HandheldSimulation.Parse(new[] { "-simHandheldDpi", "-5" }).Active);
            Assert.IsFalse(HandheldSimulation.Parse(new[] { "-simHandheldDpi" }).Active);
        }

        [Test]
        public void SafeX_Iphone16_InsetsBothSides()
        {
            HandheldSimulation.SafeX(2556f, 177f, out float x, out float w);
            Assert.AreEqual(177f, x, 1e-4f);
            Assert.AreEqual(2202f, w, 1e-4f);
        }

        [Test]
        public void SafeX_HugeInset_IsClampedToAQuarter()
        {
            HandheldSimulation.SafeX(1000f, 900f, out float x, out float w);
            Assert.AreEqual(250f, x, 1e-4f);
            Assert.AreEqual(500f, w, 1e-4f);
        }

        [Test]
        public void SimulatedIphone16_GivesTheMenuFactor()
        {
            var s = HandheldSimulation.Parse(new[] { "-simHandheldDpi", "460", "-simSafeInsetX", "177" });
            HandheldSimulation.SafeX(2556f, s.SafeInsetX, out _, out float w);
            Assert.AreEqual(HudScale.MaxScale, MenuScale.ForScreen(2556, 1179, s.Dpi, s.Active, w), 1e-4f);
        }
    }
}
