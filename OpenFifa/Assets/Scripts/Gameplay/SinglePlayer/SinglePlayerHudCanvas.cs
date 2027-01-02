using System;
using OpenFifa.Core;
using OpenFifa.Gameplay.SinglePlayer.UI;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace OpenFifa.Gameplay.SinglePlayer
{
    /// <summary>
    /// In-match EA FC 27 broadcast HUD on a uGUI ScreenSpaceOverlay canvas:
    /// - Chamfered dark-slate scorebug with team crests, red-card pips, half badge (1ST/2ND/HT/FT),
    ///   added-time volt badge (+N'), and animated goal flash bar.
    /// - Bottom-corner player nameplates with TMP typography, yellow-card pip, stamina bar,
    ///   integrated shot/pass charge power bar, and Timed Finishing shrinking timing marker.
    /// - 2D/Minimal/Off tactical radar with center circle, 6-yard boxes, and HudRadarFade smart auto-fade.
    /// - Commentary subtitles pill.
    /// Steady state allocates zero heap memory.
    /// </summary>
    [RequireComponent(typeof(SinglePlayerMatchController))]
    [DefaultExecutionOrder(200)] // after the controller and the animation drivers moved things this frame
    public sealed class SinglePlayerHudCanvas : MonoBehaviour
    {
        public const string CanvasName = "OpenFootball HUD Canvas";
        public const float RefHeight = 720f;

        /// <summary>Raised once, right after the canvas hierarchy is built (at the first kick-off).</summary>
        public static event Action<SinglePlayerHudCanvas> HudBuilt;

        public Canvas Canvas { get; private set; }
        public SafeAreaRoot SafeArea { get; private set; }

        /// <summary>How much larger than its 720-unit design the HUD is drawn (1 on iPad, desktop and external displays).</summary>
        public float Scale => RefHeight / _canvasRefHeight;

        /// <summary>Lowest edge of what the top-left corner shows now (scorebug, or the advantage pill under it), from the top.</summary>
        public float TopLeftBottom => _advantageShown ? AdvantageBottom : ScorebugBottom;

        /// <summary>
        /// Height at which a bottom-left plate clears the touch stick or buttons on that side (the design height when no
        /// touch overlay is drawn over this canvas).
        /// </summary>
        public float LowerLeftBottom { get; private set; } = BottomInset + 8f;

        // Layout (canvas units).
        public const float ScorebugHeight = 34f, ScorebugTopInset = 16f, ScorebugFrame = 3f;
        /// <summary>Bottom edge of the scorebug's backing frame, from the top of the safe area.</summary>
        public const float ScorebugBottom = ScorebugTopInset + ScorebugHeight + ScorebugFrame;
        // The advantage pill hangs below the scorebug.
        public const float AdvantageDrop = 30f, AdvantageHeight = 22f, AdvantageBottom = ScorebugTopInset + ScorebugHeight + AdvantageDrop;
        public const float PanelWidth = 230f, PanelHeight = 46f, SideInset = 16f, BottomInset = 20f;
        public const float RadarWidth = 190f, RadarHeight = 105f, RadarOpacity = 0.65f;
        public const float SubtitleHeight = 34f, SubtitleWidth = 520f, SubtitleBottom = BottomInset + RadarHeight + 6f,
            SubtitleGap = 8f; // clear space kept between the subtitle and a touch button

        private SinglePlayerMatchController _c;
        private CanvasScaler _scaler;
        private float _canvasRefHeight = RefHeight;
        private Vector2Int _scaledFor;
        private int _scaledDisplay;
        private SinglePlayerHud _imgui;
        private EaFcUiDirector _director;
        private TMP_FontAsset _font;
        private Sprite _dot, _ring;

        // Scorebug.
        private TextMeshProUGUI _homeAbbr, _awayAbbr, _score, _clock, _halfText, _addedText;
        private Image _homeChip, _awayChip, _goalFlashImg;
        private RectTransform _addedBadge, _goalFlashRect, _advantageBadge;
        private bool _advantageShown;
        private readonly Image[,] _redCardPips = new Image[2, 3];
        private readonly int[] _redCardsShown = { -1, -1 };
        private float _goalFlashTimer;

        // Procedural crests.
        private readonly Image[] _crest = new Image[2];
        private readonly TextMeshProUGUI[] _crestText = new TextMeshProUGUI[2];
        private readonly Texture2D[] _crestTex = new Texture2D[2];
        private readonly object[] _crestClub = new object[2];
        private readonly Color[] _crestPrimary = new Color[2];
        private readonly bool[] _crestBuilt = new bool[2];
        public const int CrestPx = 64;
        public const float CrestSize = 26f;
        private int _scoreKey = int.MinValue, _clockKey = int.MinValue, _halfKey = int.MinValue, _addedKey = int.MinValue;
        private int _lastHomeGoals, _lastAwayGoals;
        private string _homeShown, _awayShown;

        // Name panels: 0 = home (left), 1 = away (right).
        private readonly RectTransform[] _panel = new RectTransform[2];
        private readonly CanvasGroup[] _panelGroup = new CanvasGroup[2];
        private readonly Image[] _panelBar = new Image[2];
        private readonly Image[] _yellowPip = new Image[2];
        private readonly TextMeshProUGUI[] _panelNum = new TextMeshProUGUI[2], _panelName = new TextMeshProUGUI[2];
        private readonly RectTransform[] _staminaFill = new RectTransform[2];
        private readonly Image[] _staminaImg = new Image[2];
        private readonly int[] _panelId = { -2, -2 };
        private readonly int[] _panelYellow = { -1, -1 };
        private readonly float[] _panelAlpha = new float[2];
        private readonly float[] _staminaShown = { -1f, -1f };

        // Integrated charge + timed finishing bar on the user's nameplate.
        private RectTransform _chargeRoot, _chargeFill, _timedRoot, _timedLeftMarker, _timedRightMarker, _timedSweetZone;
        private Image _chargeFillImg, _timedFlashImg;
        private float _timedHoldTimer;
        private TimedFinishGrade _timedHoldGrade = TimedFinishGrade.None;

        // Compact set-piece aim & power telegraph pill (shown ONLY during Penalty / FreeKick / Corner restarts).
        private RectTransform _setPiecePill, _setPieceAimPip, _setPiecePowerFill;
        private TextMeshProUGUI _setPieceTitle;

        // Radar.
        private RectTransform _radar, _radarMarkings;
        private readonly RectTransform[] _radarDot = new RectTransform[MatchSimState.PlayerCount];
        private readonly Image[] _radarDotImg = new Image[MatchSimState.PlayerCount];
        private RectTransform _radarBall, _radarHalo;
        private CanvasGroup _radarGroup;
        private float _radarAlpha = 1f;
        private EaFcRadarMode _radarModeShown = (EaFcRadarMode)(-1);
        private readonly Vector3[] _radarCorners = new Vector3[4];
        private Camera _radarCam;
        /// <summary>Current radar opacity multiplier (1 = normal, <see cref="HudRadarFade.CoveredAlpha"/> = faded).</summary>
        public float RadarAlpha => _radarAlpha;

        // Subtitle.
        private RectTransform _subtitle;
        private TextMeshProUGUI _subtitleText;
        private CanvasGroup _subtitleGroup;
        private string _subtitleShown;

        private SinglePlayerMatchSession _session;
        private Color _homeCol, _awayCol;
        private bool _radarWasSuppressed;

        private void Awake()
        {
            _c = GetComponent<SinglePlayerMatchController>();
            _imgui = GetComponent<SinglePlayerHud>();
            _director = GetComponent<EaFcUiDirector>() ?? FindFirstObjectByType<EaFcUiDirector>();
        }

        private void OnDestroy()
        {
            if (Canvas != null) Destroy(Canvas.gameObject);
            for (int i = 0; i < 2; i++)
            {
                if (_crest[i] != null && _crest[i].sprite != null) Destroy(_crest[i].sprite);
                if (_crestTex[i] != null) Destroy(_crestTex[i]);
            }
        }

        private void LateUpdate()
        {
            if (_director == null) _director = GetComponent<EaFcUiDirector>() ?? FindFirstObjectByType<EaFcUiDirector>();

            if (!_c.Started || _c.Session == null)
            {
                if (Canvas != null && Canvas.gameObject.activeSelf) Canvas.gameObject.SetActive(false);
                return;
            }
            if (Canvas == null) Build();
            else if (_scaler != null && (UnityEngine.Device.Screen.width != _scaledFor.x || UnityEngine.Device.Screen.height != _scaledFor.y
                     || Canvas.targetDisplay != _scaledDisplay)) ApplyHandheldScale();
            if (!Canvas.gameObject.activeSelf) Canvas.gameObject.SetActive(true);

            // Hide HUD when SinglePlayerHud is disabled (KitCloseUps / LooksRun) or during Pause/HalfTime/FullTime/Replay overlays.
            bool hudVisible = _imgui == null || _imgui.enabled;
            if (hudVisible && _director != null && _director.State != EaFcScreenState.InMatch)
                hudVisible = false;
            if (Canvas.enabled != hudVisible) Canvas.enabled = hudVisible;
            if (!hudVisible) return;

            if (!ReferenceEquals(_session, _c.Session))
            {
                _session = _c.Session;
                _panelId[0] = _panelId[1] = -2;
                _panelYellow[0] = _panelYellow[1] = -1;
                _panelAlpha[0] = _panelAlpha[1] = 0f;
                _scoreKey = _clockKey = _halfKey = _addedKey = int.MinValue;
                _redCardsShown[0] = _redCardsShown[1] = -1;
                _lastHomeGoals = _session.Sim.State.HomeScore;
                _lastAwayGoals = _session.Sim.State.AwayScore;
                _goalFlashTimer = 0f;
                _timedHoldTimer = 0f;
                _timedHoldGrade = TimedFinishGrade.None;
            }
            UpdateColours();
            UpdateCrests();
            UpdateScorebug();
            UpdatePanels();
            UpdateChargeAndTimedBar();
            UpdateSetPieceWidget();
            UpdateRadar();
            UpdateSubtitle();
        }

        // ------------------------------------------------------------------ build

        private void Build()
        {
            _font = EaFcTheme.LoadFont();
            _dot = EaFcTheme.CircleSprite;
            _ring = EaFcTheme.RingSprite;

            var go = new GameObject(CanvasName, typeof(RectTransform));
            go.transform.SetParent(transform, false);
            Canvas = go.AddComponent<Canvas>();
            Canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            Canvas.sortingOrder = 10;
            _scaler = go.AddComponent<CanvasScaler>();
            _scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            _scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
            _scaler.matchWidthOrHeight = 1f;
            ApplyHandheldScale();

            var safe = new GameObject("SafeArea", typeof(RectTransform));
            safe.transform.SetParent(go.transform, false);
            SafeArea = safe.AddComponent<SafeAreaRoot>();
            var root = (RectTransform)safe.transform;

            BuildScorebug(root);
            BuildPanels(root);
            BuildChargeAndTimedBar();
            BuildSetPieceWidget(root);
            BuildRadar(root);
            BuildSubtitle(root);

            ExternalDisplayManager.Instance?.RequestRoute();
            HudBuilt?.Invoke(this);
        }

        /// <summary>
        /// On small handheld screens (iPhone in landscape) shrink the reference height so the HUD (all but the radar) draws larger.
        /// iPad and desktop keep the 720-unit design size. Re-run when the screen size or the canvas's display changes:
        /// ExternalDisplayManager can move this canvas to an external monitor, where the phone's size and DPI do not apply.
        /// </summary>
        private void ApplyHandheldScale()
        {
            // UnityEngine.Device.* equals Screen/Application in players and follows the Device Simulator in the editor.
            var screen = new Vector2Int(UnityEngine.Device.Screen.width, UnityEngine.Device.Screen.height);
            _scaledFor = screen;
            _scaledDisplay = Canvas.targetDisplay;
            var sim = HandheldSimulation.Current; // review-only: -simHandheldDpi
            float scale = _scaledDisplay == 0
                ? HudScale.ForScreen(screen.x, screen.y, sim.Active ? sim.Dpi : UnityEngine.Device.Screen.dpi,
                    sim.Active || UnityEngine.Device.Application.isMobilePlatform)
                : 1f;
            _canvasRefHeight = HudScale.ReferenceHeight(RefHeight, scale);
            _scaler.referenceResolution = new Vector2(1280f * _canvasRefHeight / RefHeight, _canvasRefHeight);
            KeepRadarDesignSize();
        }

        /// <summary>
        /// The radar has no text to make readable, and it fades whenever a player is behind it: enlarged, it would cover
        /// more of the pitch and be faded for most of open play. So it keeps its 720-unit size on screen.
        /// </summary>
        private void KeepRadarDesignSize()
        {
            if (_radar != null) _radar.localScale = Vector3.one / Scale;
        }

        private void BuildScorebug(RectTransform root)
        {
            const float chip = 6f, crest = 32f, team = 54f, score = 68f, halfW = 34f, clockW = 64f, addedW = 36f;
            float mainW = chip + crest + team + score + team + crest + chip;
            float totalW = mainW + halfW + clockW;

            var bug = MakeRect(root, "Scorebug", new Vector2(0f, 1f), new Vector2(20f, -ScorebugTopInset), new Vector2(totalW, ScorebugHeight));
            // Opaque dark broadcast backing frame so the scorebug & clock never bleed into pitchside LED ribbons behind it.
            Img(bug, "OuterBackdrop", new Vector2(-4f, -ScorebugFrame), new Vector2(totalW + 8f, ScorebugHeight + 2f * ScorebugFrame), new Color(0.03f, 0.04f, 0.06f, 0.96f));
            var back = Img(bug, "Back", Vector2.zero, new Vector2(mainW, ScorebugHeight), EaFcTheme.PanelDark);
            back.sprite = EaFcTheme.ChamferFillSprite;
            back.type = Image.Type.Sliced;

            // Top volt accent hairline
            Img(bug, "TopAccent", new Vector2(0f, ScorebugHeight - 2f), new Vector2(totalW, 2f), EaFcTheme.AccentVolt);

            _homeChip = Img(bug, "HomeChip", new Vector2(0f, 0f), new Vector2(chip, ScorebugHeight), Color.red);
            float pad = (ScorebugHeight - CrestSize) * 0.5f;
            _crest[0] = Img(bug, "HomeCrest", new Vector2(chip + (crest - CrestSize) * 0.5f, pad), new Vector2(CrestSize, CrestSize), Color.white);
            _homeAbbr = Txt(bug, "Home", new Vector2(chip + crest, 0f), new Vector2(team, ScorebugHeight), 15.5f, FontStyles.Bold, EaFcTheme.TextPrimary, TextAlignmentOptions.Center);

            // Home red-card pips (above left corner of abbr)
            for (int r = 0; r < 3; r++)
            {
                _redCardPips[0, r] = Img(bug, "HRed" + r, new Vector2(chip + crest + 4f + r * 8f, ScorebugHeight - 7f), new Vector2(5f, 7f), EaFcTheme.AccentCrimson);
                _redCardPips[0, r].enabled = false;
            }

            float sx = chip + crest + team;
            var scoreBack = Img(bug, "ScoreBox", new Vector2(sx, 0f), new Vector2(score, ScorebugHeight), EaFcTheme.TextPrimary);
            scoreBack.sprite = EaFcTheme.ChamferFillSprite;
            scoreBack.type = Image.Type.Sliced;
            _score = Txt(bug, "Score", new Vector2(sx, 0f), new Vector2(score, ScorebugHeight), 18.5f, FontStyles.Bold, EaFcTheme.TextDark, TextAlignmentOptions.Center);

            _awayAbbr = Txt(bug, "Away", new Vector2(sx + score, 0f), new Vector2(team, ScorebugHeight), 15.5f, FontStyles.Bold, EaFcTheme.TextPrimary, TextAlignmentOptions.Center);
            for (int r = 0; r < 3; r++)
            {
                _redCardPips[1, r] = Img(bug, "ARed" + r, new Vector2(sx + score + team - 9f - r * 8f, ScorebugHeight - 7f), new Vector2(5f, 7f), EaFcTheme.AccentCrimson);
                _redCardPips[1, r].enabled = false;
            }

            _crest[1] = Img(bug, "AwayCrest", new Vector2(sx + score + team + (crest - CrestSize) * 0.5f, pad), new Vector2(CrestSize, CrestSize), Color.white);
            _awayChip = Img(bug, "AwayChip", new Vector2(sx + score + team + crest, 0f), new Vector2(chip, ScorebugHeight), Color.blue);

            for (int i = 0; i < 2; i++)
            {
                _crest[i].preserveAspect = true;
                _crest[i].enabled = false;
                _crestText[i] = Txt(_crest[i].rectTransform, "Initials", new Vector2(0f, CrestSize * 0.3f), new Vector2(CrestSize, CrestSize * 0.6f),
                    9.5f, FontStyles.Bold, Color.white, TextAlignmentOptions.Center);
            }

            // Half indicator + Clock
            Img(bug, "HalfBox", new Vector2(mainW, 0f), new Vector2(halfW, ScorebugHeight), EaFcTheme.PanelElevated);
            _halfText = Txt(bug, "Half", new Vector2(mainW, 0f), new Vector2(halfW, ScorebugHeight), 12f, FontStyles.Bold, EaFcTheme.AccentCyan, TextAlignmentOptions.Center);

            Img(bug, "ClockBox", new Vector2(mainW + halfW, 0f), new Vector2(clockW, ScorebugHeight), EaFcTheme.PanelMid);
            _clock = Txt(bug, "Clock", new Vector2(mainW + halfW, 0f), new Vector2(clockW, ScorebugHeight), 15.5f, FontStyles.Bold, EaFcTheme.TextPrimary, TextAlignmentOptions.Center);

            // Added-time volt badge (+N')
            _addedBadge = Child(bug, "AddedBadge", new Vector2(totalW + 4f, 2f), new Vector2(addedW, ScorebugHeight - 4f));
            var addedBg = _addedBadge.gameObject.AddComponent<Image>();
            addedBg.sprite = EaFcTheme.ChamferFillSprite;
            addedBg.type = Image.Type.Sliced;
            addedBg.color = EaFcTheme.AccentVolt;
            addedBg.raycastTarget = false;
            _addedText = Txt(_addedBadge, "Txt", Vector2.zero, new Vector2(addedW, ScorebugHeight - 4f), 13.5f, FontStyles.Bold, EaFcTheme.TextDark, TextAlignmentOptions.Center);
            _addedBadge.gameObject.SetActive(false);

            // Minimal Law 12 Advantage play-on pill tucked cleanly beneath the scorebug with an 8 px safe gap
            _advantageBadge = Child(bug, "AdvantageBadge", new Vector2(0f, -AdvantageDrop), new Vector2(120f, AdvantageHeight));
            var advBg = _advantageBadge.gameObject.AddComponent<Image>();
            advBg.sprite = EaFcTheme.ChamferFillSprite;
            advBg.type = Image.Type.Sliced;
            advBg.color = EaFcTheme.AccentVolt;
            advBg.raycastTarget = false;
            Txt(_advantageBadge, "Txt", Vector2.zero, new Vector2(120f, 22f), 11f, FontStyles.Bold, EaFcTheme.TextDark, TextAlignmentOptions.Center).text = "ADVANTAGE";
            _advantageBadge.gameObject.SetActive(false);

            // Animated goal flash overlay bar across scorebug
            _goalFlashImg = Img(bug, "GoalFlash", Vector2.zero, new Vector2(0f, ScorebugHeight), new Color(0.22f, 0.96f, 0.48f, 0f));
            _goalFlashRect = _goalFlashImg.rectTransform;
            _goalFlashImg.enabled = false;
        }

        private void BuildPanels(RectTransform root)
        {
            for (int side = 0; side < 2; side++)
            {
                bool left = side == 0;
                var pivot = new Vector2(left ? 0f : 1f, 0f);
                var p = MakeRect(root, left ? "HomePlayerPanel" : "AwayPlayerPanel", pivot,
                    new Vector2(left ? SideInset : -SideInset, BottomInset + 8f), new Vector2(PanelWidth, PanelHeight));
                _panel[side] = p;
                _panelGroup[side] = p.gameObject.AddComponent<CanvasGroup>();
                _panelGroup[side].alpha = 0f;

                var back = Img(p, "Back", Vector2.zero, new Vector2(PanelWidth, PanelHeight), EaFcTheme.PanelDark);
                back.sprite = EaFcTheme.ChamferFillSprite;
                back.type = Image.Type.Sliced;

                _panelBar[side] = Img(p, "TeamBar", new Vector2(left ? 0f : PanelWidth - 6f, 0f), new Vector2(6f, PanelHeight), Color.white);
                _panelNum[side] = Txt(p, "Number", new Vector2(left ? 6f : PanelWidth - 44f, 8f), new Vector2(38f, PanelHeight - 8f),
                    20f, FontStyles.Bold, EaFcTheme.TextPrimary, TextAlignmentOptions.Center);
                _panelName[side] = Txt(p, "Name", new Vector2(left ? 48f : 14f, 8f), new Vector2(PanelWidth - 66f, PanelHeight - 8f),
                    15.5f, FontStyles.Bold, EaFcTheme.TextPrimary, left ? TextAlignmentOptions.MidlineLeft : TextAlignmentOptions.MidlineRight);
                _panelName[side].enableAutoSizing = true;
                _panelName[side].fontSizeMin = 10.5f;
                _panelName[side].fontSizeMax = 15.5f;

                // Yellow card pip
                _yellowPip[side] = Img(p, "YellowCard", new Vector2(left ? PanelWidth - 15f : 7f, PanelHeight - 17f), new Vector2(8f, 11f), EaFcTheme.AccentAmber);
                _yellowPip[side].enabled = false;

                var track = Img(p, "StaminaTrack", new Vector2(left ? 48f : 8f, 5f), new Vector2(PanelWidth - 56f, 4f), new Color(1f, 1f, 1f, 0.16f));
                var fill = Img(track.rectTransform, "StaminaFill", Vector2.zero, Vector2.zero, EaFcTheme.AccentVolt);
                var fr = fill.rectTransform;
                fr.anchorMin = new Vector2(left ? 0f : 1f, 0f);
                fr.anchorMax = new Vector2(left ? 1f : 1f, 1f);
                fr.pivot = new Vector2(left ? 0f : 1f, 0.5f);
                fr.offsetMin = fr.offsetMax = Vector2.zero;
                _staminaFill[side] = fr;
                _staminaImg[side] = fill;
            }
        }

        private void BuildChargeAndTimedBar()
        {
            // Attached cleanly on top of the Home player panel (re-parented dynamically if HumanTeam == Away).
            _chargeRoot = MakeRect(_panel[0], "ChargeBar", new Vector2(0.5f, 1f), new Vector2(0f, 8f), new Vector2(PanelWidth, 8f));
            _chargeRoot.pivot = new Vector2(0.5f, 0f);
            Img(_chargeRoot, "Bg", Vector2.zero, new Vector2(PanelWidth, 8f), new Color(0.03f, 0.04f, 0.07f, 0.90f));
            var cFill = Img(_chargeRoot, "Fill", new Vector2(2f, 2f), new Vector2(PanelWidth - 4f, 4f), EaFcTheme.AccentVolt);
            _chargeFill = cFill.rectTransform;
            _chargeFill.anchorMin = Vector2.zero;
            _chargeFill.anchorMax = Vector2.one;
            _chargeFill.offsetMin = new Vector2(2f, 2f);
            _chargeFill.offsetMax = new Vector2(-2f, -2f);
            _chargeFillImg = cFill;
            var pLbl = Txt(_chargeRoot, "PowerLabel", new Vector2(PanelWidth + 6f, -3f), new Vector2(68f, 16f), 13f, FontStyles.Bold, EaFcTheme.TextPrimary, TextAlignmentOptions.MidlineLeft);
            pLbl.text = "POWER";
            _chargeRoot.gameObject.SetActive(false);

            // Timed Finishing shrinking marker bar sitting with clean 4px breathing room above the charge bar
            _timedRoot = MakeRect(_panel[0], "TimedFinishBar", new Vector2(0.5f, 1f), new Vector2(0f, 20f), new Vector2(PanelWidth, 10f));
            _timedRoot.pivot = new Vector2(0.5f, 0f);
            Img(_timedRoot, "Bg", Vector2.zero, new Vector2(PanelWidth, 10f), new Color(0.03f, 0.04f, 0.07f, 0.92f));
            _timedFlashImg = Img(_timedRoot, "Flash", Vector2.zero, new Vector2(PanelWidth, 10f), Color.clear);

            // Sweet spot center target (Green/Volt core)
            var sweet = Img(_timedRoot, "SweetZone", new Vector2(PanelWidth * 0.5f - 10f, 1f), new Vector2(20f, 8f), EaFcTheme.AccentVolt);
            _timedSweetZone = sweet.rectTransform;

            // Two converging markers from outer edges toward center
            var leftM = Img(_timedRoot, "LeftMarker", new Vector2(0f, 0f), new Vector2(5f, 10f), EaFcTheme.AccentCyan);
            _timedLeftMarker = leftM.rectTransform;
            var rightM = Img(_timedRoot, "RightMarker", new Vector2(PanelWidth - 5f, 0f), new Vector2(5f, 10f), EaFcTheme.AccentCyan);
            _timedRightMarker = rightM.rectTransform;
            var tLbl = Txt(_timedRoot, "TimedLabel", new Vector2(PanelWidth + 6f, -2f), new Vector2(68f, 16f), 13f, FontStyles.Bold, EaFcTheme.AccentVolt, TextAlignmentOptions.MidlineLeft);
            tLbl.text = "TIMING";

            _timedRoot.gameObject.SetActive(false);
        }

        private void BuildSetPieceWidget(RectTransform root)
        {
            const float w = 260f, h = 44f;
            _setPiecePill = MakeRect(root, "SetPieceWidget", new Vector2(0.5f, 0f), new Vector2(0f, BottomInset), new Vector2(w, h));
            _setPiecePill.pivot = new Vector2(0.5f, 0f);
            Img(_setPiecePill, "Bg", Vector2.zero, new Vector2(w, h), new Color(0.04f, 0.06f, 0.10f, 0.90f));
            Frame(_setPiecePill, "Border", Vector2.zero, new Vector2(w, h), new Color(1f, 1f, 1f, 0.18f));
            _setPieceTitle = Txt(_setPiecePill, "Title", new Vector2(10f, 24f), new Vector2(w - 20f, 16f), 11f, FontStyles.Bold, EaFcTheme.TextPrimary, TextAlignmentOptions.Center);
            _setPieceTitle.text = "SET PIECE  •  AIM & POWER";
            // Aim track + target reticle pip
            var aimTrack = Img(_setPiecePill, "AimTrack", new Vector2(14f, 14f), new Vector2(w - 28f, 4f), new Color(1f, 1f, 1f, 0.22f));
            Img(aimTrack.rectTransform, "AimCenter", new Vector2((w - 28f) * 0.5f - 1f, -2f), new Vector2(2f, 8f), EaFcTheme.AccentVolt);
            var pip = Img(aimTrack.rectTransform, "AimPip", new Vector2((w - 28f) * 0.5f - 5f, -3f), new Vector2(10f, 10f), EaFcTheme.AccentCyan);
            _setPieceAimPip = pip.rectTransform;
            // Power track + fill
            var powBg = Img(_setPiecePill, "PowBg", new Vector2(14f, 5f), new Vector2(w - 28f, 5f), new Color(0.10f, 0.14f, 0.22f, 0.95f));
            var powFill = Img(powBg.rectTransform, "PowFill", Vector2.zero, new Vector2(w - 28f, 5f), EaFcTheme.AccentVolt);
            _setPiecePowerFill = powFill.rectTransform;
            _setPiecePowerFill.anchorMin = Vector2.zero;
            _setPiecePowerFill.anchorMax = new Vector2(0.45f, 1f);
            _setPiecePowerFill.offsetMin = Vector2.zero;
            _setPiecePowerFill.offsetMax = Vector2.zero;
            _setPiecePill.gameObject.SetActive(false);
        }

        private void BuildRadar(RectTransform root)
        {
            _radar = MakeRect(root, "Radar", new Vector2(0.5f, 0f), new Vector2(0f, BottomInset), new Vector2(RadarWidth, RadarHeight));
            KeepRadarDesignSize();
            _radarGroup = _radar.gameObject.AddComponent<CanvasGroup>();
            _radarGroup.blocksRaycasts = false;
            _radarGroup.interactable = false;
            var back = Img(_radar, "Back", Vector2.zero, new Vector2(RadarWidth, RadarHeight), new Color(0.03f, 0.12f, 0.06f, RadarOpacity));
            back.sprite = EaFcTheme.RoundedFillSprite;
            back.type = Image.Type.Sliced;
            back.raycastTarget = false;

            var line = new Color(1f, 1f, 1f, 0.36f);
            Frame(_radar, "Border", Vector2.zero, new Vector2(RadarWidth, RadarHeight), line);

            // Detailed 2D pitch markings (toggled off in Minimal mode)
            _radarMarkings = Child(_radar, "Markings", Vector2.zero, new Vector2(RadarWidth, RadarHeight));
            Img(_radarMarkings, "Halfway", new Vector2(RadarWidth * 0.5f - 0.5f, 0f), new Vector2(1f, RadarHeight), line);

            // Center circle + center spot
            float circD = RadarHeight * (18.3f / PitchSpec.Standard.Width);
            var cc = MakeRect(_radarMarkings, "CenterCircle", new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(circD, circD));
            cc.pivot = new Vector2(0.5f, 0.5f);
            var ccImg = cc.gameObject.AddComponent<Image>();
            ccImg.sprite = _ring;
            ccImg.color = line;
            ccImg.raycastTarget = false;

            var pitch = PitchSpec.Standard;
            float bh = RadarHeight * pitch.PenaltyAreaWidth / pitch.Width, bw = RadarWidth * pitch.PenaltyAreaDepth / pitch.Length;
            Frame(_radarMarkings, "BoxLeft", new Vector2(0f, (RadarHeight - bh) * 0.5f), new Vector2(bw, bh), line);
            Frame(_radarMarkings, "BoxRight", new Vector2(RadarWidth - bw, (RadarHeight - bh) * 0.5f), new Vector2(bw, bh), line);

            // 6-yard goal boxes
            float sixH = RadarHeight * 18.32f / pitch.Width, sixW = RadarWidth * 5.5f / pitch.Length;
            Frame(_radarMarkings, "SixLeft", new Vector2(0f, (RadarHeight - sixH) * 0.5f), new Vector2(sixW, sixH), line);
            Frame(_radarMarkings, "SixRight", new Vector2(RadarWidth - sixW, (RadarHeight - sixH) * 0.5f), new Vector2(sixW, sixH), line);

            _radarHalo = Dot(_radar, "Controlled", 12f, EaFcTheme.AccentVolt);
            for (int i = 0; i < MatchSimState.PlayerCount; i++)
            {
                var outline = Dot(_radar, "P" + i, 8f, new Color(0f, 0f, 0f, 0.65f));
                var inner = Dot(outline, "Fill", 6.4f, Color.white);
                inner.anchorMin = inner.anchorMax = new Vector2(0.5f, 0.5f);
                inner.anchoredPosition = Vector2.zero;
                _radarDot[i] = outline;
                _radarDotImg[i] = inner.GetComponent<Image>();
            }
            _radarBall = Dot(_radar, "Ball", 5.8f, Color.white);
        }

        private void BuildSubtitle(RectTransform root)
        {
            _subtitle = MakeRect(root, "Subtitle", new Vector2(0.5f, 0f), new Vector2(0f, SubtitleBottom), new Vector2(SubtitleWidth, SubtitleHeight));
            _subtitleGroup = _subtitle.gameObject.AddComponent<CanvasGroup>();
            _subtitleGroup.alpha = 0f;
            var back = Img(_subtitle, "Back", Vector2.zero, Vector2.zero, new Color(0.03f, 0.05f, 0.09f, 0.82f));
            back.sprite = EaFcTheme.RoundedFillSprite;
            back.type = Image.Type.Sliced;
            Stretch(back.rectTransform);
            _subtitleText = Txt(_subtitle, "Text", Vector2.zero, Vector2.zero, 16f, FontStyles.Bold, EaFcTheme.TextPrimary, TextAlignmentOptions.Center);
            Stretch(_subtitleText.rectTransform);
            _subtitleText.rectTransform.offsetMin = new Vector2(12f, 0f);
            _subtitleText.rectTransform.offsetMax = new Vector2(-12f, 0f);
            _subtitleText.textWrappingMode = TextWrappingModes.Normal;
            _subtitleText.enableAutoSizing = true;
            _subtitleText.fontSizeMin = 11f;
            _subtitleText.fontSizeMax = 16f;
        }

        // ------------------------------------------------------------------ update

        private void UpdateColours()
        {
            if (_homeCol == _c.HomeColour && _awayCol == _c.AwayColour) return;
            _homeCol = _c.HomeColour;
            _awayCol = _c.AwayColour;
            _homeChip.color = Opaque(_homeCol);
            _awayChip.color = Opaque(_awayCol);
            _panelBar[0].color = Opaque(_homeCol);
            _panelBar[1].color = Opaque(_awayCol);

            Color homeRadar = Opaque(_homeCol);
            Color awayRadar = Opaque(_awayCol);
            if (KitBroadcastContrast.ColourContrast(ToSimpleColor(homeRadar), ToSimpleColor(awayRadar)) < 24f)
            {
                Color alt = _c.AwayClub != null ? EaFcTheme.ParseHex(_c.AwayClub.SecondaryColour, Color.white) : Color.white;
                if (KitBroadcastContrast.ColourContrast(ToSimpleColor(homeRadar), ToSimpleColor(alt)) < 24f && _c.AwayClub != null)
                    alt = EaFcTheme.ParseHex(_c.AwayClub.AwayColour, Color.white);
                if (KitBroadcastContrast.ColourContrast(ToSimpleColor(homeRadar), ToSimpleColor(alt)) < 24f)
                    alt = new Color(0.95f, 0.97f, 1f, 1f);
                awayRadar = Opaque(alt);
            }

            for (int i = 0; i < MatchSimState.PlayerCount; i++)
                _radarDotImg[i].color = i < MatchSetup.PlayersPerTeam ? homeRadar : awayRadar;
        }

        private static SimpleColor ToSimpleColor(Color c) => new SimpleColor(c.r, c.g, c.b);

        private void UpdateCrests()
        {
            for (int side = 0; side < 2; side++)
            {
                var club = side == 0 ? _c.HomeClub : _c.AwayClub;
                Color primary = Opaque(side == 0 ? _c.HomeColour : _c.AwayColour);
                if (_crestBuilt[side] && ReferenceEquals(_crestClub[side], club) && _crestPrimary[side] == primary) continue;
                _crestBuilt[side] = true;
                _crestClub[side] = club;
                _crestPrimary[side] = primary;
                string name = club != null ? club.Name : (side == 0 ? "Home" : "Away");
                string shortName = club != null ? club.ShortName : (side == 0 ? "HOM" : "AWY");
                EaFcTheme.ResolveCrestColors(club, primary, out var pri, out var sec);
                if (_crestTex[side] == null)
                    _crestTex[side] = new Texture2D(CrestPx, CrestPx, TextureFormat.RGBA32, false)
                        { name = "Crest" + side, wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
                EaFcTheme.FillCrestTexture(_crestTex[side], shortName, pri, sec);
                if (_crest[side].sprite == null)
                    _crest[side].sprite = Sprite.Create(_crestTex[side], new Rect(0, 0, CrestPx, CrestPx), new Vector2(0.5f, 0.5f), 100f);
                _crest[side].enabled = true;
                _crestText[side].text = ClubCrest.Initials(name);
                EaFcTheme.StyleCrestInitials(_crestText[side], pri);
            }
        }

        private void UpdateScorebug()
        {
            var st = _c.Session.Sim.State;
            var cfg = _c.Session.Sim.Config;
            if (!ReferenceEquals(_homeShown, _c.HomeShort)) { _homeShown = _c.HomeShort; _homeAbbr.text = _homeShown; }
            if (!ReferenceEquals(_awayShown, _c.AwayShort)) { _awayShown = _c.AwayShort; _awayAbbr.text = _awayShown; }

            int scoreKey = st.HomeScore * 1000 + st.AwayScore;
            if (scoreKey != _scoreKey)
            {
                _scoreKey = scoreKey;
                _score.text = $"{st.HomeScore} - {st.AwayScore}";
                if (st.HomeScore > _lastHomeGoals) TriggerGoalFlash(_homeCol);
                else if (st.AwayScore > _lastAwayGoals) TriggerGoalFlash(_awayCol);
                _lastHomeGoals = st.HomeScore;
                _lastAwayGoals = st.AwayScore;
            }

            // Red card pips per side
            for (int side = 0; side < 2; side++)
            {
                int first = side * MatchSetup.PlayersPerTeam;
                int reds = 0;
                for (int i = 0; i < MatchSetup.PlayersPerTeam; i++)
                    if (st.Players[first + i].SentOff) reds++;
                if (reds != _redCardsShown[side])
                {
                    _redCardsShown[side] = reds;
                    for (int r = 0; r < 3; r++) _redCardPips[side, r].enabled = r < reds;
                }
            }

            // Half indicator
            int halfCode = st.Phase == SimMatchPhase.FullTime ? 4 : (st.Phase == SimMatchPhase.HalfTime ? 3 : (st.Half >= 2 ? 2 : 1));
            if (halfCode != _halfKey)
            {
                _halfKey = halfCode;
                _halfText.text = halfCode == 4 ? "FT" : (halfCode == 3 ? "HT" : (halfCode == 2 ? "2ND" : "1ST"));
            }

            // Clock: scaled match minutes (00:00..90:00 via MatchClock.ToDisplayedMinutes) so scorebug matches event cards.
            float dispMin = MatchClock.ToDisplayedMinutes(st.Half, st.Clock, cfg.HalfDurationSeconds);
            int clock = Mathf.Max(0, Mathf.FloorToInt(dispMin * 60f));
            if (clock != _clockKey)
            {
                _clockKey = clock;
                _clock.text = $"{clock / 60:00}:{clock % 60:00}";
            }

            // Added-time volt badge (+N') when in stoppage time or final regulation minute of half
            float regMin = cfg.HalfDurationSeconds > 0f ? (st.Clock / cfg.HalfDurationSeconds) * 45f : 0f;
            bool showAdded = st.Phase != SimMatchPhase.HalfTime && st.Phase != SimMatchPhase.FullTime
                && st.AddedTimeMinutes > 0 && regMin >= 44f;
            int addedKey = showAdded ? st.AddedTimeMinutes : 0;
            if (addedKey != _addedKey)
            {
                _addedKey = addedKey;
                _addedBadge.gameObject.SetActive(showAdded);
                if (showAdded) _addedText.text = $"+{st.AddedTimeMinutes}'";
            }

            // Advantage play-on pill (zero-alloc visibility toggle)
            if (_advantageBadge != null && st.AdvantageActive != _advantageShown)
            {
                _advantageShown = st.AdvantageActive;
                _advantageBadge.gameObject.SetActive(_advantageShown);
            }

            // Goal flash accent bar animation (top 3px stripe only so the dark scorebug stays 100% crisp and legible)
            if (_goalFlashTimer > 0f)
            {
                _goalFlashTimer = Mathf.Max(0f, _goalFlashTimer - Time.unscaledDeltaTime);
                float u = 1f - (_goalFlashTimer / 2.2f);
                float sweep = Mathf.Clamp01(u * 2.5f);
                float alpha = Mathf.Sin(u * Mathf.PI) * 0.90f;
                var c = _goalFlashImg.color;
                c.a = alpha;
                _goalFlashImg.color = c;
                _goalFlashRect.sizeDelta = new Vector2(Mathf.Lerp(20f, 360f, sweep), 3f);
                if (_goalFlashTimer <= 0f) _goalFlashImg.enabled = false;
            }
        }

        private void TriggerGoalFlash(Color teamColor)
        {
            if (_goalFlashImg == null) return;
            _goalFlashImg.enabled = true;
            _goalFlashImg.color = new Color(teamColor.r, teamColor.g, teamColor.b, 0.6f);
            _goalFlashTimer = 2.2f;
        }

        private void UpdatePanels()
        {
            var session = _c.Session;
            var st = session.Sim.State;
            bool live = st.Phase == SimMatchPhase.InPlay && !session.Paused && !session.IsFinished;
            float dt = Time.unscaledDeltaTime;
            float canvasH = _canvasRefHeight, canvasW = SafeArea.Root.rect.width;

            float leftY = BottomInset + 8f, rightY = leftY;
            float subtitleW = SubtitleWidth;
            if (_imgui != null && _imgui.TouchOverlayVisible)
            {
                bool leftHanded = _director != null && _director.Settings.LeftHandedTouch;
                var layout = _c.Input != null ? _c.Input.Touch.Layout : TouchLayout.ForAspect(canvasW / canvasH, leftHanded);
                // Button coordinates are fractions of the full screen, so the subtitle's row gets the safe-area bottom inset
                // added. On an external display
                // (canvas routed away from the device) no buttons are drawn over it, so it keeps its full width.
                if (Canvas.targetDisplay == 0)
                {
                    float subBottom = SafeArea.Root.anchorMin.y * canvasH + _subtitle.anchoredPosition.y;
                    subtitleW = HudScale.CentredWidthClearOfButtons(SubtitleWidth, subBottom, subBottom + SubtitleHeight, canvasH, layout, SubtitleGap);
                }
                float top = 0f;
                // Button Y is full-screen normalised; the panels live under SafeAreaRoot, so drop the safe-area bottom inset.
                foreach (var b in layout.Buttons) top = Mathf.Max(top, (b.Center.Y - layout.SafeArea.YMin + b.Radius) * canvasH);
                float stickLift = BottomInset + layout.StickRadius * canvasH * 2.6f + 34f;
                if (leftHanded)
                {
                    leftY = top + 10f;
                    rightY = stickLift;
                }
                else
                {
                    rightY = top + 10f;
                    leftY = stickLift;
                }
            }

            LowerLeftBottom = Canvas.targetDisplay == 0 ? leftY : BottomInset + 8f;
            if (_subtitle.sizeDelta.x != subtitleW) _subtitle.sizeDelta = new Vector2(subtitleW, SubtitleHeight);

            for (int side = 0; side < 2; side++)
            {
                var team = side == 0 ? SimTeam.Home : SimTeam.Away;
                int id = PanelPlayer(session, team);
                if (id != _panelId[side])
                {
                    _panelId[side] = id;
                    if (id >= 0)
                    {
                        _panelNum[side].text = _c.ShirtNumbers != null && id < _c.ShirtNumbers.Length ? _c.ShirtNumbers[id].ToString() : string.Empty;
                        string n = _c.Names != null && id < _c.Names.Length ? _c.Names[id] : null;
                        _panelName[side].text = string.IsNullOrEmpty(n) ? string.Empty : n.ToUpperInvariant();
                    }
                }

                int yellows = id >= 0 ? st.Players[id].YellowCards : 0;
                if (yellows != _panelYellow[side])
                {
                    _panelYellow[side] = yellows;
                    _yellowPip[side].enabled = yellows > 0;
                }

                bool overlayHides = _director != null && _director.Overlays != null && _director.Overlays.HidesRadar;
                // EA FC broadcast clarity: in single-player show only the user's controlled-player plate during open play.
                bool showSide = session.HumanSlots.Count != 1 || team == session.HumanSlots[0].Team;
                float target = (!overlayHides && showSide && live && id >= 0) ? 1f : 0f;
                if (overlayHides) _panelAlpha[side] = 0f;
                else _panelAlpha[side] = Mathf.MoveTowards(_panelAlpha[side], target, dt * 4f);
                if (_panelGroup[side].alpha != _panelAlpha[side]) _panelGroup[side].alpha = _panelAlpha[side];
                var pos = new Vector2(side == 0 ? SideInset : -SideInset, side == 0 ? leftY : rightY);
                if (_panel[side].anchoredPosition != pos) _panel[side].anchoredPosition = pos;
                if (id < 0) continue;

                float stamina = Mathf.Round(Mathf.Clamp01(st.Players[id].Stamina) * 100f) / 100f;
                if (stamina != _staminaShown[side])
                {
                    _staminaShown[side] = stamina;
                    var fr = _staminaFill[side];
                    if (side == 0) fr.anchorMax = new Vector2(stamina, 1f);
                    else fr.anchorMin = new Vector2(1f - stamina, 0f);
                    _staminaImg[side].color = EaFcTheme.StaminaColor(stamina);
                }
            }
        }

        private void UpdateChargeAndTimedBar()
        {
            if (_chargeRoot == null || _timedRoot == null) return;
            var session = _c.Session;
            var input = _c.Input;
            if (session == null || _c.AiVsAi)
            {
                if (_chargeRoot.gameObject.activeSelf) _chargeRoot.gameObject.SetActive(false);
                if (_timedRoot.gameObject.activeSelf) _timedRoot.gameObject.SetActive(false);
                return;
            }

            int side = _c.HumanTeam == SimTeam.Away ? 1 : 0;
            if (_chargeRoot.parent != _panel[side])
            {
                _chargeRoot.SetParent(_panel[side], false);
                _timedRoot.SetParent(_panel[side], false);
            }

            // Shot / pass charge bar (live input charge, or active controlled-player kick wind-up power)
            float charge = input != null ? Mathf.Clamp01(input.Last.Charge) : 0f;
            int ctrlId = session.ControlledId;
            if (charge <= 0.005f && ctrlId >= 0 && ctrlId < MatchSimState.PlayerCount)
            {
                ref readonly var cp = ref session.Sim.State.Players[ctrlId];
                if (cp.ActionState == SimPlayerActionState.WindUp && cp.PendingPower > 0.01f)
                    charge = Mathf.Clamp01(cp.PendingPower);
            }
            bool showCharge = charge > 0.005f;
            if (_chargeRoot.gameObject.activeSelf != showCharge) _chargeRoot.gameObject.SetActive(showCharge);
            if (showCharge)
            {
                _chargeFill.anchorMax = new Vector2(charge, 1f);
                _chargeFillImg.color = charge < 0.5f
                    ? Color.Lerp(EaFcTheme.AccentCyan, EaFcTheme.AccentVolt, charge * 2f)
                    : Color.Lerp(EaFcTheme.AccentVolt, EaFcTheme.AccentCrimson, (charge - 0.5f) * 2f);
            }

            // Timed Finishing shrinking marker bar
            bool timedEnabled = _director == null || _director.Settings.TimedFinishingEnabled;
            int controlledId = session.ControlledId;
            bool showTimed = false;
            if (timedEnabled && controlledId >= 0 && controlledId < MatchSimState.PlayerCount)
            {
                var st = session.Sim.State;
                ref readonly var sp = ref st.Players[controlledId];

                if (sp.TimedFinishGrade != TimedFinishGrade.None && _timedHoldGrade != sp.TimedFinishGrade)
                {
                    _timedHoldGrade = sp.TimedFinishGrade;
                    _timedHoldTimer = 0.65f;
                }

                bool windingShot = sp.ActionState == SimPlayerActionState.WindUp && PlayerIntent.IsShotAction(sp.PendingAction);
                if (windingShot)
                {
                    showTimed = true;
                    float prog = TimedFinishing.WindupProgress(sp.WindUpStartTick, st.Tick, sp.ContactTick);
                    if (sp.TimedFinishProgress > prog) prog = Mathf.Clamp01(sp.TimedFinishProgress);
                    float halfTrack = (PanelWidth - 10f) * 0.5f;
                    float offset = halfTrack * (1f - prog);
                    _timedLeftMarker.anchoredPosition = new Vector2(halfTrack - offset, 0f);
                    _timedRightMarker.anchoredPosition = new Vector2(halfTrack + offset, 0f);
                    _timedFlashImg.color = Color.clear;
                    _timedSweetZone.gameObject.SetActive(true);
                    _timedLeftMarker.gameObject.SetActive(true);
                    _timedRightMarker.gameObject.SetActive(true);
                }
                else if (_timedHoldTimer > 0f)
                {
                    _timedHoldTimer = Mathf.Max(0f, _timedHoldTimer - Time.unscaledDeltaTime);
                    showTimed = _timedHoldTimer > 0f;
                    if (showTimed)
                    {
                        Color gradeCol = _timedHoldGrade == TimedFinishGrade.Green ? EaFcTheme.AccentVolt
                            : (_timedHoldGrade == TimedFinishGrade.Yellow ? EaFcTheme.AccentAmber : EaFcTheme.AccentCrimson);
                        gradeCol.a = Mathf.Clamp01(_timedHoldTimer / 0.35f);
                        _timedFlashImg.color = gradeCol;
                        _timedSweetZone.gameObject.SetActive(false);
                        _timedLeftMarker.gameObject.SetActive(false);
                        _timedRightMarker.gameObject.SetActive(false);
                    }
                    else
                    {
                        _timedHoldGrade = TimedFinishGrade.None;
                    }
                }
            }
            if (_timedRoot.gameObject.activeSelf != showTimed) _timedRoot.gameObject.SetActive(showTimed);
        }

        private void UpdateSetPieceWidget()
        {
            if (_setPiecePill == null) return;
            var session = _c.Session;
            if (session == null) { _setPiecePill.gameObject.SetActive(false); return; }
            var st = session.Sim.State;
            bool active = st.Phase == SimMatchPhase.AwaitingRestart
                && (st.PendingRestart == RestartType.Penalty || st.PendingRestart == RestartType.DirectFreeKick || st.PendingRestart == RestartType.Corner);
            if (_setPiecePill.gameObject.activeSelf != active) _setPiecePill.gameObject.SetActive(active);
            if (!active) return;

            _setPieceTitle.text = st.PendingRestart == RestartType.Penalty
                ? "PENALTY  •  AIM & POWER"
                : (st.PendingRestart == RestartType.DirectFreeKick ? "DIRECT FREE KICK  •  AIM & POWER" : "CORNER KICK  •  DELIVERY & POWER");
            float aimFrac = 0.5f;
            float powFrac = 0f;
            if (_c.Input != null)
            {
                var li = _c.Input.Last;
                if (Mathf.Abs(li.Aim.X) > 0.05f) aimFrac = Mathf.Clamp01(0.5f + li.Aim.X * 0.45f);
                if (li.Charge > 0.01f) powFrac = Mathf.Clamp01(li.Charge);
            }
            if (powFrac <= 0.005f && st.RestartTakerId >= 0 && st.RestartTakerId < MatchSimState.PlayerCount)
            {
                var taker = st.Players[st.RestartTakerId];
                float yaw = taker.Facing;
                aimFrac = Mathf.Clamp01(0.5f + Mathf.Sin(yaw) * 0.25f);
                if (taker.ActionState == SimPlayerActionState.WindUp && taker.PendingPower > 0.01f)
                    powFrac = Mathf.Clamp01(taker.PendingPower);
            }
            const float trackW = 260f - 28f;
            _setPieceAimPip.anchoredPosition = new Vector2(aimFrac * trackW - 5f, -3f);
            _setPiecePowerFill.gameObject.SetActive(powFrac > 0.005f);
            _setPiecePowerFill.anchorMax = new Vector2(Mathf.Clamp01(powFrac), 1f);
        }

        private int PanelPlayer(SinglePlayerMatchSession session, SimTeam team)
        {
            var st = session.Sim.State;
            int first = team == SimTeam.Home ? 0 : MatchSetup.PlayersPerTeam;
            if (!_c.AiVsAi)
                for (int k = 0; k < session.HumanSlots.Count; k++)
                    if (session.HumanSlots[k].Team == team) return session.HumanSlots[k].ControlledId;
            if (st.Owner >= first && st.Owner < first + MatchSetup.PlayersPerTeam) return st.Owner;
            var ball = st.Ball.Position;
            int best = -1;
            float bestD = float.MaxValue;
            for (int i = first; i < first + MatchSetup.PlayersPerTeam; i++)
            {
                if (st.Players[i].SentOff) continue;
                var p = st.Players[i].Position;
                float d = (p.X - ball.X) * (p.X - ball.X) + (p.Z - ball.Z) * (p.Z - ball.Z);
                if (d < bestD) { bestD = d; best = i; }
            }
            return best;
        }

        private void UpdateRadar()
        {
            var mode = _director != null ? _director.Settings.RadarMode : EaFcRadarMode.Mode2D;
            if (mode != _radarModeShown)
            {
                _radarModeShown = mode;
                _radarMarkings.gameObject.SetActive(mode == EaFcRadarMode.Mode2D);
                if (mode == EaFcRadarMode.Off)
                {
                    _radarGroup.alpha = 0f;
                    return;
                }
            }
            if (mode == EaFcRadarMode.Off)
            {
                if (_radarGroup.alpha != 0f) _radarGroup.alpha = 0f;
                return;
            }

            var st = _c.Session.Sim.State;
            var pitch = _c.Session.Sim.Config.Pitch;
            int controlled = _c.AiVsAi ? -1 : _c.Session.ControlledId;
            for (int i = 0; i < MatchSimState.PlayerCount; i++)
            {
                bool on = !st.Players[i].SentOff;
                if (_radarDot[i].gameObject.activeSelf != on) _radarDot[i].gameObject.SetActive(on);
                if (on) _radarDot[i].anchoredPosition = RadarPoint(st.Players[i].Position, pitch);
            }
            bool halo = controlled >= 0 && !st.Players[controlled].SentOff;
            if (_radarHalo.gameObject.activeSelf != halo) _radarHalo.gameObject.SetActive(halo);
            if (halo) _radarHalo.anchoredPosition = RadarPoint(st.Players[controlled].Position, pitch);
            _radarBall.anchoredPosition = RadarPoint(st.Ball.Position, pitch);
            UpdateRadarFade();
        }

        private void UpdateRadarFade()
        {
            var stGoal = _c.Session != null ? _c.Session.Sim.State : null;
            bool inGoalStoppage = stGoal != null && stGoal.Phase == SimMatchPhase.Stoppage
                && stGoal.PendingRestart == RestartType.KickOff && stGoal.Tick > 60;
            bool inSetPieceCam = _c.BroadcastCamera != null && (_c.BroadcastCamera.PenaltyCameraActive
                || _c.BroadcastCamera.ThrowInCameraActive || _c.BroadcastCamera.FreeKickCameraActive
                || _c.BroadcastCamera.CornerCameraActive);
            if (inGoalStoppage || inSetPieceCam || (_director != null && _director.Overlays != null && _director.Overlays.HidesRadar))
            {
                _radarAlpha = 0f;
                if (_radarGroup.alpha != 0f) _radarGroup.alpha = 0f;
                _radarWasSuppressed = true;
                return;
            }
            if (_radarWasSuppressed)
            {
                _radarWasSuppressed = false;
                _radarAlpha = 1f;
                if (_radarGroup.alpha != 1f) _radarGroup.alpha = 1f;
            }
            var rig = _c.BroadcastCamera;
            if (_radarCam == null && rig != null) _radarCam = rig.GetComponent<Camera>();
            var cam = _radarCam != null ? _radarCam : Camera.main;
            bool covered = false;
            if (cam != null && rig != null)
            {
                _radar.GetWorldCorners(_radarCorners);
                float minX = _radarCorners[0].x, minY = _radarCorners[0].y, maxX = _radarCorners[2].x, maxY = _radarCorners[2].y;
                float margin = HudRadarFade.MarginPx720 * Screen.height / RefHeight;
                if (rig.Ball != null)
                {
                    Vector3 b = cam.WorldToScreenPoint(rig.Ball.position);
                    covered = b.z > 0f && HudRadarFade.Covers(minX, minY, maxX, maxY, b.x, b.y, margin);
                }
                if (!covered && rig.Player != null && !_c.AiVsAi)
                {
                    Vector3 feet = cam.WorldToScreenPoint(rig.Player.position);
                    Vector3 head = cam.WorldToScreenPoint(rig.Player.position + Vector3.up * 1.85f);
                    covered = feet.z > 0f && HudRadarFade.CoversSpan(minX, minY, maxX, maxY, feet.x, feet.y, head.y, margin);
                }
                if (!covered && _c.Session != null)
                {
                    var st = _c.Session.Sim.State;
                    for (int i = 0; i < MatchSimState.PlayerCount; i++)
                    {
                        if (st.Players[i].SentOff) continue;
                        var p = st.Players[i].Position;
                        Vector3 feet = cam.WorldToScreenPoint(new Vector3(p.X, 0f, p.Z));
                        if (feet.z <= 0f) continue;
                        Vector3 head = cam.WorldToScreenPoint(new Vector3(p.X, 1.85f, p.Z));
                        if (HudRadarFade.CoversSpan(minX, minY, maxX, maxY, feet.x, feet.y, head.y, margin))
                        {
                            covered = true;
                            break;
                        }
                    }
                }
            }
            if (rig != null && rig.GoalCameraActive) covered = true;
            float dt = (float)PresentationClock.FrameSeconds(Time.captureDeltaTime, Time.unscaledDeltaTime);
            _radarAlpha = HudRadarFade.Step(_radarAlpha, covered, dt);
            if (_radarGroup.alpha != _radarAlpha) _radarGroup.alpha = _radarAlpha;
        }

        private static Vector2 RadarPoint(SimVec3 pos, PitchSpec pitch)
        {
            float u = Mathf.Clamp01(pos.Z / pitch.Length + 0.5f);
            float v = Mathf.Clamp01(0.5f - pos.X / pitch.Width);
            return new Vector2(u * RadarWidth, v * RadarHeight);
        }

        private void UpdateSubtitle()
        {
            bool overlayHides = _director != null && _director.Overlays != null && _director.Overlays.HidesRadar;
            bool subsOn = _director != null && _director.Settings.SubtitlesEnabled;
            string sub = _c.Subtitle;
            bool show = !overlayHides && subsOn && !string.IsNullOrEmpty(sub) && Time.unscaledTime <= _c.SubtitleUntil;
            if (show && !ReferenceEquals(sub, _subtitleShown))
            {
                _subtitleShown = sub;
                _subtitleText.text = sub;
            }
            float a = show ? 1f : 0f;
            if (_subtitleGroup.alpha != a) _subtitleGroup.alpha = a;
        }

        // ------------------------------------------------------------------ helpers

        private static Color Opaque(Color c) => new Color(c.r, c.g, c.b, 1f);

        private static RectTransform MakeRect(RectTransform parent, string name, Vector2 anchor, Vector2 pos, Vector2 size)
        {
            var go = new GameObject(name, typeof(RectTransform));
            var rt = (RectTransform)go.transform;
            rt.SetParent(parent, false);
            rt.anchorMin = rt.anchorMax = rt.pivot = anchor;
            rt.anchoredPosition = pos;
            rt.sizeDelta = size;
            return rt;
        }

        private static RectTransform Child(RectTransform parent, string name, Vector2 pos, Vector2 size) =>
            MakeRect(parent, name, Vector2.zero, pos, size);

        private static Image Img(RectTransform parent, string name, Vector2 pos, Vector2 size, Color c)
        {
            var img = Child(parent, name, pos, size).gameObject.AddComponent<Image>();
            img.color = c;
            img.raycastTarget = false;
            return img;
        }

        private TextMeshProUGUI Txt(RectTransform parent, string name, Vector2 pos, Vector2 size,
            float fontSize, FontStyles style, Color c, TextAlignmentOptions align)
        {
            var t = Child(parent, name, pos, size).gameObject.AddComponent<TextMeshProUGUI>();
            if (_font != null) t.font = _font;
            t.fontSize = fontSize;
            t.fontStyle = style;
            t.color = c;
            t.alignment = align;
            t.textWrappingMode = TextWrappingModes.NoWrap;
            t.overflowMode = TextOverflowModes.Ellipsis;
            t.raycastTarget = false;
            return t;
        }

        private RectTransform Dot(RectTransform parent, string name, float size, Color c)
        {
            var rt = MakeRect(parent, name, Vector2.zero, Vector2.zero, new Vector2(size, size));
            rt.pivot = new Vector2(0.5f, 0.5f);
            var img = rt.gameObject.AddComponent<Image>();
            img.sprite = _dot;
            img.color = c;
            img.raycastTarget = false;
            return rt;
        }

        private static void Frame(RectTransform parent, string name, Vector2 pos, Vector2 size, Color c)
        {
            var f = Child(parent, name, pos, size);
            Img(f, "T", new Vector2(0f, size.y - 1f), new Vector2(size.x, 1f), c);
            Img(f, "B", Vector2.zero, new Vector2(size.x, 1f), c);
            Img(f, "L", Vector2.zero, new Vector2(1f, size.y), c);
            Img(f, "R", new Vector2(size.x - 1f, 0f), new Vector2(1f, size.y), c);
        }

        private static void Stretch(RectTransform rt)
        {
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = rt.offsetMax = Vector2.zero;
        }
    }

    /// <summary>
    /// Fits its RectTransform to <see cref="Screen.safeArea"/> (notch, home indicator), re-applied when the safe area,
    /// resolution, or external display routing changes (using full rect when routed onto an external monitor).
    /// </summary>
    [RequireComponent(typeof(RectTransform))]
    public sealed class SafeAreaRoot : MonoBehaviour
    {
        private Rect _applied = new Rect(-1f, -1f, -1f, -1f);
        private Vector2Int _screen;
        private bool _full;

        public RectTransform Root => (RectTransform)transform;

        public void UseFullRect(bool full)
        {
            if (_full == full) return;
            _full = full;
            _applied = new Rect(-1f, -1f, -1f, -1f);
            Apply();
        }

        private void Awake() => Apply();

        private void OnEnable()
        {
            ExternalDisplayManager.ExternalDisplayChanged += OnExternalDisplayChanged;
            ExternalDisplayManager.CanvasRouted += OnCanvasRouted;
            RefreshDisplayRouting();
        }

        private void OnDisable()
        {
            ExternalDisplayManager.ExternalDisplayChanged -= OnExternalDisplayChanged;
            ExternalDisplayManager.CanvasRouted -= OnCanvasRouted;
        }

        private void OnExternalDisplayChanged(bool external) => RefreshDisplayRouting();

        private void OnCanvasRouted(Canvas canvas, int display)
        {
            var root = GetComponentInParent<Canvas>()?.rootCanvas;
            if (canvas != null && canvas == root) UseFullRect(display != 0);
        }

        private void RefreshDisplayRouting()
        {
            var root = GetComponentInParent<Canvas>()?.rootCanvas;
            UseFullRect(root != null && root.targetDisplay != 0);
        }

        private void Update() => Apply();

        private void Apply()
        {
            var rt = (RectTransform)transform;
            if (Screen.width <= 0 || Screen.height <= 0) return;
            var area = _full ? new Rect(0f, 0f, Screen.width, Screen.height) : Screen.safeArea;
            var sim = HandheldSimulation.Current; // review-only: -simSafeInsetX (notch insets in Xvfb captures)
            if (!_full && sim.Active && sim.SafeInsetX > 0f)
            {
                HandheldSimulation.SafeX(Screen.width, sim.SafeInsetX, out float sx, out float sw);
                area = new Rect(sx, area.yMin, sw, area.height);
            }
            var screen = new Vector2Int(Screen.width, Screen.height);
            if (area == _applied && screen == _screen) return;
            _applied = area;
            _screen = screen;
            rt.anchorMin = new Vector2(area.xMin / Screen.width, area.yMin / Screen.height);
            rt.anchorMax = new Vector2(area.xMax / Screen.width, area.yMax / Screen.height);
            rt.offsetMin = rt.offsetMax = Vector2.zero;
            rt.pivot = new Vector2(0.5f, 0.5f);
        }
    }
}
