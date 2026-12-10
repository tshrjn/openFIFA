using System;
using OpenFifa.Core;
using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace OpenFifa.Gameplay.SinglePlayer.UI
{
    /// <summary>
    /// Broadcast-grade EA FC 27 Kick-Off Hub rendered over the live 3D stadium at frame 1 before StartMatch().
    /// Features: Top navigation tabs, Kick Off CTA, League Switcher, Home/Away Club Cards with procedural crests,
    /// 5-star rep pips, OVR + ATK/MID/DEF bars, tactical style badge, manual Kit Slot Selector with live swatches
    /// and automatic KitBroadcastContrast clash badge, 7-tier Difficulty Ribbon, and match summary chips.
    /// </summary>
    public sealed class EaFcMainMenuScreen
    {
        private readonly EaFcUiDirector _dir;
        private readonly SinglePlayerMatchController _c;
        private readonly RectTransform _root;
        private readonly bool _showLocal2P;

        private RectTransform _screenRoot;
        private Button _kickOffCta, _tabKickOff, _tabSquad, _tabSettings, _tabLocal2P;
        private Image _tabKickOffBar, _tabSquadBar, _tabSettingsBar;
        private TextMeshProUGUI _leagueTitle, _leagueSub;

        private struct ClubCardWidgets
        {
            public Image TopStrip, CrestImg;
            public TextMeshProUGUI ClubName, CrestInit, OvrVal, RepBadge, Stadium, StyleBadge;
            public Image[] RepStars;
            public TextMeshProUGUI AtkVal, MidVal, DefVal;
            public RectTransform AtkFill, MidFill, DefFill;
            public Image AtkBarImg, MidBarImg, DefBarImg;
            public TextMeshProUGUI KitSlotLabel, KitPatternLabel;
            public Image SwatchPrimary, SwatchSecondary, SwatchShorts;
            public GameObject UserBadge;
        }

        private readonly ClubCardWidgets[] _cards = new ClubCardWidgets[2];
        private readonly Texture2D[] _crestTex = new Texture2D[2];

        // Clash indicator
        private Image _clashPillBg;
        private TextMeshProUGUI _clashText;
        private Button _autoFixClashBtn;

        // 7-tier difficulty ribbon
        private readonly Button[] _diffBtns = new Button[TeamAIDifficultyLadder.LevelCount];
        private readonly Image[] _diffBars = new Image[TeamAIDifficultyLadder.LevelCount];
        private TextMeshProUGUI _diffStatsText;

        // Match summary chips
        private TextMeshProUGUI _chipWeather, _chipHalf, _chipTod, _chipControls, _legendText;

        private static readonly string[] KitSlotChoices = { null, "home", "away", "third" };

        private int _lastLeague = -1, _lastHome = -1, _lastAway = -1, _lastDiff = -1;
        private string _lastHomeSlot = "__init__", _lastAwaySlot = "__init__";
        private bool _lastGamepadState;

        public GameObject RootObject => _screenRoot != null ? _screenRoot.gameObject : null;
        public GameObject DefaultSelectable => _kickOffCta != null ? _kickOffCta.gameObject : null;

        public EaFcMainMenuScreen(EaFcUiDirector director, RectTransform safeRoot)
        {
            _dir = director;
            _c = director.Controller;
            _root = safeRoot;

            string lm = BuildSceneOrder.LocalMultiplayerSceneName;
            _showLocal2P = SceneManager.GetActiveScene().name != lm && Application.CanStreamedLevelBeLoaded(lm);

            Build();
            Refresh(force: true);
        }

        public void SetVisible(bool visible)
        {
            if (_screenRoot == null) return;
            if (_screenRoot.gameObject.activeSelf != visible)
                _screenRoot.gameObject.SetActive(visible);
            if (visible)
            {
                Refresh(force: true);
                EaFcTheme.SelectObject(DefaultSelectable);
            }
        }

        public void Dispose()
        {
            for (int i = 0; i < 2; i++)
            {
                if (_cards[i].CrestImg != null && _cards[i].CrestImg.sprite != null)
                    UnityEngine.Object.Destroy(_cards[i].CrestImg.sprite);
                if (_crestTex[i] != null) UnityEngine.Object.Destroy(_crestTex[i]);
                _crestTex[i] = null;
            }
        }

        public void UpdateShortcuts()
        {
            var pad = Gamepad.current;
            var kb = Keyboard.current;

            bool padConnected = pad != null;
            if (padConnected != _lastGamepadState)
            {
                _lastGamepadState = padConnected;
                UpdateLegend();
            }

            if (pad != null)
            {
                if (pad.rightShoulder.wasPressedThisFrame) { _dir.OpenSquadTactics(); return; }
                if (pad.leftShoulder.wasPressedThisFrame) { _dir.OpenSettings(); return; }
                if (pad.buttonWest.wasPressedThisFrame) { SwapKitsQuick(); return; }
                if (pad.startButton.wasPressedThisFrame) { _dir.KickOffMatch(); return; }
            }
            if (kb != null)
            {
                if (kb.tabKey.wasPressedThisFrame) { _dir.OpenSquadTactics(); return; }
                if (kb.f1Key.wasPressedThisFrame) { _dir.OpenSettings(); return; }
                if (kb.kKey.wasPressedThisFrame) { SwapKitsQuick(); return; }
            }
        }

        public void Refresh(bool force = false)
        {
            bool changed = force
                || _lastLeague != _c.LeagueIndex
                || _lastHome != _c.HomeClubIndex
                || _lastAway != _c.AwayClubIndex
                || _lastDiff != (int)_c.Level
                || !string.Equals(_lastHomeSlot, _dir.HomeKitSlot, StringComparison.Ordinal)
                || !string.Equals(_lastAwaySlot, _dir.AwayKitSlot, StringComparison.Ordinal);

            if (!changed)
            {
                RefreshSummaryChips();
                return;
            }

            _lastLeague = _c.LeagueIndex;
            _lastHome = _c.HomeClubIndex;
            _lastAway = _c.AwayClubIndex;
            _lastDiff = (int)_c.Level;
            _lastHomeSlot = _dir.HomeKitSlot;
            _lastAwaySlot = _dir.AwayKitSlot;

            RefreshLeague();
            RefreshClubs();
            RefreshDifficulty();
            RefreshSummaryChips();
        }

        // ------------------------------------------------------------------ Build

        private void Build()
        {
            _screenRoot = EaFcTheme.MakeStretch(_root, "MainMenuScreen");

            // Translucent broadcast vignette so the live illuminated 3D stadium shows through cleanly
            var backdrop = EaFcTheme.AddImage(_screenRoot, "StadiumVignette", EaFcTheme.GlassBackdrop);
            backdrop.sprite = EaFcTheme.VerticalGradientSprite;
            backdrop.color = new Color(0.02f, 0.03f, 0.06f, 0.72f);

            BuildTopBar();

            // Centered 908px wide container (fits cleanly on both 4:3 iPad [960px] and 16:9 [1280px])
            var body = EaFcTheme.MakeRect(_screenRoot, "HubBody", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
                new Vector2(0.5f, 0.5f), new Vector2(0f, -8f), new Vector2(908f, 588f));

            BuildLeagueBar(body);
            BuildMatchupRow(body);
            BuildDifficultyRibbon(body);
            BuildSummaryChips(body);

            _legendText = EaFcTheme.AddLegendBar(_screenRoot, "").GetComponentInChildren<TextMeshProUGUI>();
            _lastGamepadState = Gamepad.current != null;
            UpdateLegend();
        }

        private void BuildTopBar()
        {
            var top = EaFcTheme.MakeRect(_screenRoot, "TopBar", new Vector2(0f, 1f), new Vector2(1f, 1f),
                new Vector2(0.5f, 1f), Vector2.zero, new Vector2(0f, 58f));
            EaFcTheme.AddImage(top, "Bg", new Color(0.031f, 0.043f, 0.071f, 0.94f));
            EaFcTheme.AddRectImage(top, "BottomLine", new Vector2(0f, 0f), new Vector2(1f, 0f),
                new Vector2(0.5f, 0f), Vector2.zero, new Vector2(0f, 1f), EaFcTheme.BorderSubtle);

            var inner = EaFcTheme.MakeRect(top, "TopInner", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
                new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(908f, 44f));

            // Brand
            var brand = EaFcTheme.MakeRect(inner, "Brand", new Vector2(0f, 0.5f), new Vector2(0f, 0.5f),
                new Vector2(0f, 0.5f), Vector2.zero, new Vector2(218f, 36f));
            EaFcTheme.AddRectImage(brand, "Slash", new Vector2(0f, 0.5f), new Vector2(0f, 0.5f),
                new Vector2(0f, 0.5f), Vector2.zero, new Vector2(12f, 24f), EaFcTheme.AccentVolt, EaFcTheme.DiagonalSlashSprite);
            var brandTxt = EaFcTheme.AddText(brand, "Title", "OPENFOOTBALL", 16f, FontStyles.Bold, EaFcTheme.TextPrimary, TextAlignmentOptions.MidlineLeft);
            brandTxt.rectTransform.offsetMin = new Vector2(18f, 0f);
            brandTxt.rectTransform.offsetMax = new Vector2(-54f, 0f);
            var edBadge = EaFcTheme.AddRectImage(brand, "EdBadge", new Vector2(1f, 0.5f), new Vector2(1f, 0.5f),
                new Vector2(1f, 0.5f), new Vector2(-4f, 0f), new Vector2(46f, 20f), EaFcTheme.AccentCyan, EaFcTheme.ChamferFillSprite);
            EaFcTheme.AddText(edBadge.rectTransform, "Ed", "FC 27", 9.5f, FontStyles.Bold, EaFcTheme.TextDark, TextAlignmentOptions.Center);

            // Nav Tabs
            float tx = 228f;
            _tabKickOff = MakeNavTab(inner, "TabKickOff", "KICK OFF", tx, 94f, () => _dir.SetScreen(EaFcScreenState.MainMenu), out _tabKickOffBar);
            tx += 100f;
            _tabSquad = MakeNavTab(inner, "TabSquad", "SQUAD & TACTICS", tx, 142f, () => _dir.OpenSquadTactics(), out _tabSquadBar);
            tx += 148f;
            _tabSettings = MakeNavTab(inner, "TabSettings", "SETTINGS", tx, 96f, () => _dir.OpenSettings(), out _tabSettingsBar);
            tx += 102f;
            if (_showLocal2P)
            {
                _tabLocal2P = MakeNavTab(inner, "TabLocal2P", "LOCAL 2P", tx, 94f, LoadLocalMultiplayer, out _);
            }

            EaFcTheme.SetTabActive(_tabKickOff, _tabKickOffBar, true);
            EaFcTheme.SetTabActive(_tabSquad, _tabSquadBar, false);
            EaFcTheme.SetTabActive(_tabSettings, _tabSettingsBar, false);

            // Primary Kick Off CTA
            var ctaSlot = EaFcTheme.MakeRect(inner, "PlayCtaSlot", new Vector2(1f, 0.5f), new Vector2(1f, 0.5f),
                new Vector2(1f, 0.5f), Vector2.zero, new Vector2(168f, 38f));
            _kickOffCta = EaFcTheme.AddAccentButton(ctaSlot, "PlayKickOffBtn", "PLAY KICK OFF", 14.5f, _dir.KickOffMatch, "kickoff");
        }

        private static Button MakeNavTab(RectTransform parent, string name, string label, float x, float width,
            UnityEngine.Events.UnityAction onClick, out Image bar)
        {
            var slot = EaFcTheme.MakeRect(parent, name, new Vector2(0f, 0.5f), new Vector2(0f, 0.5f),
                new Vector2(0f, 0.5f), new Vector2(x, 0f), new Vector2(width, 36f));
            return EaFcTheme.AddTabButton(slot, "Btn", label, 12.5f, onClick, out bar);
        }

        private void BuildLeagueBar(RectTransform body)
        {
            var bar = EaFcTheme.MakeRect(body, "LeagueBar", new Vector2(0.5f, 1f), new Vector2(0.5f, 1f),
                new Vector2(0.5f, 1f), new Vector2(0f, 0f), new Vector2(908f, 44f));
            EaFcTheme.AddGlassCard(bar, "Card", new Color(0.03f, 0.045f, 0.075f, 0.96f), EaFcTheme.BorderSubtle, true);

            var prevSlot = EaFcTheme.MakeRect(bar, "PrevLeague", new Vector2(0f, 0.5f), new Vector2(0f, 0.5f),
                new Vector2(0f, 0.5f), new Vector2(8f, 0f), new Vector2(34f, 30f));
            EaFcTheme.AddButton(prevSlot, "Btn", "<", 16f, EaFcTheme.PanelMid, EaFcTheme.PanelElevated, EaFcTheme.AccentCyan, EaFcTheme.TextPrimary, () => CycleLeague(-1), false);

            var nextSlot = EaFcTheme.MakeRect(bar, "NextLeague", new Vector2(1f, 0.5f), new Vector2(1f, 0.5f),
                new Vector2(1f, 0.5f), new Vector2(-8f, 0f), new Vector2(34f, 30f));
            EaFcTheme.AddButton(nextSlot, "Btn", ">", 16f, EaFcTheme.PanelMid, EaFcTheme.PanelElevated, EaFcTheme.AccentCyan, EaFcTheme.TextPrimary, () => CycleLeague(+1), false);

            var txtBox = EaFcTheme.MakeRect(bar, "Text", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
                new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(780f, 38f));
            _leagueTitle = EaFcTheme.AddText(txtBox, "Name", "PREMIER DIVISION", 15f, FontStyles.Bold, EaFcTheme.TextPrimary, TextAlignmentOptions.Top);
            _leagueSub = EaFcTheme.AddText(txtBox, "Sub", "LEAGUE SELECT", 10.5f, FontStyles.Bold, EaFcTheme.AccentCyan, TextAlignmentOptions.Bottom);
        }

        private void BuildMatchupRow(RectTransform body)
        {
            var row = EaFcTheme.MakeRect(body, "MatchupRow", new Vector2(0.5f, 1f), new Vector2(0.5f, 1f),
                new Vector2(0.5f, 1f), new Vector2(0f, -52f), new Vector2(908f, 336f));

            _cards[0] = BuildClubCard(row, true, new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), Vector2.zero);
            _cards[1] = BuildClubCard(row, false, new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), Vector2.zero);

            // Center VS + Clash column
            var vsCol = EaFcTheme.MakeRect(row, "CenterVs", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
                new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(132f, 316f));

            var vsBadge = EaFcTheme.MakeRect(vsCol, "VsBadge", new Vector2(0.5f, 0.62f), new Vector2(0.5f, 0.62f),
                new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(64f, 64f));
            EaFcTheme.AddGlassCard(vsBadge, "Bg", EaFcTheme.PanelMid, EaFcTheme.AccentVolt, true);
            EaFcTheme.AddText(vsBadge, "VS", "VS", 24f, FontStyles.Bold, EaFcTheme.TextPrimary, TextAlignmentOptions.Center);

            var clashBox = EaFcTheme.MakeRect(vsCol, "ClashPill", new Vector2(0.5f, 0.34f), new Vector2(0.5f, 0.34f),
                new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(124f, 32f));
            _clashPillBg = EaFcTheme.AddImage(clashBox, "Bg", EaFcTheme.AccentVoltSoft, EaFcTheme.ChamferFillSprite);
            _clashPillBg.type = Image.Type.Sliced;
            _clashText = EaFcTheme.AddText(clashBox, "Label", "KITS CLEAR", 10.5f, FontStyles.Bold, EaFcTheme.AccentVolt, TextAlignmentOptions.Center);

            var fixSlot = EaFcTheme.MakeRect(vsCol, "AutoFixBtn", new Vector2(0.5f, 0.20f), new Vector2(0.5f, 0.20f),
                new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(116f, 28f));
            _autoFixClashBtn = EaFcTheme.AddButton(fixSlot, "Btn", "AUTO-FIX KIT", 10.5f,
                EaFcTheme.AccentCrimson, new Color(1f, 0.38f, 0.48f), Color.white, Color.white, AutoFixKitClash, true);

            var swapSlot = EaFcTheme.MakeRect(vsCol, "SwapSidesBtn", new Vector2(0.5f, 0.08f), new Vector2(0.5f, 0.08f),
                new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(116f, 28f));
            EaFcTheme.AddButton(swapSlot, "Btn", "SWAP CLUBS", 10.5f,
                EaFcTheme.PanelMid, EaFcTheme.PanelElevated, EaFcTheme.AccentCyan, EaFcTheme.TextSecondary, SwapClubs, false);
        }

        private ClubCardWidgets BuildClubCard(RectTransform parent, bool home,
            Vector2 aMin, Vector2 aMax, Vector2 pivot, Vector2 pos)
        {
            var w = new ClubCardWidgets();
            var card = EaFcTheme.MakeRect(parent, home ? "HomeCard" : "AwayCard", aMin, aMax, pivot, pos, new Vector2(380f, 336f));
            EaFcTheme.AddGlassCard(card, "Card", EaFcTheme.PanelDark, EaFcTheme.BorderBright, true);

            w.TopStrip = EaFcTheme.AddRectImage(card, "TopStrip", new Vector2(0f, 1f), new Vector2(1f, 1f),
                new Vector2(0.5f, 1f), Vector2.zero, new Vector2(0f, 5f), home ? EaFcTheme.AccentVolt : EaFcTheme.AccentCyan);

            // Header bar: HOME/AWAY + USER tag
            var sideTag = EaFcTheme.AddText(
                EaFcTheme.MakeRect(card, "SideTag", new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -8f), new Vector2(-28f, 20f)),
                "Label", home ? "HOME CLUB" : "AWAY CLUB", 11f, FontStyles.Bold, EaFcTheme.TextSecondary, TextAlignmentOptions.MidlineLeft);
            _ = sideTag;

            var userTag = EaFcTheme.MakeRect(card, "UserTag", new Vector2(1f, 1f), new Vector2(1f, 1f),
                new Vector2(1f, 1f), new Vector2(-14f, -8f), new Vector2(72f, 20f));
            EaFcTheme.AddImage(userTag, "Bg", EaFcTheme.AccentVolt, EaFcTheme.ChamferFillSprite).type = Image.Type.Sliced;
            EaFcTheme.AddText(userTag, "Txt", "YOU", 10.5f, FontStyles.Bold, EaFcTheme.TextDark, TextAlignmentOptions.Center);
            w.UserBadge = userTag.gameObject;

            // Club stepper row
            var clubStep = EaFcTheme.MakeRect(card, "ClubStepper", new Vector2(0.5f, 1f), new Vector2(0.5f, 1f),
                new Vector2(0.5f, 1f), new Vector2(0f, -32f), new Vector2(352f, 36f));
            EaFcTheme.AddGlassCard(clubStep, "Bg", EaFcTheme.PanelMid, EaFcTheme.BorderSubtle, false);

            var prevR = EaFcTheme.MakeRect(clubStep, "Prev", new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(4f, 0f), new Vector2(30f, 28f));
            EaFcTheme.AddButton(prevR, "Btn", "<", 15f, EaFcTheme.PanelDark, EaFcTheme.PanelElevated, EaFcTheme.AccentVolt, EaFcTheme.TextPrimary, () => CycleClub(home, -1), false);

            var nextR = EaFcTheme.MakeRect(clubStep, "Next", new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(-4f, 0f), new Vector2(30f, 28f));
            EaFcTheme.AddButton(nextR, "Btn", ">", 15f, EaFcTheme.PanelDark, EaFcTheme.PanelElevated, EaFcTheme.AccentVolt, EaFcTheme.TextPrimary, () => CycleClub(home, +1), false);

            var nameBox = EaFcTheme.MakeRect(clubStep, "NameBox", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(276f, 32f));
            w.ClubName = EaFcTheme.AddText(nameBox, "Name", "CLUB", 15f, FontStyles.Bold, EaFcTheme.TextPrimary, TextAlignmentOptions.Center, false, true, 10.5f);

            // Crest + OVR + Rep + Stadium row
            var infoRow = EaFcTheme.MakeRect(card, "ClubInfo", new Vector2(0.5f, 1f), new Vector2(0.5f, 1f),
                new Vector2(0.5f, 1f), new Vector2(0f, -76f), new Vector2(352f, 76f));

            w.CrestImg = EaFcTheme.AddRectImage(infoRow, "Crest", new Vector2(0f, 0.5f), new Vector2(0f, 0.5f),
                new Vector2(0f, 0.5f), new Vector2(4f, 0f), new Vector2(64f, 64f), Color.white);
            w.CrestImg.preserveAspect = true;
            w.CrestInit = EaFcTheme.AddText(w.CrestImg.rectTransform, "Initials", "FC", 16f, FontStyles.Bold, Color.white, TextAlignmentOptions.Center);

            var ovrBox = EaFcTheme.MakeRect(infoRow, "OvrBox", new Vector2(0f, 0.5f), new Vector2(0f, 0.5f),
                new Vector2(0f, 0.5f), new Vector2(78f, 0f), new Vector2(64f, 64f));
            EaFcTheme.AddGlassCard(ovrBox, "Bg", EaFcTheme.PanelElevated, EaFcTheme.AccentVolt, true);
            w.OvrVal = EaFcTheme.AddText(ovrBox, "Val", "82", 24f, FontStyles.Bold, EaFcTheme.TextPrimary, TextAlignmentOptions.Top);
            w.OvrVal.rectTransform.offsetMax = new Vector2(0f, -8f);
            EaFcTheme.AddText(ovrBox, "Lbl", "OVR", 9.5f, FontStyles.Bold, EaFcTheme.AccentVolt, TextAlignmentOptions.Bottom).rectTransform.offsetMin = new Vector2(0f, 8f);

            var metaCol = EaFcTheme.MakeRect(infoRow, "MetaCol", new Vector2(0f, 0.5f), new Vector2(1f, 0.5f),
                new Vector2(0f, 0.5f), new Vector2(150f, 0f), new Vector2(-154f, 66f));
            var repRow = EaFcTheme.MakeRect(metaCol, "RepRow", new Vector2(0f, 1f), new Vector2(1f, 1f),
                new Vector2(0.5f, 1f), Vector2.zero, new Vector2(0f, 18f));
            w.RepBadge = EaFcTheme.AddText(repRow, "Rep", "REP", 10.5f, FontStyles.Bold, EaFcTheme.TextSecondary, TextAlignmentOptions.MidlineLeft);
            w.RepStars = new Image[5];
            for (int r = 0; r < 5; r++)
            {
                w.RepStars[r] = EaFcTheme.AddRectImage(repRow, "Star" + r, new Vector2(0f, 0.5f), new Vector2(0f, 0.5f),
                    new Vector2(0f, 0.5f), new Vector2(36f + r * 17f, 0f), new Vector2(15f, 15f), EaFcTheme.AccentAmber, EaFcTheme.StarSprite);
            }
            w.Stadium = EaFcTheme.AddText(metaCol, "Stadium", "STADIUM", 11.5f, FontStyles.Normal, EaFcTheme.TextSecondary, TextAlignmentOptions.MidlineLeft, false, true, 9.5f);
            w.StyleBadge = EaFcTheme.AddText(metaCol, "Style", "4-3-3 • BALANCED", 11.5f, FontStyles.Bold, EaFcTheme.AccentCyan, TextAlignmentOptions.BottomLeft);

            // ATK / MID / DEF split bars
            var barsBox = EaFcTheme.MakeRect(card, "RatingBars", new Vector2(0.5f, 1f), new Vector2(0.5f, 1f),
                new Vector2(0.5f, 1f), new Vector2(0f, -158f), new Vector2(352f, 82f));
            EaFcTheme.AddGlassCard(barsBox, "Bg", new Color(0.04f, 0.055f, 0.085f, 0.9f), EaFcTheme.BorderSubtle, false);

            BuildStatBar(barsBox, "ATK", 56f, out w.AtkVal, out w.AtkFill, out w.AtkBarImg);
            BuildStatBar(barsBox, "MID", 31f, out w.MidVal, out w.MidFill, out w.MidBarImg);
            BuildStatBar(barsBox, "DEF", 6f, out w.DefVal, out w.DefFill, out w.DefBarImg);

            // Kit Slot Selector + Swatch Preview
            var kitBox = EaFcTheme.MakeRect(card, "KitBox", new Vector2(0.5f, 0f), new Vector2(0.5f, 0f),
                new Vector2(0.5f, 0f), new Vector2(0f, 12f), new Vector2(352f, 76f));
            EaFcTheme.AddGlassCard(kitBox, "Bg", EaFcTheme.PanelMid, EaFcTheme.BorderSubtle, true);

            EaFcTheme.AddText(EaFcTheme.MakeRect(kitBox, "Lbl", new Vector2(0f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, 1f), new Vector2(12f, -6f), new Vector2(0f, 18f)),
                "T", "KIT SELECTION", 10f, FontStyles.Bold, EaFcTheme.TextSecondary, TextAlignmentOptions.MidlineLeft);

            w.KitPatternLabel = EaFcTheme.AddText(
                EaFcTheme.MakeRect(kitBox, "Pat", new Vector2(0.5f, 1f), new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(-12f, -6f), new Vector2(0f, 18f)),
                "P", "SOLID", 10f, FontStyles.Bold, EaFcTheme.AccentCyan, TextAlignmentOptions.MidlineRight);

            var kPrev = EaFcTheme.MakeRect(kitBox, "KitPrev", new Vector2(0f, 0f), new Vector2(0f, 0f), new Vector2(0f, 0f), new Vector2(10f, 10f), new Vector2(28f, 32f));
            EaFcTheme.AddButton(kPrev, "Btn", "<", 14f, EaFcTheme.PanelDark, EaFcTheme.PanelElevated, EaFcTheme.AccentVolt, EaFcTheme.TextPrimary, () => CycleKitSlot(home, -1), false);

            var kLblRect = EaFcTheme.MakeRect(kitBox, "KitSlotLbl", new Vector2(0f, 0f), new Vector2(0f, 0f), new Vector2(0f, 0f), new Vector2(42f, 10f), new Vector2(138f, 32f));
            w.KitSlotLabel = EaFcTheme.AddText(kLblRect, "Txt", "AUTO (BEST)", 12f, FontStyles.Bold, EaFcTheme.TextPrimary, TextAlignmentOptions.Center);

            var kNext = EaFcTheme.MakeRect(kitBox, "KitNext", new Vector2(0f, 0f), new Vector2(0f, 0f), new Vector2(0f, 0f), new Vector2(184f, 10f), new Vector2(28f, 32f));
            EaFcTheme.AddButton(kNext, "Btn", ">", 14f, EaFcTheme.PanelDark, EaFcTheme.PanelElevated, EaFcTheme.AccentVolt, EaFcTheme.TextPrimary, () => CycleKitSlot(home, +1), false);

            // Live swatches: Shirt Primary, Secondary, Shorts
            w.SwatchPrimary = BuildSwatch(kitBox, "Shirt1", 232f, "SHIRT");
            w.SwatchSecondary = BuildSwatch(kitBox, "Shirt2", 270f, "TRIM");
            w.SwatchShorts = BuildSwatch(kitBox, "Shorts", 308f, "SHORTS");

            return w;
        }

        private static Image BuildSwatch(RectTransform parent, string name, float x, string tag)
        {
            var box = EaFcTheme.MakeRect(parent, name, new Vector2(0f, 0f), new Vector2(0f, 0f),
                new Vector2(0f, 0f), new Vector2(x, 12f), new Vector2(30f, 30f));
            var border = EaFcTheme.AddImage(box, "Border", EaFcTheme.BorderBright, EaFcTheme.RoundedFillSprite);
            border.type = Image.Type.Sliced;
            var fill = EaFcTheme.AddRectImage(box, "Fill", Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f),
                Vector2.zero, new Vector2(-4f, -4f), Color.white, EaFcTheme.RoundedFillSprite);
            fill.type = Image.Type.Sliced;
            _ = tag;
            return fill;
        }

        private static void BuildStatBar(RectTransform parent, string label, float y,
            out TextMeshProUGUI valText, out RectTransform fillRect, out Image fillImg)
        {
            var row = EaFcTheme.MakeRect(parent, label + "Row", new Vector2(0f, 0f), new Vector2(1f, 0f),
                new Vector2(0.5f, 0f), new Vector2(0f, y), new Vector2(-24f, 20f));
            var lbl = EaFcTheme.AddText(row, "Lbl", label, 11.5f, FontStyles.Bold, EaFcTheme.TextSecondary, TextAlignmentOptions.MidlineLeft);
            lbl.rectTransform.anchorMax = new Vector2(0.14f, 1f);

            valText = EaFcTheme.AddText(row, "Val", "80", 12.5f, FontStyles.Bold, EaFcTheme.TextPrimary, TextAlignmentOptions.MidlineRight);
            valText.rectTransform.anchorMin = new Vector2(0.86f, 0f);

            var track = EaFcTheme.AddRectImage(row, "Track", new Vector2(0.16f, 0.5f), new Vector2(0.84f, 0.5f),
                new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(0f, 8f), new Color(1f, 1f, 1f, 0.1f), EaFcTheme.RoundedFillSprite);
            track.rectTransform.offsetMin = new Vector2(0f, -4f);
            track.rectTransform.offsetMax = new Vector2(0f, 4f);

            fillImg = EaFcTheme.AddImage(track.rectTransform, "Fill", EaFcTheme.AccentVolt, EaFcTheme.RoundedFillSprite);
            fillRect = fillImg.rectTransform;
            fillRect.anchorMin = Vector2.zero;
            fillRect.anchorMax = new Vector2(0.8f, 1f);
            fillRect.offsetMin = fillRect.offsetMax = Vector2.zero;
        }

        private void BuildDifficultyRibbon(RectTransform body)
        {
            var ribbon = EaFcTheme.MakeRect(body, "DifficultyRibbon", new Vector2(0.5f, 1f), new Vector2(0.5f, 1f),
                new Vector2(0.5f, 1f), new Vector2(0f, -396f), new Vector2(908f, 108f));
            EaFcTheme.AddGlassCard(ribbon, "Card", EaFcTheme.PanelDark, EaFcTheme.BorderSubtle, true);

            var hdr = EaFcTheme.MakeRect(ribbon, "Header", new Vector2(0f, 1f), new Vector2(1f, 1f),
                new Vector2(0.5f, 1f), new Vector2(0f, -8f), new Vector2(-28f, 20f));
            EaFcTheme.AddText(hdr, "Lbl", "MATCH DIFFICULTY", 11f, FontStyles.Bold, EaFcTheme.AccentVolt, TextAlignmentOptions.MidlineLeft);

            _diffStatsText = EaFcTheme.AddText(hdr, "Stats", "", 11f, FontStyles.Bold, EaFcTheme.TextSecondary, TextAlignmentOptions.MidlineRight);

            var grid = EaFcTheme.MakeRect(ribbon, "TierGrid", new Vector2(0.5f, 0f), new Vector2(0.5f, 0f),
                new Vector2(0.5f, 0f), new Vector2(0f, 12f), new Vector2(880f, 62f));

            float gap = 8f;
            int count = TeamAIDifficultyLadder.LevelCount;
            float bw = (880f - gap * (count - 1)) / count;
            for (int i = 0; i < count; i++)
            {
                var level = (TeamAIDifficultyLevel)i;
                float x = i * (bw + gap);
                var slot = EaFcTheme.MakeRect(grid, "Diff_" + level, new Vector2(0f, 0.5f), new Vector2(0f, 0.5f),
                    new Vector2(0f, 0.5f), new Vector2(x, 0f), new Vector2(bw, 56f));
                _diffBtns[i] = EaFcTheme.AddTabButton(slot, "Btn", TeamAIDifficultyLadder.DisplayName(level).ToUpperInvariant(),
                    11.5f, () => SelectDifficulty(level), out _diffBars[i]);
            }
        }

        private void BuildSummaryChips(RectTransform body)
        {
            var bar = EaFcTheme.MakeRect(body, "SummaryChips", new Vector2(0.5f, 0f), new Vector2(0.5f, 0f),
                new Vector2(0.5f, 0f), new Vector2(0f, 10f), new Vector2(908f, 64f));

            float cw = 218f, gap = 12f;
            _chipWeather = MakeSummaryChip(bar, "ChipWeather", 0f, cw, "WEATHER", () => _dir.OpenSettings(0));
            _chipHalf = MakeSummaryChip(bar, "ChipHalf", cw + gap, cw, "HALF LENGTH", () => _dir.OpenSettings(0));
            _chipTod = MakeSummaryChip(bar, "ChipTod", (cw + gap) * 2f, cw, "TIME OF DAY", () => _dir.OpenSettings(0));
            _chipControls = MakeSummaryChip(bar, "ChipCtrl", (cw + gap) * 3f, cw, "CONTROLS", () => _dir.OpenSettings(2));
        }

        private static TextMeshProUGUI MakeSummaryChip(RectTransform parent, string name, float x, float width, string header,
            UnityEngine.Events.UnityAction onClick)
        {
            var slot = EaFcTheme.MakeRect(parent, name, new Vector2(0f, 0.5f), new Vector2(0f, 0.5f),
                new Vector2(0f, 0.5f), new Vector2(x, 0f), new Vector2(width, 54f));
            EaFcTheme.AddButton(slot, "Btn", "", 11f, EaFcTheme.PanelDark, EaFcTheme.PanelElevated, EaFcTheme.AccentCyan, EaFcTheme.TextPrimary, onClick, true);
            EaFcTheme.AddText(EaFcTheme.MakeRect(slot, "Hdr", new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -6f), new Vector2(-20f, 16f)),
                "T", header, 9.5f, FontStyles.Bold, EaFcTheme.TextSecondary, TextAlignmentOptions.MidlineLeft);
            var val = EaFcTheme.AddText(EaFcTheme.MakeRect(slot, "Val", new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(0.5f, 0f), new Vector2(0f, 6f), new Vector2(-20f, 22f)),
                "V", "-", 13f, FontStyles.Bold, EaFcTheme.AccentVolt, TextAlignmentOptions.MidlineLeft);
            return val;
        }

        // ------------------------------------------------------------------ Actions

        private void CycleLeague(int delta)
        {
            if (_c.Leagues == null || _c.Leagues.Count <= 1) return;
            _c.LeagueIndex = (_c.LeagueIndex + delta + _c.Leagues.Count) % _c.Leagues.Count;
            _c.HomeClubIndex = 0;
            _c.AwayClubIndex = _c.Clubs != null && _c.Clubs.Count > 1 ? 1 : 0;
            _dir.RefreshPreMatchSheet(forceReset: true);
            EaFcTheme.EmitSound("navigate");
            Refresh(force: true);
        }

        private void CycleClub(bool home, int delta)
        {
            var clubs = _c.Clubs;
            if (clubs == null || clubs.Count < 2) return;
            int count = clubs.Count;
            int idx = home ? _c.HomeClubIndex : _c.AwayClubIndex;
            int other = home ? _c.AwayClubIndex : _c.HomeClubIndex;
            idx = (idx + delta + count) % count;
            if (idx == other) idx = (idx + delta + count) % count;
            if (home) _c.HomeClubIndex = idx;
            else _c.AwayClubIndex = idx;
            _dir.RefreshPreMatchSheet(forceReset: true);
            EaFcTheme.EmitSound("navigate");
            Refresh(force: true);
        }

        private void SwapClubs()
        {
            var clubs = _c.Clubs;
            if (clubs == null || clubs.Count < 2) return;
            int h = _c.HomeClubIndex;
            _c.HomeClubIndex = _c.AwayClubIndex;
            _c.AwayClubIndex = h;
            _dir.SetKitSlots(_dir.AwayKitSlot, _dir.HomeKitSlot);
            _dir.RefreshPreMatchSheet(forceReset: true);
            EaFcTheme.EmitSound("confirm");
            Refresh(force: true);
        }

        private void CycleKitSlot(bool home, int delta)
        {
            string cur = home ? _dir.HomeKitSlot : _dir.AwayKitSlot;
            int idx = Array.IndexOf(KitSlotChoices, cur);
            if (idx < 0) idx = 0;
            idx = (idx + delta + KitSlotChoices.Length) % KitSlotChoices.Length;
            string next = KitSlotChoices[idx];
            if (home) _dir.SetKitSlots(next, _dir.AwayKitSlot);
            else _dir.SetKitSlots(_dir.HomeKitSlot, next);
            EaFcTheme.EmitSound("navigate");
            Refresh(force: true);
        }

        private void SwapKitsQuick()
        {
            CycleKitSlot(false, +1);
        }

        private void AutoFixKitClash()
        {
            _dir.SetKitSlots(_dir.HomeKitSlot, null);
            var homeClub = CurrentClub(true);
            var awayClub = CurrentClub(false);
            if (homeClub == null || awayClub == null) return;
            var hk = ResolveKitForDisplay(homeClub, _dir.HomeKitSlot, out _);
            string bestSlot = "away";
            float bestContrast = -1f;
            foreach (var slot in new[] { "home", "away", "third" })
            {
                var cand = FindKitData(awayClub, slot);
                if (cand == null) continue;
                float c = KitBroadcastContrast.Contrast(hk, cand);
                if (c >= KitBroadcastContrast.MinContrast) { bestSlot = slot; break; }
                if (c > bestContrast) { bestContrast = c; bestSlot = slot; }
            }
            _dir.SetKitSlots(_dir.HomeKitSlot, bestSlot);
            EaFcTheme.EmitSound("confirm");
            Refresh(force: true);
        }

        private void SelectDifficulty(TeamAIDifficultyLevel level)
        {
            _c.Level = level;
            EaFcTheme.EmitSound("navigate");
            Refresh(force: true);
        }

        private void LoadLocalMultiplayer()
        {
            EaFcTheme.EmitSound("confirm");
            SceneManager.LoadScene(BuildSceneOrder.LocalMultiplayerSceneName);
        }

        // ------------------------------------------------------------------ Refresh UI

        private RosterClub CurrentClub(bool home)
        {
            var clubs = _c.Clubs;
            if (clubs == null || clubs.Count == 0) return null;
            int idx = Mathf.Clamp(home ? _c.HomeClubIndex : _c.AwayClubIndex, 0, clubs.Count - 1);
            return clubs[idx];
        }

        private void RefreshLeague()
        {
            if (_c.Leagues == null || _c.Leagues.Count == 0)
            {
                _leagueTitle.text = "DEFAULT SQUADS";
                _leagueSub.text = "NO EXTERNAL ROSTERS LOADED";
                return;
            }
            var league = _c.Leagues[Mathf.Clamp(_c.LeagueIndex, 0, _c.Leagues.Count - 1)];
            _leagueTitle.text = league.Name.ToUpperInvariant();
            _leagueSub.text = $"{(string.IsNullOrEmpty(league.Country) ? "INTERNATIONAL" : league.Country.ToUpperInvariant())}  •  {league.Season}  •  {league.Clubs.Count} CLUBS";
        }

        private void RefreshClubs()
        {
            var home = CurrentClub(true);
            var away = CurrentClub(false);

            var homeKit = ResolveKitForDisplay(home, _dir.HomeKitSlot, out string homeSlotLabel);
            var awayKit = ResolveKitForDisplay(away, _dir.AwayKitSlot, out string awaySlotLabel);

            // If Away is Auto, resolve contrast against Home
            if (_dir.AwayKitSlot == null && homeKit != null && away != null)
            {
                float bestC = -1f;
                foreach (var s in new[] { "home", "away", "third" })
                {
                    var cand = FindKitData(away, s);
                    if (cand == null) continue;
                    float c = KitBroadcastContrast.Contrast(homeKit, cand);
                    if (c >= KitBroadcastContrast.MinContrast) { awayKit = cand; awaySlotLabel = "AUTO (" + s.ToUpperInvariant() + ")"; break; }
                    if (c > bestC) { bestC = c; awayKit = cand; awaySlotLabel = "AUTO (" + s.ToUpperInvariant() + ")"; }
                }
            }

            PopulateClubCard(0, home, _c.HumanTeam == SimTeam.Home, homeKit, homeSlotLabel);
            PopulateClubCard(1, away, _c.HumanTeam == SimTeam.Away, awayKit, awaySlotLabel);

            float contrast = homeKit != null && awayKit != null ? KitBroadcastContrast.Contrast(homeKit, awayKit) : 100f;
            bool clash = contrast < KitBroadcastContrast.MinContrast;
            _clashPillBg.color = clash ? new Color(1f, 0.23f, 0.34f, 0.28f) : EaFcTheme.AccentVoltSoft;
            _clashText.text = clash ? "! KIT CLASH" : "KITS CLEAR";
            _clashText.color = clash ? EaFcTheme.AccentCrimson : EaFcTheme.AccentVolt;
            _autoFixClashBtn.gameObject.SetActive(clash);
        }

        private void PopulateClubCard(int side, RosterClub club, bool isUser, KitDefinitionData kit, string kitSlotLabel)
        {
            ref var w = ref _cards[side];
            w.UserBadge.SetActive(isUser);

            Color primary = kit != null ? EaFcTheme.ParseHex(kit.PrimaryColor, side == 0 ? EaFcTheme.AccentCrimson : EaFcTheme.AccentCyan)
                : (club != null ? EaFcTheme.ParseHex(club.PrimaryColour, Color.red) : Color.grey);
            Color secondary = kit != null ? EaFcTheme.ParseHex(kit.SecondaryColor, Color.white) : Color.white;
            Color shorts = kit != null ? EaFcTheme.ParseHex(kit.ShortsColor, primary) : primary;

            w.TopStrip.color = primary;
            w.ClubName.text = (club != null ? club.Name : (side == 0 ? "HOME FC" : "AWAY FC")).ToUpperInvariant();

            // Crest
            EaFcTheme.ResolveCrestColors(club, primary, out var cPri, out var cSec);
            if (_crestTex[side] == null)
                _crestTex[side] = new Texture2D(64, 64, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
            EaFcTheme.FillCrestTexture(_crestTex[side], ClubCrest.PatternFor(club != null ? club.ShortName : "FC"), cPri, cSec);
            if (w.CrestImg.sprite == null)
                w.CrestImg.sprite = Sprite.Create(_crestTex[side], new Rect(0, 0, 64, 64), new Vector2(0.5f, 0.5f), 100f);
            w.CrestInit.text = ClubCrest.Initials(club != null ? club.Name : (side == 0 ? "Home" : "Away"));
            EaFcTheme.StyleCrestInitials(w.CrestInit, cPri);

            // Ratings
            EaFcTheme.ComputeClubRatings(club, out int ovr, out int atk, out int mid, out int def);
            w.OvrVal.text = ovr.ToString();
            int rep = club != null ? Mathf.Clamp(club.Reputation, 1, 5) : 3;
            w.RepBadge.text = "REP";
            if (w.RepStars != null)
                for (int r = 0; r < 5; r++)
                    w.RepStars[r].color = r < rep ? EaFcTheme.AccentAmber : new Color(1f, 1f, 1f, 0.14f);
            w.Stadium.text = club != null && !string.IsNullOrEmpty(club.StadiumName) ? club.StadiumName.ToUpperInvariant() : "OPENFOOTBALL ARENA";

            TeamAIFormation form = isUser && _dir.PreMatchTactics != null
                ? _dir.PreMatchTactics.Formation
                : RosterMatchBuilder.ParseFormation(club?.Formation);
            TeamAIStyle style = isUser && _dir.PreMatchTactics != null
                ? _dir.PreMatchTactics.Style
                : (club != null && TeamAITactics.TryParseStyle(club.Style, out var st) ? st : TeamAIStyle.Balanced);
            w.StyleBadge.text = $"{TeamAIFormations.Name(form)}  •  {EaFcTheme.StyleLabel(style)}";

            SetBar(w.AtkVal, w.AtkFill, w.AtkBarImg, atk, primary);
            SetBar(w.MidVal, w.MidFill, w.MidBarImg, mid, primary);
            SetBar(w.DefVal, w.DefFill, w.DefBarImg, def, primary);

            w.KitSlotLabel.text = kitSlotLabel;
            w.KitPatternLabel.text = kit != null ? kit.Pattern.ToUpperInvariant() : "SOLID";
            w.SwatchPrimary.color = primary;
            w.SwatchSecondary.color = secondary;
            w.SwatchShorts.color = shorts;
        }

        private static void SetBar(TextMeshProUGUI val, RectTransform fill, Image img, int rating, Color teamCol)
        {
            val.text = rating.ToString();
            float frac = Mathf.Clamp01((rating - 30f) / 69f);
            fill.anchorMax = new Vector2(Mathf.Max(0.12f, frac), 1f);
            img.color = teamCol.grayscale < 0.25f ? EaFcTheme.AccentCyan : teamCol;
        }

        private void RefreshDifficulty()
        {
            for (int i = 0; i < _diffBtns.Length; i++)
                EaFcTheme.SetTabActive(_diffBtns[i], _diffBars[i], i == (int)_c.Level);

            var prof = SinglePlayerDifficulty.For(_c.Level);
            string gkDelta = prof.OpponentKeeperReflexDelta > 0 ? "+" + prof.OpponentKeeperReflexDelta : prof.OpponentKeeperReflexDelta.ToString();
            _diffStatsText.text = $"OPP AI {prof.OpponentTheta:P0}  •  MATE AI {prof.TeammateTheta:P0}  •  PASS ASSIST {prof.PassAssist:P0}  •  OPP GK {gkDelta}";
        }

        private void RefreshSummaryChips()
        {
            if (_chipWeather == null) return;
            _chipWeather.text = _c.Weather.ToString().ToUpperInvariant();
            _chipHalf.text = $"{Mathf.RoundToInt(_c.HalfSeconds / 60f)} MIN / HALF";
            _chipTod.text = _dir.Settings.TimeOfDay.ToString().ToUpperInvariant();
            _chipControls.text = (_dir.Settings.ControlPresetIndex == 1 ? "ALTERNATE" : "CLASSIC")
                + (_dir.Settings.TimedFinishingEnabled ? " • TIMED" : "");
        }

        private void UpdateLegend()
        {
            if (_legendText == null) return;
            _legendText.text = _lastGamepadState
                ? "<color=#38F57B>[A]</color> Select   <color=#38F57B>[LB/RB]</color> Settings / Tactics   <color=#38F57B>[X]</color> Swap Kits   <color=#38F57B>[Start]</color> Kick Off"
                : "<color=#38F57B>[Enter / Click]</color> Select   <color=#38F57B>[Tab]</color> Squad & Tactics   <color=#38F57B>[K]</color> Swap Kits   <color=#38F57B>[F1]</color> Settings";
        }

        private static KitDefinitionData ResolveKitForDisplay(RosterClub club, string slotOverride, out string label)
        {
            if (club == null)
            {
                label = "DEFAULT";
                return null;
            }
            string slot = slotOverride ?? "home";
            var kd = FindKitData(club, slot) ?? FindKitData(club, "home");
            label = slotOverride == null ? "AUTO (" + (kd != null ? kd.Variant.ToUpperInvariant() : "HOME") + ")" : slotOverride.ToUpperInvariant();
            return kd;
        }

        private static KitDefinitionData FindKitData(RosterClub club, string slot)
        {
            if (club == null) return null;
            var rk = club.Kit(slot);
            if (rk != null) return ToKitData(club, rk);
            // Fall back to ClubKitFactory so generated third kits match the pitch.
            var gen = ClubKitFactory.Build(club);
            if (gen != null && gen.Kits != null)
                foreach (var k in gen.Kits)
                    if (string.Equals(k.Variant, slot, StringComparison.OrdinalIgnoreCase)) return k;
            return null;
        }

        private static KitDefinitionData ToKitData(RosterClub club, RosterKit rk)
        {
            if (club == null || rk == null) return null;
            return new KitDefinitionData
            {
                Id = club.Id + "-" + rk.Slot,
                TeamId = club.Id,
                Variant = rk.Slot,
                PrimaryColor = rk.Primary,
                SecondaryColor = rk.Secondary,
                TertiaryColor = rk.Tertiary,
                ShortsColor = rk.ShortsColour,
                SocksColor = rk.SocksColour,
                Pattern = rk.PatternName,
            };
        }
    }
}
