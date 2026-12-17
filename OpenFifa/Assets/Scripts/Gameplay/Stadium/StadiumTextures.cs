using OpenFifa.Core;
using UnityEngine;

namespace OpenFifa.Gameplay
{
    /// <summary>Colour cells of the stadium palette atlas (one Lit material for all structure).</summary>
    public enum StadiumCell
    {
        Concrete = 0,
        ConcreteDark = 1,
        Tread = 2,
        Roof = 3,
        RoofUnder = 4,
        Fascia = 5,
        FasciaAway = 6,
        Steel = 7,
        Glass = 8,
        Tunnel = 9,
        Apron = 10,
        BoardBack = 11,
        Bench = 12,
        White = 13,
        Wall = 14,
        LampFrame = 15,
    }

    /// <summary>
    /// Procedural textures for the stadium, generated at runtime (no asset files): palette atlas, crowd cards,
    /// LED board panels and the soft light halo. All deterministic for a given seed.
    /// </summary>
    public static class StadiumTextures
    {
        public const int PaletteCells = 4;     // 4 x 4 cells
        public const int PaletteCellPx = 8;
        public const int CrowdSeatPx = 32;
        public const int CrowdSeatsPerTile = 32;
        public const int CrowdBandPx = CrowdVariation.CardBandPx;
        /// <summary>Card height in metres that one crowd band covers (tread to above the heads).</summary>
        public const float CrowdCardHeight = 1.3f;
        public const float SeatWidth = 0.5f;
        public static float CrowdTileMetres => CrowdSeatsPerTile * SeatWidth;
        public const float LedTileMetres = 12f;

        /// <summary>UV of the centre of a palette cell.</summary>
        public static Vector2 CellUv(StadiumCell cell)
        {
            int i = (int)cell;
            return new Vector2(((i % PaletteCells) + 0.5f) / PaletteCells, ((i / PaletteCells) + 0.5f) / PaletteCells);
        }

        public static Texture2D NewPalette()
        {
            int n = PaletteCells * PaletteCellPx;
            return new Texture2D(n, n, TextureFormat.RGBA32, false)
            {
                name = "StadiumPalette",
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp,
            };
        }

        public static void FillPalette(Texture2D tex, Color home, Color away)
        {
            var cells = new Color[PaletteCells * PaletteCells];
            cells[(int)StadiumCell.Concrete] = new Color(0.54f, 0.55f, 0.56f);
            cells[(int)StadiumCell.ConcreteDark] = new Color(0.17f, 0.19f, 0.23f);
            cells[(int)StadiumCell.Tread] = new Color(0.39f, 0.40f, 0.42f);
            cells[(int)StadiumCell.Roof] = new Color(0.60f, 0.63f, 0.68f);
            cells[(int)StadiumCell.RoofUnder] = new Color(0.84f, 0.86f, 0.89f);
            cells[(int)StadiumCell.Fascia] = Color.Lerp(Shade(home, 0.72f), new Color(0.08f, 0.11f, 0.18f), 0.42f);
            cells[(int)StadiumCell.FasciaAway] = Color.Lerp(Shade(away, 0.72f), new Color(0.08f, 0.11f, 0.18f), 0.42f);
            cells[(int)StadiumCell.Steel] = new Color(0.42f, 0.45f, 0.50f);
            cells[(int)StadiumCell.Glass] = new Color(0.56f, 0.68f, 0.78f);
            cells[(int)StadiumCell.Tunnel] = new Color(0.05f, 0.055f, 0.07f);
            cells[(int)StadiumCell.Apron] = new Color(0.13f, 0.23f, 0.13f);
            cells[(int)StadiumCell.BoardBack] = new Color(0.11f, 0.12f, 0.15f);
            cells[(int)StadiumCell.Bench] = Color.Lerp(Shade(home, 0.72f), new Color(0.24f, 0.27f, 0.32f), 0.34f);
            cells[(int)StadiumCell.White] = new Color(0.91f, 0.91f, 0.92f);
            cells[(int)StadiumCell.Wall] = new Color(0.11f, 0.13f, 0.18f);
            cells[(int)StadiumCell.LampFrame] = new Color(0.10f, 0.11f, 0.13f);
            int n = PaletteCells * PaletteCellPx;
            var px = new Color32[n * n];
            for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
                px[y * n + x] = cells[(y / PaletteCellPx) * PaletteCells + x / PaletteCellPx];
            tex.SetPixels32(px);
            tex.Apply(false, false);
        }

