using System;

namespace OpenFifa.Core
{
    /// <summary>
    /// Result of resolving which kits two teams wear in a match, with optional manual kit slot overrides.
    /// </summary>
    public class MatchKitSelection
    {
        /// <summary>Kit worn by the home side (null if the team has no kits).</summary>
        public KitDefinitionData HomeKit;

        /// <summary>Kit worn by the away side (null if the team has no kits).</summary>
        public KitDefinitionData AwayKit;

        /// <summary>Variant chosen for the home side.</summary>
        public KitVariant HomeVariant;

        /// <summary>Variant chosen for the away side.</summary>
        public KitVariant AwayVariant;

        /// <summary>Optional manual override for the home kit slot: null = auto, or "home" | "away" | "third".</summary>
        public string HomeKitSlotOverride;

        /// <summary>Optional manual override for the away kit slot: null = auto, or "home" | "away" | "third".</summary>
        public string AwayKitSlotOverride;

        /// <summary>True when every away variant clashed and the fallback was used.</summary>
        public bool ClashUnresolved;

        /// <summary>
        /// Broadcast contrast of the chosen outfield kits (<see cref="KitBroadcastContrast"/>); NaN when the selection
        /// did not measure it (<see cref="KitLibraryLogic.ResolveMatchKits(string, string)"/>).
        /// </summary>
        public float Contrast = float.NaN;

        /// <summary>Home goalkeeper kit (null until <see cref="KitLibraryLogic.ResolveGoalkeeperKits"/> ran).</summary>
        public KitDefinitionData HomeKeeperKit;

        /// <summary>Away goalkeeper kit (null until <see cref="KitLibraryLogic.ResolveGoalkeeperKits"/> ran).</summary>
        public KitDefinitionData AwayKeeperKit;

        /// <summary>
        /// Parses a manual kit slot override string ("home", "away", "third", case-insensitive).
        /// Returns false when null/empty or unrecognized.
        /// </summary>
        public static bool TryParseKitSlot(string slotOverride, out KitVariant variant)
        {
            variant = KitVariant.Home;
            if (string.IsNullOrWhiteSpace(slotOverride)) return false;
            switch (slotOverride.Trim().ToLowerInvariant())
            {
                case "home": variant = KitVariant.Home; return true;
                case "away": variant = KitVariant.Away; return true;
                case "third": variant = KitVariant.Third; return true;
                default: return false;
            }
        }

        /// <summary>Returns canonical lowercase slot name ("home", "away", "third") or null when empty/unrecognized.</summary>
        public static string NormalizeSlotOverride(string slotOverride)
        {
            if (!TryParseKitSlot(slotOverride, out var v)) return null;
            switch (v)
            {
                case KitVariant.Away: return "away";
                case KitVariant.Third: return "third";
                default: return "home";
            }
        }

        /// <summary>
        /// Resolves match kits with optional manual <paramref name="homeSlotOverride"/> and
        /// <paramref name="awaySlotOverride"/> ("home" | "away" | "third", or null for auto-contrast).
        /// </summary>
        public static MatchKitSelection ResolveWithOverrides(KitLibraryLogic library, string homeTeamId, string awayTeamId,
            string homeSlotOverride = null, string awaySlotOverride = null,
            float minContrast = KitBroadcastContrast.MinContrast)
        {
            if (library == null) throw new ArgumentNullException(nameof(library));
            var selection = library.ResolveMatchKitsContrasting(homeTeamId, awayTeamId, minContrast);
            selection.HomeKitSlotOverride = NormalizeSlotOverride(homeSlotOverride);
            selection.AwayKitSlotOverride = NormalizeSlotOverride(awaySlotOverride);
            selection.ApplyOverrides(library, homeTeamId, awayTeamId, minContrast);
            return selection;
        }

        /// <summary>
        /// Applies <see cref="HomeKitSlotOverride"/> and <see cref="AwayKitSlotOverride"/> onto this selection,
        /// falling back to auto-contrast for any un-overridden side, then resolves goalkeeper kits.
        /// </summary>
        public void ApplyOverrides(KitLibraryLogic library, string homeTeamId, string awayTeamId,
            float minContrast = KitBroadcastContrast.MinContrast)
        {
            if (library == null) throw new ArgumentNullException(nameof(library));

            bool hasHomeOverride = TryParseKitSlot(HomeKitSlotOverride, out var homeVar);
            bool hasAwayOverride = TryParseKitSlot(AwayKitSlotOverride, out var awayVar);

            if (hasHomeOverride)
            {
                var kit = library.GetKit(homeTeamId, homeVar);
                if (kit != null)
                {
                    HomeKit = kit;
                    HomeVariant = homeVar;
                }
            }

            if (hasAwayOverride)
            {
                var kit = library.GetKit(awayTeamId, awayVar);
                if (kit != null)
                {
                    AwayKit = kit;
                    AwayVariant = awayVar;
                }
            }
            else if (hasHomeOverride && HomeKit != null)
            {
                // Home was forced manually while Away stays auto: re-select Away for best contrast against forced Home.
                KitDefinitionData best = null;
                KitVariant bestVar = AwayVariant;
                float bestContrast = float.NegativeInfinity;
                foreach (var v in new[] { KitVariant.Home, KitVariant.Away, KitVariant.Third })
                {
                    var cand = library.GetKit(awayTeamId, v);
                    if (cand == null) continue;
                    float c = KitBroadcastContrast.Contrast(HomeKit, cand);
                    if (c >= minContrast)
                    {
                        best = cand;
                        bestVar = v;
                        bestContrast = c;
                        break;
                    }
                    if (c > bestContrast + 1e-3f)
                    {
                        best = cand;
                        bestVar = v;
                        bestContrast = c;
                    }
                }
                if (best != null)
                {
                    AwayKit = best;
                    AwayVariant = bestVar;
                }
            }

            if (HomeKit != null && AwayKit != null)
            {
                Contrast = KitBroadcastContrast.Contrast(HomeKit, AwayKit);
                ClashUnresolved = Contrast < minContrast;
            }

            library.ResolveGoalkeeperKits(this, homeTeamId, awayTeamId);
        }
    }
}
