using System;
using OpenFifa.Core;
using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace OpenFifa.Gameplay.SinglePlayer.UI
{
    /// <summary>
    /// Interactive EA FC 27 Squad & Tactics screen. Works BOTH pre-match (configuring Starting XI, formation,
    /// bench & tactics before kick-off) and live mid-match from Pause or Half-Time (live substitutions via
    /// SinglePlayerMatchSession.SubstitutePlayer + live formation/tactics updates).
    /// </summary>
    public sealed class EaFcSquadTacticsScreen
    {
        private readonly EaFcUiDirector _dir;
        private readonly SinglePlayerMatchController _c;
        private readonly RectTransform _root;

        private RectTransform _screenRoot;
        private TextMeshProUGUI _headerClub, _headerSubs, _toastText, _formationName;
        private Button _backBtn, _resetBtn;

        private struct PitchNodeWidgets
        {
            public RectTransform Rect;
            public Button Btn;
            public Image Bg, Border, StaminaFill, CardPip;
            public TextMeshProUGUI Pos, Num, Name, Ovr;
        }

        private struct BenchSlotWidgets
        {
            public RectTransform Rect;
            public Button Btn;
            public Image Bg, Border;
            public TextMeshProUGUI Pos, Num, Name, Ovr, Status;
        }

        private readonly PitchNodeWidgets[] _pitchNodes = new PitchNodeWidgets[MatchSetup.PlayersPerTeam];
        private readonly BenchSlotWidgets[] _benchSlots = new BenchSlotWidgets[MatchSetup.MaxBenchPlayers];

        private readonly Button[] _formBtns = new Button[TeamAIFormations.All.Length];
        private readonly Image[] _formBars = new Image[TeamAIFormations.All.Length];
        private readonly Button[] _styleBtns = new Button[7];
        private readonly Image[] _styleBars = new Image[7];
        private readonly Button[] _mentalityBtns = new Button[5];
        private readonly Image[] _mentalityBars = new Image[5];

        private Slider _slWidth, _slDepth, _slPress, _slDirect, _slRuns, _slCounter;
        private TextMeshProUGUI _valWidth, _valDepth, _valPress, _valDirect, _valRuns, _valCounter;

        private int _selectedStarter = -1;
        private int _selectedBench = -1;
        private float _toastUntil;
        private bool _suppressSliderCallbacks;
        private bool _openedFromPause;

        private static readonly TeamAIStyle[] Styles =
        {
            TeamAIStyle.Balanced, TeamAIStyle.Possession, TeamAIStyle.HighPress,
            TeamAIStyle.CounterAttack, TeamAIStyle.LongBall, TeamAIStyle.WingPlay, TeamAIStyle.ParkTheBus,
        };

        private static readonly TeamAIMentality[] Mentalities =
        {
            TeamAIMentality.UltraDefensive, TeamAIMentality.Defensive, TeamAIMentality.Balanced,
            TeamAIMentality.Attacking, TeamAIMentality.AllOutAttack,
        };

        public GameObject RootObject => _screenRoot != null ? _screenRoot.gameObject : null;
        public GameObject DefaultSelectable => _pitchNodes[10].Btn != null ? _pitchNodes[10].Btn.gameObject : (_backBtn != null ? _backBtn.gameObject : null);

        public EaFcSquadTacticsScreen(EaFcUiDirector director, RectTransform safeRoot)
        {
            _dir = director;
            _c = director.Controller;
            _root = safeRoot;
            Build();
        }

        public void SetVisible(bool visible, bool fromPause = false, bool focusBench = false)
        {
            if (_screenRoot == null) return;
            _openedFromPause = fromPause;
            if (_screenRoot.gameObject.activeSelf != visible)
                _screenRoot.gameObject.SetActive(visible);
            if (visible)
            {
                _selectedStarter = -1;
                _selectedBench = -1;
                _toastUntil = 0f;
                RefreshAll();
                if (focusBench && _benchSlots[0].Btn != null && _benchSlots[0].Btn.gameObject.activeSelf)
                    EaFcTheme.SelectObject(_benchSlots[0].Btn.gameObject);
                else
                    EaFcTheme.SelectObject(DefaultSelectable);
            }
        }

        public void UpdateShortcuts()
        {
            if (_toastUntil > 0f && Time.unscaledTime > _toastUntil)
            {
                _toastUntil = 0f;
                RefreshToast();
            }

            var pad = Gamepad.current;
            var kb = Keyboard.current;
            if ((pad != null && pad.buttonEast.wasPressedThisFrame)
                || (kb != null && (kb.escapeKey.wasPressedThisFrame || kb.backspaceKey.wasPressedThisFrame)))
            {
                if (_selectedStarter >= 0 || _selectedBench >= 0)
                {
                    _selectedStarter = _selectedBench = -1;
                    EaFcTheme.EmitSound("back");
                    RefreshLineup();
                    RefreshToast();
                    return;
                }
                CloseScreen();
            }
        }

        private void CloseScreen()
        {
            EaFcTheme.EmitSound("back");
            _dir.CloseSubScreen(_openedFromPause);
        }

        // ------------------------------------------------------------------ Build

        private void Build()
        {
            _screenRoot = EaFcTheme.MakeStretch(_root, "SquadTacticsScreen");
            EaFcTheme.AddImage(_screenRoot, "Backdrop", new Color(0.024f, 0.033f, 0.055f, 0.88f));

            // Top bar
            var top = EaFcTheme.MakeRect(_screenRoot, "TopBar", new Vector2(0f, 1f), new Vector2(1f, 1f),
                new Vector2(0.5f, 1f), Vector2.zero, new Vector2(0f, 52f));
            EaFcTheme.AddImage(top, "Bg", EaFcTheme.BgDeep);
            EaFcTheme.AddRectImage(top, "Line", new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(0.5f, 0f), Vector2.zero, new Vector2(0f, 1f), EaFcTheme.BorderSubtle);

            var topInner = EaFcTheme.MakeRect(top, "Inner", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
                new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(908f, 40f));

            var backSlot = EaFcTheme.MakeRect(topInner, "BackBtn", new Vector2(0f, 0.5f), new Vector2(0f, 0.5f),
                new Vector2(0f, 0.5f), Vector2.zero, new Vector2(96f, 34f));
            _backBtn = EaFcTheme.AddButton(backSlot, "Btn", "BACK", 12.5f, EaFcTheme.PanelMid, EaFcTheme.PanelElevated, EaFcTheme.AccentCyan, EaFcTheme.TextPrimary, CloseScreen, true, "back");

            var titleBox = EaFcTheme.MakeRect(topInner, "Title", new Vector2(0f, 0.5f), new Vector2(0f, 0.5f),
                new Vector2(0f, 0.5f), new Vector2(112f, 0f), new Vector2(440f, 36f));
            _headerClub = EaFcTheme.AddText(titleBox, "Club", "SQUAD & TACTICS", 16f, FontStyles.Bold, EaFcTheme.TextPrimary, TextAlignmentOptions.MidlineLeft);

            var subBox = EaFcTheme.MakeRect(topInner, "Subs", new Vector2(1f, 0.5f), new Vector2(1f, 0.5f),
                new Vector2(1f, 0.5f), new Vector2(-132f, 0f), new Vector2(220f, 34f));
            _headerSubs = EaFcTheme.AddText(subBox, "Subs", "PRE-MATCH LINEUP", 12.5f, FontStyles.Bold, EaFcTheme.AccentVolt, TextAlignmentOptions.MidlineRight);

            var resetSlot = EaFcTheme.MakeRect(topInner, "ResetBtn", new Vector2(1f, 0.5f), new Vector2(1f, 0.5f),
                new Vector2(1f, 0.5f), Vector2.zero, new Vector2(120f, 34f));
            _resetBtn = EaFcTheme.AddButton(resetSlot, "Btn", "RESET DEFAULT", 11f, EaFcTheme.PanelMid, EaFcTheme.PanelElevated, EaFcTheme.AccentAmber, EaFcTheme.TextSecondary, ResetTactics, true);

            // Body: 908 x 610
            var body = EaFcTheme.MakeRect(_screenRoot, "Body", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
                new Vector2(0.5f, 0.5f), new Vector2(0f, -6f), new Vector2(908f, 610f));

            BuildLeftPitchPane(body);
            BuildRightTacticsPane(body);

            EaFcTheme.AddLegendBar(_screenRoot, "<color=#38F57B>[A / Click]</color> Select Player to Swap / Sub   <color=#38F57B>[B / Esc]</color> Back");
        }

        private void BuildLeftPitchPane(RectTransform body)
        {
            var pane = EaFcTheme.MakeRect(body, "PitchPane", new Vector2(0f, 0.5f), new Vector2(0f, 0.5f),
                new Vector2(0f, 0.5f), Vector2.zero, new Vector2(464f, 610f));
            EaFcTheme.AddGlassCard(pane, "Card", EaFcTheme.PanelDark, EaFcTheme.BorderBright, true);

            // Prompt / swap toast strip at top of pitch pane
            var toastBox = EaFcTheme.MakeRect(pane, "ToastBox", new Vector2(0.5f, 1f), new Vector2(0.5f, 1f),
                new Vector2(0.5f, 1f), new Vector2(0f, -8f), new Vector2(440f, 24f));
            _toastText = EaFcTheme.AddText(toastBox, "Txt", "SELECT TWO PLAYERS TO SWAP", 11.5f, FontStyles.Bold, EaFcTheme.AccentCyan, TextAlignmentOptions.Center);

            // 2D Tactical Pitch (440 x 442)
            var pitch = EaFcTheme.MakeRect(pane, "TacticalPitch", new Vector2(0.5f, 1f), new Vector2(0.5f, 1f),
                new Vector2(0.5f, 1f), new Vector2(0f, -36f), new Vector2(440f, 442f));
            EaFcTheme.AddImage(pitch, "Turf", new Color(0.055f, 0.145f, 0.085f, 0.96f), EaFcTheme.RoundedFillSprite);
            // Subtle grass bands
            for (int b = 0; b < 6; b += 2)
            {
                EaFcTheme.AddRectImage(pitch, "Stripe" + b, new Vector2(0f, b / 6f), new Vector2(1f, (b + 1) / 6f),
                    new Vector2(0.5f, 0.5f), Vector2.zero, Vector2.zero, new Color(1f, 1f, 1f, 0.03f));
            }
            Color lineCol = new Color(1f, 1f, 1f, 0.24f);
            // Pitch outline & halfway line
            EaFcTheme.AddImage(pitch, "PitchBorder", lineCol, EaFcTheme.RoundedOutlineSprite);
            EaFcTheme.AddRectImage(pitch, "HalfLine", new Vector2(0f, 0.5f), new Vector2(1f, 0.5f), new Vector2(0.5f, 0.5f),
                Vector2.zero, new Vector2(-12f, 1.5f), lineCol);
            EaFcTheme.AddRectImage(pitch, "CenterCircle", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
                Vector2.zero, new Vector2(88f, 88f), lineCol, EaFcTheme.RingSprite);
            // Own box (bottom) & opp box (top)
            BuildPitchBox(pitch, false, lineCol);
            BuildPitchBox(pitch, true, lineCol);

            // 11 Player Nodes
            for (int s = 0; s < MatchSetup.PlayersPerTeam; s++)
                _pitchNodes[s] = BuildPitchNode(pitch, s);

            // 7 Bench Strip at bottom (444 x 116)
            var benchArea = EaFcTheme.MakeRect(pane, "BenchArea", new Vector2(0.5f, 0f), new Vector2(0.5f, 0f),
                new Vector2(0.5f, 0f), new Vector2(0f, 8f), new Vector2(444f, 118f));
            EaFcTheme.AddGlassCard(benchArea, "Bg", new Color(0.035f, 0.048f, 0.075f, 0.95f), EaFcTheme.BorderSubtle, false);
            EaFcTheme.AddText(EaFcTheme.MakeRect(benchArea, "Hdr", new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -4f), new Vector2(-16f, 16f)),
                "T", "SUBSTITUTES BENCH (7)", 10f, FontStyles.Bold, EaFcTheme.TextSecondary, TextAlignmentOptions.MidlineLeft);

            float bw = 59f, gap = 3.5f;
            float totalW = MatchSetup.MaxBenchPlayers * bw + (MatchSetup.MaxBenchPlayers - 1) * gap;
            float x0 = (444f - totalW) * 0.5f;
            for (int b = 0; b < MatchSetup.MaxBenchPlayers; b++)
                _benchSlots[b] = BuildBenchCard(benchArea, b, x0 + b * (bw + gap), bw);
        }

        private static void BuildPitchBox(RectTransform pitch, bool top, Color lineCol)
        {
            float yA = top ? 1f : 0f;
            var box = EaFcTheme.MakeRect(pitch, top ? "TopBox" : "BotBox", new Vector2(0.5f, yA), new Vector2(0.5f, yA),
                new Vector2(0.5f, yA), new Vector2(0f, top ? -6f : 6f), new Vector2(210f, 68f));
            EaFcTheme.AddRectImage(box, "H", new Vector2(0f, top ? 0f : 1f), new Vector2(1f, top ? 0f : 1f),
                new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(0f, 1.5f), lineCol);
            EaFcTheme.AddRectImage(box, "L", new Vector2(0f, 0f), new Vector2(0f, 1f),
                new Vector2(0f, 0.5f), Vector2.zero, new Vector2(1.5f, 0f), lineCol);
            EaFcTheme.AddRectImage(box, "R", new Vector2(1f, 0f), new Vector2(1f, 1f),
                new Vector2(1f, 0.5f), Vector2.zero, new Vector2(1.5f, 0f), lineCol);
        }

        private PitchNodeWidgets BuildPitchNode(RectTransform pitch, int slot)
        {
            var n = new PitchNodeWidgets();
            var rt = EaFcTheme.MakeRect(pitch, "Slot_" + slot, new Vector2(0.5f, 0f), new Vector2(0.5f, 0f),
                new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(66f, 52f));
            n.Rect = rt;
            n.Bg = rt.gameObject.AddComponent<Image>();
            n.Bg.sprite = EaFcTheme.ChamferFillSprite;
            n.Bg.type = Image.Type.Sliced;
            n.Bg.color = EaFcTheme.PanelDark;
            n.Bg.raycastTarget = true;

            n.Border = EaFcTheme.AddImage(rt, "Border", EaFcTheme.BorderBright, EaFcTheme.ChamferOutlineSprite);
            n.Btn = rt.gameObject.AddComponent<Button>();
            n.Btn.targetGraphic = n.Bg;
            n.Btn.transition = Selectable.Transition.None;
            n.Btn.onClick.AddListener(() => OnStarterClicked(slot));

            var fx = rt.gameObject.AddComponent<EaFcSelectableFx>();
            fx.Configure(n.Bg, n.Border, null, EaFcTheme.PanelDark, EaFcTheme.PanelElevated, EaFcTheme.BorderSubtle, EaFcTheme.AccentCyan, Color.white, Color.white, "navigate");

            // Top row: Pos badge (left) + OVR (right)
            var topRow = EaFcTheme.MakeRect(rt, "Top", new Vector2(0f, 1f), new Vector2(1f, 1f),
                new Vector2(0.5f, 1f), new Vector2(0f, -3f), new Vector2(-8f, 13f));
            n.Pos = EaFcTheme.AddText(topRow, "Pos", "CM", 9f, FontStyles.Bold, EaFcTheme.AccentVolt, TextAlignmentOptions.MidlineLeft);
            n.Ovr = EaFcTheme.AddText(topRow, "Ovr", "82", 9.5f, FontStyles.Bold, EaFcTheme.AccentAmber, TextAlignmentOptions.MidlineRight);

            // Middle row: # + Name
            var midRow = EaFcTheme.MakeRect(rt, "Mid", new Vector2(0f, 0.5f), new Vector2(1f, 0.5f),
                new Vector2(0.5f, 0.5f), new Vector2(0f, -1f), new Vector2(-8f, 18f));
            n.Num = EaFcTheme.AddText(midRow, "Num", "10", 10f, FontStyles.Bold, EaFcTheme.TextSecondary, TextAlignmentOptions.MidlineLeft);
            n.Num.rectTransform.anchorMax = new Vector2(0.32f, 1f);
            n.Name = EaFcTheme.AddText(midRow, "Name", "NAME", 10f, FontStyles.Bold, EaFcTheme.TextPrimary, TextAlignmentOptions.MidlineRight, false, true, 7.5f);
            n.Name.rectTransform.anchorMin = new Vector2(0.30f, 0f);

            // Card pip
            n.CardPip = EaFcTheme.AddRectImage(rt, "CardPip", new Vector2(1f, 1f), new Vector2(1f, 1f),
                new Vector2(1f, 1f), new Vector2(-3f, -14f), new Vector2(6f, 9f), EaFcTheme.AccentAmber);
            n.CardPip.enabled = false;

            // Stamina track at bottom
            var track = EaFcTheme.AddRectImage(rt, "StamTrack", new Vector2(0f, 0f), new Vector2(1f, 0f),
                new Vector2(0.5f, 0f), new Vector2(0f, 4f), new Vector2(-10f, 4f), new Color(1f, 1f, 1f, 0.16f));
            n.StaminaFill = EaFcTheme.AddImage(track.rectTransform, "Fill", EaFcTheme.AccentVolt);
            n.StaminaFill.rectTransform.anchorMin = Vector2.zero;
            n.StaminaFill.rectTransform.anchorMax = Vector2.one;
            n.StaminaFill.rectTransform.offsetMin = n.StaminaFill.rectTransform.offsetMax = Vector2.zero;

            return n;
        }

        private BenchSlotWidgets BuildBenchCard(RectTransform parent, int idx, float x, float width)
        {
            var b = new BenchSlotWidgets();
            var rt = EaFcTheme.MakeRect(parent, "Bench_" + idx, new Vector2(0f, 0f), new Vector2(0f, 0f),
                new Vector2(0f, 0f), new Vector2(x, 6f), new Vector2(width, 90f));
            b.Rect = rt;
            b.Bg = rt.gameObject.AddComponent<Image>();
            b.Bg.sprite = EaFcTheme.RoundedFillSprite;
            b.Bg.type = Image.Type.Sliced;
            b.Bg.color = EaFcTheme.PanelMid;
            b.Bg.raycastTarget = true;

            b.Border = EaFcTheme.AddImage(rt, "Border", EaFcTheme.BorderSubtle, EaFcTheme.RoundedOutlineSprite);
            b.Btn = rt.gameObject.AddComponent<Button>();
            b.Btn.targetGraphic = b.Bg;
            b.Btn.transition = Selectable.Transition.None;
            b.Btn.onClick.AddListener(() => OnBenchClicked(idx));

            var fx = rt.gameObject.AddComponent<EaFcSelectableFx>();
            fx.Configure(b.Bg, b.Border, null, EaFcTheme.PanelMid, EaFcTheme.PanelElevated, EaFcTheme.BorderSubtle, EaFcTheme.AccentVolt, Color.white, Color.white, "navigate");

            b.Pos = EaFcTheme.AddText(EaFcTheme.MakeRect(rt, "Pos", new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -4f), new Vector2(-6f, 15f)),
                "T", "ST", 9.5f, FontStyles.Bold, EaFcTheme.AccentCyan, TextAlignmentOptions.Center);
            b.Num = EaFcTheme.AddText(EaFcTheme.MakeRect(rt, "Num", new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -21f), new Vector2(-6f, 18f)),
                "T", "#14", 12f, FontStyles.Bold, EaFcTheme.TextPrimary, TextAlignmentOptions.Center);
            b.Name = EaFcTheme.AddText(EaFcTheme.MakeRect(rt, "Name", new Vector2(0f, 0.5f), new Vector2(1f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0f, -6f), new Vector2(-6f, 22f)),
                "T", "SUB", 9.5f, FontStyles.Bold, EaFcTheme.TextPrimary, TextAlignmentOptions.Center, false, true, 7.5f);
            b.Ovr = EaFcTheme.AddText(EaFcTheme.MakeRect(rt, "Ovr", new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(0.5f, 0f), new Vector2(0f, 18f), new Vector2(-6f, 15f)),
                "T", "78", 10f, FontStyles.Bold, EaFcTheme.AccentVolt, TextAlignmentOptions.Center);
            b.Status = EaFcTheme.AddText(EaFcTheme.MakeRect(rt, "St", new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(0.5f, 0f), new Vector2(0f, 3f), new Vector2(-6f, 13f)),
                "T", "READY", 8f, FontStyles.Bold, EaFcTheme.TextSecondary, TextAlignmentOptions.Center);

            return b;
        }

        private void BuildRightTacticsPane(RectTransform body)
        {
            var pane = EaFcTheme.MakeRect(body, "TacticsPane", new Vector2(1f, 0.5f), new Vector2(1f, 0.5f),
                new Vector2(1f, 0.5f), Vector2.zero, new Vector2(432f, 610f));
            EaFcTheme.AddGlassCard(pane, "Card", EaFcTheme.PanelDark, EaFcTheme.BorderBright, true);

            float y = -12f;

            // 1. Formation Picker (8 formations, 2 rows of 4)
            var fHdr = EaFcTheme.MakeRect(pane, "FormHdr", new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, y), new Vector2(-24f, 18f));
            EaFcTheme.AddText(fHdr, "Lbl", "FORMATION", 11f, FontStyles.Bold, EaFcTheme.AccentVolt, TextAlignmentOptions.MidlineLeft);
            _formationName = EaFcTheme.AddText(fHdr, "Val", "4-3-3", 12f, FontStyles.Bold, EaFcTheme.TextPrimary, TextAlignmentOptions.MidlineRight);
            y -= 22f;

            var fGrid = EaFcTheme.MakeRect(pane, "FormGrid", new Vector2(0.5f, 1f), new Vector2(0.5f, 1f),
                new Vector2(0.5f, 1f), new Vector2(0f, y), new Vector2(408f, 62f));
            float fw = 97.5f, fh = 28f, fGap = 6f;
            for (int i = 0; i < TeamAIFormations.All.Length; i++)
            {
                var form = TeamAIFormations.All[i];
                int col = i % 4, row = i / 4;
                var slot = EaFcTheme.MakeRect(fGrid, "F_" + form, new Vector2(0f, 1f), new Vector2(0f, 1f),
                    new Vector2(0f, 1f), new Vector2(col * (fw + fGap), -row * (fh + fGap)), new Vector2(fw, fh));
                _formBtns[i] = EaFcTheme.AddTabButton(slot, "Btn", TeamAIFormations.Name(form), 11.5f, () => SelectFormation(form), out _formBars[i]);
            }
            y -= 72f;

            // 2. Tactical Style Presets (7 styles: 4 + 3)
            var sHdr = EaFcTheme.MakeRect(pane, "StyleHdr", new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, y), new Vector2(-24f, 18f));
            EaFcTheme.AddText(sHdr, "Lbl", "TACTICAL STYLE PRESET", 11f, FontStyles.Bold, EaFcTheme.AccentCyan, TextAlignmentOptions.MidlineLeft);
            y -= 22f;

            var sGrid = EaFcTheme.MakeRect(pane, "StyleGrid", new Vector2(0.5f, 1f), new Vector2(0.5f, 1f),
                new Vector2(0.5f, 1f), new Vector2(0f, y), new Vector2(408f, 62f));
            for (int i = 0; i < Styles.Length; i++)
            {
                var st = Styles[i];
                int col = i % 4, row = i / 4;
                float sw = row == 0 ? 97.5f : 132f;
                var slot = EaFcTheme.MakeRect(sGrid, "S_" + st, new Vector2(0f, 1f), new Vector2(0f, 1f),
                    new Vector2(0f, 1f), new Vector2(col * (sw + fGap), -row * (fh + fGap)), new Vector2(sw, fh));
                _styleBtns[i] = EaFcTheme.AddTabButton(slot, "Btn", EaFcTheme.StyleLabel(st), 10f, () => SelectStyle(st), out _styleBars[i]);
            }
            y -= 72f;

            // 3. Mentality Strip (5 buttons)
            var mHdr = EaFcTheme.MakeRect(pane, "MentHdr", new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, y), new Vector2(-24f, 18f));
            EaFcTheme.AddText(mHdr, "Lbl", "TEAM MENTALITY", 11f, FontStyles.Bold, EaFcTheme.AccentAmber, TextAlignmentOptions.MidlineLeft);
            y -= 22f;

            var mStrip = EaFcTheme.MakeRect(pane, "MentStrip", new Vector2(0.5f, 1f), new Vector2(0.5f, 1f),
                new Vector2(0.5f, 1f), new Vector2(0f, y), new Vector2(408f, 30f));
            float mw = (408f - 4f * 4f) / 5f;
            for (int i = 0; i < Mentalities.Length; i++)
            {
                var ment = Mentalities[i];
                var slot = EaFcTheme.MakeRect(mStrip, "M_" + ment, new Vector2(0f, 0.5f), new Vector2(0f, 0.5f),
                    new Vector2(0f, 0.5f), new Vector2(i * (mw + 4f), 0f), new Vector2(mw, 28f));
                _mentalityBtns[i] = EaFcTheme.AddTabButton(slot, "Btn", EaFcTheme.MentalityLabel(ment), 9f, () => SelectMentality(ment), out _mentalityBars[i]);
            }
            y -= 42f;

            // 4. 6 Live Tactics Sliders
            var tHdr = EaFcTheme.MakeRect(pane, "TacHdr", new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, y), new Vector2(-24f, 18f));
            EaFcTheme.AddText(tHdr, "Lbl", "CUSTOM TACTICAL SLIDERS", 11f, FontStyles.Bold, EaFcTheme.TextSecondary, TextAlignmentOptions.MidlineLeft);
            y -= 24f;

            _slWidth = MakeTacticSlider(pane, "WIDTH", y, out _valWidth, v => UpdateSlider(t => t.Width = v)); y -= 44f;
            _slDepth = MakeTacticSlider(pane, "DEFENSIVE DEPTH", y, out _valDepth, v => UpdateSlider(t => t.Depth = v)); y -= 44f;
            _slPress = MakeTacticSlider(pane, "PRESSING", y, out _valPress, v => UpdateSlider(t => t.PressingIntensity = v)); y -= 44f;
            _slDirect = MakeTacticSlider(pane, "BUILD-UP DIRECT", y, out _valDirect, v => UpdateSlider(t => t.Directness = v)); y -= 44f;
            _slRuns = MakeTacticSlider(pane, "FORWARD RUNS", y, out _valRuns, v => UpdateSlider(t => t.ForwardRuns = v)); y -= 44f;
            _slCounter = MakeTacticSlider(pane, "COUNTER ATTACK", y, out _valCounter, v => UpdateSlider(t => t.CounterAttack = v));
        }

        private static Slider MakeTacticSlider(RectTransform parent, string title, float y, out TextMeshProUGUI valText, Action<float> onNormChanged)
        {
            var slot = EaFcTheme.MakeRect(parent, "Slider_" + title, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f),
                new Vector2(0.5f, 1f), new Vector2(0f, y), new Vector2(408f, 38f));
            TextMeshProUGUI captured = null;
            var s = EaFcTheme.AddSliderRow(slot, "Row", title, 0f, 100f, true, out captured, v =>
            {
                if (captured != null) captured.text = Mathf.RoundToInt(v).ToString();
                onNormChanged?.Invoke(Mathf.Clamp01(v * 0.01f));
            });
            valText = captured;
            return s;
        }

        // ------------------------------------------------------------------ Actions

        private bool IsLiveMatch => _c.Started && _c.Session != null;
        private int HumanTeamIdx => SimTeamAIAdapter.TeamIndex(_c.HumanTeam);

        private TeamAITactics ActiveTactics()
        {
            if (IsLiveMatch) return _c.Session.Director.Brains[HumanTeamIdx].Tactics;
            return _dir.PreMatchTactics;
        }

        private void ApplyTacticsLive()
        {
            if (IsLiveMatch)
            {
                _c.Session.SetUserTactics(HumanTeamIdx, ActiveTactics());
            }
            else
            {
                _dir.NotifyPreMatchTacticsChanged();
            }
        }

        private void SelectFormation(TeamAIFormation form)
        {
            var tac = ActiveTactics();
            if (tac == null) return;
            tac.Formation = form;
            if (IsLiveMatch) _c.Session.SetUserFormation(HumanTeamIdx, form);
            else _dir.NotifyPreMatchTacticsChanged();
            EaFcTheme.EmitSound("confirm");
            RefreshAll();
        }

        private void SelectStyle(TeamAIStyle style)
        {
            var tac = ActiveTactics();
            if (tac == null) return;
            var preset = TeamAITactics.FromStyle(style, tac.Formation);
            tac.CopyFrom(preset);
            ApplyTacticsLive();
            EaFcTheme.EmitSound("confirm");
            RefreshTacticsControls();
        }

        private void SelectMentality(TeamAIMentality mentality)
        {
            var tac = ActiveTactics();
            if (tac == null) return;
            tac.Mentality = mentality;
            ApplyTacticsLive();
            EaFcTheme.EmitSound("navigate");
            RefreshTacticsControls();
        }

        private void UpdateSlider(Action<TeamAITactics> setter)
        {
            if (_suppressSliderCallbacks) return;
            var tac = ActiveTactics();
            if (tac == null) return;
            setter(tac);
            ApplyTacticsLive();
        }

        private void ResetTactics()
        {
            var club = _c.HumanTeam == SimTeam.Away ? _c.AwayClub : _c.HomeClub;
            var tac = ActiveTactics();
            if (tac == null) return;
            var form = RosterMatchBuilder.ParseFormation(club?.Formation);
            var defTac = club != null ? RosterMatchBuilder.TacticsFor(club, form) : new TeamAITactics();
            tac.CopyFrom(defTac);
            if (!IsLiveMatch) _dir.RefreshPreMatchSheet(forceReset: true);
            else _c.Session.SetUserTactics(HumanTeamIdx, tac);
            EaFcTheme.EmitSound("back");
            SetToast("TACTICS RESET TO CLUB DEFAULT");
            RefreshAll();
        }

        private void OnStarterClicked(int slot)
        {
            if (IsLiveMatch)
            {
                int id = HumanTeamIdx * MatchSetup.PlayersPerTeam + slot;
                if (_c.Session.Sim.State.Players[id].SentOff)
                {
                    SetToast("CANNOT SUBSTITUTE A SENT-OFF PLAYER");
                    EaFcTheme.EmitSound("back");
                    return;
                }
                if (_selectedBench >= 0)
                {
                    ExecuteLiveSub(slot, _selectedBench);
                    return;
                }
                _selectedStarter = _selectedStarter == slot ? -1 : slot;
                EaFcTheme.EmitSound("navigate");
                RefreshLineup();
                RefreshToast();
                return;
            }

            // Pre-match
            var sheet = _dir.PreMatchSheet;
            if (sheet == null) return;
            if (_selectedBench >= 0)
            {
                RosterMatchBuilder.SwapStarterWithBench(sheet, slot, _selectedBench);
                _selectedBench = -1;
                _selectedStarter = -1;
                EaFcTheme.EmitSound("confirm");
                SetToast("LINEUP UPDATED");
                RefreshLineup();
                return;
            }
            if (_selectedStarter < 0)
            {
                _selectedStarter = slot;
                EaFcTheme.EmitSound("navigate");
                RefreshLineup();
                RefreshToast();
            }
            else if (_selectedStarter == slot)
            {
                _selectedStarter = -1;
                EaFcTheme.EmitSound("back");
                RefreshLineup();
                RefreshToast();
            }
            else
            {
                RosterMatchBuilder.SwapStarters(sheet, _selectedStarter, slot);
                _selectedStarter = -1;
                EaFcTheme.EmitSound("confirm");
                SetToast("PLAYERS SWAPPED");
                RefreshLineup();
            }
        }

        private void OnBenchClicked(int benchIdx)
        {
            if (IsLiveMatch)
            {
                if (_c.Session.Sim.IsBenchUsed(HumanTeamIdx, benchIdx))
                {
                    SetToast("PLAYER ALREADY SUBSTITUTED");
                    EaFcTheme.EmitSound("back");
                    return;
                }
                if (_c.Session.Sim.SubsUsed(HumanTeamIdx) >= MatchSetup.MaxSubstitutions)
                {
                    SetToast("NO SUBSTITUTIONS REMAINING");
                    EaFcTheme.EmitSound("back");
                    return;
                }
                if (_selectedStarter >= 0)
                {
                    ExecuteLiveSub(_selectedStarter, benchIdx);
                    return;
                }
                _selectedBench = _selectedBench == benchIdx ? -1 : benchIdx;
                EaFcTheme.EmitSound("navigate");
                RefreshLineup();
                RefreshToast();
                return;
            }

            // Pre-match
            var sheet = _dir.PreMatchSheet;
            if (sheet == null || sheet.Bench == null || benchIdx >= sheet.Bench.Length) return;
            if (_selectedStarter >= 0)
            {
                RosterMatchBuilder.SwapStarterWithBench(sheet, _selectedStarter, benchIdx);
                _selectedStarter = -1;
                _selectedBench = -1;
                EaFcTheme.EmitSound("confirm");
                SetToast("STARTER & BENCH SWAPPED");
                RefreshLineup();
            }
            else
            {
                _selectedBench = _selectedBench == benchIdx ? -1 : benchIdx;
                EaFcTheme.EmitSound("navigate");
                RefreshLineup();
                RefreshToast();
            }
        }

        private void ExecuteLiveSub(int starterSlot, int benchIdx)
        {
            var session = _c.Session;
            int team = HumanTeamIdx;
            int id = team * MatchSetup.PlayersPerTeam + starterSlot;
            string outName = _c.Names != null && id < _c.Names.Length ? _c.Names[id] : "PLAYER";

            if (!session.SubstitutePlayer(team, starterSlot, benchIdx))
            {
                SetToast("SUBSTITUTION UNAVAILABLE");
                EaFcTheme.EmitSound("back");
                _selectedStarter = _selectedBench = -1;
                RefreshLineup();
                return;
            }

            // Sync controller display name & shirt number for HUD/overlays
            var sheet = _dir.PreMatchSheet;
            string inName = null;
            int inNum = starterSlot + 1;
            if (sheet != null && sheet.Bench != null && benchIdx < sheet.Bench.Length && sheet.Bench[benchIdx] != null)
            {
                inName = sheet.Bench[benchIdx].KnownAs;
                inNum = sheet.Bench[benchIdx].ShirtNumber;
            }
            else
            {
                var benchNames = team == 0 ? session.Options.HomeBenchNames : session.Options.AwayBenchNames;
                if (benchNames != null && benchIdx < benchNames.Length) inName = benchNames[benchIdx];
            }
            if (!string.IsNullOrEmpty(inName) && _c.Names != null && id < _c.Names.Length) _c.Names[id] = inName;
            if (_c.ShirtNumbers != null && id < _c.ShirtNumbers.Length) _c.ShirtNumbers[id] = inNum;

            _selectedStarter = -1;
            _selectedBench = -1;
            EaFcTheme.EmitSound("confirm");
            SetToast($"SUB MADE: {(inName ?? "BENCH #" + (benchIdx + 1)).ToUpperInvariant()} ON FOR {outName.ToUpperInvariant()}");
            RefreshAll();
        }

        // ------------------------------------------------------------------ Refresh UI

        private void RefreshAll()
        {
            var club = _c.HumanTeam == SimTeam.Away ? _c.AwayClub : _c.HomeClub;
            string cName = club != null ? club.Name.ToUpperInvariant() : (_c.HumanTeam == SimTeam.Away ? "AWAY" : "HOME");
            _headerClub.text = $"SQUAD & TACTICS  •  {cName}";

            if (IsLiveMatch)
            {
                int left = Mathf.Max(0, MatchSetup.MaxSubstitutions - _c.Session.Sim.SubsUsed(HumanTeamIdx));
                _headerSubs.text = $"LIVE MATCH  •  SUBS LEFT: {left}/{MatchSetup.MaxSubstitutions}";
            }
            else
            {
                _headerSubs.text = "PRE-MATCH STARTING XI";
            }

            RefreshLineup();
            RefreshTacticsControls();
            RefreshToast();
        }

        private void RefreshLineup()
        {
            var tac = ActiveTactics();
            TeamAIFormation formation = tac != null ? tac.Formation : TeamAIFormation.F433;
            _formationName.text = TeamAIFormations.Name(formation);

            var sheet = _dir.PreMatchSheet;
            var session = _c.Session;
            bool live = IsLiveMatch;
            int team = HumanTeamIdx;

            for (int s = 0; s < MatchSetup.PlayersPerTeam; s++)
            {
                var slot = TeamAIFormations.GetSlot(formation, s);
                float nx = 0.50f + slot.Lateral * 0.41f;
                float ny = s == 0 ? 0.08f : (0.23f + slot.BlockDepth * 0.67f);
                var n = _pitchNodes[s];
                n.Rect.anchorMin = n.Rect.anchorMax = new Vector2(nx, ny);
                n.Rect.anchoredPosition = Vector2.zero;

                int id = team * MatchSetup.PlayersPerTeam + s;
                string pName;
                int pNum;
                int pOvr = 75;
                float stam = 1f;
                bool yellow = false, red = false;

                if (live)
                {
                    pName = _c.Names != null && id < _c.Names.Length ? _c.Names[id] : ("P" + (s + 1));
                    pNum = _c.ShirtNumbers != null && id < _c.ShirtNumbers.Length ? _c.ShirtNumbers[id] : (s + 1);
                    var sp = session.Sim.State.Players[id];
                    stam = sp.Stamina;
                    yellow = sp.YellowCards > 0;
                    red = sp.SentOff;
                    var attr = session.Sim.AttributesOf(id);
                    if (attr != null) pOvr = Mathf.RoundToInt((attr.Pace + attr.ShortPassing + attr.Finishing + attr.Dribbling + attr.StandingTackle) * 0.2f);
                }
                else
                {
                    var rp = sheet != null && sheet.Starters != null && s < sheet.Starters.Length ? sheet.Starters[s] : null;
                    pName = rp != null ? rp.KnownAs : ("Player " + (s + 1));
                    pNum = rp != null ? rp.ShirtNumber : (s + 1);
                    pOvr = EaFcTheme.PlayerOvr(rp);
                }

                n.Pos.text = RosterMatchBuilder.PositionFor(slot).ToString();
                n.Num.text = pNum.ToString();
                n.Name.text = (pName ?? string.Empty).ToUpperInvariant();
                n.Ovr.text = pOvr.ToString();
                n.StaminaFill.rectTransform.anchorMax = new Vector2(Mathf.Clamp01(stam), 1f);
                n.StaminaFill.color = EaFcTheme.StaminaColor(stam);
                n.CardPip.enabled = yellow || red;
                if (red) n.CardPip.color = EaFcTheme.AccentCrimson;
                else if (yellow) n.CardPip.color = EaFcTheme.AccentAmber;

                bool selected = _selectedStarter == s;
                n.Border.color = red ? EaFcTheme.AccentCrimson : (selected ? EaFcTheme.AccentVolt : EaFcTheme.BorderBright);
                n.Bg.color = selected ? EaFcTheme.PanelElevated : (red ? new Color(0.22f, 0.06f, 0.08f, 0.9f) : EaFcTheme.PanelDark);
            }

            // Bench
            var benchArr = live ? session.Sim.GetBenchPlayers(team) : null;
            for (int b = 0; b < MatchSetup.MaxBenchPlayers; b++)
            {
                var bw = _benchSlots[b];
                bool hasPlayer = live
                    ? (benchArr != null && b < benchArr.Length && benchArr[b] != null)
                    : (sheet != null && sheet.Bench != null && b < sheet.Bench.Length && sheet.Bench[b] != null);

                bw.Rect.gameObject.SetActive(hasPlayer);
                if (!hasPlayer) continue;

                bool used = live && session.Sim.IsBenchUsed(team, b);
                string bName = "SUB " + (b + 1);
                string bPos = "SUB";
                int bNum = 12 + b;
                int bOvr = 74;

                if (sheet != null && sheet.Bench != null && b < sheet.Bench.Length && sheet.Bench[b] != null)
                {
                    var rp = sheet.Bench[b];
                    bName = rp.KnownAs;
                    bPos = rp.PrimaryPosition.ToString();
                    bNum = rp.ShirtNumber;
                    bOvr = EaFcTheme.PlayerOvr(rp);
                }
                else if (live)
                {
                    var names = team == 0 ? session.Options.HomeBenchNames : session.Options.AwayBenchNames;
                    if (names != null && b < names.Length && !string.IsNullOrEmpty(names[b])) bName = names[b];
                    var attr = benchArr[b];
                    bPos = attr.IsGoalkeeper ? "GK" : "SUB";
                    bOvr = Mathf.RoundToInt((attr.Pace + attr.ShortPassing + attr.Finishing + attr.Dribbling + attr.StandingTackle) * 0.2f);
                }

                bw.Pos.text = bPos;
                bw.Num.text = "#" + bNum;
                bw.Name.text = bName.ToUpperInvariant();
                bw.Ovr.text = bOvr.ToString();
                bw.Status.text = used ? "USED" : "READY";
                bw.Status.color = used ? EaFcTheme.TextMuted : EaFcTheme.AccentVolt;

                bool selected = _selectedBench == b;
                bw.Border.color = selected ? EaFcTheme.AccentVolt : EaFcTheme.BorderSubtle;
                bw.Bg.color = used ? new Color(0.05f, 0.06f, 0.09f, 0.6f) : (selected ? EaFcTheme.PanelElevated : EaFcTheme.PanelMid);
            }
        }

        private void RefreshTacticsControls()
        {
            var tac = ActiveTactics();
            if (tac == null) return;

            for (int i = 0; i < TeamAIFormations.All.Length; i++)
                EaFcTheme.SetTabActive(_formBtns[i], _formBars[i], TeamAIFormations.All[i] == tac.Formation);

            for (int i = 0; i < Styles.Length; i++)
                EaFcTheme.SetTabActive(_styleBtns[i], _styleBars[i], Styles[i] == tac.Style);

            for (int i = 0; i < Mentalities.Length; i++)
                EaFcTheme.SetTabActive(_mentalityBtns[i], _mentalityBars[i], Mentalities[i] == tac.Mentality);

            _suppressSliderCallbacks = true;
            SetSlider(_slWidth, _valWidth, tac.Width);
            SetSlider(_slDepth, _valDepth, tac.Depth);
            SetSlider(_slPress, _valPress, tac.PressingIntensity);
            SetSlider(_slDirect, _valDirect, tac.Directness);
            SetSlider(_slRuns, _valRuns, tac.ForwardRuns);
            SetSlider(_slCounter, _valCounter, tac.CounterAttack);
            _suppressSliderCallbacks = false;
        }

        private static void SetSlider(Slider sl, TextMeshProUGUI txt, float norm)
        {
            int pct = Mathf.RoundToInt(Mathf.Clamp01(norm) * 100f);
            if (sl != null) sl.value = pct;
            if (txt != null) txt.text = pct.ToString();
        }

        private void SetToast(string msg)
        {
            _toastText.text = msg;
            _toastText.color = EaFcTheme.AccentVolt;
            _toastUntil = Time.unscaledTime + 2.4f;
        }

        private void RefreshToast()
        {
            if (_toastUntil > 0f && Time.unscaledTime <= _toastUntil) return;
            _toastText.color = EaFcTheme.AccentCyan;
            if (_selectedStarter >= 0)
                _toastText.text = IsLiveMatch ? "NOW SELECT A BENCH PLAYER TO SUB IN" : "SELECT ANOTHER STARTER OR BENCH PLAYER TO SWAP";
            else if (_selectedBench >= 0)
                _toastText.text = IsLiveMatch ? "NOW SELECT AN ON-PITCH PLAYER TO REPLACE" : "NOW SELECT A STARTER TO SWAP WITH BENCH";
            else
                _toastText.text = IsLiveMatch ? "SELECT STARTER + BENCH PLAYER TO SUBSTITUTE" : "SELECT TWO PLAYERS TO SWAP POSITIONS";
        }
    }
}
