// SPDX-License-Identifier: AGPL-3.0-or-later
using NUnit.Framework;
using OpenFifa.Core;
using OpenFifa.Gameplay.SinglePlayer;
using OpenFifa.Gameplay.SinglePlayer.UI;

namespace OpenFifa.Tests.Editor
{
    [Category("FID_CONTROLS")]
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
            // iPhone 16 landscape is 393 pt tall. 11-unit text on a 720-unit canvas is ~6 pt; with the scale it is ~8.7 pt.
            float refH = HudScale.ReferenceHeight(720f, HudScale.ForScreen(2556, 1179, 460f, true));
            Assert.GreaterOrEqual(11f * 393f / refH, 8.5f);
        }

        [TestCase(1334, 750, 326f, 0f, TestName = "BottomRow_IphoneSe_Fits")]
        [TestCase(2556, 1179, 460f, 177f, TestName = "BottomRow_Iphone16_FitsInsideSafeArea")]
        [TestCase(2340, 1080, 476f, 150f, TestName = "BottomRow_Iphone13Mini_FitsInsideSafeArea")]
        public void BottomRow_OnPhone_Fits(int widthPx, int heightPx, float dpi, float sideInsetPx)
        {
            // Offside plate and nameplate sit bottom-left, the radar bottom-centre, all inside the safe area.
            float scale = HudScale.ForScreen(widthPx, heightPx, dpi, true);
            float canvasH = HudScale.ReferenceHeight(SinglePlayerHudCanvas.RefHeight, scale);
            float safeW = canvasH * (widthPx - 2f * sideInsetPx) / heightPx;
            float radarLeft = (safeW - SinglePlayerHudCanvas.RadarWidth / scale) * 0.5f; // the radar keeps its design size on screen
            Assert.Greater(radarLeft, SinglePlayerHudCanvas.SideInset + SinglePlayerOffsideBanner.Width,
                $"Offside plate overlaps the radar: safe area {safeW:F0}x{canvasH:F0}");
            Assert.Greater(radarLeft, SinglePlayerHudCanvas.SideInset + SinglePlayerHudCanvas.PanelWidth, "Nameplate overlaps the radar");
        }

        // The broadcast overlay canvas is not enlarged, so its plates must move down with the scaled scorebug and advantage pill.
        [TestCase(1f)]
        [TestCase(1.2f)]
        [TestCase(HudScale.MaxScale)]
        public void OverlayOffsetBelow_ScorebugAndAdvantagePill_StaysClear(float scale)
        {
            foreach (float bottom in new[] { SinglePlayerHudCanvas.ScorebugBottom, SinglePlayerHudCanvas.AdvantageBottom })
            {
                float top = HudScale.OverlayOffsetBelow(bottom, scale, EaFcBroadcastOverlays.BelowScorebugGap);
                Assert.Greater(top, bottom * scale + 5f, $"Plate at {top:F1} covers the HUD element ending at {bottom * scale:F1}");
            }
        }

        [Test]
        public void OverlayOffsetBelow_Unscaled_IsTheDesignPosition() => Assert.AreEqual(64f,
            HudScale.OverlayOffsetBelow(SinglePlayerHudCanvas.ScorebugBottom, 1f, EaFcBroadcastOverlays.BelowScorebugGap), 1e-4f);

        private const float SubBottom = SinglePlayerHudCanvas.SubtitleBottom;
        private const float SubTop = SubBottom + SinglePlayerHudCanvas.SubtitleHeight, SubW = SinglePlayerHudCanvas.SubtitleWidth, Gap = SinglePlayerHudCanvas.SubtitleGap;

        private static void AssertClear(float width, float canvasH, TouchLayout layout, float bandBottom = SubBottom, float bandTop = SubTop)
        {
            float canvasW = layout.Aspect * canvasH, left = (canvasW - width) * 0.5f, right = left + width;
            foreach (var b in layout.Buttons)
            {
                // Disc vs rectangle: nearest point of the subtitle rect to the disc centre.
                float cx = b.Center.X * canvasW, cy = b.Center.Y * canvasH, r = b.Radius * canvasH;
                float nx = System.Math.Max(left, System.Math.Min(cx, right)), ny = System.Math.Max(bandBottom, System.Math.Min(cy, bandTop));
                float d2 = (cx - nx) * (cx - nx) + (cy - ny) * (cy - ny);
                Assert.GreaterOrEqual(d2, r * r - 1e-3f, $"Subtitle {left:F0}..{right:F0} runs under {b.Slot} at ({cx:F0},{cy:F0}) r {r:F0}");
            }
        }

        [Test]
        public void Subtitle_IphoneSeAtMaxScale_ShrinksClearOfButtons()
        {
            float canvasH = HudScale.ReferenceHeight(720f, HudScale.MaxScale);
            var layout = TouchLayout.ForAspect(1334f / 750f);
            float w = HudScale.CentredWidthClearOfButtons(SubW, SubBottom, SubTop, canvasH, layout, Gap);
            Assert.Less(w, SubW);
            Assert.Greater(w, 300f, "Subtitle collapsed");
            AssertClear(w, canvasH, layout);
            AssertClear(HudScale.CentredWidthClearOfButtons(SubW, SubBottom, SubTop, canvasH, TouchLayout.ForAspect(1334f / 750f, true), Gap),
                canvasH, TouchLayout.ForAspect(1334f / 750f, true));
        }

        [Test]
        public void Subtitle_IpadAtDesignSize_StaysClearOfButtons()
        {
            // At 720 units the 4:3 subtitle already clipped the Primary button's top edge (131 vs 137), so it narrows too.
            foreach (var layout in new[] { TouchLayout.IPad4x3(), TouchLayout.IPad3x2() })
            {
                float w = HudScale.CentredWidthClearOfButtons(SubW, SubBottom, SubTop, 720f, layout, Gap);
                Assert.Greater(w, 350f, $"Subtitle collapsed at aspect {layout.Aspect}");
                AssertClear(w, 720f, layout);
            }
        }

        // Real safe areas: the buttons sit inside it (TouchLayout.ForScreen) and it lifts the subtitle's band by the bottom inset.
        [TestCase(2732, 2048, 264f, 0f, 40f, false, TestName = "Subtitle_Ipad13SafeArea_StaysClearAndReadable")]
        [TestCase(2556, 1179, 460f, 177f, 63f, false, TestName = "Subtitle_Iphone16SafeArea_StaysClearAndReadable")]
        [TestCase(2556, 1179, 460f, 177f, 63f, true, TestName = "Subtitle_Iphone16SafeAreaLeftHanded_StaysClearAndReadable")]
        public void Subtitle_InSafeArea_StaysClearAndReadable(int w, int h, float dpi, float side, float bottom, bool leftHanded)
        {
            float canvasH = HudScale.ReferenceHeight(SinglePlayerHudCanvas.RefHeight, HudScale.ForScreen(w, h, dpi, true));
            float lift = bottom / h * canvasH;
            var layout = TouchLayout.ForScreen(w, h, side, bottom, w - 2f * side, h - bottom, leftHanded);
            float width = HudScale.CentredWidthClearOfButtons(SubW, SubBottom + lift, SubTop + lift, canvasH, layout, Gap);
            Assert.Greater(width, 400f, "Subtitle collapsed");
            AssertClear(width, canvasH, layout, SubBottom + lift, SubTop + lift);
        }

        [Test]
        public void Subtitle_BandAboveButtons_KeepsFullWidth() =>
            Assert.AreEqual(SubW, HudScale.CentredWidthClearOfButtons(SubW, 400f, 434f, 480f, TouchLayout.ForAspect(2.17f), Gap), 1e-3f);

        [Test]
        public void Subtitle_NoLayout_KeepsFullWidth() =>
            Assert.AreEqual(SubW, HudScale.CentredWidthClearOfButtons(SubW, SubBottom, SubTop, 480f, null, Gap), 1e-3f);

        [Test] public void ReferenceHeight_UnscaledIsBase() => Assert.AreEqual(720f, HudScale.ReferenceHeight(720f, 1f), 1e-4f);
    }
}
