// SPDX-License-Identifier: AGPL-3.0-or-later
using System;
using System.Globalization;

namespace OpenFifa.Core
{
    /// <summary>
    /// Review-only command-line hook that makes a desktop player size its HUD and menus as if it ran on a phone, so the
    /// iPhone layouts can be screenshotted on Linux under Xvfb (scripts/capture-gameplay.sh with -spUiShowcase).
    /// <c>-simHandheldDpi &lt;dpi&gt;</c> reports the screen as handheld at that DPI (iPhone 16: 460, SE: 326), and
    /// <c>-simSafeInsetX &lt;px&gt;</c> insets the safe area by that many pixels on the left and right (iPhone 16 landscape:
    /// 177; SE: 0). Without the flags nothing changes, and device builds never pass them.
    /// </summary>
    public static class HandheldSimulation
    {
        public readonly struct Settings
        {
            public readonly float Dpi;
            public readonly float SafeInsetX;
            public Settings(float dpi, float safeInsetX) { Dpi = dpi; SafeInsetX = safeInsetX; }
            public bool Active => Dpi > 0f;
        }

        private static Settings? s_current;

        /// <summary>Parsed once from this process's command line.</summary>
        public static Settings Current
        {
            get
            {
                if (s_current == null) s_current = Parse(Environment.GetCommandLineArgs());
                return s_current.Value;
            }
        }

        public static Settings Parse(string[] args)
        {
            float dpi = 0f, inset = 0f;
            if (args != null)
            {
                for (int i = 0; i + 1 < args.Length; i++)
                {
                    if (args[i] == "-simHandheldDpi") dpi = ParsePositive(args[i + 1]);
                    else if (args[i] == "-simSafeInsetX") inset = ParsePositive(args[i + 1]);
                }
            }
            return new Settings(dpi, dpi > 0f ? inset : 0f);
        }

        /// <summary>The safe-area x range for a screen <paramref name="widthPx"/> wide with the simulated inset applied
        /// (the inset is clamped so at least half the width stays usable).</summary>
        public static void SafeX(float widthPx, float insetPx, out float xMin, out float width)
        {
            float inset = Math.Max(0f, Math.Min(insetPx, widthPx * 0.25f));
            xMin = inset;
            width = Math.Max(0f, widthPx - 2f * inset);
        }

        private static float ParsePositive(string s) =>
            float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out float v) && v > 0f ? v : 0f;
    }
}