        public static Texture2D NewCrowd()
        {
            return new Texture2D(CrowdSeatPx * CrowdSeatsPerTile, CrowdBandPx * CrowdVariation.TotalRows, TextureFormat.RGBA32, true)
            {
                name = "StadiumCrowdCards",
                filterMode = FilterMode.Trilinear,
                wrapMode = TextureWrapMode.Repeat,
                anisoLevel = 4,
                mipMapBias = -0.3f,
            };
        }

        private static readonly Color[] SkinTones =
        {
            new Color(0.96f, 0.80f, 0.69f), new Color(0.90f, 0.72f, 0.58f), new Color(0.80f, 0.60f, 0.45f),
            new Color(0.65f, 0.46f, 0.33f), new Color(0.47f, 0.32f, 0.22f), new Color(0.33f, 0.22f, 0.15f),
        };

        private static readonly Color[] NeutralShirts =
        {
            new Color(0.12f, 0.12f, 0.14f), new Color(0.88f, 0.88f, 0.86f), new Color(0.38f, 0.4f, 0.44f),
            new Color(0.15f, 0.22f, 0.42f), new Color(0.3f, 0.45f, 0.65f), new Color(0.5f, 0.38f, 0.25f),
            new Color(0.25f, 0.38f, 0.22f), new Color(0.7f, 0.66f, 0.55f), new Color(0.75f, 0.2f, 0.2f),
            new Color(0.9f, 0.75f, 0.2f),
        };

        private static readonly Color[] HairTones =
        {
            new Color(0.08f, 0.06f, 0.05f), new Color(0.2f, 0.13f, 0.08f), new Color(0.35f, 0.24f, 0.13f),
            new Color(0.55f, 0.42f, 0.25f), new Color(0.6f, 0.6f, 0.6f),
        };

        /// <summary>
        /// Seated spectators: <see cref="StadiumCrowd.BandCount"/> crowd mixes x <see cref="CrowdVariation.VariantsPerBand"/>
        /// variant rows, each a 64 px card (<see cref="CrowdCardHeight"/> m) of 32 seats x 32 px. Figures are drawn big and
        /// flat (wide shirt blocks, 16 px heads, little dark gap) so they read as people, not 1-2 px noise, at broadcast
        /// distance. The top CrowdVariation.CardTopPadPx (8) px of every card are background and the bob is clamped inside them, so a card never shows a neighbouring row.
        /// </summary>
        public static void FillCrowd(Texture2D tex, Color home, Color away, uint seed)
        {
            tex.SetPixels(CrowdPixels(tex.width, tex.height, home, away, seed));
            tex.Apply(true, false);
        }

