namespace OpenFifa.Core
{
    /// <summary>
    /// Appearance of one player: skin tone, hair, facial hair, eyes, facial morph weights, and boots. Fields the
    /// roster gives (<see cref="RosterAppearance"/>) are used as given; anything missing is chosen deterministically
    /// from the roster id. Stylised procedural looks, no likenesses.
    /// </summary>
    public sealed class PlayerLook
    {
        /// <summary>Blendshape names matching the 10 Face_* shape keys on Athlete_LOD0 / Athlete_LOD1.</summary>
        public static readonly string[] FaceMorphNames =
        {
            "Face_JawWide",
            "Face_JawNarrow",
            "Face_ChinStrong",
            "Face_CheekbonesHigh",
            "Face_FaceRound",
            "Face_NoseWide",
            "Face_NoseLong",
            "Face_NoseBridgeHigh",
            "Face_BrowHeavy",
            "Face_LipsFull",
        };

        public SimpleColor Skin;
        public int SkinIndex;
        public HairStyle Hair;
        public SimpleColor HairColour;
        public FacialHair Facial;
        /// <summary>0 = dark brown eyes .. 1 = light blue-grey.</summary>
        public float EyeTone;
        /// <summary>Calibrated iris RGB color (linear-friendly sRGB [0..1]).</summary>
        public float EyeR;
        public float EyeG;
        public float EyeB;
        /// <summary>10 deterministic facial identity blendshape weights matching <see cref="FaceMorphNames"/>.</summary>
        public float[] FaceMorphWeights;
        public SimpleColor BootBase;
        public SimpleColor BootAccent;

        public static readonly string[] HairColours =
        {
            "#120E0C", "#2A1B12", "#4A2E1C", "#6B4A2E", "#A27A4A", "#C9A66B", "#7A3B1E",
        };

        /// <summary>
        /// Look for a roster player: roster appearance fields when present, the id hash for the rest (stable across runs).
        /// </summary>
        public static PlayerLook ForPlayer(string playerId, RosterAppearance appearance)
        {
            var look = ForPlayer(playerId);
            if (appearance == null) return look;

            if (appearance.HasSkinTone)
            {
                look.Skin = KitSkinTones.FromTone(appearance.SkinTone);
                look.SkinIndex = KitSkinTones.IndexForTone(appearance.SkinTone);
                uint hEye = ClubKitFactory.StableHash((playerId ?? "") + "#eye");
                look.EyeTone = look.SkinIndex <= 1 ? ((hEye % 8u) / 7f) : 0.05f * (hEye % 4u);
                ComputeIrisRgb(look.EyeTone, look.SkinIndex, hEye, out look.EyeR, out look.EyeG, out look.EyeB);
            }
            if (appearance.HairStyle != null && TryHairStyle(appearance.HairStyle, out var hair)) look.Hair = hair;
            if (appearance.HasHairColour && KitColorUtility.TryParseHex(appearance.HairColour, out var hairColour))
                look.HairColour = hairColour;
            // An appearance block without facialHair means clean-shaven (roster authors omit it on purpose).
            look.Facial = appearance.FacialHair != null && TryFacialHair(appearance.FacialHair, out var facial)
                ? facial
                : FacialHair.None;
            if (appearance.HasBootColour && KitColorUtility.TryParseHex(appearance.BootColour, out var boot))
            {
                look.BootBase = boot;
                // Accent: dark trim on light boots, otherwise the seeded accent unless it is too close to the base.
                if (JerseyComparer.GetLuminance(boot) > 0.55f) look.BootAccent = new SimpleColor(0.07f, 0.07f, 0.08f);
                else if (JerseyComparer.ColorDistance(look.BootAccent, boot) < 0.35f) look.BootAccent = SimpleColor.White;
            }
            return look;
        }

        /// <summary>Roster hair token (RosterAppearance.HairStyles) to HairStyle enum.</summary>
        public static bool TryHairStyle(string token, out HairStyle style)
        {
            switch (token)
            {
                case "buzz": style = HairStyle.Buzz; return true;
                case "short": style = HairStyle.Short; return true;
                case "curly": style = HairStyle.Curly; return true;
                case "afro": style = HairStyle.Afro; return true;
                case "long_tied": style = HairStyle.Tied; return true;
                case "bald": style = HairStyle.Bald; return true;
                case "braids": style = HairStyle.Braids; return true;
                case "parted": style = HairStyle.Parted; return true;
                default: style = HairStyle.Short; return false;
            }
        }

        /// <summary>Roster facial-hair token (RosterAppearance.FacialHairStyles) to FacialHair enum.</summary>
        public static bool TryFacialHair(string token, out FacialHair facial)
        {
            switch (token)
            {
                case "none": facial = FacialHair.None; return true;
                case "stubble": facial = FacialHair.Stubble; return true;
                case "beard": facial = FacialHair.Beard; return true;
                case "goatee": facial = FacialHair.Goatee; return true;
                case "moustache": facial = FacialHair.Moustache; return true;
                default: facial = FacialHair.None; return false;
            }
        }

