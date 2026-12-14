using System;
using System.IO;

namespace OpenFifa.Editor
{
    /// <summary>
    /// Optionally removes the shipped league packs (StreamingAssets/Rosters/Packs) from an exported Xcode project,
    /// so the app contains only the fictional default league (<c>default_league.json</c>, id <c>opd</c>).
    /// With no packs on disk, <c>RosterMatchBuilder.LoadLeagues</c> returns the fictional league first and the game
    /// defaults to it. Nothing under Assets/ is touched; only the export output changes.
    /// Kept free of engine types so it can be checked outside Unity.
    /// </summary>
    public static class RosterPackExport
    {
        /// <summary>Where Unity's iOS export puts StreamingAssets, relative to the Xcode project root.</summary>
        public const string IosRawDataDir = "Data/Raw";

        /// <summary>Pack folder relative to StreamingAssets.</summary>
        public const string PacksDir = "Rosters/Packs";

        /// <summary>
        /// Parses the <c>-ipadRosterPacks</c> value. "include" (or empty) keeps the packs, "exclude" strips them.
        /// Returns false for any other value.
        /// </summary>
        public static bool TryParseExclude(string value, out bool exclude)
        {
            exclude = false;
            switch ((value ?? string.Empty).Trim().ToLowerInvariant())
            {
                case "":
                case "include":
                    return true;
                case "exclude":
                    exclude = true;
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>
        /// Deletes &lt;streamingAssetsRoot&gt;/Rosters/Packs. Returns the number of *.roster.json files removed.
        /// Fails (returns -1 with an <paramref name="error"/>) when the fictional default league is missing, because
        /// the app would then start with no league at all.
        /// </summary>
        public static int StripPacks(string streamingAssetsRoot, out string error)
        {
            error = null;
            if (string.IsNullOrEmpty(streamingAssetsRoot) || !Directory.Exists(streamingAssetsRoot))
            {
                error = $"StreamingAssets folder not found in the export: {streamingAssetsRoot}";
                return -1;
            }
            var fictional = Path.Combine(streamingAssetsRoot, "Rosters", "default_league.json");
            if (!File.Exists(fictional))
            {
                error = $"fictional default league missing ({fictional}); refusing to strip the packs";
                return -1;
            }
            var packs = Path.Combine(streamingAssetsRoot, PacksDir.Replace('/', Path.DirectorySeparatorChar));
            if (!Directory.Exists(packs)) return 0;
            int removed = Directory.GetFiles(packs, "*.roster.json", SearchOption.AllDirectories).Length;
            try
            {
                Directory.Delete(packs, true);
            }
            catch (Exception e)
            {
                error = $"could not delete {packs}: {e.Message}";
                return -1;
            }
            return removed;
        }
    }
}