        /// <summary>Pixels for <see cref="FillCrowd"/> (row-major, y = 0 at the bottom); no texture needed, so it can be previewed offline.</summary>
        public static Color[] CrowdPixels(int w, int h, Color home, Color away, uint seed)
        {
            var px = new Color[w * h];
            var bg = new Color(0.075f, 0.082f, 0.098f);
            var seat = Color.Lerp(Shade(home, 0.44f), new Color(0.13f, 0.15f, 0.21f), 0.58f);
            for (int i = 0; i < px.Length; i++) px[i] = bg;

            for (int band = 0; band < StadiumCrowd.BandCount; band++)
            for (int variant = 0; variant < CrowdVariation.VariantsPerBand; variant++)
            {
                int y0 = (band * CrowdVariation.VariantsPerBand + variant) * CrowdBandPx;
                uint vs = seed ^ (uint)(variant * 0x51ED27u);
                for (int s = 0; s < CrowdSeatsPerTile; s++)
                {
                    uint hsh = StadiumCrowd.Hash((uint)(band * 977 + variant * 7919 + s * 131) ^ seed);
                    float r0 = StadiumCrowd.Unit(hsh), r1 = StadiumCrowd.Unit(StadiumCrowd.Hash(hsh + 1)),
                        r2 = StadiumCrowd.Unit(StadiumCrowd.Hash(hsh + 2)), r3 = StadiumCrowd.Unit(StadiumCrowd.Hash(hsh + 3)),
                        r4 = StadiumCrowd.Unit(StadiumCrowd.Hash(hsh + 4)), r5 = StadiumCrowd.Unit(StadiumCrowd.Hash(hsh + 5));
                    int cx = s * CrowdSeatPx + CrowdSeatPx / 2;
                    // Seat back with crisp bevelled rim & under-rim shadow recess (shows on empty seats and between spectators).
                    FillRect(px, w, h, cx - 13, y0 + 8, cx + 13, y0 + 31, seat * 0.66f, seat * 1.04f, 3f);
                    FillRect(px, w, h, cx - 12, y0 + 26, cx + 12, y0 + 28, seat * 0.55f, seat * 0.62f, 0f);
                    FillRect(px, w, h, cx - 12, y0 + 28, cx + 12, y0 + 31, seat * 1.26f, seat * 1.44f, 1f);
                    int kind = StadiumCrowd.SeatKind(band, s, vs);
                    if (kind < 0) continue;

                    Color baseClub = kind == 0 ? home : away;
                    Color shirt = kind < 2 ? baseClub : NeutralShirts[(int)(r0 * NeutralShirts.Length) % NeutralShirts.Length];
                    shirt = Shade(shirt, 0.80f + 0.34f * r1);
                    Color accent = shirt.grayscale > 0.6f ? new Color(0.12f, 0.14f, 0.18f) : new Color(0.96f, 0.96f, 0.97f);
                    int jx = cx + (int)((r2 - 0.5f) * 4f);
                    int halfW = 11 + (int)(r3 * 3f);
                    int shoulder = y0 + CrowdVariation.ShoulderBasePx + Mathf.Min(CrowdVariation.ShoulderJitterPx, (int)(r4 * 4f));
                    int headR = CrowdVariation.HeadRadiusMaxPx - 1 + (r5 > 0.6f ? 1 : 0);
                    int headY = shoulder + headR + 1;
                    int armTop = y0 + CrowdBandPx - CrowdVariation.CardTopPadPx - 1; // strictly inside top pad
                    var skin = SkinTones[(int)(r1 * 97f) % SkinTones.Length];
                    var hair = HairTones[(int)(r0 * 53f) % HairTones.Length];

                    // Raised arms or held scarf on enthusiastic supporters (kept strictly below top pad).
                    if (r5 < 0.11f)
                    {
                        FillRect(px, w, h, jx - halfW - 2, shoulder - 5, jx - halfW + 3, armTop, shirt * 0.85f, shirt, 1f);
                        FillRect(px, w, h, jx + halfW - 3, shoulder - 5, jx + halfW + 2, armTop, shirt * 0.85f, shirt, 1f);
                        if (kind < 2 && r2 > 0.45f)
                        {
                            // Overhead club scarf stretched between raised hands
                            FillRect(px, w, h, jx - halfW - 1, armTop - 4, jx + halfW + 1, armTop, baseClub, accent, 0f);
                        }
                    }

                    // Torso: shaded jersey with club pattern variety (stripes, sash, hoop, jacket over shirt)
                    FillRect(px, w, h, jx - halfW, y0 + 6, jx + halfW, shoulder, shirt * 0.64f, shirt * 1.07f, 5f);
                    if (kind < 2)
                    {
                        int style = (int)(r3 * 5f);
                        if (style == 0)
                        {
                            // Vertical kit stripes
                            FillRect(px, w, h, jx - 6, y0 + 8, jx - 2, shoulder - 1, accent * 0.78f, accent * 0.92f, 0f);
                            FillRect(px, w, h, jx + 2, y0 + 8, jx + 6, shoulder - 1, accent * 0.78f, accent * 0.92f, 0f);
                        }
                        else if (style == 1)
                        {
                            // Chest band / hoop
                            FillRect(px, w, h, jx - halfW + 1, shoulder - 12, jx + halfW - 1, shoulder - 6, accent * 0.82f, accent * 0.95f, 0f);
                        }
                        else if (style == 2)
                        {
                            // Dark jacket worn open over team shirt
                            Color jacket = new Color(0.14f, 0.16f, 0.2f);
                            FillRect(px, w, h, jx - halfW, y0 + 6, jx - 4, shoulder, jacket * 0.8f, jacket * 1.1f, 3f);
                            FillRect(px, w, h, jx + 4, y0 + 6, jx + halfW, shoulder, jacket * 0.8f, jacket * 1.1f, 3f);
                        }
                        else if (style == 3)
                        {
                            // Club scarf around neck & chest
                            FillRect(px, w, h, jx - 6, shoulder - 5, jx + 6, shoulder - 1, accent * 0.85f, accent * 0.95f, 1f);
                            FillRect(px, w, h, jx - 4, shoulder - 13, jx - 1, shoulder - 4, baseClub * 0.9f, accent * 0.9f, 0f);
                        }
                    }
                    else if (r4 > 0.55f)
                    {
                        // Subtle collar/zipper detail on neutral fans
                        FillRect(px, w, h, jx - 2, shoulder - 8, jx + 2, shoulder - 1, shirt * 1.18f, shirt * 1.25f, 0f);
                    }

                    // Subtle side shading for shoulder separation
                    FillRect(px, w, h, jx - halfW, y0 + 6, jx - halfW + 2, shoulder - 4, shirt * 0.55f, shirt * 0.65f, 0f);
                    FillRect(px, w, h, jx + halfW - 2, y0 + 6, jx + halfW, shoulder - 4, shirt * 0.55f, shirt * 0.65f, 0f);

                    // Neck, shaded head, and occasional club cap/beanie
                    FillRect(px, w, h, jx - 3, shoulder - 1, jx + 3, shoulder + 2, skin * 0.76f, skin * 0.82f, 0f);
                    FillCircle(px, w, h, jx, headY, headR, skin, hair, r3 > 0.25f ? 0.2f : 1.1f);
                    if (kind < 2 && r1 > 0.82f && headY + headR <= armTop)
                    {
                        FillRect(px, w, h, jx - headR + 1, headY + 2, jx + headR - 1, headY + headR, baseClub * 0.85f, accent * 0.9f, 2f);
                    }
                }
            }
            return px;
        }