        /// <summary>Look for a roster player id (stable across runs).</summary>
        public static PlayerLook ForPlayer(string playerId)
        {
            string id = playerId ?? "";
            uint h = ClubKitFactory.StableHash(id + "#look");
            var look = new PlayerLook();
            look.SkinIndex = string.IsNullOrEmpty(id)
                ? KitSkinTones.Palette.Length / 2
                : (int)(ClubKitFactory.StableHash(id) % (uint)KitSkinTones.Palette.Length);
            look.Skin = KitSkinTones.ForPlayer(playerId);

            uint r = h % 100u;
            look.Hair = r < 6u ? HairStyle.Bald
                : r < 24u ? HairStyle.Buzz
                : r < 50u ? HairStyle.Short
                : r < 66u ? HairStyle.Parted
                : r < 82u ? HairStyle.Curly
                : r < 91u ? HairStyle.Tied
                : r < 96u ? HairStyle.Afro
                : HairStyle.Braids;

            uint f = (h >> 8) % 100u;
            // Without roster data: mostly clean-shaven, some light stubble, never a full beard or goatee.
            look.Facial = f < 80u ? FacialHair.None : FacialHair.Stubble;

            // Darker skin tones mostly pair with black / dark brown hair; lighter ones use the whole range.
            uint c = (h >> 16) % 100u;
            int hairIndex;
            if (look.SkinIndex >= 3) hairIndex = c < 70u ? 0 : 1;
            else hairIndex = (int)((h >> 16) % (uint)HairColours.Length);
            look.HairColour = KitColorUtility.ParseOrDefault(HairColours[hairIndex], new SimpleColor(0.1f, 0.07f, 0.05f));

            uint hEye = ClubKitFactory.StableHash(id + "#eye");
            look.EyeTone = look.SkinIndex <= 1 ? ((hEye % 8u) / 7f) : 0.05f * (hEye % 4u);
            ComputeIrisRgb(look.EyeTone, look.SkinIndex, hEye, out look.EyeR, out look.EyeG, out look.EyeB);

            look.FaceMorphWeights = ComputeFaceMorphs(id);

            KitBootColours.ForPlayer(playerId, out look.BootBase, out look.BootAccent);
            return look;
        }

        private static float[] ComputeFaceMorphs(string id)
        {
            var weights = new float[FaceMorphNames.Length];
            uint s0 = ClubKitFactory.StableHash(id + "#faceA");
            uint s1 = ClubKitFactory.StableHash(id + "#faceB");
            // Keep JawWide (0) and JawNarrow (1) mutually exclusive so they sculpt rather than cancel.
            uint jawPick = s0 % 3u;
            if (jawPick == 0u) weights[0] = 0.15f + 0.60f * (((s0 >> 4) & 0xFFu) / 255f);
            else if (jawPick == 1u) weights[1] = 0.15f + 0.60f * (((s0 >> 4) & 0xFFu) / 255f);

            for (int i = 2; i < weights.Length; i++)
            {
                uint word = ((i & 1) == 0 ? s0 : s1) ^ (uint)(i * 2654435761u);
                word = (word ^ (word >> 13)) * 1274126177u;
                float u = ((word >> 8) & 0xFFu) / 255f;
                // Subtle realistic facial variation (0..0.75) to preserve natural athletic proportions.
                weights[i] = u * 0.75f;
            }
            return weights;
        }

        private static void ComputeIrisRgb(float eyeTone, int skinIndex, uint seed, out float r, out float g, out float b)
        {
            float t = eyeTone < 0f ? 0f : (eyeTone > 1f ? 1f : eyeTone);
            float jitter = (((seed >> 12) & 0x1Fu) / 31f - 0.5f) * 0.04f;
            if (t < 0.25f)
            {
                // Deep brown to warm chestnut brown.
                float k = t / 0.25f;
                float darkShift = skinIndex >= 4 ? 0.85f : 1.0f;
                r = (0.14f + 0.12f * k) * darkShift;
                g = (0.08f + 0.08f * k) * darkShift;
                b = (0.05f + 0.04f * k) * darkShift;
            }
            else if (t < 0.52f)
            {
                // Warm amber to olive-hazel.
                float k = (t - 0.25f) / 0.27f;
                r = 0.28f + 0.05f * k;
                g = 0.20f + 0.11f * k;
                b = 0.09f + 0.07f * k;
            }
            else if (t < 0.78f)
            {
                // Hazel-green to sea-green.
                float k = (t - 0.52f) / 0.26f;
                r = 0.24f - 0.04f * k;
                g = 0.32f + 0.06f * k;
                b = 0.20f + 0.12f * k;
            }
            else
            {
                // Steel-blue to crisp blue-grey.
                float k = (t - 0.78f) / 0.22f;
                r = 0.20f + 0.08f * k;
                g = 0.34f + 0.08f * k;
                b = 0.48f + 0.08f * k;
            }
            r = Clamp01(r + jitter);
            g = Clamp01(g + jitter * 0.7f);
            b = Clamp01(b + jitter * 0.5f);
        }

        private static float Clamp01(float v) => v < 0f ? 0f : (v > 1f ? 1f : v);
    }
}
