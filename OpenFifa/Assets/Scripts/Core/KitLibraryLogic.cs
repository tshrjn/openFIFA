using System;
using System.Collections.Generic;

namespace OpenFifa.Core
{
    /// <summary>
    /// Indexed, validated view over <see cref="KitLibraryData"/>: kit lookup by team and
    /// variant, merging of extra kit packs (e.g. licensed kits added as data), and
    /// match kit selection using the existing <see cref="KitVariantManager"/> clash rules.
    /// Invalid kits are excluded from lookups and reported in <see cref="Errors"/>.
    /// Pure C#.
    /// </summary>
    public class KitLibraryLogic
    {
        private readonly Dictionary<string, KitTeamData> _teams =
            new Dictionary<string, KitTeamData>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, KitDefinitionData> _kitsById =
            new Dictionary<string, KitDefinitionData>(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> _errors = new List<string>();

        private string _defaultHomeTeamId = "";
        private string _defaultAwayTeamId = "";

        public KitLibraryLogic()
        {
        }

        public KitLibraryLogic(KitLibraryData data)
        {
            Merge(data);
        }

        /// <summary>Validation errors collected while merging data.</summary>
        public IReadOnlyList<string> Errors => _errors;

        /// <summary>Number of valid kits.</summary>
        public int KitCount => _kitsById.Count;

        /// <summary>Number of teams.</summary>
        public int TeamCount => _teams.Count;

        /// <summary>Default home team id (from the last merged file that set one).</summary>
        public string DefaultHomeTeamId => _defaultHomeTeamId;

        /// <summary>Default away team id (from the last merged file that set one).</summary>
        public string DefaultAwayTeamId => _defaultAwayTeamId;

        /// <summary>
        /// Merges a library file. Teams and kits with an existing id are replaced, so a
        /// licensed pack loaded after the placeholder library overrides it.
        /// </summary>
        public void Merge(KitLibraryData data)
        {
            if (data == null) return;

            if (data.SchemaVersion > KitLibraryData.CurrentSchemaVersion)
                _errors.Add($"Kit library schema {data.SchemaVersion} is newer than supported {KitLibraryData.CurrentSchemaVersion}; loading best-effort.");

            if (!string.IsNullOrEmpty(data.DefaultHomeTeamId)) _defaultHomeTeamId = data.DefaultHomeTeamId;
            if (!string.IsNullOrEmpty(data.DefaultAwayTeamId)) _defaultAwayTeamId = data.DefaultAwayTeamId;

            if (data.Teams != null)
            {
                foreach (var team in data.Teams)
                {
                    if (team == null || string.IsNullOrWhiteSpace(team.Id))
                    {
                        _errors.Add("Team entry without Id skipped.");
                        continue;
                    }
                    _teams[team.Id] = team;
                }
            }

            if (data.Kits != null)
            {
                var seenInFile = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var kit in data.Kits)
                {
                    if (kit != null && !string.IsNullOrEmpty(kit.Id) && !seenInFile.Add(kit.Id))
                        _errors.Add($"Duplicate kit id '{kit.Id}' in the same file; last one wins.");
                    AddOrReplace(kit);
                }
            }
        }

        /// <summary>
        /// Adds a single kit (or replaces the kit with the same id, or the same team+variant).
        /// Returns false and records errors when the kit is invalid.
        /// </summary>
        public bool AddOrReplace(KitDefinitionData kit)
        {
            var kitErrors = KitDefinitionValidator.Validate(kit);
            if (kitErrors.Count > 0)
            {
                _errors.AddRange(kitErrors);
                return false;
            }

            // One kit per team+variant: a new kit for the same slot replaces the old one.
            var variant = KitDefinitionConverter.GetVariant(kit);
            var existing = GetKit(kit.TeamId, variant);
            if (existing != null && !string.Equals(existing.Id, kit.Id, StringComparison.OrdinalIgnoreCase))
                _kitsById.Remove(existing.Id);

            _kitsById[kit.Id] = kit;
            return true;
        }

