using System;
using OpenFifa.Core;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem.UI;
using UnityEngine.UI;

namespace OpenFifa.Gameplay.SinglePlayer.UI
{
    /// <summary>
    /// Shared EA FC 27 visual tokens, procedural 9-sliced UI sprites, LiberationSans SDF typography,
    /// club crest/rating utilities, EventSystem bootstrap, and interactive widget builders.
    /// Zero external art dependencies; all procedural textures/sprites are generated once and cached.
    /// </summary>
    public static class EaFcTheme
    {
        // Core EA FC 27 palette
        public static readonly Color BgDeep = new Color(0.031f, 0.043f, 0.071f, 0.96f);        // #080B12
        public static readonly Color PanelDark = new Color(0.051f, 0.067f, 0.098f, 0.92f);     // #0D1119
        public static readonly Color PanelMid = new Color(0.082f, 0.110f, 0.157f, 0.94f);      // #151C28
        public static readonly Color PanelElevated = new Color(0.118f, 0.153f, 0.220f, 0.96f); // #1E2738
        public static readonly Color GlassBackdrop = new Color(0.031f, 0.043f, 0.071f, 0.68f);
        public static readonly Color GlassCard = new Color(0.051f, 0.067f, 0.098f, 0.88f);

        public static readonly Color AccentVolt = new Color(0.220f, 0.961f, 0.482f, 1f);       // #38F57B
        public static readonly Color AccentVoltSoft = new Color(0.220f, 0.961f, 0.482f, 0.22f);
        public static readonly Color AccentCyan = new Color(0.000f, 0.831f, 1.000f, 1f);       // #00D4FF
        public static readonly Color AccentCyanSoft = new Color(0.000f, 0.831f, 1.000f, 0.20f);
        public static readonly Color AccentAmber = new Color(1.000f, 0.820f, 0.231f, 1f);      // #FFD13B
        public static readonly Color AccentCrimson = new Color(1.000f, 0.231f, 0.341f, 1f);    // #FF3B57

        public static readonly Color TextPrimary = new Color(0.957f, 0.969f, 0.988f, 1f);      // #F4F7FC
        public static readonly Color TextSecondary = new Color(0.608f, 0.659f, 0.749f, 1f);    // #9BA8BF
        public static readonly Color TextMuted = new Color(0.384f, 0.439f, 0.541f, 1f);        // #62708A
        public static readonly Color TextDark = new Color(0.031f, 0.043f, 0.071f, 1f);         // #080B12

        public static readonly Color BorderSubtle = new Color(1f, 1f, 1f, 0.12f);
        public static readonly Color BorderBright = new Color(1f, 1f, 1f, 0.28f);

        public const string FontResourcePath = "Fonts & Materials/LiberationSans SDF";

        private static TMP_FontAsset s_font;
        private static bool s_fontSearched;

        private static Sprite s_roundedFill, s_roundedOutline;
        private static Sprite s_chamferFill, s_chamferOutline;
        private static Sprite s_circle, s_ring, s_slash, s_star, s_gradV, s_gradH, s_sharpCard;

        /// <summary>Global UI sound sink wired by <see cref="EaFcUiDirector"/>.</summary>
        internal static Action<string> UiSoundHandler;

        public static void EmitSound(string cue)
        {
            if (!string.IsNullOrEmpty(cue)) UiSoundHandler?.Invoke(cue);
        }

        public static TMP_FontAsset LoadFont()
        {
            if (s_font != null) return s_font;
            if (!s_fontSearched)
            {
                s_fontSearched = true;
                s_font = Resources.Load<TMP_FontAsset>(FontResourcePath);
                if (s_font == null) s_font = TMP_Settings.defaultFontAsset;
                if (s_font == null)
                {
                    var all = Resources.FindObjectsOfTypeAll<TMP_FontAsset>();
                    if (all != null && all.Length > 0) s_font = all[0];
                }
            }
            return s_font;
        }

        public static Sprite RoundedFillSprite
        {
            get
            {
                if (s_roundedFill == null) s_roundedFill = CreateRoundedSprite(64, 10f, 0f, false);
                return s_roundedFill;
            }
        }

        public static Sprite RoundedOutlineSprite
        {
            get
            {
                if (s_roundedOutline == null) s_roundedOutline = CreateRoundedSprite(64, 10f, 2.2f, false);
                return s_roundedOutline;
            }
        }

        public static Sprite ChamferFillSprite
        {
            get
            {
                if (s_chamferFill == null) s_chamferFill = CreateRoundedSprite(64, 10f, 0f, true);
                return s_chamferFill;
            }
        }

        public static Sprite ChamferOutlineSprite
        {
            get
            {
                if (s_chamferOutline == null) s_chamferOutline = CreateRoundedSprite(64, 10f, 2.2f, true);
                return s_chamferOutline;
            }
        }

        public static Sprite CircleSprite
        {
            get
            {
                if (s_circle == null) s_circle = CreateDiscSprite(64, 0f);
                return s_circle;
            }
        }

