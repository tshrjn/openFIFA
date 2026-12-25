using OpenFifa.Core;
using OpenFifa.Gameplay.SinglePlayer.UI;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace OpenFifa.Gameplay.SinglePlayer
{
    /// <summary>
    /// The offside lower-third on the single-player uGUI HUD ("OpenFootball HUD Canvas"): an EA FC 27 dark-slate
    /// chamfered plate bottom-left with a crimson accent bar, "OFFSIDE BY 0.34 m" VAR margin readout, a team-colour
    /// chip carrying the shirt number, then the player's name and the team's short name. Slides in from the left on
    /// unscaled time through the slow-motion and freeze.
    /// </summary>
    [DefaultExecutionOrder(210)] // after SinglePlayerHudCanvas (200) built or refreshed the canvas
    public sealed class SinglePlayerOffsideBanner : MonoBehaviour, IOffsideBannerView
    {
        public const string PlateName = "OffsideBanner";
        // Layout in HUD canvas units (720 high at scale 1; see SinglePlayerHudCanvas.Scale).
        public const float Width = 324f, Height = 64f, AccentWidth = 6f, ChipWidth = 36f, ChipHeight = 24f;
        public const float HiddenOffset = -360f;

        private static readonly Color PlateColor = EaFcTheme.PanelDark;
        private static readonly Color AccentColor = EaFcTheme.AccentCrimson;
        private static readonly Color DetailColor = EaFcTheme.TextSecondary;

        private SinglePlayerHudCanvas _hud;
        private RectTransform _plate;
        private CanvasGroup _group;
        private Image _chip;
        private TextMeshProUGUI _title, _number, _name, _team;
        private TMP_FontAsset _font;
        private GameObject _ownCanvas;
        private float _progress, _target;
        private float _slideDuration = 0.2f;

        public bool IsShowing => _target > 0.5f;
        /// <summary>The plate (null until first shown).</summary>
        public RectTransform Plate => _plate;
        public string ShownName => _name != null ? _name.text : string.Empty;
        public string ShownNumber => _number != null ? _number.text : string.Empty;
        public string ShownTitle => _title != null ? _title.text : string.Empty;

        public float SlideDuration
        {
            get => _slideDuration;
            set => _slideDuration = Mathf.Max(0.01f, value);
        }

        public void Show(OffsideBannerInfo info)
        {
            if (_plate == null) Build();
            if (_plate == null) return;
            var c = new Color(info.TeamColor.r, info.TeamColor.g, info.TeamColor.b, 1f);
            _chip.color = c;
            float lum = 0.2126f * c.r + 0.7152f * c.g + 0.0722f * c.b;
            _number.color = lum > 0.6f ? EaFcTheme.TextDark : Color.white;
            _number.text = info.ShirtNumber > 0 ? info.ShirtNumber.ToString() : string.Empty;
            _name.text = (info.PlayerName ?? string.Empty).ToUpperInvariant();
            _team.text = (info.TeamLabel ?? string.Empty).ToUpperInvariant();

            float margin = ResolveOffsideMarginMetres();
            _title.text = margin > 0.005f ? $"OFFSIDE BY {margin:F2} m" : "OFFSIDE";

            _target = 1f;
            _plate.SetAsLastSibling();
        }

        public void Hide() => _target = 0f;

        public void HideImmediate()
        {
            _target = 0f;
            _progress = 0f;
            Apply();
        }

        private float ResolveOffsideMarginMetres()
        {
            var ctrl = GetComponent<SinglePlayerMatchController>();
            if (ctrl == null) return 0f;

            // Prefer exact sim margin emitted on MatchEventType.Offside this frame.
            if (ctrl.Session != null)
            {
                var evs = ctrl.Session.FrameEvents;
                for (int i = evs.Count - 1; i >= 0; i--)
                {
                    if (evs[i].Type == MatchEventType.Offside && evs[i].Value > 0f)
                        return evs[i].Value;
                }
            }

            var d = ctrl.Offside != null && ctrl.Offside.Decision != null && ctrl.Offside.Decision.IsOffence
                ? ctrl.Offside.Decision
                : ctrl.OffsideSource?.Last;
            if (d == null || !d.IsOffence) return 0f;

            float defDiff = Mathf.Abs(d.AttackerLineX - d.DefenderLineX);
            float ballDiff = Mathf.Abs(d.AttackerLineX - d.BallLineX);
            return Mathf.Abs(d.BallLineX) > 1e-4f ? Mathf.Min(defDiff, ballDiff) : defDiff;
        }

        private void Update()
        {
            // Keep applying while the plate is held, so it follows the touch controls appearing or disappearing under it.
            if (_plate == null || (_target <= 0f && _progress <= 0f)) return;
            _progress = Mathf.MoveTowards(_progress, _target, OffsidePresentation.FrameSeconds() / _slideDuration);
            Apply();
        }

        private void Apply()
        {
            if (_plate == null) return;
            float eased = 1f - Mathf.Pow(1f - _progress, 3f);
            _plate.anchoredPosition = new Vector2(Mathf.Lerp(HiddenOffset, SinglePlayerHudCanvas.SideInset, eased),
                _hud != null ? _hud.LowerLeftBottom : SinglePlayerHudCanvas.BottomInset + 8f); // clear of the touch controls
            _group.alpha = eased;
        }

        private void OnDestroy()
        {
            if (_ownCanvas != null) Destroy(_ownCanvas);
            else if (_plate != null) Destroy(_plate.gameObject);
        }

        private void Build()
        {
            _font = EaFcTheme.LoadFont();
            RectTransform root = null;
            _hud = GetComponent<SinglePlayerHudCanvas>();
            if (_hud != null && _hud.SafeArea != null) root = _hud.SafeArea.Root;
            if (root == null)
            {
                _hud = null; // its heights are in the scaled canvas's units, not this fallback's
                root = BuildOwnCanvas();
            }

            _plate = Rect(root, PlateName, Vector2.zero, new Vector2(HiddenOffset, SinglePlayerHudCanvas.BottomInset + 8f),
                new Vector2(Width, Height));
            _group = _plate.gameObject.AddComponent<CanvasGroup>();
            _group.alpha = 0f;
            _group.blocksRaycasts = false;
            _group.interactable = false;

            var back = Img(_plate, "Back", Vector2.zero, new Vector2(Width, Height), PlateColor);
            back.sprite = EaFcTheme.ChamferFillSprite;
            back.type = Image.Type.Sliced;

            Img(_plate, "Accent", Vector2.zero, new Vector2(AccentWidth, Height), AccentColor);
            Img(_plate, "TopLine", new Vector2(0f, Height - 2f), new Vector2(Width, 2f), AccentColor);

            _title = Txt(_plate, "Title", new Vector2(14f, Height - 28f), new Vector2(Width - 24f, 24f), 17f,
                EaFcTheme.AccentCrimson, TextAlignmentOptions.MidlineLeft);
            _title.text = "OFFSIDE";

            _chip = Img(_plate, "TeamChip", new Vector2(14f, 8f), new Vector2(ChipWidth, ChipHeight), Color.white);
            _chip.sprite = EaFcTheme.ChamferFillSprite;
            _chip.type = Image.Type.Sliced;
            _number = Txt(_chip.rectTransform, "Number", Vector2.zero, new Vector2(ChipWidth, ChipHeight), 15f,
                Color.white, TextAlignmentOptions.Center);

            _name = Txt(_plate, "Name", new Vector2(14f + ChipWidth + 10f, 8f), new Vector2(188f, ChipHeight), 16f,
                EaFcTheme.TextPrimary, TextAlignmentOptions.MidlineLeft);
            _name.enableAutoSizing = true;
            _name.fontSizeMin = 10.5f;
            _name.fontSizeMax = 16f;

            _team = Txt(_plate, "Team", new Vector2(Width - 62f, 8f), new Vector2(52f, ChipHeight), 13.5f,
                DetailColor, TextAlignmentOptions.MidlineRight);
        }

        private RectTransform BuildOwnCanvas()
        {
            _ownCanvas = new GameObject("OffsideBannerCanvas", typeof(RectTransform));
            _ownCanvas.transform.SetParent(transform, false);
            var canvas = _ownCanvas.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 11;
            var scaler = _ownCanvas.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1280f, SinglePlayerHudCanvas.RefHeight);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
            scaler.matchWidthOrHeight = 1f;
            return (RectTransform)_ownCanvas.transform;
        }

        private static RectTransform Rect(RectTransform parent, string name, Vector2 anchor, Vector2 pos, Vector2 size)
        {
            var rt = (RectTransform)new GameObject(name, typeof(RectTransform)).transform;
            rt.SetParent(parent, false);
            rt.anchorMin = rt.anchorMax = rt.pivot = anchor;
            rt.anchoredPosition = pos;
            rt.sizeDelta = size;
            return rt;
        }

        private static Image Img(RectTransform parent, string name, Vector2 pos, Vector2 size, Color c)
        {
            var img = Rect(parent, name, Vector2.zero, pos, size).gameObject.AddComponent<Image>();
            img.color = c;
            img.raycastTarget = false;
            return img;
        }

        private TextMeshProUGUI Txt(RectTransform parent, string name, Vector2 pos, Vector2 size, float fontSize,
            Color c, TextAlignmentOptions align)
        {
            var t = Rect(parent, name, Vector2.zero, pos, size).gameObject.AddComponent<TextMeshProUGUI>();
            if (_font != null) t.font = _font;
            t.fontSize = fontSize;
            t.fontStyle = FontStyles.Bold;
            t.color = c;
            t.alignment = align;
            t.textWrappingMode = TextWrappingModes.NoWrap;
            t.overflowMode = TextOverflowModes.Ellipsis;
            t.raycastTarget = false;
            return t;
        }
    }
}