        /// <summary>
        /// Library-level consistency problems: kits for unknown teams and teams without a home kit.
        /// Combined with <see cref="Errors"/>.
        /// </summary>
        public List<string> ValidateLibrary()
        {
            var problems = new List<string>(_errors);

            foreach (var kit in _kitsById.Values)
            {
                if (!_teams.ContainsKey(kit.TeamId))
                    problems.Add($"Kit '{kit.Id}' references unknown team '{kit.TeamId}'.");
            }

            foreach (var team in _teams.Values)
            {
                if (GetKit(team.Id, KitVariant.Home) == null)
                    problems.Add($"Team '{team.Id}' has no Home kit.");
            }

            if (!string.IsNullOrEmpty(_defaultHomeTeamId) && !_teams.ContainsKey(_defaultHomeTeamId))
                problems.Add($"DefaultHomeTeamId '{_defaultHomeTeamId}' is not a team.");
            if (!string.IsNullOrEmpty(_defaultAwayTeamId) && !_teams.ContainsKey(_defaultAwayTeamId))
                problems.Add($"DefaultAwayTeamId '{_defaultAwayTeamId}' is not a team.");

            return problems;
        }

        /// <summary>Kit by id, or null.</summary>
        public KitDefinitionData GetKitById(string kitId)
        {
            if (string.IsNullOrEmpty(kitId)) return null;
            KitDefinitionData kit;
            return _kitsById.TryGetValue(kitId, out kit) ? kit : null;
        }

        /// <summary>Kit for a team and variant, or null.</summary>
        public KitDefinitionData GetKit(string teamId, KitVariant variant)
        {
            if (string.IsNullOrEmpty(teamId)) return null;
            foreach (var kit in _kitsById.Values)
            {
                if (string.Equals(kit.TeamId, teamId, StringComparison.OrdinalIgnoreCase)
                    && KitDefinitionConverter.GetVariant(kit) == variant)
                {
                    return kit;
                }
            }
            return null;
        }

        /// <summary>Team by id, or null.</summary>
        public KitTeamData GetTeam(string teamId)
        {
            if (string.IsNullOrEmpty(teamId)) return null;
            KitTeamData team;
            return _teams.TryGetValue(teamId, out team) ? team : null;
        }

        /// <summary>
        /// Builds a <see cref="KitVariantManager"/> with every kit the team owns, so existing
        /// clash logic (and <c>JerseyRenderer.ResolveClash</c>) works on library kits.
        /// </summary>
        public KitVariantManager BuildVariantManager(string teamId)
        {
            var manager = new KitVariantManager();
            foreach (KitVariant variant in Enum.GetValues(typeof(KitVariant)))
            {
                if (variant == KitVariant.Goalkeeper) continue;
                var kit = GetKit(teamId, variant);
                if (kit != null)
                    manager.SetKit(variant, KitDefinitionConverter.ToJerseyDesign(kit));
            }
            return manager;
        }

        /// <summary>
        /// Chooses kits for a match. The home side wears its Home kit (falling back to any kit
        /// it has). The away side uses <see cref="KitVariantManager.SelectNonClashingVariant"/>
        /// against the home primary colour: Home, then Away, then Third.
        /// </summary>
        public MatchKitSelection ResolveMatchKits(string homeTeamId, string awayTeamId, float clashThreshold)
        {
            var result = new MatchKitSelection();

            result.HomeVariant = KitVariant.Home;
            result.HomeKit = GetKit(homeTeamId, KitVariant.Home) ?? FirstKitOf(homeTeamId, out result.HomeVariant);

            var awayManager = BuildVariantManager(awayTeamId);
            if (awayManager.KitCount == 0)
            {
                result.AwayVariant = KitVariant.Home;
                return result;
            }

            if (result.HomeKit == null)
            {
                result.AwayVariant = KitVariant.Home;
                result.AwayKit = GetKit(awayTeamId, KitVariant.Home) ?? FirstKitOf(awayTeamId, out result.AwayVariant);
                return result;
            }

            var homePrimary = KitDefinitionConverter.ToJerseyDesign(result.HomeKit).PrimaryColor;
            var chosen = awayManager.SelectNonClashingVariant(homePrimary, clashThreshold);

            result.AwayVariant = chosen;
            result.AwayKit = GetKit(awayTeamId, chosen);
            if (result.AwayKit == null)
            {
                result.AwayKit = FirstKitOf(awayTeamId, out result.AwayVariant);
            }

            var awayPrimary = KitDefinitionConverter.ToJerseyDesign(result.AwayKit).PrimaryColor;
            result.ClashUnresolved = JerseyComparer.ColorDistance(homePrimary, awayPrimary) <= clashThreshold;
            return result;
        }