        public static Sprite RingSprite
        {
            get
            {
                if (s_ring == null) s_ring = CreateDiscSprite(64, 0.80f);
                return s_ring;
            }
        }

        public static Sprite DiagonalSlashSprite
        {
            get
            {
                if (s_slash == null) s_slash = CreateSlashSprite(64);
                return s_slash;
            }
        }

        public static Sprite StarSprite
        {
            get
            {
                if (s_star == null) s_star = CreateStarSprite(64);
                return s_star;
            }
        }

        public static Sprite VerticalGradientSprite
        {
            get
            {
                if (s_gradV == null) s_gradV = CreateGradientSprite(false);
                return s_gradV;
            }
        }

        public static Sprite HorizontalGradientSprite
        {
            get
            {
                if (s_gradH == null) s_gradH = CreateGradientSprite(true);
                return s_gradH;
            }
        }

        public static Sprite SharpCardSprite
        {
            get
            {
                if (s_sharpCard == null) s_sharpCard = CreateSharpCardSprite(64, 96);
                return s_sharpCard;
            }
        }

        /// <summary>Ensures an EventSystem with InputSystemUIInputModule exists in the scene for full Gamepad/Keyboard/Mouse/Touch UI navigation.</summary>
        public static EventSystem EnsureEventSystem()
        {
            var es = UnityEngine.Object.FindFirstObjectByType<EventSystem>();
            if (es == null)
            {
                var go = new GameObject("EventSystem", typeof(EventSystem), typeof(InputSystemUIInputModule));
                return go.GetComponent<EventSystem>();
            }
            var legacy = es.GetComponent<StandaloneInputModule>();
            if (legacy != null) UnityEngine.Object.Destroy(legacy);
            if (es.GetComponent<InputSystemUIInputModule>() == null)
                es.gameObject.AddComponent<InputSystemUIInputModule>();
            return es;
        }

        public static void SelectObject(GameObject target)
        {
            if (target == null || !target.activeInHierarchy) return;
            var es = EventSystem.current != null ? EventSystem.current : EnsureEventSystem();
            if (es != null) es.SetSelectedGameObject(target);
        }

        public static Canvas CreateOverlayCanvas(Transform parent, string name, int sortingOrder, bool interactive, out SafeAreaRoot safeArea)
        {
            var go = new GameObject(name, typeof(RectTransform));
            if (parent != null) go.transform.SetParent(parent, false);
            var canvas = go.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = sortingOrder;

            var scaler = go.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1280f, SinglePlayerHudCanvas.RefHeight);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
            scaler.matchWidthOrHeight = 1f;

            if (interactive) go.AddComponent<GraphicRaycaster>();

            var safe = new GameObject("SafeArea", typeof(RectTransform));
            safe.transform.SetParent(go.transform, false);
            safeArea = safe.AddComponent<SafeAreaRoot>();
            return canvas;
        }

        // ------------------------------------------------------------------ Layout & Primitives

        public static RectTransform MakeRect(RectTransform parent, string name,
            Vector2 anchorMin, Vector2 anchorMax, Vector2 pivot, Vector2 pos, Vector2 size)
        {
            var go = new GameObject(name, typeof(RectTransform));
            var rt = (RectTransform)go.transform;
            rt.SetParent(parent, false);
            rt.anchorMin = anchorMin;
            rt.anchorMax = anchorMax;
            rt.pivot = pivot;
            rt.anchoredPosition = pos;
            rt.sizeDelta = size;
            return rt;
        }