        /// <summary>One ad cell is LedAdPx x LedRowPx; the texture holds the ad row (top) and the goal row (bottom).</summary>
        public const int LedAdPx = 384, LedRowPx = 72;

        public static Texture2D NewLed()
        {
            return new Texture2D(LedAdPx * LedBoardSchedule.AdCount, LedRowPx * 2, TextureFormat.RGBA32, true)
            {
                name = "StadiumLedBoards",
                filterMode = FilterMode.Trilinear,
                wrapMode = TextureWrapMode.Repeat,
                anisoLevel = 8,
                mipMapBias = -0.45f,
            };
        }

        /// <summary>Original, sponsor-free wordmarks (generic football phrases; no real brands).</summary>
        public static readonly string[] LedWords =
        {
            "OPENFOOTBALL", "FAIR PLAY", "MATCHDAY", "RESPECT", "PITCHSIDE", "KICK OFF", "TEAM SPIRIT", "GOAL RUSH",
        };

        /// <summary>
        /// Eight ad designs (background, graphic and a pixel-font wordmark in club and neutral colours) in the top row,
        /// and the goal graphic ("GOAL!" on alternating club colours) in the bottom row.
        /// </summary>
        public static void FillLed(Texture2D tex, Color home, Color away)
            => FillLed(tex, home, away, null, null);