        /// <summary>Resolves match kits with <see cref="JerseyComparer.DefaultClashThreshold"/>.</summary>
        public MatchKitSelection ResolveMatchKits(string homeTeamId, string awayTeamId)
        {
            return ResolveMatchKits(homeTeamId, awayTeamId, JerseyComparer.DefaultClashThreshold);
        }

        /// <summary>
        /// Match kits as the broadcast camera sees them (<see cref="KitBroadcastContrast"/>): the home side wears its
        /// Home kit; the away side wears the first of Home, Away, Third whose shirt + shorts contrast with it reaches
        /// <paramref name="minContrast"/>, otherwise the variant with the most contrast (and
        /// a best <see cref="MatchKitSelection.Contrast"/> below the threshold sets <see cref="MatchKitSelection.ClashUnresolved"/>).
        /// Unlike plain RGB distance or a luminance gap, this keeps red v sky blue (clearly different) and rejects sky
        /// blue v white or navy v maroon (the same from the gantry).
        /// </summary>
        public MatchKitSelection ResolveMatchKitsContrasting(string homeTeamId, string awayTeamId,
            float minContrast = KitBroadcastContrast.MinContrast)
        {
            var result = ResolveMatchKits(homeTeamId, awayTeamId);
            if (result.HomeKit == null || result.AwayKit == null) return result;

            KitDefinitionData best = null;
            KitVariant bestVariant = result.AwayVariant;
            float bestContrast = float.NegativeInfinity;
            foreach (var variant in new[] { KitVariant.Home, KitVariant.Away, KitVariant.Third })
            {
                var kit = GetKit(awayTeamId, variant);
                if (kit == null) continue;
                float contrast = KitBroadcastContrast.Contrast(result.HomeKit, kit);
                if (contrast >= minContrast)
                {
                    best = kit;
                    bestVariant = variant;
                    bestContrast = contrast;
                    break;
                }
                if (contrast > bestContrast + 1e-3f)
                {
                    best = kit;
                    bestVariant = variant;
                    bestContrast = contrast;
                }
            }
            if (best == null) return result;
            result.AwayKit = best;
            result.AwayVariant = bestVariant;
            result.Contrast = bestContrast;
            result.ClashUnresolved = bestContrast < minContrast;
            return result;
        }

        /// <summary>Minimum primary-colour distance between a goalkeeper and every other kit on the pitch.</summary>
        public const float KeeperClashThreshold = 0.45f;

        /// <summary>
        /// Picks goalkeeper kits that stand apart from both outfield kits and from each other: the team's own
        /// Goalkeeper kit when it does, otherwise the first colour of <see cref="ClubKitFactory.KeeperPalette"/>
        /// (starting at a team-specific offset) that does. Alternatives are copies of the team's keeper kit with
        /// only the colours changed (id suffixed "-alt"). Fills <see cref="MatchKitSelection.HomeKeeperKit"/> and
        /// <see cref="MatchKitSelection.AwayKeeperKit"/>.
        /// </summary>
        /// <summary>Config-driven perceptual broadcast contrast &amp; hue-separation thresholds for goalkeeper kits (Law 4).</summary>
        public readonly struct KeeperContrastConfig
        {
            public readonly float MinDeltaE2000;
            public readonly float MinChromaticHueSepDeg;
            public readonly float ChromaFloorForHueCheck;
            public readonly string RefereeShirtHex;

            public KeeperContrastConfig(float minDeltaE2000, float minChromaticHueSepDeg, float chromaFloorForHueCheck, string refereeShirtHex)
            {
                MinDeltaE2000 = minDeltaE2000;
                MinChromaticHueSepDeg = minChromaticHueSepDeg;
                ChromaFloorForHueCheck = chromaFloorForHueCheck;
                RefereeShirtHex = refereeShirtHex;
            }

            public static readonly KeeperContrastConfig Default = new KeeperContrastConfig(28f, 52f, 25f, "#1A1D24");
        }

        public static float DefaultKeeperBroadcastDeltaE => KeeperContrastConfig.Default.MinDeltaE2000;
        public static string DefaultRefereeShirtHex => KeeperContrastConfig.Default.RefereeShirtHex;

