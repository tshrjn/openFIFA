using System;
using System.Collections.Generic;
using OpenFifa.Core;
using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace OpenFifa.Gameplay.SinglePlayer.UI
{
    /// <summary>
    /// Pause Menu, Half-Time Screen, Full-Time Match Hub (MOTM Spotlight, Match Facts, Timeline,
    /// Player Ratings, 12x8 Tactical Heatmap), and Replay Transport Bar.
    /// </summary>
    public sealed class EaFcMatchFlowScreens
    {
        private readonly EaFcUiDirector _dir;
        private readonly SinglePlayerMatchController _c;
        private readonly RectTransform _root;

        // Pause root + widgets
        private RectTransform _pauseRoot, _pauseStatsDrawer;
        private Button _pauseResumeBtn, _pauseReplayBtn;
        private TextMeshProUGUI _pauseScore, _pauseMeta, _pauseLiveFacts, _pauseReplayLabel;
        private bool _pauseStatsOpen;

        // Half-Time root + widgets
        private RectTransform _htRoot;
        private Button _htStart2ndBtn;
        private Image _htHomeCrest, _htAwayCrest;
        private TextMeshProUGUI _htHomeInit, _htAwayInit, _htScore, _htHomeName, _htAwayName, _htScorers;
        private readonly StatBarPair[] _htBars = new StatBarPair[6];

        // Full-Time root + widgets
        private RectTransform _ftRoot;
        private Button _ftRematchBtn;
        private Image _ftHomeCrest, _ftAwayCrest, _ftMotmBar;
        private TextMeshProUGUI _ftHomeInit, _ftAwayInit, _ftVerdict, _ftScore, _ftHomeName, _ftAwayName, _ftSubMeta;
        private TextMeshProUGUI _ftMotmName, _ftMotmNum, _ftMotmClub, _ftMotmRating, _ftMotmStats;
        private readonly Button[] _ftTabBtns = new Button[4];
        private readonly Image[] _ftTabBars = new Image[4];
        private readonly RectTransform[] _ftPages = new RectTransform[4];
        private int _ftTab;

        // FT Tab 0: Match Facts
        private readonly StatBarPair[] _ftFactBars = new StatBarPair[11];

        // FT Tab 1: Timeline
        private readonly TextMeshProUGUI[] _ftTimelineRows = new TextMeshProUGUI[14];
        private readonly Image[] _ftTimelineBadges = new Image[14];

        // FT Tab 2: Player Ratings
        private readonly TextMeshProUGUI[] _ftHomeRatingRows = new TextMeshProUGUI[16];
        private readonly TextMeshProUGUI[] _ftAwayRatingRows = new TextMeshProUGUI[16];

        // FT Tab 3: 12x8 Heatmap
        private readonly Image[] _heatCells = new Image[MatchStatsTracker.HeatmapSize];
        private Button _heatHomeBtn, _heatAwayBtn;
        private Image _heatHomeBar, _heatAwayBar;
        private TextMeshProUGUI _heatTeamLabel;
        private SimTeam _heatTeam = SimTeam.Home;

        // Replay bar
        private RectTransform _replayRoot;
        private Button _replayPlayBtn, _replayExitBtn;
        private TextMeshProUGUI _replayPlayLabel, _replaySpeedLabel, _replayAngleLabel;
        private RectTransform _replayProgressFill;

        private readonly Texture2D[] _htTex = new Texture2D[2];
        private readonly Texture2D[] _ftTex = new Texture2D[2];
        private readonly List<PlayerMatchStats> _participantsScratch = new List<PlayerMatchStats>(32);

        private struct StatBarPair
        {
            public TextMeshProUGUI Left, Center, Right;
            public RectTransform LeftFill, RightFill;
            public Image LeftImg, RightImg;
        }

        private struct TimelineItem
        {
            public int Tick;
            public string MinuteText;
            public string Text;
            public Color BadgeColor;
        }

        private readonly List<TimelineItem> _timelineScratch = new List<TimelineItem>(32);

        public EaFcMatchFlowScreens(EaFcUiDirector director, RectTransform safeRoot)
        {
            _dir = director;
            _c = director.Controller;
            _root = safeRoot;
            BuildPause();
            BuildHalfTime();
            BuildFullTime();
            BuildReplayBar();
        }

        public void Dispose()
        {
            DestroyTex(ref _htTex[0], _htHomeCrest);
            DestroyTex(ref _htTex[1], _htAwayCrest);
            DestroyTex(ref _ftTex[0], _ftHomeCrest);
            DestroyTex(ref _ftTex[1], _ftAwayCrest);
        }

        private static void DestroyTex(ref Texture2D t, Image img)
        {
            if (img != null && img.sprite != null) UnityEngine.Object.Destroy(img.sprite);
            if (t != null) UnityEngine.Object.Destroy(t);
            t = null;
        }

        public void ShowScreen(EaFcScreenState state)
        {
            if (_pauseRoot != null) _pauseRoot.gameObject.SetActive(state == EaFcScreenState.Pause);
            if (_htRoot != null) _htRoot.gameObject.SetActive(state == EaFcScreenState.HalfTime);
            if (_ftRoot != null) _ftRoot.gameObject.SetActive(state == EaFcScreenState.FullTime);
            if (_replayRoot != null) _replayRoot.gameObject.SetActive(state == EaFcScreenState.Replay);

            if (state == EaFcScreenState.Pause)
            {
                _pauseStatsOpen = false;
                if (_pauseStatsDrawer != null) _pauseStatsDrawer.gameObject.SetActive(false);
                RefreshPause();
                EaFcTheme.SelectObject(_pauseResumeBtn != null ? _pauseResumeBtn.gameObject : null);
            }
            else if (state == EaFcScreenState.HalfTime)
            {
                RefreshHalfTime();
                EaFcTheme.SelectObject(_htStart2ndBtn != null ? _htStart2ndBtn.gameObject : null);
            }
            else if (state == EaFcScreenState.FullTime)
            {
                RefreshFullTime();
                SelectFullTimeTab(_ftTab, silent: true);
                EaFcTheme.SelectObject(_ftRematchBtn != null ? _ftRematchBtn.gameObject : null);
            }
            else if (state == EaFcScreenState.Replay)
            {
                RefreshReplayBar();
                EaFcTheme.SelectObject(_replayPlayBtn != null ? _replayPlayBtn.gameObject : null);
            }
        }

        public void UpdateShortcuts(EaFcScreenState state)
        {
            var pad = Gamepad.current;
            var kb = Keyboard.current;
            bool back = (pad != null && pad.buttonEast.wasPressedThisFrame)
                || (kb != null && (kb.escapeKey.wasPressedThisFrame || kb.backspaceKey.wasPressedThisFrame));

            if (state == EaFcScreenState.Pause)
            {
                if (back)
                {
                    if (_pauseStatsOpen)
                    {
                        _pauseStatsOpen = false;
                        _pauseStatsDrawer.gameObject.SetActive(false);
                        if (_c.Session != null && !_c.Session.Paused) _c.Session.Pause();
                        EaFcTheme.EmitSound("back");
                    }
                    else
                    {
                        _dir.ResumeMatch();
                    }
                }
            }
            else if (state == EaFcScreenState.FullTime)
            {
                if (pad != null)
                {
                    if (pad.leftShoulder.wasPressedThisFrame) SelectFullTimeTab((_ftTab + 3) % 4);
                    else if (pad.rightShoulder.wasPressedThisFrame) SelectFullTimeTab((_ftTab + 1) % 4);
                }
            }
            else if (state == EaFcScreenState.Replay)
            {
                RefreshReplayBar();
                if (back)
                {
                    EaFcTheme.EmitSound("back");
                    _dir.InstantReplayBridge?.StopReplay?.Invoke();
                }
            }
        }

        // ------------------------------------------------------------------ Pause Menu

        private void BuildPause()
        {
            _pauseRoot = EaFcTheme.MakeStretch(_root, "PauseScreen");
            EaFcTheme.AddImage(_pauseRoot, "Backdrop", new Color(0.02f, 0.03f, 0.05f, 0.78f));

            var body = EaFcTheme.MakeCentered(_pauseRoot, "PauseBody", 860f, 520f);

            // Left menu rail
            var rail = EaFcTheme.MakeRect(body, "MenuRail", new Vector2(0f, 0.5f), new Vector2(0f, 0.5f),
                new Vector2(0f, 0.5f), Vector2.zero, new Vector2(320f, 520f));
            EaFcTheme.AddGlassCard(rail, "Card", EaFcTheme.PanelDark, EaFcTheme.BorderBright, true);
            EaFcTheme.AddRectImage(rail, "TopTrim", new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f),
                Vector2.zero, new Vector2(0f, 4f), EaFcTheme.AccentVolt);

            EaFcTheme.AddText(EaFcTheme.MakeRect(rail, "Hdr", new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -18f), new Vector2(280f, 34f)),
                "T", "MATCH PAUSED", 22f, FontStyles.Bold, EaFcTheme.TextPrimary, TextAlignmentOptions.MidlineLeft);

            // 8 slots of 48 px: a 54 px step keeps the last one inside the 520 px rail.
            float y = -64f;
            _pauseResumeBtn = EaFcTheme.AddAccentButton(MakeRailSlot(rail, "Resume", y), "Btn", "RESUME MATCH", 14f, _dir.ResumeMatch, "confirm"); y -= RailStep;
            EaFcTheme.AddButton(MakeRailSlot(rail, "Squad", y), "Btn", "SQUAD & TACTICS", 13.5f, EaFcTheme.PanelMid, EaFcTheme.PanelElevated, EaFcTheme.AccentCyan, EaFcTheme.TextPrimary, () => _dir.OpenSquadTacticsFromPause(), true); y -= RailStep;
            EaFcTheme.AddButton(MakeRailSlot(rail, "Stats", y), "Btn", "MATCH STATS", 13.5f, EaFcTheme.PanelMid, EaFcTheme.PanelElevated, EaFcTheme.AccentCyan, EaFcTheme.TextPrimary, TogglePauseStats, true); y -= RailStep;

            _pauseReplayBtn = EaFcTheme.AddButton(MakeRailSlot(rail, "Replay", y), "Btn", "INSTANT REPLAY", 13.5f, EaFcTheme.PanelMid, EaFcTheme.PanelElevated, EaFcTheme.AccentCyan, EaFcTheme.TextPrimary, TriggerInstantReplay, true);
            _pauseReplayLabel = _pauseReplayBtn.GetComponentInChildren<TextMeshProUGUI>();
            y -= RailStep;

            EaFcTheme.AddButton(MakeRailSlot(rail, "Settings", y), "Btn", "SETTINGS", 13.5f, EaFcTheme.PanelMid, EaFcTheme.PanelElevated, EaFcTheme.AccentCyan, EaFcTheme.TextPrimary, () => _dir.OpenSettingsFromPause(), true); y -= RailStep;
            EaFcTheme.AddButton(MakeRailSlot(rail, "Feedback", y), "Btn", SinglePlayerFeedback.ButtonLabel.ToUpperInvariant(), 13.5f, EaFcTheme.PanelMid, EaFcTheme.PanelElevated, EaFcTheme.AccentCyan, EaFcTheme.TextPrimary, () => SinglePlayerFeedback.Open(_c), true); y -= RailStep;
            EaFcTheme.AddButton(MakeRailSlot(rail, "Restart", y), "Btn", "RESTART MATCH", 13.5f, EaFcTheme.PanelMid, EaFcTheme.PanelElevated, EaFcTheme.AccentAmber, EaFcTheme.TextPrimary, _dir.Rematch, true); y -= RailStep;
            EaFcTheme.AddButton(MakeRailSlot(rail, "Quit", y), "Btn", "QUIT TO MAIN MENU", 13.5f, new Color(0.18f, 0.06f, 0.08f, 0.92f), new Color(0.32f, 0.09f, 0.12f, 0.95f), EaFcTheme.AccentCrimson, Color.white, _dir.QuitToMainMenu, true, "back");

            // Right summary card
            var summary = EaFcTheme.MakeRect(body, "SummaryCard", new Vector2(1f, 0.5f), new Vector2(1f, 0.5f),
                new Vector2(1f, 0.5f), Vector2.zero, new Vector2(520f, 520f));
            EaFcTheme.AddGlassCard(summary, "Card", EaFcTheme.PanelDark, EaFcTheme.BorderSubtle, true);

            _pauseScore = EaFcTheme.AddText(EaFcTheme.MakeRect(summary, "Score", new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -26f), new Vector2(480f, 44f)),
                "T", "HOM 0 - 0 AWY", 26f, FontStyles.Bold, EaFcTheme.TextPrimary, TextAlignmentOptions.Center);
            _pauseMeta = EaFcTheme.AddText(EaFcTheme.MakeRect(summary, "Meta", new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -72f), new Vector2(480f, 24f)),
                "T", "1ST HALF • 00:00", 12.5f, FontStyles.Bold, EaFcTheme.AccentVolt, TextAlignmentOptions.Center);

            _pauseStatsDrawer = EaFcTheme.MakeRect(summary, "StatsDrawer", new Vector2(0.5f, 0f), new Vector2(0.5f, 0f),
                new Vector2(0.5f, 0f), new Vector2(0f, 20f), new Vector2(480f, 390f));
            EaFcTheme.AddGlassCard(_pauseStatsDrawer, "Bg", EaFcTheme.PanelMid, EaFcTheme.BorderSubtle, false);
            _pauseLiveFacts = EaFcTheme.AddText(_pauseStatsDrawer, "Txt", "", 14f, FontStyles.Bold, EaFcTheme.TextPrimary, TextAlignmentOptions.TopLeft, true);
            _pauseLiveFacts.rectTransform.offsetMin = new Vector2(20f, 16f);
            _pauseLiveFacts.rectTransform.offsetMax = new Vector2(-20f, -16f);
            _pauseLiveFacts.richText = true;
            _pauseStatsDrawer.gameObject.SetActive(false);

            // Always show quick match overview text when drawer closed
            EaFcTheme.AddText(EaFcTheme.MakeRect(summary, "QuickTip", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0f, -30f), new Vector2(440f, 180f)),
                "Tip", "Use SQUAD & TACTICS to make live substitutions, adjust your formation, or tweak tactical sliders mid-match.\n\nSelect MATCH STATS for live team statistics.",
                14f, FontStyles.Normal, EaFcTheme.TextSecondary, TextAlignmentOptions.Center, true);

            EaFcTheme.AddLegendBar(_pauseRoot, "<color=#38F57B>[A / Enter]</color> Select   <color=#38F57B>[B / Esc]</color> Resume Match");
            _pauseRoot.gameObject.SetActive(false);
        }

        private const float RailStep = 54f;

        private static RectTransform MakeRailSlot(RectTransform parent, string name, float y) =>
            EaFcTheme.MakeRect(parent, name, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, y), new Vector2(284f, 48f));

        private void TogglePauseStats()
        {
            _pauseStatsOpen = !_pauseStatsOpen;
            _pauseStatsDrawer.gameObject.SetActive(_pauseStatsOpen);
            if (_pauseStatsOpen) RefreshPause();
        }

        private void TriggerInstantReplay()
        {
            _dir.TriggerInstantReplay();
        }

        private void RefreshPause()
        {
            var s = _c.Session;
            if (s == null) return;
            var st = s.Sim.State;
            int clk = _c.ClockSeconds();
            _pauseScore.text = $"{_c.HomeShort}  {st.HomeScore}  -  {st.AwayScore}  {_c.AwayShort}";
            string half = st.Half >= 2 ? "2ND HALF" : "1ST HALF";
            _pauseMeta.text = $"{half}  •  {clk / 60:00}:{clk % 60:00}  •  {TeamAIDifficultyLadder.DisplayName(_c.Level).ToUpperInvariant()}";

            bool canReplay = _dir.InstantReplayBridge != null && _dir.InstantReplayBridge.IsAvailable != null && _dir.InstantReplayBridge.IsAvailable();
            if (_pauseReplayLabel != null)
            {
                _pauseReplayLabel.text = canReplay ? "INSTANT REPLAY" : "INSTANT REPLAY (READY)";
            }

            if (_pauseStatsOpen)
            {
                var h = s.Stats.Home;
                var a = s.Stats.Away;
                _pauseLiveFacts.text =
                    $"<color=#38F57B>LIVE MATCH STATISTICS</color>\n\n" +
                    $"Possession:          <b>{h.PossessionPercent:F0}%</b>  —  <b>{a.PossessionPercent:F0}%</b>\n" +
                    $"Shots (On Target):   <b>{h.Shots} ({h.ShotsOnTarget})</b>  —  <b>{a.Shots} ({a.ShotsOnTarget})</b>\n" +
                    $"Expected Goals (xG): <b>{h.ExpectedGoals:F2}</b>  —  <b>{a.ExpectedGoals:F2}</b>\n" +
                    $"Pass Accuracy:       <b>{h.PassAccuracyPercent:F0}%</b>  —  <b>{a.PassAccuracyPercent:F0}%</b>\n" +
                    $"Tackles Won:         <b>{h.TacklesWon}</b>  —  <b>{a.TacklesWon}</b>\n" +
                    $"Interceptions:       <b>{h.Interceptions}</b>  —  <b>{a.Interceptions}</b>\n" +
                    $"Saves:               <b>{h.Saves}</b>  —  <b>{a.Saves}</b>\n" +
                    $"Corners / Offsides:  <b>{h.Corners} / {h.Offsides}</b>  —  <b>{a.Corners} / {a.Offsides}</b>\n" +
                    $"Fouls (Y / R):       <b>{h.Fouls} ({h.YellowCards}/{h.RedCards})</b>  —  <b>{a.Fouls} ({a.YellowCards}/{a.RedCards})</b>";
            }
        }

        // ------------------------------------------------------------------ Half-Time Screen

        private void BuildHalfTime()
        {
            _htRoot = EaFcTheme.MakeStretch(_root, "HalfTimeScreen");
            EaFcTheme.AddImage(_htRoot, "Backdrop", new Color(0.02f, 0.03f, 0.055f, 0.86f));

            var body = EaFcTheme.MakeCentered(_htRoot, "HtBody", 860f, 580f, new Vector2(0f, 6f));
            EaFcTheme.AddGlassCard(body, "Card", EaFcTheme.PanelDark, EaFcTheme.BorderBright, true);
            EaFcTheme.AddRectImage(body, "TopTrim", new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f), Vector2.zero, new Vector2(0f, 4f), EaFcTheme.AccentCyan);

            EaFcTheme.AddText(EaFcTheme.MakeRect(body, "Title", new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -18f), new Vector2(400f, 26f)),
                "T", "HALF TIME", 16f, FontStyles.Bold, EaFcTheme.AccentCyan, TextAlignmentOptions.Center);

            // Scoreboard row
            var hdr = EaFcTheme.MakeRect(body, "ScoreRow", new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -48f), new Vector2(780f, 64f));
            _htHomeCrest = EaFcTheme.AddRectImage(hdr, "HCrest", new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), Vector2.zero, new Vector2(54f, 54f), Color.white);
            _htHomeCrest.preserveAspect = true;
            _htHomeInit = EaFcTheme.AddText(_htHomeCrest.rectTransform, "Init", "", 15f, FontStyles.Bold, Color.white, TextAlignmentOptions.Center);
            _htHomeName = EaFcTheme.AddText(EaFcTheme.MakeRect(hdr, "HName", new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(66f, 0f), new Vector2(240f, 44f)),
                "T", "HOME", 19f, FontStyles.Bold, EaFcTheme.TextPrimary, TextAlignmentOptions.MidlineLeft, false, true, 12f);

            _htScore = EaFcTheme.AddText(EaFcTheme.MakeRect(hdr, "Score", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(140f, 52f)),
                "T", "0 - 0", 34f, FontStyles.Bold, EaFcTheme.TextPrimary, TextAlignmentOptions.Center);

            _htAwayCrest = EaFcTheme.AddRectImage(hdr, "ACrest", new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), Vector2.zero, new Vector2(54f, 54f), Color.white);
            _htAwayCrest.preserveAspect = true;
            _htAwayInit = EaFcTheme.AddText(_htAwayCrest.rectTransform, "Init", "", 15f, FontStyles.Bold, Color.white, TextAlignmentOptions.Center);
            _htAwayName = EaFcTheme.AddText(EaFcTheme.MakeRect(hdr, "AName", new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(-66f, 0f), new Vector2(240f, 44f)),
                "T", "AWAY", 19f, FontStyles.Bold, EaFcTheme.TextPrimary, TextAlignmentOptions.MidlineRight, false, true, 12f);

            _htScorers = EaFcTheme.AddText(EaFcTheme.MakeRect(body, "Scorers", new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -118f), new Vector2(780f, 24f)),
                "T", "", 12f, FontStyles.Bold, EaFcTheme.AccentVolt, TextAlignmentOptions.Center, false, true, 9.5f);

            // Comparison bars (6 rows)
            var statsBox = EaFcTheme.MakeRect(body, "Stats", new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -150f), new Vector2(780f, 340f));
            EaFcTheme.AddGlassCard(statsBox, "Bg", EaFcTheme.PanelMid, EaFcTheme.BorderSubtle, false);
            string[] htTitles = { "POSSESSION", "SHOTS", "SHOTS ON TARGET", "EXPECTED GOALS (xG)", "PASS ACCURACY", "TACKLES WON" };
            for (int i = 0; i < 6; i++)
                _htBars[i] = BuildComparisonBar(statsBox, htTitles[i], -22f - i * 52f, 740f);

            // Bottom action buttons
            var btnRow = EaFcTheme.MakeRect(body, "BtnRow", new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0f, 18f), new Vector2(780f, 48f));
            _htStart2ndBtn = EaFcTheme.AddAccentButton(EaFcTheme.MakeRect(btnRow, "Start2nd", new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(0f, 0f), new Vector2(240f, 44f)),
                "Btn", "START 2ND HALF", 14.5f, _dir.ResumeSecondHalf, "kickoff");
            EaFcTheme.AddButton(EaFcTheme.MakeRect(btnRow, "Squad", new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(256f, 0f), new Vector2(210f, 44f)),
                "Btn", "SQUAD & TACTICS", 13f, EaFcTheme.PanelMid, EaFcTheme.PanelElevated, EaFcTheme.AccentCyan, EaFcTheme.TextPrimary, () => _dir.OpenSquadTacticsFromPause(), true);
            EaFcTheme.AddButton(EaFcTheme.MakeRect(btnRow, "Settings", new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(482f, 0f), new Vector2(140f, 44f)),
                "Btn", "SETTINGS", 13f, EaFcTheme.PanelMid, EaFcTheme.PanelElevated, EaFcTheme.AccentCyan, EaFcTheme.TextPrimary, () => _dir.OpenSettingsFromPause(), true);
            EaFcTheme.AddButton(EaFcTheme.MakeRect(btnRow, "Quit", new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), Vector2.zero, new Vector2(142f, 44f)),
                "Btn", "QUIT MATCH", 13f, new Color(0.2f, 0.06f, 0.08f), new Color(0.32f, 0.1f, 0.12f), EaFcTheme.AccentCrimson, Color.white, _dir.QuitToMainMenu, true, "back");

            _htRoot.gameObject.SetActive(false);
        }

        private void RefreshHalfTime()
        {
            var s = _c.Session;
            if (s == null) return;
            var st = s.Sim.State;
            _htScore.text = $"{st.HomeScore}  -  {st.AwayScore}";
            _htHomeName.text = (_c.HomeClub != null ? _c.HomeClub.Name : _c.HomeShort).ToUpperInvariant();
            _htAwayName.text = (_c.AwayClub != null ? _c.AwayClub.Name : _c.AwayShort).ToUpperInvariant();
            UpdateCrest(_c.HomeClub, _c.HomeColour, _htHomeCrest, _htHomeInit, ref _htTex[0], "HtHome");
            UpdateCrest(_c.AwayClub, _c.AwayColour, _htAwayCrest, _htAwayInit, ref _htTex[1], "HtAway");

            var goals = s.Stats.GoalTimeline;
            if (goals.Count == 0) _htScorers.text = "NO GOALS IN FIRST HALF";
            else
            {
                var sb = new System.Text.StringBuilder();
                for (int i = 0; i < goals.Count; i++)
                {
                    if (i > 0) sb.Append("   •   ");
                    var g = goals[i];
                    string name = PlayerName(g.ScorerId);
                    string min = g.AddedMinute > 0 ? $"{g.Minute}+{g.AddedMinute}'" : $"{g.Minute}'";
                    sb.Append(name).Append(' ').Append(min);
                }
                _htScorers.text = sb.ToString();
            }

            var h = s.Stats.Home;
            var a = s.Stats.Away;
            Color hc = _c.HomeColour, ac = _c.AwayColour;
            SetComparison(_htBars[0], $"{h.PossessionPercent:F0}%", $"{a.PossessionPercent:F0}%", h.PossessionPercent, a.PossessionPercent, hc, ac);
            SetComparison(_htBars[1], h.Shots.ToString(), a.Shots.ToString(), h.Shots, a.Shots, hc, ac);
            SetComparison(_htBars[2], h.ShotsOnTarget.ToString(), a.ShotsOnTarget.ToString(), h.ShotsOnTarget, a.ShotsOnTarget, hc, ac);
            SetComparison(_htBars[3], $"{h.ExpectedGoals:F2}", $"{a.ExpectedGoals:F2}", h.ExpectedGoals, a.ExpectedGoals, hc, ac);
            SetComparison(_htBars[4], $"{h.PassAccuracyPercent:F0}%", $"{a.PassAccuracyPercent:F0}%", h.PassAccuracyPercent, a.PassAccuracyPercent, hc, ac);
            SetComparison(_htBars[5], h.TacklesWon.ToString(), a.TacklesWon.ToString(), h.TacklesWon, a.TacklesWon, hc, ac);
        }

        // ------------------------------------------------------------------ Full-Time Screen

        private void BuildFullTime()
        {
            _ftRoot = EaFcTheme.MakeStretch(_root, "FullTimeScreen");
            EaFcTheme.AddImage(_ftRoot, "Backdrop", new Color(0.02f, 0.03f, 0.055f, 0.90f));

            var body = EaFcTheme.MakeCentered(_ftRoot, "FtBody", 908f, 646f, new Vector2(0f, 10f));
            EaFcTheme.AddGlassCard(body, "Card", EaFcTheme.PanelDark, EaFcTheme.BorderBright, true);
            EaFcTheme.AddRectImage(body, "TopTrim", new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f), Vector2.zero, new Vector2(0f, 4f), EaFcTheme.AccentVolt);

            // Top Result Banner (height 102)
            var hdr = EaFcTheme.MakeRect(body, "ResultHdr", new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -10f), new Vector2(880f, 88f));
            _ftVerdict = EaFcTheme.AddText(EaFcTheme.MakeRect(hdr, "Verdict", new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), Vector2.zero, new Vector2(360f, 22f)),
                "T", "FULL TIME", 12.5f, FontStyles.Bold, EaFcTheme.AccentVolt, TextAlignmentOptions.Center);

            _ftHomeCrest = EaFcTheme.AddRectImage(hdr, "HCrest", new Vector2(0f, 0.45f), new Vector2(0f, 0.45f), new Vector2(0f, 0.5f), new Vector2(10f, 0f), new Vector2(56f, 56f), Color.white);
            _ftHomeCrest.preserveAspect = true;
            _ftHomeInit = EaFcTheme.AddText(_ftHomeCrest.rectTransform, "Init", "", 15f, FontStyles.Bold, Color.white, TextAlignmentOptions.Center);
            _ftHomeName = EaFcTheme.AddText(EaFcTheme.MakeRect(hdr, "HName", new Vector2(0f, 0.45f), new Vector2(0f, 0.45f), new Vector2(0f, 0.5f), new Vector2(78f, 0f), new Vector2(260f, 46f)),
                "T", "HOME", 20f, FontStyles.Bold, EaFcTheme.TextPrimary, TextAlignmentOptions.MidlineLeft, false, true, 12f);

            _ftScore = EaFcTheme.AddText(EaFcTheme.MakeRect(hdr, "Score", new Vector2(0.5f, 0.45f), new Vector2(0.5f, 0.45f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(150f, 52f)),
                "T", "0 - 0", 36f, FontStyles.Bold, EaFcTheme.TextPrimary, TextAlignmentOptions.Center);

            _ftAwayCrest = EaFcTheme.AddRectImage(hdr, "ACrest", new Vector2(1f, 0.45f), new Vector2(1f, 0.45f), new Vector2(1f, 0.5f), new Vector2(-10f, 0f), new Vector2(56f, 56f), Color.white);
            _ftAwayCrest.preserveAspect = true;
            _ftAwayInit = EaFcTheme.AddText(_ftAwayCrest.rectTransform, "Init", "", 15f, FontStyles.Bold, Color.white, TextAlignmentOptions.Center);
            _ftAwayName = EaFcTheme.AddText(EaFcTheme.MakeRect(hdr, "AName", new Vector2(1f, 0.45f), new Vector2(1f, 0.45f), new Vector2(1f, 0.5f), new Vector2(-78f, 0f), new Vector2(260f, 46f)),
                "T", "AWAY", 20f, FontStyles.Bold, EaFcTheme.TextPrimary, TextAlignmentOptions.MidlineRight, false, true, 12f);

            _ftSubMeta = EaFcTheme.AddText(EaFcTheme.MakeRect(hdr, "Sub", new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), Vector2.zero, new Vector2(400f, 18f)),
                "T", "FULL TIME • PROFESSIONAL", 10.5f, FontStyles.Bold, EaFcTheme.TextSecondary, TextAlignmentOptions.Center);

            // Man of the Match Spotlight Strip (height 68)
            var motm = EaFcTheme.MakeRect(body, "MotmSpotlight", new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -102f), new Vector2(880f, 68f));
            EaFcTheme.AddGlassCard(motm, "Bg", EaFcTheme.PanelMid, EaFcTheme.AccentVolt, true);
            _ftMotmBar = EaFcTheme.AddRectImage(motm, "TeamBar", new Vector2(0f, 0f), new Vector2(0f, 1f), new Vector2(0f, 0.5f), Vector2.zero, new Vector2(8f, 0f), EaFcTheme.AccentVolt);

            EaFcTheme.AddText(EaFcTheme.MakeRect(motm, "Tag", new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(20f, -6f), new Vector2(190f, 18f)),
                "T", "MAN OF THE MATCH", 10.5f, FontStyles.Bold, EaFcTheme.AccentVolt, TextAlignmentOptions.MidlineLeft);
            _ftMotmNum = EaFcTheme.AddText(EaFcTheme.MakeRect(motm, "Num", new Vector2(0f, 0f), new Vector2(0f, 0f), new Vector2(0f, 0f), new Vector2(20f, 8f), new Vector2(46f, 34f)),
                "T", "#10", 20f, FontStyles.Bold, EaFcTheme.AccentCyan, TextAlignmentOptions.MidlineLeft);
            _ftMotmName = EaFcTheme.AddText(EaFcTheme.MakeRect(motm, "Name", new Vector2(0f, 0f), new Vector2(0f, 0f), new Vector2(0f, 0f), new Vector2(72f, 10f), new Vector2(250f, 32f)),
                "T", "PLAYER", 18f, FontStyles.Bold, EaFcTheme.TextPrimary, TextAlignmentOptions.MidlineLeft, false, true, 12f);
            _ftMotmClub = EaFcTheme.AddText(EaFcTheme.MakeRect(motm, "Club", new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(334f, 0f), new Vector2(90f, 24f)),
                "T", "HOM", 12f, FontStyles.Bold, EaFcTheme.TextSecondary, TextAlignmentOptions.Center);
            _ftMotmStats = EaFcTheme.AddText(EaFcTheme.MakeRect(motm, "Stats", new Vector2(0f, 0.5f), new Vector2(1f, 0.5f), new Vector2(0f, 0.5f), new Vector2(430f, 0f), new Vector2(-530f, 42f)),
                "T", "GOALS 0 • ASSISTS 0 • PASS 0%", 11.5f, FontStyles.Bold, EaFcTheme.TextSecondary, TextAlignmentOptions.MidlineLeft, true);

            var rBox = EaFcTheme.MakeRect(motm, "RatingBox", new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(-14f, 0f), new Vector2(74f, 50f));
            EaFcTheme.AddGlassCard(rBox, "Bg", EaFcTheme.AccentVolt, Color.white, true);
            _ftMotmRating = EaFcTheme.AddText(rBox, "Val", "8.5", 22f, FontStyles.Bold, EaFcTheme.TextDark, TextAlignmentOptions.Center);

            // Sub-tabs row (height 34)
            var tabRow = EaFcTheme.MakeRect(body, "FtTabs", new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -178f), new Vector2(880f, 34f));
            string[] ftTabs = { "MATCH FACTS", "TIMELINE", "PLAYER RATINGS", "TACTICAL HEATMAP" };
            float tw = (880f - 24f) / 4f;
            for (int i = 0; i < 4; i++)
            {
                int idx = i;
                var slot = EaFcTheme.MakeRect(tabRow, "Tab_" + i, new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(i * (tw + 8f), 0f), new Vector2(tw, 32f));
                _ftTabBtns[i] = EaFcTheme.AddTabButton(slot, "Btn", ftTabs[i], 11.5f, () => SelectFullTimeTab(idx), out _ftTabBars[i]);
            }

            // Tab Content Container (height 358)
            var content = EaFcTheme.MakeRect(body, "Content", new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -218f), new Vector2(880f, 358f));
            EaFcTheme.AddGlassCard(content, "Bg", new Color(0.035f, 0.048f, 0.075f, 0.92f), EaFcTheme.BorderSubtle, false);

            for (int i = 0; i < 4; i++)
                _ftPages[i] = EaFcTheme.MakeStretch(content, "FtPage_" + i, 14f, 10f);

            BuildFtFactsTab(_ftPages[0]);
            BuildFtTimelineTab(_ftPages[1]);
            BuildFtRatingsTab(_ftPages[2]);
            BuildFtHeatmapTab(_ftPages[3]);

            // Bottom Actions (Rematch, Change Teams, Send Feedback, Main Menu): 4 x 186 px with 12 px gaps in the 780 px row
            var actRow = EaFcTheme.MakeRect(body, "ActionRow", new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0f, 14f), new Vector2(780f, 46f));
            var actSize = new Vector2(186f, 44f);
            _ftRematchBtn = EaFcTheme.AddAccentButton(EaFcTheme.MakeRect(actRow, "Rematch", new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), Vector2.zero, actSize),
                "Btn", "REMATCH", 14.5f, _dir.Rematch, "kickoff");
            EaFcTheme.AddButton(EaFcTheme.MakeRect(actRow, "ChangeTeams", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(-99f, 0f), actSize),
                "Btn", "CHANGE TEAMS", 13.5f, EaFcTheme.PanelMid, EaFcTheme.PanelElevated, EaFcTheme.AccentCyan, EaFcTheme.TextPrimary, _dir.ChangeTeams, true);
            EaFcTheme.AddButton(EaFcTheme.MakeRect(actRow, "Feedback", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(99f, 0f), actSize),
                "Btn", SinglePlayerFeedback.ButtonLabel.ToUpperInvariant(), 13.5f, EaFcTheme.PanelMid, EaFcTheme.PanelElevated, EaFcTheme.AccentCyan, EaFcTheme.TextPrimary, () => SinglePlayerFeedback.Open(_c), true);
            EaFcTheme.AddButton(EaFcTheme.MakeRect(actRow, "MainMenu", new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), Vector2.zero, actSize),
                "Btn", "MAIN MENU", 13.5f, EaFcTheme.PanelMid, EaFcTheme.PanelElevated, EaFcTheme.AccentAmber, EaFcTheme.TextPrimary, _dir.QuitToMainMenu, true, "back");

            EaFcTheme.AddLegendBar(_ftRoot, "<color=#38F57B>[LB / RB]</color> Switch Report Tab   <color=#38F57B>[A / Click]</color> Select Action");
            _ftRoot.gameObject.SetActive(false);
        }

        private void BuildFtFactsTab(RectTransform page)
        {
            string[] names =
            {
                "POSSESSION %", "SHOTS", "SHOTS ON TARGET", "EXPECTED GOALS (xG)", "BIG CHANCES",
                "PASSES (ACCURACY)", "TACKLES WON", "INTERCEPTIONS", "GOALKEEPER SAVES",
                "CORNERS / OFFSIDES", "FOULS (Y / R CARDS)"
            };
            for (int i = 0; i < _ftFactBars.Length; i++)
                _ftFactBars[i] = BuildComparisonBar(page, names[i], -6f - i * 30f, 836f, compact: true);
        }

        private void BuildFtTimelineTab(RectTransform page)
        {
            for (int i = 0; i < _ftTimelineRows.Length; i++)
            {
                int col = i / 7, row = i % 7;
                var slot = EaFcTheme.MakeRect(page, "TL_" + i, new Vector2(col == 0 ? 0f : 0.51f, 1f), new Vector2(col == 0 ? 0.49f : 1f, 1f),
                    new Vector2(0.5f, 1f), new Vector2(0f, -8f - row * 46f), new Vector2(0f, 40f));
                var bg = EaFcTheme.AddImage(slot, "Bg", EaFcTheme.PanelMid, EaFcTheme.RoundedFillSprite);
                _ftTimelineBadges[i] = EaFcTheme.AddRectImage(slot, "Badge", new Vector2(0f, 0f), new Vector2(0f, 1f), new Vector2(0f, 0.5f),
                    Vector2.zero, new Vector2(6f, 0f), EaFcTheme.AccentVolt);
                _ftTimelineRows[i] = EaFcTheme.AddText(slot, "Txt", "", 12f, FontStyles.Bold, EaFcTheme.TextPrimary, TextAlignmentOptions.MidlineLeft, false, true, 9.5f);
                _ftTimelineRows[i].rectTransform.offsetMin = new Vector2(14f, 0f);
                _ftTimelineRows[i].rectTransform.offsetMax = new Vector2(-10f, 0f);
                _ftTimelineRows[i].richText = true;
                slot.gameObject.SetActive(false);
                _ = bg;
            }
        }

        private void BuildFtRatingsTab(RectTransform page)
        {
            var hCol = EaFcTheme.MakeRect(page, "HomeCol", new Vector2(0f, 0.5f), new Vector2(0.49f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(0f, 332f));
            var aCol = EaFcTheme.MakeRect(page, "AwayCol", new Vector2(0.51f, 0.5f), new Vector2(1f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(0f, 332f));

            EaFcTheme.AddText(EaFcTheme.MakeRect(hCol, "Hdr", new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), Vector2.zero, new Vector2(400f, 20f)),
                "T", "HOME RATINGS", 11f, FontStyles.Bold, EaFcTheme.AccentVolt, TextAlignmentOptions.MidlineLeft);
            EaFcTheme.AddText(EaFcTheme.MakeRect(aCol, "Hdr", new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), Vector2.zero, new Vector2(400f, 20f)),
                "T", "AWAY RATINGS", 11f, FontStyles.Bold, EaFcTheme.AccentCyan, TextAlignmentOptions.MidlineLeft);

            for (int i = 0; i < 16; i++)
            {
                _ftHomeRatingRows[i] = MakeRatingRow(hCol, i);
                _ftAwayRatingRows[i] = MakeRatingRow(aCol, i);
            }
        }

        private static TextMeshProUGUI MakeRatingRow(RectTransform parent, int index)
        {
            var r = EaFcTheme.MakeRect(parent, "R_" + index, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f),
                new Vector2(0f, -22f - index * 19f), new Vector2(0f, 18f));
            var t = EaFcTheme.AddText(r, "Txt", "", 11f, FontStyles.Bold, EaFcTheme.TextPrimary, TextAlignmentOptions.MidlineLeft, false, true, 8.5f);
            t.richText = true;
            r.gameObject.SetActive(false);
            return t;
        }

        private void BuildFtHeatmapTab(RectTransform page)
        {
            var top = EaFcTheme.MakeRect(page, "Top", new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -4f), new Vector2(820f, 34f));
            _heatHomeBtn = EaFcTheme.AddTabButton(EaFcTheme.MakeRect(top, "HBtn", new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), Vector2.zero, new Vector2(170f, 30f)),
                "B", "HOME HEATMAP", 11.5f, () => { _heatTeam = SimTeam.Home; RefreshHeatmap(); }, out _heatHomeBar);
            _heatAwayBtn = EaFcTheme.AddTabButton(EaFcTheme.MakeRect(top, "ABtn", new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(180f, 0f), new Vector2(170f, 30f)),
                "B", "AWAY HEATMAP", 11.5f, () => { _heatTeam = SimTeam.Away; RefreshHeatmap(); }, out _heatAwayBar);

            _heatTeamLabel = EaFcTheme.AddText(EaFcTheme.MakeRect(top, "Dir", new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), Vector2.zero, new Vector2(440f, 24f)),
                "T", "ATTACKING DIRECTION  >>>", 11f, FontStyles.Bold, EaFcTheme.AccentVolt, TextAlignmentOptions.MidlineRight);

            // 12 x 8 Heatmap Grid over 2D Pitch (648 x 280)
            var pitch = EaFcTheme.MakeRect(page, "HeatmapPitch", new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0f, 10f), new Vector2(648f, 280f));
            EaFcTheme.AddImage(pitch, "PitchBg", new Color(0.04f, 0.11f, 0.065f, 0.96f), EaFcTheme.RoundedFillSprite);

            float cw = 648f / MatchStatsTracker.HeatmapCols;
            float ch = 280f / MatchStatsTracker.HeatmapRows;
            for (int r = 0; r < MatchStatsTracker.HeatmapRows; r++)
            {
                for (int c = 0; c < MatchStatsTracker.HeatmapCols; c++)
                {
                    var cell = EaFcTheme.AddRectImage(pitch, $"C_{c}_{r}", Vector2.zero, Vector2.zero, Vector2.zero,
                        new Vector2(c * cw + 1f, r * ch + 1f), new Vector2(cw - 2f, ch - 2f), new Color(0f, 0f, 0f, 0.1f), EaFcTheme.RoundedFillSprite);
                    _heatCells[r * MatchStatsTracker.HeatmapCols + c] = cell;
                }
            }
            // Pitch lines overlay
            Color line = new Color(1f, 1f, 1f, 0.3f);
            EaFcTheme.AddImage(pitch, "Outline", line, EaFcTheme.RoundedOutlineSprite);
            EaFcTheme.AddRectImage(pitch, "Halfway", new Vector2(0.5f, 0f), new Vector2(0.5f, 1f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(1.5f, 0f), line);
            EaFcTheme.AddRectImage(pitch, "Circle", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(64f, 64f), line, EaFcTheme.RingSprite);
        }

        private void SelectFullTimeTab(int tab, bool silent = false)
        {
            _ftTab = Mathf.Clamp(tab, 0, 3);
            if (!silent) EaFcTheme.EmitSound("navigate");
            for (int i = 0; i < 4; i++)
            {
                EaFcTheme.SetTabActive(_ftTabBtns[i], _ftTabBars[i], i == _ftTab);
                if (_ftPages[i] != null) _ftPages[i].gameObject.SetActive(i == _ftTab);
            }
            if (_ftTab == 3) RefreshHeatmap();
        }

        private void RefreshFullTime()
        {
            var s = _c.Session;
            if (s == null) return;
            var res = s.Result;
            var stats = s.Stats;
            stats.RefreshRatings();

            _ftScore.text = $"{res.HomeScore}  -  {res.AwayScore}";
            _ftHomeName.text = (_c.HomeClub != null ? _c.HomeClub.Name : _c.HomeShort).ToUpperInvariant();
            _ftAwayName.text = (_c.AwayClub != null ? _c.AwayClub.Name : _c.AwayShort).ToUpperInvariant();
            UpdateCrest(_c.HomeClub, _c.HomeColour, _ftHomeCrest, _ftHomeInit, ref _ftTex[0], "FtHome");
            UpdateCrest(_c.AwayClub, _c.AwayColour, _ftAwayCrest, _ftAwayInit, ref _ftTex[1], "FtAway");

            if (_c.AiVsAi)
            {
                _ftVerdict.text = "FULL TIME";
                _ftVerdict.color = EaFcTheme.AccentCyan;
            }
            else if (res.Outcome > 0)
            {
                _ftVerdict.text = "VICTORY";
                _ftVerdict.color = EaFcTheme.AccentVolt;
            }
            else if (res.Outcome < 0)
            {
                _ftVerdict.text = "DEFEAT";
                _ftVerdict.color = EaFcTheme.AccentCrimson;
            }
            else
            {
                _ftVerdict.text = "DRAW";
                _ftVerdict.color = EaFcTheme.AccentAmber;
            }
            _ftSubMeta.text = $"FULL TIME  •  {TeamAIDifficultyLadder.DisplayName(res.Level).ToUpperInvariant()}";

            // MOTM Spotlight
            var motm = stats.ManOfTheMatchStats;
            int motmId = motm.SlotId;
            bool motmHome = motm.Team != SimTeam.Away;
            _ftMotmBar.color = motmHome ? _c.HomeColour : _c.AwayColour;
            string motmName = !string.IsNullOrEmpty(motm.PlayerName) ? motm.PlayerName : PlayerName(motmId);
            int motmNum = _c.ShirtNumbers != null && motmId >= 0 && motmId < _c.ShirtNumbers.Length ? _c.ShirtNumbers[motmId] : (motmId % 11 + 1);
            _ftMotmNum.text = "#" + motmNum;
            _ftMotmName.text = motmName.ToUpperInvariant();
            _ftMotmClub.text = motmHome ? _c.HomeShort : _c.AwayShort;
            _ftMotmRating.text = stats.ManOfTheMatchRating.ToString("F1");
            _ftMotmStats.text = $"GOALS {motm.Goals}  •  ASSISTS {motm.Assists}  •  SHOTS {motm.Shots} ({motm.ShotsOnTarget} ON)  •  PASS {motm.PassAccuracyPercent:F0}%  •  TCK {motm.TacklesWon}";

            // Tab 0: Match Facts
            var h = stats.Home;
            var a = stats.Away;
            Color hc = _c.HomeColour, ac = _c.AwayColour;
            SetComparison(_ftFactBars[0], $"{h.PossessionPercent:F0}%", $"{a.PossessionPercent:F0}%", h.PossessionPercent, a.PossessionPercent, hc, ac);
            SetComparison(_ftFactBars[1], h.Shots.ToString(), a.Shots.ToString(), h.Shots, a.Shots, hc, ac);
            SetComparison(_ftFactBars[2], h.ShotsOnTarget.ToString(), a.ShotsOnTarget.ToString(), h.ShotsOnTarget, a.ShotsOnTarget, hc, ac);
            SetComparison(_ftFactBars[3], $"{h.ExpectedGoals:F2}", $"{a.ExpectedGoals:F2}", h.ExpectedGoals, a.ExpectedGoals, hc, ac);
            SetComparison(_ftFactBars[4], h.BigChances.ToString(), a.BigChances.ToString(), h.BigChances, a.BigChances, hc, ac);
            SetComparison(_ftFactBars[5], $"{h.PassesCompleted}/{h.Passes} ({h.PassAccuracyPercent:F0}%)", $"{a.PassesCompleted}/{a.Passes} ({a.PassAccuracyPercent:F0}%)", h.PassAccuracyPercent, a.PassAccuracyPercent, hc, ac);
            SetComparison(_ftFactBars[6], h.TacklesWon.ToString(), a.TacklesWon.ToString(), h.TacklesWon, a.TacklesWon, hc, ac);
            SetComparison(_ftFactBars[7], h.Interceptions.ToString(), a.Interceptions.ToString(), h.Interceptions, a.Interceptions, hc, ac);
            SetComparison(_ftFactBars[8], h.Saves.ToString(), a.Saves.ToString(), h.Saves, a.Saves, hc, ac);
            SetComparison(_ftFactBars[9], $"{h.Corners} / {h.Offsides}", $"{a.Corners} / {a.Offsides}", h.Corners + h.Offsides, a.Corners + a.Offsides, hc, ac);
            SetComparison(_ftFactBars[10], $"{h.Fouls} ({h.YellowCards}Y/{h.RedCards}R)", $"{a.Fouls} ({a.YellowCards}Y/{a.RedCards}R)", h.Fouls, a.Fouls, hc, ac);

            // Tab 1: Timeline
            _timelineScratch.Clear();
            foreach (var g in stats.GoalTimeline)
            {
                string min = g.AddedMinute > 0 ? $"{g.Minute}+{g.AddedMinute}'" : $"{g.Minute}'";
                string side = g.Team == SimTeam.Away ? _c.AwayShort : _c.HomeShort;
                string pName = PlayerName(g.ScorerId);
                string og = g.IsOwnGoal ? " (OG)" : "";
                string ast = g.AssistId >= 0 ? $"  [A: {PlayerName(g.AssistId)}]" : "";
                _timelineScratch.Add(new TimelineItem
                {
                    Tick = g.Tick,
                    MinuteText = min,
                    BadgeColor = EaFcTheme.AccentVolt,
                    Text = $"<color=#38F57B>{min}</color>  GOAL  <b>{pName.ToUpperInvariant()}{og}</b> ({side}){ast}"
                });
            }
            foreach (var c in stats.CardTimeline)
            {
                string min = c.AddedMinute > 0 ? $"{c.Minute}+{c.AddedMinute}'" : $"{c.Minute}'";
                string side = c.Team == SimTeam.Away ? _c.AwayShort : _c.HomeShort;
                string pName = PlayerName(c.PlayerId);
                Color cc = c.IsRed ? EaFcTheme.AccentCrimson : EaFcTheme.AccentAmber;
                string hex = c.IsRed ? "#FF3B57" : "#FFD13B";
                _timelineScratch.Add(new TimelineItem
                {
                    Tick = c.Tick,
                    MinuteText = min,
                    BadgeColor = cc,
                    Text = $"<color={hex}>{min}</color>  {(c.IsRed ? "RED" : "YEL")}  <b>{pName.ToUpperInvariant()}</b> ({side})"
                });
            }
            _timelineScratch.Sort((x, y) => x.Tick.CompareTo(y.Tick));
            for (int i = 0; i < _ftTimelineRows.Length; i++)
            {
                bool show = i < _timelineScratch.Count;
                _ftTimelineRows[i].transform.parent.gameObject.SetActive(show);
                if (!show) continue;
                _ftTimelineRows[i].text = _timelineScratch[i].Text;
                _ftTimelineBadges[i].color = _timelineScratch[i].BadgeColor;
            }
            if (_timelineScratch.Count == 0)
            {
                _ftTimelineRows[0].transform.parent.gameObject.SetActive(true);
                _ftTimelineBadges[0].color = EaFcTheme.TextMuted;
                _ftTimelineRows[0].text = "NO GOALS OR CARDS RECORDED";
            }

            // Tab 2: Player Ratings
            stats.CopyAllParticipants(_participantsScratch);
            int hi = 0, ai = 0;
            for (int i = 0; i < _participantsScratch.Count; i++)
            {
                var p = _participantsScratch[i];
                if (p.TicksPlayed <= 0 && !p.IsSubbedOff) continue;
                string pName = !string.IsNullOrEmpty(p.PlayerName) ? p.PlayerName : PlayerName(p.SlotId);
                int num = _c.ShirtNumbers != null && p.SlotId >= 0 && p.SlotId < _c.ShirtNumbers.Length ? _c.ShirtNumbers[p.SlotId] : (p.SlotId % 11 + 1);
                string tags = "";
                if (p.Goals > 0) tags += $" G{p.Goals}";
                if (p.Assists > 0) tags += $" A{p.Assists}";
                if (p.YellowCards > 0) tags += " YC";
                if (p.RedCards > 0) tags += " RC";
                if (p.IsSubbedOff) tags += $" OUT({p.SubbedMinute}')";
                else if (p.IsSubbedOn) tags += $" IN({p.SubbedMinute}')";
                bool isMotm = p.SlotId == motm.SlotId && p.IsSubbedOff == motm.IsSubbedOff;
                Color rc = EaFcTheme.RatingBadgeColor(p.Rating);
                string hex = "#" + ColorUtility.ToHtmlStringRGB(rc);
                string line = $"<color={hex}>[{p.Rating:F1}]</color>  #{num:00}  {pName.ToUpperInvariant()}{(isMotm ? " <color=#38F57B>[MOTM]</color>" : "")}<color=#9BA8BF>{tags}</color>";

                if (p.Team != SimTeam.Away && hi < _ftHomeRatingRows.Length)
                {
                    _ftHomeRatingRows[hi].transform.parent.gameObject.SetActive(true);
                    _ftHomeRatingRows[hi].text = line;
                    hi++;
                }
                else if (p.Team == SimTeam.Away && ai < _ftAwayRatingRows.Length)
                {
                    _ftAwayRatingRows[ai].transform.parent.gameObject.SetActive(true);
                    _ftAwayRatingRows[ai].text = line;
                    ai++;
                }
            }
            for (int i = hi; i < _ftHomeRatingRows.Length; i++) _ftHomeRatingRows[i].transform.parent.gameObject.SetActive(false);
            for (int i = ai; i < _ftAwayRatingRows.Length; i++) _ftAwayRatingRows[i].transform.parent.gameObject.SetActive(false);

            RefreshHeatmap();
        }

        private void RefreshHeatmap()
        {
            var s = _c.Session;
            if (s == null) return;
            EaFcTheme.SetTabActive(_heatHomeBtn, _heatHomeBar, _heatTeam == SimTeam.Home);
            EaFcTheme.SetTabActive(_heatAwayBtn, _heatAwayBar, _heatTeam == SimTeam.Away);
            string teamName = _heatTeam == SimTeam.Away ? _c.AwayShort : _c.HomeShort;
            _heatTeamLabel.text = $"{teamName} ATTACKING DIRECTION  >>>";

            var map = s.Stats.GetHeatmap(_heatTeam);
            for (int i = 0; i < _heatCells.Length && i < map.Length; i++)
            {
                float v = Mathf.Clamp01(map[i]);
                Color c;
                if (v < 0.05f) c = new Color(0.05f, 0.14f, 0.09f, 0.18f);
                else if (v < 0.35f) c = Color.Lerp(new Color(0.0f, 0.45f, 0.65f, 0.35f), EaFcTheme.AccentCyan, (v - 0.05f) / 0.30f);
                else if (v < 0.70f) c = Color.Lerp(EaFcTheme.AccentCyan, EaFcTheme.AccentVolt, (v - 0.35f) / 0.35f);
                else c = Color.Lerp(EaFcTheme.AccentVolt, EaFcTheme.AccentCrimson, (v - 0.70f) / 0.30f);
                c.a = Mathf.Lerp(0.18f, 0.88f, Mathf.Sqrt(v));
                _heatCells[i].color = c;
            }
        }

        // ------------------------------------------------------------------ Replay Bar

        private void BuildReplayBar()
        {
            _replayRoot = EaFcTheme.MakeRect(_root, "ReplayControlBar", new Vector2(0.5f, 0f), new Vector2(0.5f, 0f),
                new Vector2(0.5f, 0f), new Vector2(0f, 18f), new Vector2(720f, 64f));
            EaFcTheme.AddGlassCard(_replayRoot, "Card", EaFcTheme.PanelDark, EaFcTheme.AccentCyan, true);

            _replayPlayBtn = EaFcTheme.AddAccentButton(EaFcTheme.MakeRect(_replayRoot, "PlayPause", new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(14f, 0f), new Vector2(110f, 38f)),
                "Btn", "PAUSE", 12.5f, () => _dir.InstantReplayBridge?.TogglePlayPause?.Invoke());
            _replayPlayLabel = _replayPlayBtn.GetComponentInChildren<TextMeshProUGUI>();

            var spdBtn = EaFcTheme.AddButton(EaFcTheme.MakeRect(_replayRoot, "Speed", new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(132f, 0f), new Vector2(96f, 38f)),
                "Btn", "0.50x", 12.5f, EaFcTheme.PanelMid, EaFcTheme.PanelElevated, EaFcTheme.AccentCyan, EaFcTheme.TextPrimary, () => _dir.InstantReplayBridge?.CycleSpeed?.Invoke(), true);
            _replaySpeedLabel = spdBtn.GetComponentInChildren<TextMeshProUGUI>();

            var angBtn = EaFcTheme.AddButton(EaFcTheme.MakeRect(_replayRoot, "Angle", new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(236f, 0f), new Vector2(150f, 38f)),
                "Btn", "BROADCAST", 11.5f, EaFcTheme.PanelMid, EaFcTheme.PanelElevated, EaFcTheme.AccentCyan, EaFcTheme.TextPrimary, () => _dir.InstantReplayBridge?.CycleAngle?.Invoke(), true);
            _replayAngleLabel = angBtn.GetComponentInChildren<TextMeshProUGUI>();

            // Timeline scrub track
            var track = EaFcTheme.AddRectImage(_replayRoot, "ProgressTrack", new Vector2(0f, 0.5f), new Vector2(1f, 0.5f),
                new Vector2(0f, 0.5f), new Vector2(398f, 0f), new Vector2(-536f, 10f), new Color(1f, 1f, 1f, 0.16f), EaFcTheme.RoundedFillSprite);
            var fill = EaFcTheme.AddImage(track.rectTransform, "Fill", EaFcTheme.AccentVolt, EaFcTheme.RoundedFillSprite);
            _replayProgressFill = fill.rectTransform;
            _replayProgressFill.anchorMin = Vector2.zero;
            _replayProgressFill.anchorMax = new Vector2(0.5f, 1f);
            _replayProgressFill.offsetMin = _replayProgressFill.offsetMax = Vector2.zero;

            _replayExitBtn = EaFcTheme.AddButton(EaFcTheme.MakeRect(_replayRoot, "Exit", new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(-14f, 0f), new Vector2(114f, 38f)),
                "Btn", "EXIT REPLAY", 12f, new Color(0.22f, 0.06f, 0.09f), EaFcTheme.AccentCrimson, Color.white, Color.white, () => _dir.InstantReplayBridge?.StopReplay?.Invoke(), true, "back");

            _replayRoot.gameObject.SetActive(false);
        }

        private void RefreshReplayBar()
        {
            var b = _dir.InstantReplayBridge;
            if (b == null) return;
            bool paused = b.IsPaused != null && b.IsPaused();
            _replayPlayLabel.text = paused ? "PLAY" : "PAUSE";
            float spd = b.GetPlaybackSpeed != null ? b.GetPlaybackSpeed() : 0.5f;
            _replaySpeedLabel.text = $"{spd:0.00}x";
            string ang = b.GetAngleName != null ? b.GetAngleName() : "BroadcastSlowMo";
            _replayAngleLabel.text = EaFcTheme.FormatCameraAngle(ang);
            float prog = b.GetNormalizedTime != null ? Mathf.Clamp01(b.GetNormalizedTime()) : 0f;
            _replayProgressFill.anchorMax = new Vector2(prog, 1f);
        }

        // ------------------------------------------------------------------ Shared UI Helpers

        private static StatBarPair BuildComparisonBar(RectTransform parent, string title, float y, float width, bool compact = false)
        {
            var p = new StatBarPair();
            float rowH = compact ? 26f : 42f;
            var row = EaFcTheme.MakeRect(parent, "Stat_" + title, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f),
                new Vector2(0.5f, 1f), new Vector2(0f, y), new Vector2(width, rowH));

            float topY = compact ? 13f : 22f;
            p.Left = EaFcTheme.AddText(EaFcTheme.MakeRect(row, "L", new Vector2(0f, 1f), new Vector2(0.28f, 1f), new Vector2(0f, 1f), Vector2.zero, new Vector2(0f, topY)),
                "T", "0", compact ? 11f : 13.5f, FontStyles.Bold, EaFcTheme.TextPrimary, TextAlignmentOptions.MidlineLeft);
            p.Center = EaFcTheme.AddText(EaFcTheme.MakeRect(row, "C", new Vector2(0.28f, 1f), new Vector2(0.72f, 1f), new Vector2(0.5f, 1f), Vector2.zero, new Vector2(0f, topY)),
                "T", title, compact ? 10.5f : 12f, FontStyles.Bold, EaFcTheme.TextSecondary, TextAlignmentOptions.Center);
            p.Right = EaFcTheme.AddText(EaFcTheme.MakeRect(row, "R", new Vector2(0.72f, 1f), new Vector2(1f, 1f), new Vector2(1f, 1f), Vector2.zero, new Vector2(0f, topY)),
                "T", "0", compact ? 11f : 13.5f, FontStyles.Bold, EaFcTheme.TextPrimary, TextAlignmentOptions.MidlineRight);

            float barH = compact ? 6f : 8f;
            var lTrack = EaFcTheme.AddRectImage(row, "LTrack", new Vector2(0f, 0f), new Vector2(0.49f, 0f), new Vector2(0f, 0f), Vector2.zero, new Vector2(0f, barH), new Color(1f, 1f, 1f, 0.1f));
            p.LeftImg = EaFcTheme.AddImage(lTrack.rectTransform, "Fill", EaFcTheme.AccentVolt);
            p.LeftFill = p.LeftImg.rectTransform;
            p.LeftFill.anchorMin = new Vector2(0.5f, 0f);
            p.LeftFill.anchorMax = new Vector2(1f, 1f);
            p.LeftFill.offsetMin = p.LeftFill.offsetMax = Vector2.zero;

            var rTrack = EaFcTheme.AddRectImage(row, "RTrack", new Vector2(0.51f, 0f), new Vector2(1f, 0f), new Vector2(1f, 0f), Vector2.zero, new Vector2(0f, barH), new Color(1f, 1f, 1f, 0.1f));
            p.RightImg = EaFcTheme.AddImage(rTrack.rectTransform, "Fill", EaFcTheme.AccentCyan);
            p.RightFill = p.RightImg.rectTransform;
            p.RightFill.anchorMin = new Vector2(0f, 0f);
            p.RightFill.anchorMax = new Vector2(0.5f, 1f);
            p.RightFill.offsetMin = p.RightFill.offsetMax = Vector2.zero;

            return p;
        }

        private static void SetComparison(in StatBarPair bar, string leftText, string rightText, float lv, float rv, Color lc, Color rc)
        {
            bar.Left.text = leftText;
            bar.Right.text = rightText;
            float sum = lv + rv;
            float lf = sum > 1e-4f ? Mathf.Clamp01(lv / sum) : 0.5f;
            float rf = sum > 1e-4f ? Mathf.Clamp01(rv / sum) : 0.5f;
            bar.LeftFill.anchorMin = new Vector2(1f - lf, 0f);
            bar.LeftFill.anchorMax = new Vector2(1f, 1f);
            bar.RightFill.anchorMin = new Vector2(0f, 0f);
            bar.RightFill.anchorMax = new Vector2(rf, 1f);
            bar.LeftImg.color = lc.grayscale < 0.25f ? EaFcTheme.AccentVolt : lc;
            bar.RightImg.color = rc.grayscale < 0.25f ? EaFcTheme.AccentCyan : rc;
        }

        private void UpdateCrest(RosterClub club, Color primaryOverride, Image img, TextMeshProUGUI init, ref Texture2D tex, string texName)
        {
            EaFcTheme.ResolveCrestColors(club, primaryOverride, out var primary, out var secondary);
            if (tex == null)
                tex = new Texture2D(64, 64, TextureFormat.RGBA32, false) { name = texName, wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
            EaFcTheme.FillCrestTexture(tex, club != null ? club.ShortName : "FC", primary, secondary);
            if (img.sprite == null)
                img.sprite = Sprite.Create(tex, new Rect(0, 0, 64, 64), new Vector2(0.5f, 0.5f), 100f);
            init.text = ClubCrest.Initials(club != null ? club.Name : "Club");
            init.color = primary.grayscale > 0.62f ? EaFcTheme.TextDark : Color.white;
        }

        private string PlayerName(int id)
        {
            if (_c != null && _c.Names != null && id >= 0 && id < _c.Names.Length && !string.IsNullOrEmpty(_c.Names[id]))
                return _c.Names[id];
            return "Player " + (id >= 0 ? (id % 11 + 1).ToString() : "?");
        }
    }
}