        /// <summary>Populates the LED strip with Home/Away club colours, club names, and canonical 3-letter short codes.</summary>
        public static void FillLed(Texture2D tex, Color home, Color away, string homeName, string awayName,
            string homeShort = null, string awayShort = null)
        {
            tex.SetPixels(LedPixels(tex.width, tex.height, home, away, homeName, awayName, homeShort, awayShort));
            tex.Apply(true, false);
        }

        /// <summary>Pixels for <see cref="FillLed"/> (row-major, y = 0 at the bottom).</summary>
        public static Color[] LedPixels(int w, int h, Color home, Color away, string homeName = null, string awayName = null,
            string homeShort = null, string awayShort = null)
        {
            var px = new Color[w * h];
            Color homeDark = Shade(home, 0.42f);
            Color awayDark = Shade(away, 0.42f);
            Color homeAccent = home.grayscale > 0.65f ? new Color(0.06f, 0.08f, 0.12f) : Color.white;
            Color awayAccent = away.grayscale > 0.65f ? new Color(0.06f, 0.08f, 0.12f) : Color.white;

            Color[] bgs =
            {
                Shade(home, 0.78f), new Color(0.02f, 0.03f, 0.085f), new Color(0.94f, 0.94f, 0.95f), Shade(away, 0.74f),
                new Color(0.015f, 0.19f, 0.25f), new Color(0.025f, 0.03f, 0.055f), new Color(0.96f, 0.74f, 0.05f), homeDark,
            };
            Color[] fgs =
            {
                homeAccent, new Color(0.24f, 0.90f, 1f), Shade(home, 0.84f), awayAccent,
                new Color(0.98f, 0.98f, 0.98f), new Color(1f, 0.60f, 0.16f), new Color(0.04f, 0.05f, 0.08f), new Color(1f, 0.92f, 0.40f),
            };

            string homeWord = SanitizeLedWord(homeName);
            string awayWord = SanitizeLedWord(awayName);
            string[] words = (string[])LedWords.Clone();
            if (!string.IsNullOrEmpty(homeWord)) words[0] = homeWord;
            if (!string.IsNullOrEmpty(awayWord)) words[3] = awayWord;
            if (!string.IsNullOrEmpty(homeWord) && !string.IsNullOrEmpty(awayWord))
            {
                // Use canonical 3-letter roster short codes (matching HUD scorebug 100%, e.g. KMU V ASH).
                string hTag = !string.IsNullOrEmpty(homeShort) ? SanitizeLedWord(homeShort) : ShortCode(homeWord);
                string aTag = !string.IsNullOrEmpty(awayShort) ? SanitizeLedWord(awayShort) : ShortCode(awayWord);
                if (!string.IsNullOrEmpty(hTag) && !string.IsNullOrEmpty(aTag))
                    words[7] = hTag + " V " + aTag;
            }

            int row = LedRowPx;
            for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int ad = x / LedAdPx;
                int lx = x % LedAdPx;
                bool goalRow = y < row;
                int ly = goalRow ? y : y - row;
                float u = lx / (float)LedAdPx, v = ly / (float)(row - 1);
                Color c;
                if (goalRow)
                {
                    bool homeCell = (ad & 1) == 0;
                    var gb = Color.Lerp(homeCell ? Shade(home, 0.88f) : Shade(away, 0.88f), homeCell ? homeDark : awayDark, Mathf.Abs(v - 0.5f) * 0.7f);
                    var gf = homeCell ? homeAccent : awayAccent;
                    bool chevrons = Mathf.Abs(Mathf.Repeat(u * 11f - Mathf.Abs(v - 0.5f) * 2.2f, 1f) - 0.5f) < 0.08f && (u < 0.22f || u > 0.78f);
                    bool trim = v < 0.09f || v > 0.91f;
                    bool ink = TextInk("GOAL!", lx, ly, LedAdPx, row, 6) || chevrons || trim;
                    c = ink ? gf : gb;
                }
                else
                {
                    bool fg;
                    switch (ad % 4)
                    {
                        case 0: fg = u < 0.11f && v > 0.20f && v < 0.80f && ((int)(u * 54) & 1) == 0; break;
                        case 1: fg = u < 0.11f && Mathf.Abs(Mathf.Repeat(u * 18f - Mathf.Abs(v - 0.5f) * 1.6f, 1f) - 0.5f) < 0.18f; break;
                        case 2: { float dx = (u - 0.055f) * LedAdPx / row, dy = v - 0.5f; float r = Mathf.Sqrt(dx * dx + dy * dy); fg = r > 0.16f && r < 0.29f; break; }
                        default: fg = u < 0.11f && Mathf.Repeat(u * 28f + v * 1.5f, 1f) < 0.45f && v > 0.14f && v < 0.86f; break;
                    }
                    // Subtle top/bottom club accent rail on club-themed slots
                    if ((ad == 0 || ad == 3 || ad == 7) && (v < 0.08f || v > 0.92f)) fg = true;

                    int tx = (int)(LedAdPx * 0.12f);
                    fg |= TextInk(words[ad % words.Length], lx - tx, ly, LedAdPx - tx, row, 5);
                    Color bgGrad = Color.Lerp(bgs[ad], bgs[ad] * 0.82f, Mathf.Abs(v - 0.5f) * 1.4f);
                    c = fg ? fgs[ad] : bgGrad;
                }
                // Crisp dark pixel border + subtle LED pitch matrix scanline
                if (lx <= 1 || ly <= 1 || ly >= row - 2) c = new Color(0.01f, 0.012f, 0.02f);
                if ((y & 1) == 1) c *= 0.93f;
                c.a = 1f;
                px[y * w + x] = c;
            }
            return px;
        }