        public void ResolveGoalkeeperKits(MatchKitSelection selection, string homeTeamId, string awayTeamId)
        {
            ResolveGoalkeeperKits(selection, homeTeamId, awayTeamId, KeeperContrastConfig.Default);
        }

        public void ResolveGoalkeeperKits(MatchKitSelection selection, string homeTeamId, string awayTeamId, KeeperContrastConfig cfg)
        {
            if (selection == null) return;
            var primaryTaken = new List<SimpleColor>();
            var taken = new List<SimpleColor>();
            // Always reserve the officials' dark kit colour so neither keeper wears referee black (Law 4).
            var refCol = KitColorUtility.ParseOrDefault(cfg.RefereeShirtHex, SimpleColor.Black);
            primaryTaken.Add(refCol);
            taken.Add(refCol);
            if (selection.HomeKit != null)
            {
                var hd = KitDefinitionConverter.ToJerseyDesign(selection.HomeKit);
                primaryTaken.Add(hd.PrimaryColor);
                taken.Add(hd.PrimaryColor);
                if (!string.IsNullOrEmpty(selection.HomeKit.SecondaryColor) && selection.HomeKit.Pattern != "Solid")
                    taken.Add(hd.SecondaryColor);
            }
            if (selection.AwayKit != null)
            {
                var ad = KitDefinitionConverter.ToJerseyDesign(selection.AwayKit);
                primaryTaken.Add(ad.PrimaryColor);
                taken.Add(ad.PrimaryColor);
                if (!string.IsNullOrEmpty(selection.AwayKit.SecondaryColor) && selection.AwayKit.Pattern != "Solid")
                    taken.Add(ad.SecondaryColor);
            }

            selection.HomeKeeperKit = PickKeeperKit(homeTeamId, taken, primaryTaken, cfg);
            if (selection.HomeKeeperKit != null)
            {
                var hk = KitDefinitionConverter.ToJerseyDesign(selection.HomeKeeperKit).PrimaryColor;
                primaryTaken.Add(hk);
                taken.Add(hk);
            }
            selection.AwayKeeperKit = PickKeeperKit(awayTeamId, taken, primaryTaken, cfg);
        }

        private KitDefinitionData PickKeeperKit(string teamId, List<SimpleColor> taken, List<SimpleColor> primaryTaken, KeeperContrastConfig cfg)
        {
            var own = GetKit(teamId, KitVariant.Goalkeeper)
                      ?? ClubKitFactory.BuildKeeperKit(teamId ?? "team", ClubKitFactory.KeeperPalette[0], 0u);
            var ownCol = KitDefinitionConverter.ToJerseyDesign(own).PrimaryColor;
            if (IsDistinct(ownCol, taken, cfg.MinDeltaE2000, cfg.MinChromaticHueSepDeg, cfg.ChromaFloorForHueCheck)) return own;

            var palette = ClubKitFactory.KeeperPalette;
            uint start = ClubKitFactory.StableHash(teamId) % (uint)palette.Length;
            // Tier 1: strict perceptual DeltaE + chromatic hue separation against all outfield/referee/other-GK colours.
            for (int i = 0; i < palette.Length; i++)
            {
                string hex = palette[(start + i) % palette.Length];
                var candidate = RecolourKeeper(own, hex, (uint)i);
                var col = KitColorUtility.ParseOrDefault(candidate.PrimaryColor, SimpleColor.Black);
                if (IsDistinct(col, taken, cfg.MinDeltaE2000, cfg.MinChromaticHueSepDeg, cfg.ChromaFloorForHueCheck))
                    return candidate;
            }
            // Tier 2: relax hue check before relaxing DeltaE2000 so dense multi-colour pairings still maximize perceptual separation.
            KitDefinitionData bestFallback = null;
            float bestFallbackMinDe = -1f;
            for (int i = 0; i < palette.Length; i++)
            {
                string hex = palette[(start + i) % palette.Length];
                var candidate = RecolourKeeper(own, hex, (uint)i);
                var col = KitColorUtility.ParseOrDefault(candidate.PrimaryColor, SimpleColor.Black);
                if (IsDistinct(col, taken, cfg.MinDeltaE2000, 0f, 0f))
                    return candidate;
                float minPrimaryDe = MinDeltaE(col, primaryTaken);
                float minAllDe = MinDeltaE(col, taken);
                float score = minPrimaryDe >= 20f ? (100f + minAllDe) : minPrimaryDe;
                if (score > bestFallbackMinDe)
                {
                    bestFallbackMinDe = score;
                    bestFallback = candidate;
                }
            }
            return bestFallback ?? own;
        }

