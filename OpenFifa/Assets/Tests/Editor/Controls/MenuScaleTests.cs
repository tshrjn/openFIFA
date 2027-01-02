// SPDX-License-Identifier: AGPL-3.0-or-later
using NUnit.Framework;
using OpenFifa.Core;

namespace OpenFifa.Tests.Editor
{
    [Category("FID_CONTROLS")]
    public class MenuScaleTests
    {
        // Landscape pixel sizes, the DPI Unity reports on device, and the landscape safe-area width in pixels.
        [Test] public void Ipad11_KeepsDesignSize() => Assert.AreEqual(1f, MenuScale.ForScreen(2360, 1640, 264f, true, 2360f), 1e-4f);
        [Test] public void IpadMini_KeepsDesignSize() => Assert.AreEqual(1f, MenuScale.ForScreen(2266, 1488, 326f, true, 2266f), 1e-4f);
        [Test] public void Desktop_KeepsDesignSize() => Assert.AreEqual(1f, MenuScale.ForScreen(1280, 600, 220f, false, 1280f), 1e-4f);
        [Test] public void UnknownDpi_KeepsDesignSize() => Assert.AreEqual(1f, MenuScale.ForScreen(2556, 1179, 0f, true, 2202f), 1e-4f);

        [Test]
        public void Iphone16_UsesHudFactor()
        {
            // Safe width 2556 - 2 x 177 px: 2202 x 720 / (920 x 1179) = 1.462, above the HUD cap.
            Assert.AreEqual(HudScale.MaxScale, MenuScale.ForScreen(2556, 1179, 460f, true, 2202f), 1e-4f);
        }

        [Test]
        public void IphoneSe_IsCappedByWidth()
        {
            // 16:9 with no notch: 1334 x 720 / (920 x 750) = 1.392, below the HUD's 1.45.
            float s = MenuScale.ForScreen(1334, 750, 326f, true, 1334f);
            Assert.AreEqual(1334f * 720f / (920f * 750f), s, 1e-4f);
            Assert.Less(s, HudScale.MaxScale);
        }

        [TestCase(1334, 750, 326f, 1334f, TestName = "WidestPanel_IphoneSe_FitsSafeWidth")]
        [TestCase(2556, 1179, 460f, 2202f, TestName = "WidestPanel_Iphone16_FitsSafeWidth")]
        [TestCase(2340, 1080, 476f, 2040f, TestName = "WidestPanel_Iphone13Mini_FitsSafeWidth")]
        [TestCase(2796, 1290, 460f, 2442f, TestName = "WidestPanel_Iphone15ProMax_FitsSafeWidth")]
        public void WidestPanel_FitsBetweenSafeAreaEdges(int w, int h, float dpi, float safeW)
        {
            float s = MenuScale.ForScreen(w, h, dpi, true, safeW);
            Assert.GreaterOrEqual(MenuScale.CanvasWidth(safeW, h, s), MenuScale.MinContentWidth - 0.01f,
                $"scale {s}: safe width {MenuScale.CanvasWidth(safeW, h, s)} units");
        }

        [Test]
        public void Iphone16_MenuTextBecomesLarger()
        {
            // iPhone 16 landscape is 393 pt tall. 14-unit menu text on a 720-unit canvas is ~7.6 pt; scaled it is ~11 pt.
            float refH = HudScale.ReferenceHeight(MenuScale.DesignHeight, MenuScale.ForScreen(2556, 1179, 460f, true, 2202f));
            Assert.GreaterOrEqual(14f * 393f / refH, 11f);
        }

        [Test] public void SafeWidthUnknown_UsesFullWidth() =>
            Assert.AreEqual(MenuScale.ForScreen(1334, 750, 326f, true, 1334f), MenuScale.ForScreen(1334, 750, 326f, true, 0f), 1e-4f);

        [Test] public void ContentHeight_AtDesignSize_FollowsViewport() => Assert.AreEqual(700f, MenuScale.ContentHeight(700f, 1f), 1e-4f);
        [Test] public void ContentHeight_Enlarged_KeepsDesignHeight() => Assert.AreEqual(720f, MenuScale.ContentHeight(480f, 1.45f), 1e-4f);
        [Test] public void ContentHeight_Enlarged_NeverShorterThanViewport() => Assert.AreEqual(800f, MenuScale.ContentHeight(800f, 1.2f), 1e-4f);

        [Test] public void Reveal_VisibleItem_KeepsOffset() => Assert.AreEqual(100f, MenuScale.RevealOffset(100f, 480f, 720f, 200f, 260f, 12f), 1e-4f);
        [Test] public void Reveal_ItemBelow_ScrollsDown() => Assert.AreEqual(240f - 0f, MenuScale.RevealOffset(0f, 480f, 720f, 650f, 708f, 12f), 1e-4f);
        [Test] public void Reveal_ItemAbove_ScrollsUp() => Assert.AreEqual(38f, MenuScale.RevealOffset(200f, 480f, 720f, 50f, 90f, 12f), 1e-4f);
        [Test] public void Reveal_NearTop_ClampsToZero() => Assert.AreEqual(0f, MenuScale.RevealOffset(200f, 480f, 720f, 4f, 40f, 12f), 1e-4f);
        [Test] public void Reveal_TallItem_AlignsTop() => Assert.AreEqual(88f, MenuScale.RevealOffset(0f, 480f, 720f, 100f, 600f, 12f), 1e-4f);
        [Test] public void Reveal_NoScrollRange_StaysAtZero() => Assert.AreEqual(0f, MenuScale.RevealOffset(0f, 720f, 720f, 650f, 708f, 12f), 1e-4f);
    }
}