        public static RectTransform MakeCentered(RectTransform parent, string name, float width, float height, Vector2 offset = default) =>
            MakeRect(parent, name, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), offset, new Vector2(width, height));

        public static RectTransform MakeStretch(RectTransform parent, string name, float padX = 0f, float padY = 0f)
        {
            var rt = MakeRect(parent, name, Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f), Vector2.zero, Vector2.zero);
            rt.offsetMin = new Vector2(padX, padY);
            rt.offsetMax = new Vector2(-padX, -padY);
            return rt;
        }

        public static void Stretch(RectTransform rt, float padLeft = 0f, float padBottom = 0f, float padRight = 0f, float padTop = 0f)
        {
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = new Vector2(padLeft, padBottom);
            rt.offsetMax = new Vector2(-padRight, -padTop);
        }

        public static Image AddImage(RectTransform parent, string name, Color color, Sprite sprite = null,
            Image.Type type = Image.Type.Simple, bool raycast = false)
        {
            var rt = MakeStretch(parent, name);
            var img = rt.gameObject.AddComponent<Image>();
            img.color = color;
            img.sprite = sprite;
            img.type = sprite != null && sprite.border.sqrMagnitude > 0.01f ? Image.Type.Sliced : type;
            img.raycastTarget = raycast;
            return img;
        }

        public static Image AddRectImage(RectTransform parent, string name, Vector2 anchorMin, Vector2 anchorMax, Vector2 pivot,
            Vector2 pos, Vector2 size, Color color, Sprite sprite = null, bool raycast = false)
        {
            var rt = MakeRect(parent, name, anchorMin, anchorMax, pivot, pos, size);
            var img = rt.gameObject.AddComponent<Image>();
            img.color = color;
            img.sprite = sprite;
            img.type = sprite != null && sprite.border.sqrMagnitude > 0.01f ? Image.Type.Sliced : Image.Type.Simple;
            img.raycastTarget = raycast;
            return img;
        }

        public static TextMeshProUGUI AddText(RectTransform parent, string name, string text, float fontSize,
            FontStyles style, Color color, TextAlignmentOptions align, bool wrap = false, bool autoSize = false, float minSize = 10f)
        {
            var rt = MakeStretch(parent, name);
            var tmp = rt.gameObject.AddComponent<TextMeshProUGUI>();
            var font = LoadFont();
            if (font != null) tmp.font = font;
            tmp.text = text ?? string.Empty;
            tmp.fontSize = fontSize;
            tmp.fontStyle = style;
            tmp.color = color;
            tmp.alignment = align;
            tmp.textWrappingMode = wrap ? TextWrappingModes.Normal : TextWrappingModes.NoWrap;
            tmp.overflowMode = wrap ? TextOverflowModes.Overflow : TextOverflowModes.Ellipsis;
            tmp.enableAutoSizing = autoSize;
            if (autoSize)
            {
                tmp.fontSizeMin = minSize;
                tmp.fontSizeMax = fontSize;
            }
            tmp.raycastTarget = false;
            return tmp;
        }

        public static RectTransform AddGlassCard(RectTransform parent, string name, Color bgColor, Color borderColor, bool chamfer = true)
        {
            var rt = MakeStretch(parent, name);
            var bg = rt.gameObject.AddComponent<Image>();
            bg.sprite = chamfer ? ChamferFillSprite : RoundedFillSprite;
            bg.type = Image.Type.Sliced;
            bg.color = bgColor;
            bg.raycastTarget = false;

            var border = AddImage(rt, "Border", borderColor, chamfer ? ChamferOutlineSprite : RoundedOutlineSprite);
            border.type = Image.Type.Sliced;
            return rt;
        }

        public static Button AddButton(RectTransform parent, string name, string label, float fontSize,
            Color bgNormal, Color bgHighlight, Color borderHighlight, Color textColor, UnityAction onClick,
            bool chamfer = true, string submitSound = "confirm")
        {
            var rt = MakeStretch(parent, name);
            var bg = rt.gameObject.AddComponent<Image>();
            bg.sprite = chamfer ? ChamferFillSprite : RoundedFillSprite;
            bg.type = Image.Type.Sliced;
            bg.color = bgNormal;
            bg.raycastTarget = true;

            var border = AddImage(rt, "FocusBorder", BorderSubtle, chamfer ? ChamferOutlineSprite : RoundedOutlineSprite);
            border.type = Image.Type.Sliced;

            var btn = rt.gameObject.AddComponent<Button>();
            btn.targetGraphic = bg;
            btn.transition = Selectable.Transition.None;
            btn.navigation = new Navigation { mode = Navigation.Mode.Automatic };
            if (onClick != null) btn.onClick.AddListener(onClick);

            var txt = AddText(rt, "Label", label, fontSize, FontStyles.Bold, textColor, TextAlignmentOptions.Center, false, true, 10f);
            txt.rectTransform.offsetMin = new Vector2(8f, 2f);
            txt.rectTransform.offsetMax = new Vector2(-8f, -2f);

            var fx = rt.gameObject.AddComponent<EaFcSelectableFx>();
            fx.Configure(bg, border, txt, bgNormal, bgHighlight, BorderSubtle, borderHighlight, textColor, textColor, submitSound);
            return btn;
        }

        public static Button AddAccentButton(RectTransform parent, string name, string label, float fontSize,
            UnityAction onClick, string submitSound = "confirm")
        {
            return AddButton(parent, name, label, fontSize,
                AccentVolt, new Color(0.36f, 1f, 0.58f, 1f), Color.white, TextDark, onClick, true, submitSound);
        }

        public static Button AddTabButton(RectTransform parent, string name, string label, float fontSize, UnityAction onClick, out Image underline)
        {
            var btn = AddButton(parent, name, label, fontSize, PanelMid, PanelElevated, AccentVolt, TextPrimary, onClick, false, "navigate");
            var rt = (RectTransform)btn.transform;
            underline = AddRectImage(rt, "ActiveBar", new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(0.5f, 0f),
                Vector2.zero, new Vector2(0f, 3f), AccentVolt);
            underline.rectTransform.offsetMin = new Vector2(6f, 0f);
            underline.rectTransform.offsetMax = new Vector2(-6f, 3f);
            underline.enabled = false;
            return btn;
        }

        public static void SetTabActive(Button btn, Image underline, bool active)
        {
            if (underline != null) underline.enabled = active;
            var fx = btn != null ? btn.GetComponent<EaFcSelectableFx>() : null;
            if (fx != null)
            {
                Color activeBg = new Color(0.08f, 0.22f, 0.15f, 0.96f);
                fx.SetColors(active ? activeBg : PanelDark, PanelElevated,
                    active ? AccentVolt : BorderSubtle, AccentVolt,
                    active ? AccentVolt : TextSecondary, TextPrimary);
            }
        }

        public static Slider AddSliderRow(RectTransform parent, string name, string title, float min, float max, bool wholeNumbers,
            out TextMeshProUGUI valueText, UnityAction<float> onChanged)
        {
            var row = MakeStretch(parent, name);
            var bg = AddImage(row, "RowBg", PanelMid, RoundedFillSprite);
            bg.type = Image.Type.Sliced;

            var label = AddText(row, "Title", title, 14f, FontStyles.Bold, TextPrimary, TextAlignmentOptions.MidlineLeft);
            label.rectTransform.anchorMin = new Vector2(0f, 0f);
            label.rectTransform.anchorMax = new Vector2(0.42f, 1f);
            label.rectTransform.offsetMin = new Vector2(14f, 0f);
            label.rectTransform.offsetMax = new Vector2(-6f, 0f);

            var valTxt = AddText(row, "Value", "50", 14f, FontStyles.Bold, AccentVolt, TextAlignmentOptions.MidlineRight);
            valTxt.rectTransform.anchorMin = new Vector2(0.84f, 0f);
            valTxt.rectTransform.anchorMax = new Vector2(1f, 1f);
            valTxt.rectTransform.offsetMin = new Vector2(4f, 0f);
            valTxt.rectTransform.offsetMax = new Vector2(-14f, 0f);
            valueText = valTxt;

            var sliderGo = MakeRect(row, "Slider", new Vector2(0.44f, 0.5f), new Vector2(0.83f, 0.5f),
                new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(0f, 22f));
            sliderGo.offsetMin = new Vector2(0f, -11f);
            sliderGo.offsetMax = new Vector2(0f, 11f);

            var track = AddRectImage(sliderGo, "Background", new Vector2(0f, 0.5f), new Vector2(1f, 0.5f),
                new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(0f, 6f), new Color(1f, 1f, 1f, 0.14f), RoundedFillSprite);
            track.rectTransform.offsetMin = new Vector2(0f, -3f);
            track.rectTransform.offsetMax = new Vector2(0f, 3f);

            var fillArea = MakeStretch(sliderGo, "Fill Area");
            fillArea.anchorMin = new Vector2(0f, 0.5f);
            fillArea.anchorMax = new Vector2(1f, 0.5f);
            fillArea.offsetMin = new Vector2(0f, -3f);
            fillArea.offsetMax = new Vector2(0f, 3f);
            var fill = AddImage(fillArea, "Fill", AccentVolt, RoundedFillSprite);
            fill.type = Image.Type.Sliced;

            var handleArea = MakeStretch(sliderGo, "Handle Slide Area", 4f, 0f);
            var handleImg = AddRectImage(handleArea, "Handle", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
                new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(14f, 14f), Color.white, CircleSprite, true);

            var sliderFocus = AddImage(row, "FocusBorder", Color.clear, RoundedOutlineSprite);
            sliderFocus.type = Image.Type.Sliced;

            var slider = sliderGo.gameObject.AddComponent<Slider>();
            slider.fillRect = fill.rectTransform;
            slider.handleRect = handleImg.rectTransform;
            slider.targetGraphic = handleImg;
            slider.direction = Slider.Direction.LeftToRight;
            slider.minValue = min;
            slider.maxValue = max;
            slider.wholeNumbers = wholeNumbers;
            slider.transition = Selectable.Transition.None;
            if (onChanged != null) slider.onValueChanged.AddListener(onChanged);

            var fx = sliderGo.gameObject.AddComponent<EaFcSelectableFx>();
            fx.Configure(bg, sliderFocus, label, PanelMid, PanelElevated, Color.clear, AccentCyan, TextPrimary, Color.white, "navigate");

            return slider;
        }

        public static RectTransform AddLegendBar(RectTransform parent, string text)
        {
            var bar = MakeRect(parent, "LegendBar", new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(0.5f, 0f),
                Vector2.zero, new Vector2(0f, 30f));
            AddImage(bar, "Bg", new Color(0.025f, 0.035f, 0.06f, 0.88f));
            AddRectImage(bar, "TopHairline", new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f),
                Vector2.zero, new Vector2(0f, 1f), BorderSubtle);
            var tmp = AddText(bar, "LegendText", text, 12.5f, FontStyles.Bold, TextSecondary, TextAlignmentOptions.MidlineLeft);
            tmp.rectTransform.offsetMin = new Vector2(20f, 0f);
            tmp.rectTransform.offsetMax = new Vector2(-20f, 0f);
            tmp.richText = true;
            return bar;
        }

        // ------------------------------------------------------------------ Club & Roster Metrics

        public static int TenthsToEaOvr(int tenths)
        {
            if (tenths <= 0) return 70;
            int clamped = Mathf.Clamp(tenths, 10, 200);
            return 15 + Mathf.RoundToInt((clamped - 10) * 84f / 190f);
        }

        public static int PlayerOvr(RosterPlayer p) => p != null ? TenthsToEaOvr(p.OverallTenths) : 72;

        public static void ComputeClubRatings(RosterClub club, out int ovr, out int atk, out int mid, out int def)
        {
            if (club == null || club.Players == null || club.Players.Count == 0)
            {
                ovr = 75; atk = 75; mid = 75; def = 75;
                return;
            }
            ovr = TenthsToEaOvr(club.StartingElevenTenths());
            int atkSum = 0, atkN = 0, midSum = 0, midN = 0, defSum = 0, defN = 0;
            var players = club.Players;
            for (int i = 0; i < players.Count; i++)
            {
                var p = players[i];
                if (p == null) continue;
                int r = PlayerOvr(p);
                switch (p.PrimaryPosition)
                {
                    case RosterPosition.LW:
                    case RosterPosition.RW:
                    case RosterPosition.CF:
                    case RosterPosition.ST:
                        atkSum += r; atkN++;
                        break;
                    case RosterPosition.CDM:
                    case RosterPosition.CM:
                    case RosterPosition.CAM:
                    case RosterPosition.RM:
                    case RosterPosition.LM:
                        midSum += r; midN++;
                        break;
                    default:
                        defSum += r; defN++;
                        break;
                }
            }
            atk = atkN > 0 ? Mathf.RoundToInt(atkSum / (float)atkN) : ovr;
            mid = midN > 0 ? Mathf.RoundToInt(midSum / (float)midN) : ovr;
            def = defN > 0 ? Mathf.RoundToInt(defSum / (float)defN) : ovr;
        }

        public static Color ParseHex(string hex, Color fallback)
        {
            if (!string.IsNullOrEmpty(hex) && ColorUtility.TryParseHtmlString(hex, out var c)) return new Color(c.r, c.g, c.b, 1f);
            return fallback;
        }

        public static void FillCrestTexture(Texture2D tex, ClubCrest.Pattern pattern, Color primary, Color secondary)
        {
            FillCrestTexture(tex, new ClubCrest.CrestStyle(ClubCrest.Shape.ClassicShield, pattern, goldTrim: false), primary, secondary);
        }

        public static void FillCrestTexture(Texture2D tex, string shortName, Color primary, Color secondary)
        {
            FillCrestTexture(tex, ClubCrest.StyleFor(shortName), primary, secondary);
        }

        public static void FillCrestTexture(Texture2D tex, ClubCrest.CrestStyle style, Color primary, Color secondary)
        {
            if (tex == null) return;
            int n = tex.width;
            var px = new Color32[n * n];
            Color metallicTrim = style.GoldTrim ? new Color(0.92f, 0.78f, 0.34f) : new Color(0.93f, 0.95f, 0.98f);
            Color darkTrim = style.GoldTrim ? new Color(0.58f, 0.44f, 0.14f) : new Color(0.54f, 0.58f, 0.65f);
            for (int y = 0; y < n; y++)
            {
                for (int x = 0; x < n; x++)
                {
                    Color acc = Color.clear;
                    int hits = 0;
                    for (int sy = 0; sy < 3; sy++)
                    for (int sxx = 0; sxx < 3; sxx++)
                    {
                        float u = (x + (sxx + 0.5f) / 3f) / n;
                        float v = (y + (sy + 0.5f) / 3f) / n;
                        if (!ClubCrest.InShape(style.Shape, u, v)) continue;
                        Color c;
                        if (ClubCrest.OnShapeBorder(style.Shape, u, v, 0.058f))
                        {
                            // Metallic bevel sheen from top-left to bottom-right
                            float bevel = Mathf.Clamp01(0.45f + (v - 0.5f) * 0.8f - (u - 0.5f) * 0.4f);
                            c = Color.Lerp(darkTrim, metallicTrim, bevel);
                        }
                        else if (ClubCrest.OnInnerRing(style.Shape, u, v, 0.058f, 0.014f))
                        {
                            c = Color.Lerp(metallicTrim, Color.white, 0.18f);
                        }
                        else if (style.TopStar && ClubCrest.InCrownStar(u, v))
                        {
                            c = Color.Lerp(metallicTrim, Color.white, 0.32f);
                        }
                        else
                        {
                            c = ClubCrest.SecondaryStyled(style, u, v) ? secondary : primary;
                            // Broadcast studio top sheen + lower depth shading
                            float topGlow = Mathf.Clamp01((v - 0.62f) * 0.45f);
                            float bottomShade = Mathf.Clamp01((0.36f - v) * 0.40f);
                            c = Color.Lerp(c, Color.white, topGlow);
                            c = Color.Lerp(c, Color.black, bottomShade * 0.32f);
                        }
                        acc += c;
                        hits++;
                    }
                    if (hits > 0) { acc /= hits; acc.a = hits / 9f; }
                    px[y * n + x] = acc;
                }
            }
            tex.SetPixels32(px);
            tex.Apply(false, false);
        }

        public static string FormatCameraAngle(string raw)
        {
            switch ((raw ?? string.Empty).Trim())
            {
                case "BroadcastSlowMo": return "BROADCAST SLOW-MO";
                case "BehindGoalLow": return "BEHIND GOAL LOW";
                case "ReverseGoalLine": return "REVERSE GOAL LINE";
                case "TouchlineFollow": return "TOUCHLINE FOLLOW";
                case "HeroOrbit": return "HERO ORBIT";
                case "": return "BROADCAST SLOW-MO";
                default: return raw.ToUpperInvariant();
            }
        }

        public static void StyleCrestInitials(TextMeshProUGUI t, Color crestPrimary)
        {
            if (t == null) return;
            t.color = crestPrimary.grayscale > 0.62f ? TextDark : Color.white;
            t.outlineWidth = 0.24f;
            t.outlineColor = crestPrimary.grayscale > 0.62f ? new Color32(255, 255, 255, 190) : new Color32(10, 14, 22, 230);
        }

        public static void ResolveCrestColors(RosterClub club, Color primaryOverride, out Color primary, out Color secondary)
        {
            primary = new Color(primaryOverride.r, primaryOverride.g, primaryOverride.b, 1f);
            secondary = club != null ? ParseHex(club.SecondaryColour, Color.white) : Color.white;
            if (Mathf.Abs(secondary.r - primary.r) + Mathf.Abs(secondary.g - primary.g) + Mathf.Abs(secondary.b - primary.b) < 0.35f)
                secondary = primary.grayscale > 0.6f ? new Color(0.08f, 0.08f, 0.1f) : Color.white;
        }

        public static Color StaminaColor(float stamina)
        {
            stamina = Mathf.Clamp01(stamina);
            if (stamina > 0.55f) return Color.Lerp(AccentAmber, AccentVolt, (stamina - 0.55f) / 0.45f);
            return Color.Lerp(AccentCrimson, AccentAmber, stamina / 0.55f);
        }

        public static Color RatingBadgeColor(float rating)
        {
            if (rating >= 8.2f) return AccentVolt;
            if (rating >= 7.2f) return AccentCyan;
            if (rating >= 6.2f) return AccentAmber;
            return AccentCrimson;
        }

        public static string PositionLabel(RosterPosition pos) => pos.ToString();

        public static string StyleLabel(TeamAIStyle style)
        {
            switch (style)
            {
                case TeamAIStyle.Possession: return "POSSESSION";
                case TeamAIStyle.HighPress: return "HIGH PRESS";
                case TeamAIStyle.CounterAttack: return "COUNTER";
                case TeamAIStyle.LongBall: return "LONG BALL";
                case TeamAIStyle.WingPlay: return "WING PLAY";
                case TeamAIStyle.ParkTheBus: return "PARK THE BUS";
                default: return "BALANCED";
            }
        }

        public static string MentalityLabel(TeamAIMentality m)
        {
            switch (m)
            {
                case TeamAIMentality.UltraDefensive: return "ULTRA DEF";
                case TeamAIMentality.Defensive: return "DEFENSIVE";
                case TeamAIMentality.Attacking: return "ATTACKING";
                case TeamAIMentality.AllOutAttack: return "ALL OUT ATK";
                default: return "BALANCED";
            }
        }

        // ------------------------------------------------------------------ Procedural Sprites

        private static Sprite CreateRoundedSprite(int size, float radius, float borderThickness, bool chamfer)
        {
            var px = new Color32[size * size];
            float half = size * 0.5f;
            float r = Mathf.Clamp(radius, 1f, half - 2f);
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float dx = Mathf.Abs((x + 0.5f) - half) - (half - r);
                    float dy = Mathf.Abs((y + 0.5f) - half) - (half - r);
                    float dist;
                    if (chamfer)
                    {
                        float maxAxis = Mathf.Max(dx, dy) - r;
                        float diag = (dx + dy - r) * 0.70710678f;
                        dist = Mathf.Max(maxAxis, diag);
                    }
                    else
                    {
                        float ox = Mathf.Max(dx, 0f);
                        float oy = Mathf.Max(dy, 0f);
                        dist = Mathf.Sqrt(ox * ox + oy * oy) + Mathf.Min(Mathf.Max(dx, dy), 0f) - r;
                    }
                    float outerAlpha = Mathf.Clamp01(0.75f - dist);
                    float a = outerAlpha;
                    if (borderThickness > 0f)
                    {
                        float innerAlpha = Mathf.Clamp01(dist + borderThickness + 0.75f);
                        a *= innerAlpha;
                    }
                    px[y * size + x] = new Color32(255, 255, 255, (byte)(a * 255f));
                }
            }
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                name = (chamfer ? "Chamfer" : "Rounded") + (borderThickness > 0f ? "Outline" : "Fill"),
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                hideFlags = HideFlags.DontSave,
            };
            tex.SetPixels32(px);
            tex.Apply(false, true);
            float b = Mathf.Ceil(r + borderThickness + 4f);
            return Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), 100f, 0, SpriteMeshType.FullRect, new Vector4(b, b, b, b));
        }

        private static Sprite CreateDiscSprite(int size, float innerFrac)
        {
            var px = new Color32[size * size];
            float c = (size - 1) * 0.5f, ro = size * 0.5f - 1f, ri = ro * innerFrac;
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float d = Mathf.Sqrt((x - c) * (x - c) + (y - c) * (y - c));
                    float a = Mathf.Clamp01(ro - d + 0.5f);
                    if (innerFrac > 0f) a *= Mathf.Clamp01(d - ri + 0.5f);
                    px[y * size + x] = new Color32(255, 255, 255, (byte)(a * 255f));
                }
            }
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                name = innerFrac > 0f ? "UiRing" : "UiDisc",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                hideFlags = HideFlags.DontSave,
            };
            tex.SetPixels32(px);
            tex.Apply(false, true);
            return Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), 100f);
        }

        private static Sprite CreateStarSprite(int size)
        {
            var px = new Color32[size * size];
            float half = (size - 1) * 0.5f;
            float rOuter = size * 0.44f;
            float rInner = rOuter * 0.40f;
            // Precompute 10 vertices of a 5-point star (pointing up)
            var vx = new float[10];
            var vy = new float[10];
            for (int i = 0; i < 10; i++)
            {
                float a = Mathf.PI * 0.5f + i * (Mathf.PI / 5f);
                float r = (i & 1) == 0 ? rOuter : rInner;
                vx[i] = half + Mathf.Cos(a) * r;
                vy[i] = half + Mathf.Sin(a) * r;
            }
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    int hits = 0;
                    for (int sy = 0; sy < 2; sy++)
                    for (int sx = 0; sx < 2; sx++)
                    {
                        float pxX = x + 0.25f + 0.5f * sx;
                        float pxY = y + 0.25f + 0.5f * sy;
                        bool inside = false;
                        for (int i = 0, j = 9; i < 10; j = i++)
                        {
                            if (((vy[i] > pxY) != (vy[j] > pxY)) &&
                                (pxX < (vx[j] - vx[i]) * (pxY - vy[i]) / (vy[j] - vy[i] + 1e-6f) + vx[i]))
                                inside = !inside;
                        }
                        if (inside) hits++;
                    }
                    px[y * size + x] = new Color32(255, 255, 255, (byte)(hits * 63.75f));
                }
            }
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                name = "UiStar",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                hideFlags = HideFlags.DontSave,
            };
            tex.SetPixels32(px);
            tex.Apply(false, true);
            return Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), 100f);
        }

        private static Sprite CreateSlashSprite(int size)
        {
            var px = new Color32[size * size];
            for (int y = 0; y < size; y++)
            {
                float v = (y + 0.5f) / size;
                float slant = (v - 0.5f) * 0.35f;
                for (int x = 0; x < size; x++)
                {
                    float u = (x + 0.5f) / size;
                    float left = Mathf.Clamp01((u - (0.18f + slant)) * size * 0.6f);
                    float right = Mathf.Clamp01(((0.82f + slant) - u) * size * 0.6f);
                    px[y * size + x] = new Color32(255, 255, 255, (byte)(left * right * 255f));
                }
            }
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                name = "UiSlash",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                hideFlags = HideFlags.DontSave,
            };
            tex.SetPixels32(px);
            tex.Apply(false, true);
            return Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), 100f);
        }

        private static Sprite CreateGradientSprite(bool horizontal)
        {
            int w = horizontal ? 64 : 4, h = horizontal ? 4 : 64;
            var px = new Color32[w * h];
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    float t = horizontal ? (float)x / (w - 1) : (float)y / (h - 1);
                    byte a = (byte)(Mathf.Clamp01(1f - t) * 255f);
                    px[y * w + x] = new Color32(255, 255, 255, a);
                }
            }
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, false)
            {
                name = horizontal ? "GradH" : "GradV",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                hideFlags = HideFlags.DontSave,
            };
            tex.SetPixels32(px);
            tex.Apply(false, true);
            return Sprite.Create(tex, new Rect(0, 0, w, h), new Vector2(0.5f, 0.5f), 100f);
        }

        private static Sprite CreateSharpCardSprite(int width, int height)
        {
            var px = new Color32[width * height];
            float halfW = width * 0.5f;
            float halfH = height * 0.5f;
            const float radius = 5f;
            // 1px transparent outer margin prevents bilinear clamp bleed when rotated.
            float extX = halfW - 1f - radius;
            float extY = halfH - 1f - radius;

            for (int y = 0; y < height; y++)
            {
                float v = (y + 0.5f) / height;
                for (int x = 0; x < width; x++)
                {
                    float u = (x + 0.5f) / width;
                    float dx = Mathf.Abs((x + 0.5f) - halfW) - extX;
                    float dy = Mathf.Abs((y + 0.5f) - halfH) - extY;
                    float ox = Mathf.Max(dx, 0f);
                    float oy = Mathf.Max(dy, 0f);
                    float dist = Mathf.Sqrt(ox * ox + oy * oy) + Mathf.Min(Mathf.Max(dx, dy), 0f) - radius;

                    float outerAlpha = Mathf.Clamp01(0.5f - dist);
                    float sheenBand = Mathf.Exp(-Mathf.Pow((u * 0.8f + v * 0.5f - 0.82f) / 0.16f, 2f));
                    float sheen = Mathf.Clamp01(sheenBand * 0.85f + (v - 0.3f) * 0.25f);
                    float shade = Mathf.Lerp(0.92f, 1.0f, sheen);

                    // Clean 1.5px slightly darker beveled inner border.
                    float borderMask = Mathf.Clamp01((dist + 1.5f) * 1.25f);
                    float rimShade = Mathf.Lerp(0.84f, 0.72f, 1f - v);
                    shade = Mathf.Lerp(shade, rimShade, borderMask * 0.85f);

                    byte c = (byte)Mathf.RoundToInt(shade * 255f);
                    byte a = (byte)Mathf.RoundToInt(outerAlpha * 255f);
                    px[y * width + x] = new Color32(c, c, c, a);
                }
            }

            var tex = new Texture2D(width, height, TextureFormat.RGBA32, false)
            {
                name = "UiSharpCard",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                hideFlags = HideFlags.DontSave,
            };
            tex.SetPixels32(px);
            tex.Apply(false, true);
            return Sprite.Create(tex, new Rect(0, 0, width, height), new Vector2(0.5f, 0.5f), 100f, 0,
                SpriteMeshType.FullRect, Vector4.zero);
        }
    }

    /// <summary>
    /// Interactive hover/focus scale + volt border glow + UI audio feedback for buttons and sliders.
    /// </summary>
    public sealed class EaFcSelectableFx : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler, ISelectHandler, IDeselectHandler, ISubmitHandler, IPointerClickHandler
    {
        private Image _bg, _border;
        private TextMeshProUGUI _label;
        private Color _bgNormal, _bgHot, _borderNormal, _borderHot, _textNormal, _textHot;
        private string _submitSound;
        private bool _hovered, _selected;
        private float _scale = 1f;

        public void Configure(Image bg, Image border, TextMeshProUGUI label,
            Color bgNormal, Color bgHot, Color borderNormal, Color borderHot,
            Color textNormal, Color textHot, string submitSound)
        {
            _bg = bg;
            _border = border;
            _label = label;
            _bgNormal = bgNormal;
            _bgHot = bgHot;
            _borderNormal = borderNormal;
            _borderHot = borderHot;
            _textNormal = textNormal;
            _textHot = textHot;
            _submitSound = submitSound;
            ApplyInstant();
        }

        public void SetColors(Color bgNormal, Color bgHot, Color borderNormal, Color borderHot, Color textNormal, Color textHot)
        {
            _bgNormal = bgNormal;
            _bgHot = bgHot;
            _borderNormal = borderNormal;
            _borderHot = borderHot;
            _textNormal = textNormal;
            _textHot = textHot;
            ApplyInstant();
        }

        private void OnDisable()
        {
            _hovered = _selected = false;
            _scale = 1f;
            transform.localScale = Vector3.one;
            ApplyInstant();
        }

        private void Update()
        {
            float target = (_hovered || _selected) ? 1.035f : 1f;
            if (!Mathf.Approximately(_scale, target))
            {
                _scale = Mathf.MoveTowards(_scale, target, Time.unscaledDeltaTime * 9f);
                transform.localScale = new Vector3(_scale, _scale, 1f);
            }
        }

        public void OnPointerEnter(PointerEventData eventData)
        {
            if (!_hovered) EaFcTheme.EmitSound("navigate");
            _hovered = true;
            ApplyInstant();
        }

        public void OnPointerExit(PointerEventData eventData)
        {
            _hovered = false;
            ApplyInstant();
        }

        public void OnSelect(BaseEventData eventData)
        {
            if (!_selected) EaFcTheme.EmitSound("navigate");
            _selected = true;
            ApplyInstant();
        }

        public void OnDeselect(BaseEventData eventData)
        {
            _selected = false;
            ApplyInstant();
        }

        public void OnSubmit(BaseEventData eventData) => EaFcTheme.EmitSound(_submitSound);

        public void OnPointerClick(PointerEventData eventData) => EaFcTheme.EmitSound(_submitSound);

        private void ApplyInstant()
        {
            bool hot = _hovered || _selected;
            if (_bg != null) _bg.color = hot ? _bgHot : _bgNormal;
            if (_border != null) _border.color = hot ? _borderHot : _borderNormal;
            if (_label != null) _label.color = hot ? _textHot : _textNormal;
        }
    }
}