        private static string SanitizeLedWord(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            string upper = raw.Trim().ToUpperInvariant();
            var sb = new System.Text.StringBuilder(20);
            for (int i = 0; i < upper.Length && sb.Length < 20; i++)
            {
                char ch = upper[i];
                if (PixelFont.Supports(ch)) sb.Append(ch);
            }
            string s = sb.ToString().Trim();
            return s.Length >= 2 ? s : null;
        }

        private static string ShortCode(string cleanUpper)
        {
            string[] parts = cleanUpper.Split(new[] { ' ' }, System.StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2 && parts[0].Length >= 2 && parts[1].Length >= 1)
                return parts[0].Substring(0, 2) + parts[1].Substring(0, 1);
            string tok = ShortToken(cleanUpper);
            return tok.Length > 3 ? tok.Substring(0, 3) : tok;
        }

        private static string ShortToken(string cleanUpper)
        {
            string[] parts = cleanUpper.Split(new[] { ' ' }, System.StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) return cleanUpper;
            string token = parts[0];
            if ((token == "AFC" || token == "FC") && parts.Length > 1) token = parts[1];
            return token.Length > 9 ? token.Substring(0, 9) : token;
        }

        /// <summary>Pixel-font text centred in a cellW x cellH cell at an integer scale (enforces legible min scale >= 2). y = 0 is the bottom row.</summary>
        private static bool TextInk(string text, int x, int y, int cellW, int cellH, int scale)
        {
            int tw = PixelFont.Width(text);
            while (scale > 2 && tw * scale > cellW - 8) scale--;
            int ox = (cellW - tw * scale) / 2, oy = (cellH - PixelFont.GlyphHeight * scale) / 2;
            int fx = x - ox, fy = y - oy;
            if (fx < 0 || fy < 0) return false;
            fx /= scale;
            fy /= scale;
            return PixelFont.TextPixel(text, fx, PixelFont.GlyphHeight - 1 - fy);
        }

