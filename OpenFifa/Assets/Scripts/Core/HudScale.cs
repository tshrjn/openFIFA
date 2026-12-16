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

        /// <summary>Upper bound, so the bottom row (two 230-unit nameplates + 190-unit radar) still fits a 16:9 phone.</summary>
        public const float MaxScale = 1.5f;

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
    }
}