        private static float MinDeltaE(SimpleColor c, List<SimpleColor> taken)
        {
            if (taken == null || taken.Count == 0) return 100f;
            var cLab = KitBroadcastContrast.ToLab(c);
            float minDe = float.MaxValue;
            foreach (var t in taken)
            {
                float de = KitBroadcastContrast.DeltaE2000(cLab, KitBroadcastContrast.ToLab(t));
                if (de < minDe) minDe = de;
            }
            return minDe;
        }

        private static KitDefinitionData RecolourKeeper(KitDefinitionData own, string hex, uint idx)
        {
            var recoloured = ClubKitFactory.BuildKeeperKit(own.TeamId, hex, idx);
            var alt = ClubKitFactory.Clone(own);
            alt.Id = own.Id + "-alt" + idx;
            alt.PrimaryColor = recoloured.PrimaryColor;
            alt.SecondaryColor = recoloured.SecondaryColor;
            alt.TertiaryColor = recoloured.TertiaryColor;
            alt.ShortsColor = recoloured.ShortsColor;
            alt.SocksColor = recoloured.SocksColor;
            alt.NumberColor = recoloured.NumberColor;
            alt.NumberOutlineColor = recoloured.NumberOutlineColor;
            return alt;
        }

        private static bool IsDistinct(SimpleColor c, List<SimpleColor> taken, float minDeltaE,
            float minHueSepDeg = 0f, float chromaFloor = 25f)
        {
            var cLab = (minDeltaE > 0f || minHueSepDeg > 0f) ? KitBroadcastContrast.ToLab(c) : default;
            float cChroma = minHueSepDeg > 0f ? (float)Math.Sqrt(cLab.A * cLab.A + cLab.B * cLab.B) : 0f;
            float cHue = cChroma >= chromaFloor ? (float)(Math.Atan2(cLab.B, cLab.A) * (180.0 / Math.PI)) : 0f;
            foreach (var t in taken)
            {
                if (JerseyComparer.ColorDistance(c, t) <= KeeperClashThreshold) return false;
                if (minDeltaE > 0f || minHueSepDeg > 0f)
                {
                    var tLab = KitBroadcastContrast.ToLab(t);
                    if (minDeltaE > 0f && KitBroadcastContrast.DeltaE2000(cLab, tLab) < minDeltaE) return false;
                    if (minHueSepDeg > 0f && cChroma >= chromaFloor)
                    {
                        float tChroma = (float)Math.Sqrt(tLab.A * tLab.A + tLab.B * tLab.B);
                        if (tChroma >= chromaFloor)
                        {
                            float tHue = (float)(Math.Atan2(tLab.B, tLab.A) * (180.0 / Math.PI));
                            float dHue = Math.Abs(cHue - tHue);
                            if (dHue > 180f) dHue = 360f - dHue;
                            if (dHue < minHueSepDeg) return false;
                        }
                    }
                }
            }
            return true;
        }

        /// <summary>
        /// Name and number for a formation slot: the team roster entry when present,
        /// otherwise an empty name and number slot+1.
        /// </summary>
        public KitRosterEntry GetRosterEntry(string teamId, int slotIndex)
        {
            var team = GetTeam(teamId);
            if (team != null && team.Roster != null && slotIndex >= 0 && slotIndex < team.Roster.Count
                && team.Roster[slotIndex] != null)
            {
                return team.Roster[slotIndex];
            }
            return new KitRosterEntry { Name = "", Number = Math.Max(1, Math.Min(99, slotIndex + 1)) };
        }

        private KitDefinitionData FirstKitOf(string teamId, out KitVariant variant)
        {
            foreach (KitVariant v in Enum.GetValues(typeof(KitVariant)))
            {
                if (v == KitVariant.Goalkeeper) continue;
                var kit = GetKit(teamId, v);
                if (kit != null)
                {
                    variant = v;
                    return kit;
                }
            }
            variant = KitVariant.Home;
            return null;
        }
    }
}