        /// <summary>Soft radial glow, premultiplied (rgb fades with alpha), for additive or alpha-blended halos.</summary>
        public static Texture2D NewHalo()
        {
            const int N = 64;
            var tex = new Texture2D(N, N, TextureFormat.RGBA32, true)
            {
                name = "StadiumHalo",
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
            };
            var px = new Color[N * N];
            for (int y = 0; y < N; y++)
            for (int x = 0; x < N; x++)
            {
                float dx = (x + 0.5f) / N * 2f - 1f, dy = (y + 0.5f) / N * 2f - 1f;
                float r = Mathf.Sqrt(dx * dx + dy * dy);
                float a = Mathf.Clamp01(1f - r);
                a = a * a * (0.35f + 0.65f * a) + (r < 0.12f ? 0.4f * (1f - r / 0.12f) : 0f);
                a = Mathf.Clamp01(a);
                px[y * N + x] = new Color(a, a * 0.97f, a * 0.9f, a);
            }
            tex.SetPixels(px);
            tex.Apply(true, true);
            return tex;
        }

        /// <summary>Soft-edged longitudinal &amp; radial beam texture for volumetric floodlight cones (additive).</summary>
        public static Texture2D NewLightBeam()
        {
            const int N = 64;
            var tex = new Texture2D(N, N, TextureFormat.RGBA32, true)
            {
                name = "FloodlightBeam",
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
            };
            var px = new Color[N * N];
            for (int y = 0; y < N; y++)
            {
                float v = (y + 0.5f) / N; // 0 near lamp, 1 far end
                float nearFade = Mathf.SmoothStep(0f, 0.10f, v);
                float farFade = Mathf.Pow(1f - v, 2.0f);
                float longitudinal = nearFade * farFade;
                for (int x = 0; x < N; x++)
                {
                    float u = (x + 0.5f) / N;
                    float lateral = Mathf.Pow(Mathf.Sin(Mathf.PI * u), 2.1f);
                    float intensity = Mathf.Clamp01(longitudinal * lateral);
                    px[y * N + x] = new Color(intensity, intensity, intensity, intensity);
                }
            }
            tex.SetPixels(px);
            tex.Apply(true, true);
            return tex;
        }

        /// <summary>4-point crisp star flare texture for stadium crowd camera flashbulbs (additive).</summary>
        public static Texture2D NewFlash()
        {
            const int N = 64;
            var tex = new Texture2D(N, N, TextureFormat.RGBA32, true)
            {
                name = "CrowdFlashStar",
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
            };
            var px = new Color[N * N];
            for (int y = 0; y < N; y++)
            for (int x = 0; x < N; x++)
            {
                float dx = (x + 0.5f) / N * 2f - 1f;
                float dy = (y + 0.5f) / N * 2f - 1f;
                float r = Mathf.Sqrt(dx * dx + dy * dy);
                float core = Mathf.Exp(-r * r * 14f) * Mathf.Clamp01(1f - r);
                float spikeX = Mathf.Exp(-Mathf.Abs(dy) * 18f) * Mathf.Clamp01(1f - Mathf.Abs(dx));
                float spikeY = Mathf.Exp(-Mathf.Abs(dx) * 18f) * Mathf.Clamp01(1f - Mathf.Abs(dy));
                float a = Mathf.Clamp01(core + 0.65f * (spikeX + spikeY) * Mathf.Clamp01(1f - r));
                px[y * N + x] = new Color(a * 0.92f, a * 0.96f, a, a);
            }
            tex.SetPixels(px);
            tex.Apply(true, true);
            return tex;
        }

        public static Texture2D NewCrowdFlagsAtlas()
        {
            return new Texture2D(64, 32, TextureFormat.RGBA32, true)
            {
                name = "CrowdFlagsAtlas",
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
            };
        }

