// SPDX-License-Identifier: AGPL-3.0-or-later
using System;

namespace OpenFifa.Core
{
    /// <summary>
    /// How much to enlarge the menu screens (main menu, squad, settings, pause, half/full time) on small handheld screens.
    /// The menus are laid out for a 1280x720 canvas, like the HUD (see <see cref="HudScale"/>), so on an iPhone in landscape
    /// one canvas unit is about 0.55 pt and menu text renders at about half its iPad size.
    ///
    /// Menus are limited by height, not width: their panels are 588-668 units tall, so a uniform scale above about 1.1x
    /// no longer fits the screen. Instead the menu canvas takes the HUD's factor (capped so the widest panel still fits
    /// between the safe-area edges) and the screens keep their full <see cref="DesignHeight"/> layout inside a vertical
    /// scroll view (<c>MenuScrollRoot</c>). At scale 1 (iPad, Mac, desktop) nothing changes.
    /// </summary>
    public static class MenuScale
    {
        /// <summary>Canvas height the menu screens are laid out for.</summary>
        public const float DesignHeight = 720f;

        /// <summary>Widest menu panel (main menu, settings and squad bodies are 908 units) plus a 6-unit margin on each side.</summary>
        public const float MinContentWidth = 920f;

        /// <summary>
        /// Returns a factor in [1, <see cref="HudScale.MaxScale"/>]: the HUD's factor for this screen, lowered when the
        /// safe-area width (in pixels) would otherwise be narrower than <see cref="MinContentWidth"/> canvas units.
        /// <paramref name="safeWidthPx"/> &lt;= 0 means "use the full width".
        /// </summary>
        public static float ForScreen(int widthPx, int heightPx, float dpi, bool handheld, float safeWidthPx)
        {
            float scale = HudScale.ForScreen(widthPx, heightPx, dpi, handheld);
            if (scale <= 1f) return 1f;
            if (safeWidthPx <= 0f || safeWidthPx > widthPx) safeWidthPx = widthPx;
            // The canvas matches height: its height is DesignHeight / scale units, so one pixel is
            // DesignHeight / (scale * heightPx) units and the safe width is safeWidthPx * DesignHeight / (scale * heightPx) units.
            float widthFit = safeWidthPx * DesignHeight / (MinContentWidth * heightPx);
            return Math.Max(1f, Math.Min(scale, widthFit));
        }

        /// <summary>Canvas width in units for a screen at this scale (the canvas is DesignHeight / scale units tall).</summary>
        public static float CanvasWidth(float widthPx, float heightPx, float scale) =>
            heightPx > 0f ? widthPx * HudScale.ReferenceHeight(DesignHeight, scale) / heightPx : 0f;

        /// <summary>
        /// Height of the scrolling content for a viewport of <paramref name="viewportHeight"/> units: the full design
        /// height when the menus are enlarged (so every screen keeps its iPad layout and scrolls), otherwise the viewport.
        /// </summary>
        public static float ContentHeight(float viewportHeight, float scale) =>
            scale > 1f ? Math.Max(viewportHeight, DesignHeight) : viewportHeight;

        /// <summary>
        /// Scroll offset (units from the content's top edge, 0 = top) that brings the item spanning
        /// [<paramref name="itemTop"/>, <paramref name="itemBottom"/>] (units from the content's top) fully into a viewport
        /// of <paramref name="viewport"/> units, with <paramref name="margin"/> units of room. Keeps
        /// <paramref name="current"/> when the item is already visible; an item taller than the viewport is aligned to the top.
        /// The result is clamped to [0, content - viewport].
        /// </summary>
        public static float RevealOffset(float current, float viewport, float content, float itemTop, float itemBottom, float margin)
        {
            float max = Math.Max(0f, content - viewport);
            float offset = current;
            if (itemBottom - itemTop + 2f * margin >= viewport || itemTop - margin < offset) offset = itemTop - margin;
            else if (itemBottom + margin > offset + viewport) offset = itemBottom + margin - viewport;
            return Math.Max(0f, Math.Min(max, offset));
        }
    }
}
