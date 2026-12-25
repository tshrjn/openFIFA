// SPDX-License-Identifier: AGPL-3.0-or-later
using System;

namespace OpenFifa.Core
{
    /// <summary>
    /// How much to enlarge the in-match HUD on small handheld screens.
    /// The HUD canvas is laid out for a 720-unit-tall screen. On an iPad in landscape (about 6 in tall) one canvas
    /// unit is about 1.1 pt, but on an iPhone in landscape (about 2.6 in tall, 375-430 pt) it drops to about 0.55 pt,
    /// so 11-unit HUD text renders at about 6 pt. Shrinking the canvas reference height by the returned factor
    /// makes every HUD element that many times larger on screen.
    /// </summary>
    public static class HudScale
    {
        /// <summary>Short-side physical height (inches) at and above which the HUD keeps its designed size.</summary>
        public const float FullSizeShortSideInches = 4.0f;

        /// <summary>
        /// Upper bound. On a 16:9 phone (iPhone SE: 883 units wide at this scale) the bottom row still fits: the 324-unit
        /// offside plate at x 16..340 stays clear of the centred 190-unit radar (x 347..537), and two 230-unit nameplates
        /// fit either side of it. At 1.5 the canvas is 854 units wide and the offside plate overlaps the radar.
        /// </summary>
        public const float MaxScale = 1.45f;

        /// <summary>
        /// Returns a factor in [1, <see cref="MaxScale"/>]. 1 on desktop, on unknown DPI, and on screens whose short side
        /// is at least <see cref="FullSizeShortSideInches"/>.
        /// </summary>
        public static float ForScreen(int widthPx, int heightPx, float dpi, bool handheld)
        {
            if (!handheld || dpi <= 0f || widthPx <= 0 || heightPx <= 0) return 1f;
            float shortInches = Math.Min(widthPx, heightPx) / dpi;
            if (shortInches >= FullSizeShortSideInches) return 1f;
            return Math.Min(MaxScale, FullSizeShortSideInches / shortInches);
        }

        /// <summary>Canvas reference height to use for a given base height and scale factor.</summary>
        public static float ReferenceHeight(float baseHeight, float scale) => scale > 1f ? baseHeight / scale : baseHeight;

        /// <summary>
        /// Top offset for something drawn on an unscaled overlay canvas just below a HUD element. Moves
        /// <paramref name="designOffset"/> down by however much the element's bottom edge (HUD canvas units from the top)
        /// grew at <paramref name="scale"/>, so the designed gap between the two is kept.
        /// </summary>
        public static float OverlayOffsetBelow(float designOffset, float elementBottom, float scale) =>
            designOffset + elementBottom * Math.Max(0f, scale - 1f);

        /// <summary>
        /// Width for a bar centred on the screen whose vertical band (canvas units from the screen's bottom edge) must not
        /// run under a touch button. Buttons are in screen-height fractions; the canvas is <paramref name="canvasHeight"/>
        /// units tall and <c>layout.Aspect * canvasHeight</c> wide. Returns <paramref name="designWidth"/> when no button
        /// whose disc reaches into the band comes close enough, otherwise the free width between the buttons minus
        /// <paramref name="gap"/> on each side.
        /// </summary>
        public static float CentredWidthClearOfButtons(float designWidth, float bandBottom, float bandTop, float canvasHeight,
            TouchLayout layout, float gap)
        {
            if (layout == null || layout.Buttons == null || canvasHeight <= 0f) return designWidth;
            float clear = 0f; // in screen-height units, from the nearer side edge
            foreach (var b in layout.Buttons)
            {
                // Buttons are discs: use the disc's half-width at the band row nearest its centre, not its bounding box.
                float cy = b.Center.Y * canvasHeight, r = b.Radius * canvasHeight;
                float dy = cy < bandBottom ? bandBottom - cy : cy > bandTop ? cy - bandTop : 0f;
                if (dy >= r) continue;
                float halfWidth = (float)Math.Sqrt(r * r - dy * dy) / canvasHeight;
                clear = Math.Max(clear, Math.Min(b.Center.X, 1f - b.Center.X) * layout.Aspect + halfWidth);
            }
            float free = (layout.Aspect - 2f * clear) * canvasHeight - 2f * gap;
            return Math.Max(0f, Math.Min(designWidth, free));
        }
    }
}