        /// <summary>4 supporter flag patterns: Home stripe, Away stripe, Home checker, Away hoist.</summary>
        public static void FillCrowdFlagsAtlas(Texture2D tex, Color home, Color away)
        {
            const int w = 64, h = 32;
            var px = new Color[w * h];
            Color homeAcc = home.grayscale > 0.65f ? new Color(0.12f, 0.14f, 0.18f) : Color.white;
            Color awayAcc = away.grayscale > 0.65f ? new Color(0.12f, 0.14f, 0.18f) : Color.white;
            for (int y = 0; y < h; y++)
            {
                int row = y / 16;
                float v = (y % 16) / 15f;
                for (int x = 0; x < w; x++)
                {
                    int col = x / 32;
                    float u = (x % 32) / 31f;
                    int cell = row * 2 + col;
                    Color c;
                    switch (cell)
                    {
                        case 0: // Home horizontal triband
                            c = (v > 0.34f && v < 0.66f) ? homeAcc : home;
                            break;
                        case 1: // Away horizontal triband
                            c = (v > 0.34f && v < 0.66f) ? awayAcc : away;
                            break;
                        case 2: // Home diagonal cross / quartered
                            c = (((x / 8) + (y / 8)) & 1) == 0 ? home : homeAcc;
                            break;
                        default: // Away vertical split
                            c = u < 0.45f ? awayAcc : away;
                            break;
                    }
                    c.a = 1f;
                    px[y * w + x] = c;
                }
            }
            tex.SetPixels(px);
            tex.Apply(true, false);
        }

        private static Color Shade(Color c, float k) => new Color(Mathf.Clamp01(c.r * k), Mathf.Clamp01(c.g * k), Mathf.Clamp01(c.b * k), 1f);

        /// <summary>Rectangle [x0,x1) x [y0,y1) with a bottom-to-top colour ramp and optional rounded top corners.</summary>
        private static void FillRect(Color[] px, int w, int h, int x0, int y0, int x1, int y1, Color bottom, Color top, float cornerR)
        {
            for (int y = Mathf.Max(0, y0); y < Mathf.Min(h, y1); y++)
            {
                float t = y1 - 1 > y0 ? (y - y0) / (float)(y1 - 1 - y0) : 1f;
                var c = Color.Lerp(bottom, top, t);
                c.a = 1f;
                for (int xx = x0; xx < x1; xx++)
                {
                    if (cornerR > 0f)
                    {
                        float cy = y1 - cornerR;
                        if (y > cy)
                        {
                            float cxl = x0 + cornerR, cxr = x1 - 1 - cornerR;
                            float ddx = xx < cxl ? cxl - xx : xx > cxr ? xx - cxr : 0f;
                            float ddy = y - cy;
                            if (ddx * ddx + ddy * ddy > cornerR * cornerR) continue;
                        }
                    }
                    int x = ((xx % w) + w) % w;
                    px[y * w + x] = c;
                }
            }
        }

        /// <summary>Head disc: skin, with hair over the top part (hairFrom = fraction of radius above centre where hair starts).</summary>
        private static void FillCircle(Color[] px, int w, int h, int cx, int cy, int r, Color skin, Color hair, float hairFrom)
        {
            for (int y = cy - r; y <= cy + r; y++)
            {
                if (y < 0 || y >= h) continue;
                for (int xx = cx - r; xx <= cx + r; xx++)
                {
                    float dx = xx - cx, dy = y - cy;
                    if (dx * dx + dy * dy > (r + 0.3f) * (r + 0.3f)) continue;
                    var c = dy > hairFrom * r ? hair : skin * (0.85f + 0.15f * (dy / r + 1f) * 0.5f);
                    c.a = 1f;
                    int x = ((xx % w) + w) % w;
                    px[y * w + x] = c;
                }
            }
        }
    }
}
