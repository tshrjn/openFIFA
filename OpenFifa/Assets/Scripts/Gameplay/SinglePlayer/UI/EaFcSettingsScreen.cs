using System;
using OpenFifa.Core;
using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace OpenFifa.Gameplay.SinglePlayer.UI
{
    /// <summary>
    /// 4-Tab EA FC 27 Settings screen: Match, Camera & Visuals, Controls (with Controller & Keyboard cheat-sheet),
    /// and Audio (persisted via PlayerPrefs "audio.*"). Works pre-match and mid-match from Pause.
    /// </summary>
    public sealed class EaFcSettingsScreen
    {
        private readonly EaFcUiDirector _dir;
        private readonly SinglePlayerMatchController _c;
        private readonly RectTransform _root;

        private RectTransform _screenRoot;
        private Button _backBtn;
        private readonly Button[] _tabBtns = new Button[4];
        private readonly Image[] _tabBars = new Image[4];
        private readonly RectTransform[] _tabPages = new RectTransform[4];
        private int _activeTab;
        private bool _openedFromPause;

        // Match tab controls
        private readonly Button[] _halfBtns = new Button[4];
        private readonly Image[] _halfBars = new Image[4];
        private readonly Button[] _weatherBtns = new Button[6];
        private readonly Image[] _weatherBars = new Image[6];
        private readonly Button[] _todBtns = new Button[3];
        private readonly Image[] _todBars = new Image[3];
        private readonly Button[] _surfaceBtns = new Button[5];
        private readonly Image[] _surfaceBars = new Image[5];
        private TextMeshProUGUI _matchLiveHint;

        // Camera & Visuals tab controls
        private readonly Button[] _camBtns = new Button[5];
        private readonly Image[] _camBars = new Image[5];
        private readonly Button[] _qualBtns = new Button[2];
        private readonly Image[] _qualBars = new Image[2];
        private readonly Button[] _radarBtns = new Button[3];
        private readonly Image[] _radarBars = new Image[3];
        private readonly Button[] _subBtns = new Button[2];
        private readonly Image[] _subBars = new Image[2];

        // Controls tab controls
        private readonly Button[] _presetBtns = new Button[2];
        private readonly Image[] _presetBars = new Image[2];
        private readonly Button[] _timedBtns = new Button[2];
        private readonly Image[] _timedBars = new Image[2];
        private readonly Button[] _passAssistBtns = new Button[4];
        private readonly Image[] _passAssistBars = new Image[4];
        private readonly Button[] _shotAssistBtns = new Button[4];
        private readonly Image[] _shotAssistBars = new Image[4];
        private readonly Button[] _autoSprintBtns = new Button[2];
        private readonly Image[] _autoSprintBars = new Image[2];
        private readonly Button[] _leftHandBtns = new Button[2];
        private readonly Image[] _leftHandBars = new Image[2];
        private TextMeshProUGUI _cheatShootLbl, _cheatLobLbl;

        // Audio sliders
        private Slider _slMaster, _slComm, _slSfx, _slCrowd, _slMusic;
        private TextMeshProUGUI _valMaster, _valComm, _valSfx, _valCrowd, _valMusic;
        private bool _suppressAudio;

        private static readonly int[] HalfMinutes = { 2, 4, 6, 10 };
        private static readonly WeatherType[] Weathers =
        {
            WeatherType.Clear, WeatherType.LightRain, WeatherType.HeavyRain,
            WeatherType.Snow, WeatherType.Fog, WeatherType.Overcast
        };
        private static readonly EaFcTimeOfDay[] TimesOfDay = { EaFcTimeOfDay.Daylight, EaFcTimeOfDay.Dusk, EaFcTimeOfDay.Night };
        private static readonly float[] AssistValues = { -1f, 1.0f, 0.55f, 0.0f };
        private static readonly string[] AssistLabels = { "DIFFICULTY", "ASSISTED", "SEMI", "MANUAL" };

        public GameObject RootObject => _screenRoot != null ? _screenRoot.gameObject : null;
        public GameObject DefaultSelectable => _tabBtns[0] != null ? _tabBtns[0].gameObject : null;

        public EaFcSettingsScreen(EaFcUiDirector director, RectTransform safeRoot)
        {
            _dir = director;
            _c = director.Controller;
            _root = safeRoot;
            Build();
        }

        public void SetVisible(bool visible, int tab = -1, bool fromPause = false)
        {
            if (_screenRoot == null) return;
            _openedFromPause = fromPause;
            if (_screenRoot.gameObject.activeSelf != visible)
                _screenRoot.gameObject.SetActive(visible);
            if (visible)
            {
                if (tab >= 0 && tab < 4) _activeTab = tab;
                RefreshAll();
                SelectTab(_activeTab, silent: true);
            }
        }

        public void UpdateShortcuts()
        {
            var pad = Gamepad.current;
            var kb = Keyboard.current;
            if (pad != null)
            {
                if (pad.leftShoulder.wasPressedThisFrame) { SelectTab((_activeTab + 3) % 4); return; }
                if (pad.rightShoulder.wasPressedThisFrame) { SelectTab((_activeTab + 1) % 4); return; }
                if (pad.buttonEast.wasPressedThisFrame) { Close(); return; }
            }
            if (kb != null)
            {
                if (kb.escapeKey.wasPressedThisFrame || kb.backspaceKey.wasPressedThisFrame) { Close(); return; }
            }
        }

        private void Close()
        {
            _dir.Settings.SaveToPrefs();
            EaFcTheme.EmitSound("back");
            _dir.CloseSubScreen(_openedFromPause);
        }

        // ------------------------------------------------------------------ Build

        private void Build()
        {
            _screenRoot = EaFcTheme.MakeStretch(_root, "SettingsScreen");
            EaFcTheme.AddImage(_screenRoot, "Backdrop", new Color(0.024f, 0.033f, 0.055f, 0.90f));

            // Top header
            var top = EaFcTheme.MakeRect(_screenRoot, "TopBar", new Vector2(0f, 1f), new Vector2(1f, 1f),
                new Vector2(0.5f, 1f), Vector2.zero, new Vector2(0f, 52f));
            EaFcTheme.AddImage(top, "Bg", EaFcTheme.BgDeep);
            EaFcTheme.AddRectImage(top, "Line", new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(0.5f, 0f), Vector2.zero, new Vector2(0f, 1f), EaFcTheme.BorderSubtle);

            var topInner = EaFcTheme.MakeRect(top, "Inner", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
                new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(908f, 40f));

            _backBtn = EaFcTheme.AddButton(EaFcTheme.MakeRect(topInner, "Back", new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), Vector2.zero, new Vector2(96f, 34f)),
                "Btn", "BACK", 12.5f, EaFcTheme.PanelMid, EaFcTheme.PanelElevated, EaFcTheme.AccentCyan, EaFcTheme.TextPrimary, Close, true, "back");

            EaFcTheme.AddText(EaFcTheme.MakeRect(topInner, "Title", new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(114f, 0f), new Vector2(200f, 34f)),
                "T", "SETTINGS", 18f, FontStyles.Bold, EaFcTheme.TextPrimary, TextAlignmentOptions.MidlineLeft);

            string[] tabTitles = { "MATCH", "CAMERA & VISUALS", "CONTROLS", "AUDIO" };
            float tx = 310f;
            float[] tabWidths = { 104f, 166f, 120f, 104f };
            for (int i = 0; i < 4; i++)
            {
                int idx = i;
                var slot = EaFcTheme.MakeRect(topInner, "Tab_" + i, new Vector2(0f, 0.5f), new Vector2(0f, 0.5f),
                    new Vector2(0f, 0.5f), new Vector2(tx, 0f), new Vector2(tabWidths[i], 36f));
                _tabBtns[i] = EaFcTheme.AddTabButton(slot, "Btn", tabTitles[i], 12f, () => SelectTab(idx), out _tabBars[i]);
                tx += tabWidths[i] + 8f;
            }

            // Body container (908 x 596)
            var body = EaFcTheme.MakeRect(_screenRoot, "Body", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
                new Vector2(0.5f, 0.5f), new Vector2(0f, -8f), new Vector2(908f, 596f));
            EaFcTheme.AddGlassCard(body, "Card", EaFcTheme.PanelDark, EaFcTheme.BorderBright, true);

            for (int i = 0; i < 4; i++)
                _tabPages[i] = EaFcTheme.MakeStretch(body, "Page_" + i, 20f, 16f);

            BuildMatchTab(_tabPages[0]);
            BuildCameraTab(_tabPages[1]);
            BuildControlsTab(_tabPages[2]);
            BuildAudioTab(_tabPages[3]);

            EaFcTheme.AddLegendBar(_screenRoot, "<color=#38F57B>[LB / RB]</color> Switch Tab   <color=#38F57B>[A / Click]</color> Change Setting   <color=#38F57B>[B / Esc]</color> Save & Back");
        }

        private void BuildMatchTab(RectTransform page)
        {
            float y = -18f;
            _matchLiveHint = EaFcTheme.AddText(EaFcTheme.MakeRect(page, "Hint", new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, y), new Vector2(860f, 22f)),
                "T", "MATCH CONFIGURATION", 12f, FontStyles.Bold, EaFcTheme.AccentCyan, TextAlignmentOptions.MidlineLeft);
            y -= 34f;

            string[] halfLbls = { "2 MIN", "4 MIN", "6 MIN", "10 MIN" };
            MakeOptionRow(page, "HALF LENGTH (PER HALF)", y, halfLbls, _halfBtns, _halfBars, idx =>
            {
                _dir.Settings.HalfLengthMinutes = HalfMinutes[idx];
                _c.HalfSeconds = HalfMinutes[idx] * 60f;
                _dir.Settings.SaveToPrefs();
                RefreshMatchTab();
            });
            y -= 86f;

            string[] wLbls = { "CLEAR", "LIGHT RAIN", "HEAVY RAIN", "SNOW", "FOG", "OVERCAST" };
            MakeOptionRow(page, "MATCH WEATHER", y, wLbls, _weatherBtns, _weatherBars, idx =>
            {
                _dir.Settings.Weather = Weathers[idx];
                _c.Weather = Weathers[idx];
                _dir.Settings.SaveToPrefs();
                _dir.NotifyWeatherChanged(Weathers[idx]);
                RefreshMatchTab();
            });
            y -= 86f;

            string[] todLbls = { "DAYLIGHT", "DUSK", "NIGHT" };
            MakeOptionRow(page, "TIME OF DAY", y, todLbls, _todBtns, _todBars, idx =>
            {
                _dir.Settings.TimeOfDay = TimesOfDay[idx];
                _dir.Settings.SaveToPrefs();
                _dir.NotifyTimeOfDayChanged(TimesOfDay[idx]);
                RefreshMatchTab();
            });
            y -= 86f;

            string[] surfLbls = { "AUTO (WEATHER)", "NORMAL", "DRY (FAST)", "WET (SKID)", "HEAVY (SLOW)" };
            MakeOptionRow(page, "PITCH SURFACE", y, surfLbls, _surfaceBtns, _surfaceBars, idx =>
            {
                _dir.Settings.SurfaceAuto = idx == 0;
                _dir.Settings.SurfaceOverride = idx == 0 ? PitchSurface.Normal : (PitchSurface)(idx - 1);
                _c.SurfaceOverride = _dir.Settings.SurfaceOverride;
                _dir.Settings.SaveToPrefs();
                RefreshMatchTab();
            });
        }

        private void BuildCameraTab(RectTransform page)
        {
            float y = -22f;
            string[] camLbls = { "CLASSIC TELE", "TELE BROADCAST", "CO-OP WIDE", "DYNAMIC", "END-TO-END" };
            MakeOptionRow(page, "BROADCAST CAMERA PRESET", y, camLbls, _camBtns, _camBars, idx =>
            {
                _dir.Settings.CameraPreset = (EaFcCameraPreset)idx;
                _dir.Settings.SaveToPrefs();
                _dir.ApplyCameraPreset(_dir.Settings.CameraPreset);
                RefreshCameraTab();
            });
            y -= 94f;

            string[] qualLbls = { "HIGH (DESKTOP)", "MOBILE (IPAD)" };
            MakeOptionRow(page, "RENDER QUALITY TIER", y, qualLbls, _qualBtns, _qualBars, idx =>
            {
                _dir.Settings.QualityTier = (RenderQualityTier)idx;
                _dir.Settings.SaveToPrefs();
                _dir.NotifyQualityTierChanged(_dir.Settings.QualityTier);
                RefreshCameraTab();
            });
            y -= 94f;

            string[] radLbls = { "2D PITCH", "MINIMAL", "OFF" };
            MakeOptionRow(page, "PITCH RADAR MODE", y, radLbls, _radarBtns, _radarBars, idx =>
            {
                _dir.Settings.RadarMode = (EaFcRadarMode)idx;
                _dir.Settings.SaveToPrefs();
                RefreshCameraTab();
            });
            y -= 94f;

            string[] subLbls = { "ON", "OFF" };
            MakeOptionRow(page, "COMMENTARY SUBTITLES", y, subLbls, _subBtns, _subBars, idx =>
            {
                _dir.Settings.SubtitlesEnabled = idx == 0;
                _dir.Settings.SaveToPrefs();
                RefreshCameraTab();
            });
        }

        private void BuildControlsTab(RectTransform page)
        {
            float y = -10f;
            // Left column (420px): Options; Right column (430px): Visual Cheat Sheet
            var left = EaFcTheme.MakeRect(page, "LeftOpts", new Vector2(0f, 0.5f), new Vector2(0f, 0.5f),
                new Vector2(0f, 0.5f), Vector2.zero, new Vector2(422f, 550f));

            float ly = -6f;
            MakeCompactOptionRow(left, "CONTROLLER PRESET", ly, new[] { "CLASSIC", "ALTERNATE" }, _presetBtns, _presetBars, idx =>
            {
                _dir.Settings.ControlPresetIndex = idx;
                _dir.Settings.SaveToPrefs();
                _dir.ApplyControlsToSession();
                RefreshControlsTab();
            });
            ly -= 76f;

            MakeCompactOptionRow(left, "TIMED FINISHING", ly, new[] { "ON", "OFF" }, _timedBtns, _timedBars, idx =>
            {
                _dir.Settings.TimedFinishingEnabled = idx == 0;
                _dir.Settings.SaveToPrefs();
                RefreshControlsTab();
            });
            ly -= 76f;

            MakeCompactOptionRow(left, "PASS ASSISTANCE", ly, AssistLabels, _passAssistBtns, _passAssistBars, idx =>
            {
                _dir.Settings.PassAssistOverride = AssistValues[idx];
                _dir.Settings.SaveToPrefs();
                _dir.ApplyControlsToSession();
                RefreshControlsTab();
            });
            ly -= 76f;

            MakeCompactOptionRow(left, "SHOT ASSISTANCE", ly, AssistLabels, _shotAssistBtns, _shotAssistBars, idx =>
            {
                _dir.Settings.ShotAssistOverride = AssistValues[idx];
                _dir.Settings.SaveToPrefs();
                RefreshControlsTab();
            });
            ly -= 76f;

            MakeCompactOptionRow(left, "AUTO-SPRINT (TOUCH STICK)", ly, new[] { "ON", "OFF" }, _autoSprintBtns, _autoSprintBars, idx =>
            {
                _dir.Settings.AutoSprintTouch = idx == 0;
                _dir.Settings.SaveToPrefs();
                _dir.ApplyControlsToSession();
                RefreshControlsTab();
            });
            ly -= 76f;

            MakeCompactOptionRow(left, "LEFT-HANDED TOUCH LAYOUT", ly, new[] { "OFF (RIGHT)", "ON (LEFT)" }, _leftHandBtns, _leftHandBars, idx =>
            {
                _dir.Settings.LeftHandedTouch = idx == 1;
                _dir.Settings.SaveToPrefs();
                _dir.ApplyControlsToSession();
                RefreshControlsTab();
            });
            _ = y;

            // Right column: Visual Controller & Keyboard Layout Cheat-Sheet
            var right = EaFcTheme.MakeRect(page, "CheatSheet", new Vector2(1f, 0.5f), new Vector2(1f, 0.5f),
                new Vector2(1f, 0.5f), Vector2.zero, new Vector2(428f, 540f));
            EaFcTheme.AddGlassCard(right, "Card", EaFcTheme.PanelMid, EaFcTheme.BorderSubtle, true);

            EaFcTheme.AddText(EaFcTheme.MakeRect(right, "Hdr", new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -12f), new Vector2(400f, 22f)),
                "T", "CONTROLLER & KEYBOARD LAYOUT", 13f, FontStyles.Bold, EaFcTheme.AccentVolt, TextAlignmentOptions.MidlineLeft);

            float cy = -44f;
            AddCheatRow(right, cy, "L-STICK / WASD", "Move & Aim"); cy -= 36f;
            AddCheatRow(right, cy, "R-STICK FLICK", "Skill Move (Att) / Directional Switch (Def)"); cy -= 36f;
            AddCheatRow(right, cy, "A / SPACE", "Ground Pass (Att) / Contain (Def)"); cy -= 36f;
            _cheatShootLbl = AddCheatRow(right, cy, "B / F", "Shoot (Att) / Stand Tackle (Def)"); cy -= 36f;
            _cheatLobLbl = AddCheatRow(right, cy, "X / E", "Lob / Cross (Att) / Slide Tackle (Def)"); cy -= 36f;
            AddCheatRow(right, cy, "Y / R", "Through Ball (Att) / Keeper Rush (Def)"); cy -= 36f;
            AddCheatRow(right, cy, "RT / L-SHIFT", "Sprint (+ Pass/Shoot = Driven)"); cy -= 36f;
            AddCheatRow(right, cy, "LT / C", "Shield / Jockey / +Shoot = Knuckle/Trivela"); cy -= 36f;
            AddCheatRow(right, cy, "LB / Q", "Switch Player (Def) / Trigger Run (Att)"); cy -= 36f;
            AddCheatRow(right, cy, "RB / Z", "Teammate Press (Def) / Call Short (Att)"); cy -= 36f;
            AddCheatRow(right, cy, "LB+SHOOT / RB+SHOOT", "Chip Shot / Finesse Shot (Classic)"); cy -= 36f;
            AddCheatRow(right, cy, "2x SHOOT TAP", "Timed Finish (in wind-up) / Low Shot"); cy -= 36f;
            AddCheatRow(right, cy, "D-PAD PAIRS", "Up+Up Trap • Up+Left Press • Dn+Dn Sub");
        }

        private static TextMeshProUGUI AddCheatRow(RectTransform parent, float y, string input, string action)
        {
            var row = EaFcTheme.MakeRect(parent, "Row_" + input, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f),
                new Vector2(0.5f, 1f), new Vector2(0f, y), new Vector2(400f, 30f));
            EaFcTheme.AddImage(row, "Bg", new Color(0.05f, 0.07f, 0.11f, 0.85f), EaFcTheme.RoundedFillSprite);
            var keyTxt = EaFcTheme.AddText(row, "Key", input, 10.5f, FontStyles.Bold, EaFcTheme.AccentCyan, TextAlignmentOptions.MidlineLeft);
            keyTxt.rectTransform.anchorMax = new Vector2(0.41f, 1f);
            keyTxt.rectTransform.offsetMin = new Vector2(8f, 0f);
            var actTxt = EaFcTheme.AddText(row, "Act", action, 10.5f, FontStyles.Normal, EaFcTheme.TextPrimary, TextAlignmentOptions.MidlineRight, false, true, 8.5f);
            actTxt.rectTransform.anchorMin = new Vector2(0.41f, 0f);
            actTxt.rectTransform.offsetMax = new Vector2(-8f, 0f);
            return actTxt;
        }

        private void BuildAudioTab(RectTransform page)
        {
            float y = -28f;
            EaFcTheme.AddText(EaFcTheme.MakeRect(page, "Hdr", new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, y), new Vector2(820f, 22f)),
                "T", "AUDIO MIXER (PERSISTED AUTOMATICALLY)", 12f, FontStyles.Bold, EaFcTheme.AccentVolt, TextAlignmentOptions.MidlineLeft);
            y -= 44f;

            _slMaster = MakeAudioSlider(page, "MASTER VOLUME", y, out _valMaster, v => { _dir.Settings.Audio.Master = v; SaveAudio(); }); y -= 64f;
            _slComm = MakeAudioSlider(page, "COMMENTARY VOICE", y, out _valComm, v => { _dir.Settings.Audio.Commentary = v; SaveAudio(); }); y -= 64f;
            _slSfx = MakeAudioSlider(page, "MATCH SFX (KICKS & WHISTLES)", y, out _valSfx, v => { _dir.Settings.Audio.Sfx = v; SaveAudio(); }); y -= 64f;
            _slCrowd = MakeAudioSlider(page, "STADIUM CROWD & CHANTS", y, out _valCrowd, v => { _dir.Settings.Audio.Crowd = v; SaveAudio(); }); y -= 64f;
            _slMusic = MakeAudioSlider(page, "MENU MUSIC & STINGERS", y, out _valMusic, v => { _dir.Settings.Audio.MenuMusic = v; SaveAudio(); }); y -= 76f;

            var resetSlot = EaFcTheme.MakeRect(page, "ResetAudio", new Vector2(0.5f, 1f), new Vector2(0.5f, 1f),
                new Vector2(0.5f, 1f), new Vector2(0f, y), new Vector2(220f, 40f));
            EaFcTheme.AddButton(resetSlot, "Btn", "RESET AUDIO DEFAULTS", 12f,
                EaFcTheme.PanelMid, EaFcTheme.PanelElevated, EaFcTheme.AccentAmber, EaFcTheme.TextPrimary, ResetAudioDefaults, true);
        }

        private static Slider MakeAudioSlider(RectTransform parent, string title, float y, out TextMeshProUGUI valText, Action<float> onNorm)
        {
            var slot = EaFcTheme.MakeRect(parent, "Audio_" + title, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f),
                new Vector2(0.5f, 1f), new Vector2(0f, y), new Vector2(820f, 50f));
            TextMeshProUGUI cap = null;
            var s = EaFcTheme.AddSliderRow(slot, "Row", title, 0f, 100f, true, out cap, v =>
            {
                if (cap != null) cap.text = Mathf.RoundToInt(v) + "%";
                onNorm?.Invoke(Mathf.Clamp01(v * 0.01f));
            });
            valText = cap;
            return s;
        }

        private static void MakeOptionRow(RectTransform parent, string title, float y, string[] labels, Button[] btns, Image[] bars, Action<int> onPick)
        {
            var group = EaFcTheme.MakeRect(parent, "Opt_" + title, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f),
                new Vector2(0.5f, 1f), new Vector2(0f, y), new Vector2(860f, 70f));
            EaFcTheme.AddText(EaFcTheme.MakeRect(group, "Lbl", new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f), Vector2.zero, new Vector2(0f, 20f)),
                "T", title, 11.5f, FontStyles.Bold, EaFcTheme.TextSecondary, TextAlignmentOptions.MidlineLeft);

            float gap = 8f;
            float bw = (860f - gap * (labels.Length - 1)) / labels.Length;
            for (int i = 0; i < labels.Length; i++)
            {
                int idx = i;
                var slot = EaFcTheme.MakeRect(group, "B_" + i, new Vector2(0f, 0f), new Vector2(0f, 0f),
                    new Vector2(0f, 0f), new Vector2(i * (bw + gap), 0f), new Vector2(bw, 42f));
                btns[i] = EaFcTheme.AddTabButton(slot, "Btn", labels[i], 12f, () =>
                {
                    EaFcTheme.EmitSound("confirm");
                    onPick(idx);
                }, out bars[i]);
            }
        }

        private static void MakeCompactOptionRow(RectTransform parent, string title, float y, string[] labels, Button[] btns, Image[] bars, Action<int> onPick)
        {
            var group = EaFcTheme.MakeRect(parent, "Opt_" + title, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f),
                new Vector2(0.5f, 1f), new Vector2(0f, y), new Vector2(416f, 64f));
            EaFcTheme.AddText(EaFcTheme.MakeRect(group, "Lbl", new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f), Vector2.zero, new Vector2(0f, 18f)),
                "T", title, 10.5f, FontStyles.Bold, EaFcTheme.TextSecondary, TextAlignmentOptions.MidlineLeft);

            float gap = 6f;
            float bw = (416f - gap * (labels.Length - 1)) / labels.Length;
            for (int i = 0; i < labels.Length; i++)
            {
                int idx = i;
                var slot = EaFcTheme.MakeRect(group, "B_" + i, new Vector2(0f, 0f), new Vector2(0f, 0f),
                    new Vector2(0f, 0f), new Vector2(i * (bw + gap), 0f), new Vector2(bw, 38f));
                btns[i] = EaFcTheme.AddTabButton(slot, "Btn", labels[i], 11f, () =>
                {
                    EaFcTheme.EmitSound("confirm");
                    onPick(idx);
                }, out bars[i]);
            }
        }

        // ------------------------------------------------------------------ Tab & Refresh

        private void SelectTab(int tab, bool silent = false)
        {
            _activeTab = Mathf.Clamp(tab, 0, 3);
            if (!silent) EaFcTheme.EmitSound("navigate");
            for (int i = 0; i < 4; i++)
            {
                EaFcTheme.SetTabActive(_tabBtns[i], _tabBars[i], i == _activeTab);
                if (_tabPages[i] != null) _tabPages[i].gameObject.SetActive(i == _activeTab);
            }
            GameObject focus = _activeTab == 0 ? _halfBtns[0].gameObject
                : _activeTab == 1 ? _camBtns[0].gameObject
                : _activeTab == 2 ? _presetBtns[0].gameObject
                : _slMaster.gameObject;
            EaFcTheme.SelectObject(focus);
        }

        private void RefreshAll()
        {
            RefreshMatchTab();
            RefreshCameraTab();
            RefreshControlsTab();
            RefreshAudioTab();
        }

        private void RefreshMatchTab()
        {
            _matchLiveHint.text = _c.Started
                ? "MATCH IN PROGRESS — HALF LENGTH APPLIES TO NEXT MATCH"
                : "PRE-MATCH RULES & STADIUM CONDITIONS";

            int halfMin = Mathf.RoundToInt(_c.HalfSeconds / 60f);
            for (int i = 0; i < HalfMinutes.Length; i++)
                EaFcTheme.SetTabActive(_halfBtns[i], _halfBars[i], HalfMinutes[i] == halfMin);

            for (int i = 0; i < Weathers.Length; i++)
                EaFcTheme.SetTabActive(_weatherBtns[i], _weatherBars[i], Weathers[i] == _c.Weather);

            for (int i = 0; i < TimesOfDay.Length; i++)
                EaFcTheme.SetTabActive(_todBtns[i], _todBars[i], TimesOfDay[i] == _dir.Settings.TimeOfDay);

            int surfIdx = _dir.Settings.SurfaceAuto ? 0 : ((int)_c.SurfaceOverride + 1);
            for (int i = 0; i < _surfaceBtns.Length; i++)
                EaFcTheme.SetTabActive(_surfaceBtns[i], _surfaceBars[i], i == surfIdx);
        }

        private void RefreshCameraTab()
        {
            for (int i = 0; i < _camBtns.Length; i++)
                EaFcTheme.SetTabActive(_camBtns[i], _camBars[i], i == (int)_dir.Settings.CameraPreset);

            for (int i = 0; i < _qualBtns.Length; i++)
                EaFcTheme.SetTabActive(_qualBtns[i], _qualBars[i], i == (int)_dir.Settings.QualityTier);

            for (int i = 0; i < _radarBtns.Length; i++)
                EaFcTheme.SetTabActive(_radarBtns[i], _radarBars[i], i == (int)_dir.Settings.RadarMode);

            EaFcTheme.SetTabActive(_subBtns[0], _subBars[0], _dir.Settings.SubtitlesEnabled);
            EaFcTheme.SetTabActive(_subBtns[1], _subBars[1], !_dir.Settings.SubtitlesEnabled);
        }

        private void RefreshControlsTab()
        {
            var s = _dir.Settings;
            EaFcTheme.SetTabActive(_presetBtns[0], _presetBars[0], s.ControlPresetIndex == 0);
            EaFcTheme.SetTabActive(_presetBtns[1], _presetBars[1], s.ControlPresetIndex == 1);

            EaFcTheme.SetTabActive(_timedBtns[0], _timedBars[0], s.TimedFinishingEnabled);
            EaFcTheme.SetTabActive(_timedBtns[1], _timedBars[1], !s.TimedFinishingEnabled);

            int pa = FindClosestAssist(s.PassAssistOverride);
            int sa = FindClosestAssist(s.ShotAssistOverride);
            for (int i = 0; i < 4; i++)
            {
                EaFcTheme.SetTabActive(_passAssistBtns[i], _passAssistBars[i], i == pa);
                EaFcTheme.SetTabActive(_shotAssistBtns[i], _shotAssistBars[i], i == sa);
            }

            EaFcTheme.SetTabActive(_autoSprintBtns[0], _autoSprintBars[0], s.AutoSprintTouch);
            EaFcTheme.SetTabActive(_autoSprintBtns[1], _autoSprintBars[1], !s.AutoSprintTouch);

            EaFcTheme.SetTabActive(_leftHandBtns[0], _leftHandBars[0], !s.LeftHandedTouch);
            EaFcTheme.SetTabActive(_leftHandBtns[1], _leftHandBars[1], s.LeftHandedTouch);

            if (s.ControlPresetIndex == 1)
            {
                _cheatShootLbl.text = "Lob / Cross (Att) / Stand Tackle (Def)";
                _cheatLobLbl.text = "Shoot (Att) / Slide Tackle (Def)";
            }
            else
            {
                _cheatShootLbl.text = "Shoot (Att) / Stand Tackle (Def)";
                _cheatLobLbl.text = "Lob / Cross (Att) / Slide Tackle (Def)";
            }
        }

        private void RefreshAudioTab()
        {
            _suppressAudio = true;
            var a = _dir.Settings.Audio;
            SetAudioSlider(_slMaster, _valMaster, a.Master);
            SetAudioSlider(_slComm, _valComm, a.Commentary);
            SetAudioSlider(_slSfx, _valSfx, a.Sfx);
            SetAudioSlider(_slCrowd, _valCrowd, a.Crowd);
            SetAudioSlider(_slMusic, _valMusic, a.MenuMusic);
            _suppressAudio = false;
        }

        private static void SetAudioSlider(Slider sl, TextMeshProUGUI txt, float val)
        {
            int pct = Mathf.RoundToInt(Mathf.Clamp01(val) * 100f);
            if (sl != null) sl.value = pct;
            if (txt != null) txt.text = pct + "%";
        }

        private void SaveAudio()
        {
            if (_suppressAudio) return;
            _dir.Settings.SaveToPrefs();
            _dir.ApplyAudioSettings();
        }

        private void ResetAudioDefaults()
        {
            _dir.Settings.Audio = EaFcAudioSettings.Default;
            _dir.Settings.SaveToPrefs();
            _dir.ApplyAudioSettings();
            EaFcTheme.EmitSound("confirm");
            RefreshAudioTab();
        }

        private static int FindClosestAssist(float val)
        {
            if (val < 0f) return 0;
            if (val >= 0.8f) return 1;
            if (val >= 0.25f) return 2;
            return 3;
        }
    }
}
