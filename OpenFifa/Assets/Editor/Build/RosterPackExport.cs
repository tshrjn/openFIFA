using System;
using System.Collections.Generic;
using System.IO;
using OpenFifa.Core;

namespace OpenFifa.Editor
{
    /// <summary>
    /// Optionally removes the shipped league packs (StreamingAssets/Rosters/Packs) and the commentary clips that speak
    /// their player and club names from an exported Xcode project, so the app contains only the fictional default
    /// league (<c>default_league.json</c>, id <c>opd</c>). With no packs on disk, <c>RosterMatchBuilder.LoadLeagues</c> returns the fictional league first and the game
    /// defaults to it. Nothing under Assets/ is touched; only the export output changes.
    /// Kept free of engine types so it can be checked outside Unity.
    /// </summary>
    public static class RosterPackExport
    {
        /// <summary>Where Unity's iOS export puts StreamingAssets, relative to the Xcode project root.</summary>
        public const string IosRawDataDir = "Data/Raw";

        /// <summary>Pack folder relative to StreamingAssets.</summary>
        public const string PacksDir = "Rosters/Packs";

        /// <summary>Rendered commentary audio relative to StreamingAssets, one folder per language.</summary>
        public const string CommentaryAudioDir = "Commentary/audio";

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

        /// <summary>
        /// Deletes every spoken player and club name (every clip but the bank's <c>line.*</c>) that is not in the fictional
        /// default league, from each language's index.json and from disk. Without this an "exclude" build still ships
        /// the real names as audio files. Names are kept by allow-list, so a new pack needs no change here. The engine
        /// picks lines from the index, so a name that is gone is skipped, not requested.
        /// Returns the number of clips removed (index entry, file or both), or -1 with an <paramref name="error"/>.
        /// </summary>
        public static int StripPackNameClips(string streamingAssetsRoot, out string error)
        {
            error = null;
            var audio = Path.Combine(streamingAssetsRoot ?? string.Empty, CommentaryAudioDir.Replace('/', Path.DirectorySeparatorChar));
            if (!Directory.Exists(audio)) return 0;
            try
            {
                var fictional = new BundledRosterSource(streamingAssetsRoot).Load();
                if (!fictional.Success)
                {
                    error = "fictional default league unreadable; cannot tell which name clips to keep. " + fictional.Describe();
                    return -1;
                }
                var keep = NameClipPrefixes(fictional.League);
                var removed = new HashSet<string>(StringComparer.Ordinal);
                foreach (var language in Directory.GetDirectories(audio))
                {
                    var indexPath = Path.Combine(language, "index.json");
                    if (File.Exists(indexPath)) StripIndex(indexPath, keep, removed);
                    foreach (var clip in Directory.GetFiles(language, "*.ogg", SearchOption.AllDirectories))
                    {
                        var id = Path.GetFileNameWithoutExtension(clip);
                        if (!IsPackName(id, keep)) continue;
                        File.Delete(clip);
                        removed.Add(ClipKey(language, Path.GetFileName(Path.GetDirectoryName(clip)), id));
                    }
                }
                return removed.Count;
            }
            catch (Exception e)
            {
                error = $"could not strip the pack name clips in {audio}: {e.Message}";
                return -1;
            }
        }

        /// <summary>"name.&lt;slug&gt;." and "team.&lt;slug&gt;." for every player and club of the league.</summary>
        private static HashSet<string> NameClipPrefixes(RosterLeague league)
        {
            var keep = new HashSet<string>(StringComparer.Ordinal);
            foreach (var club in league.Clubs)
            {
                keep.Add(Prefix(CommentaryClip.TeamClipId(club.Name, CommentaryIntonation.Neutral)));
                foreach (var player in club.Players)
                {
                    keep.Add(Prefix(CommentaryClip.NameClipId(player.KnownAs, CommentaryIntonation.Neutral)));
                }
            }
            return keep;
        }

        private static void StripIndex(string indexPath, HashSet<string> keep, HashSet<string> removed)
        {
            var root = JsonParser.Parse(File.ReadAllText(indexPath));
            var voices = root.Get("voices");
            if (voices == null || !voices.IsObject) throw new InvalidDataException(indexPath + " has no voices object");
            var kept = JsonNode.NewObject();
            foreach (var voice in voices.Members)
            {
                var clips = JsonNode.NewObject();
                foreach (var clip in voice.Value.Members)
                {
                    if (IsPackName(clip.Key, keep)) removed.Add(ClipKey(Path.GetDirectoryName(indexPath), voice.Key, clip.Key));
                    else clips.Set(clip.Key, clip.Value);
                }
                kept.Set(voice.Key, clips);
            }
            root.Set("voices", kept);
            File.WriteAllText(indexPath, JsonWriter.Serialize(root));
        }

        /// <summary>
        /// Every clip that is not a bank line (<c>line.*</c>) speaks a name, as in CommentaryAudioPlayer. A new kind of name
        /// clip is therefore removed until <see cref="NameClipPrefixes"/> lists it.
        /// </summary>
        private static bool IsPackName(string clipId, HashSet<string> keep) =>
            !clipId.StartsWith("line.", StringComparison.Ordinal) && !keep.Contains(Prefix(clipId));

        /// <summary>The clip id without its intonation: "name.sabeic.excited" gives "name.sabeic.".</summary>
        private static string Prefix(string clipId) => clipId.Substring(0, clipId.LastIndexOf('.') + 1);

        private static string ClipKey(string language, string voice, string clipId) => language + "|" + voice + "|" + clipId;
    }
}
