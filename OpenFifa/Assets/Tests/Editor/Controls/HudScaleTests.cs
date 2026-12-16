using NUnit.Framework;
using OpenFifa.Core;

namespace OpenFifa.Tests.Editor
{
    public class HudScaleTests
    {
        // Landscape pixel sizes and the DPI Unity reports on device.
        [Test] public void Iphone16_ScalesToMax() => Assert.AreEqual(HudScale.MaxScale, HudScale.ForScreen(2556, 1179, 460f, true), 1e-4f);
        [Test] public void IphoneSe_ScalesToMax() => Assert.AreEqual(HudScale.MaxScale, HudScale.ForScreen(1334, 750, 326f, true), 1e-4f);
        [Test] public void IpadMini_KeepsDesignSize() => Assert.AreEqual(1f, HudScale.ForScreen(2266, 1488, 326f, true), 1e-4f);
        [Test] public void Ipad11_KeepsDesignSize() => Assert.AreEqual(1f, HudScale.ForScreen(2360, 1640, 264f, true), 1e-4f);
        [Test] public void Desktop_NeverScales() => Assert.AreEqual(1f, HudScale.ForScreen(1280, 600, 220f, false), 1e-4f);
        [Test] public void UnknownDpi_NeverScales() => Assert.AreEqual(1f, HudScale.ForScreen(2556, 1179, 0f, true), 1e-4f);
        [Test] public void PortraitAndLandscape_Match() =>
            Assert.AreEqual(HudScale.ForScreen(2556, 1179, 460f, true), HudScale.ForScreen(1179, 2556, 460f, true), 1e-4f);

        [Test]
        public void InBetweenScreen_ScalesPartially()
        {
            // 3.5 in short side -> 4.0 / 3.5 = 1.143.
            float s = HudScale.ForScreen(1400, 1050, 300f, true);
            Assert.AreEqual(4f / 3.5f, s, 1e-4f);
        }

        [Test]
        public void Iphone16_SmallestHudTextBecomesReadable()
        {
            // iPhone 16 landscape is 393 pt tall. 11-unit text on a 720-unit canvas is ~6 pt; with the scale it is >= 9 pt.
            float refH = HudScale.ReferenceHeight(720f, HudScale.ForScreen(2556, 1179, 460f, true));
            Assert.GreaterOrEqual(11f * 393f / refH, 9f);
        }

        [Test] public void ReferenceHeight_UnscaledIsBase() => Assert.AreEqual(720f, HudScale.ReferenceHeight(720f, 1f), 1e-4f);
    }
}
