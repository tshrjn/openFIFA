using System;
using OpenFifa.Core;
using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace OpenFifa.Gameplay.SinglePlayer.UI
{
    /// <summary>
    /// Broadcast TV lower-thirds and live event overlays:
    /// 1) Pre-match Matchday Intro lower-third (3s skippable: stadium, weather, Home XI vs Away XI formations).
    /// 2) Animated GOAL! broadcast splash + lower-third (club crest, scorer # & name, minute, assist, shot type, xG).
    /// 3) Yellow / Red card lower-thirds.
    /// 4) D-Pad Quick Tactics transient toast + active Offside Trap indicator.
    /// 5) Replay broadcast bug + diagonal wipe transition.
    /// Non-interactive ScreenSpaceOverlay canvas so ExternalDisplayManager routes it to external monitors cleanly.
    /// </summary>
    public sealed class EaFcBroadcastOverlays
    {
        private readonly SinglePlayerMatchController _c;
        private readonly RectTransform _root;
        private SinglePlayerHudCanvas _hud;
        private SinglePlayerHudCanvas Hud => _hud != null ? _hud : _hud = _c.GetComponent<SinglePlayerHudCanvas>();

        /// <summary>Space between the scorebug (or the advantage pill under it) and the goal splash / tactic toast.</summary>
        public const float BelowScorebugGap = 11f;
        private const float BelowScorebugTop = SinglePlayerHudCanvas.ScorebugBottom + BelowScorebugGap;

        // Matchday intro
        private RectTransform _introPlate;
        private CanvasGroup _introGroup;
        private TextMeshProUGUI _introTop, _introHomeName, _introHomeForm, _introAwayName, _introAwayForm, _introVsMeta;
        private Image _introHomeCrest, _introAwayCrest;
        private TextMeshProUGUI _introHomeInit, _introAwayInit;
        private Texture2D _introHomeTex, _introAwayTex;
        private float _introTimer;
        private bool _introActive;

        // Goal splash + lower-third
        private RectTransform _goalBanner, _goalLower;
        private CanvasGroup _goalBannerGroup, _goalLowerGroup;
        private Image _goalAccent, _goalCrest, _goalTeamChip;
        private TextMeshProUGUI _goalCrestInit, _goalTitle, _goalScorer, _goalMeta, _goalMinute, _goalNumber;
        private Texture2D _goalCrestTex;
        private float _goalTimer;
        private const float GoalDuration = 3.2f;

        // Card lower-third
        private RectTransform _cardPlate;
        private CanvasGroup _cardGroup;
        private Image _cardGraphic, _cardAccent;
        private TextMeshProUGUI _cardTitle, _cardPlayer, _cardSub;
        private float _cardTimer;
        private const float CardDuration = 2.8f;

        // Quick tactic toast
        private RectTransform _tacticPlate;
        private CanvasGroup _tacticGroup;
        private Image _tacticAccent;
        private TextMeshProUGUI _tacticText, _tacticSub;
        private string _lastToastShown;

        // Replay broadcast bug + diagonal wipe
        private RectTransform _replayBug, _wipePanel;
        private CanvasGroup _replayBugGroup, _wipeGroup;
        private TextMeshProUGUI _replayBugText, _replayAngleText;
        private float _wipeTimer;
        private bool _wasReplayActive;

        // Track last observed shot per team (0=Home, 1=Away) for Shot Type readout on Goal
        private readonly IntentAction[] _lastShotAction = new IntentAction[2];
        private readonly KickStyle[] _lastShotStyle = new KickStyle[2];
        private SinglePlayerMatchSession _session;
        private int _lastGoalCount, _lastCardCount;

        public EaFcBroadcastOverlays(SinglePlayerMatchController controller, RectTransform safeRoot)
        {
            _c = controller;
            _root = safeRoot;
            BuildIntro();
            BuildGoalOverlay();
            BuildCardOverlay();
            BuildQuickTacticToast();
            BuildReplayBug();
        }

        public void Dispose()
        {
            DestroyCrest(ref _introHomeTex, _introHomeCrest);
            DestroyCrest(ref _introAwayTex, _introAwayCrest);
            DestroyCrest(ref _goalCrestTex, _goalCrest);
        }

        private static void DestroyCrest(ref Texture2D tex, Image img)
        {
            if (img != null && img.sprite != null) UnityEngine.Object.Destroy(img.sprite);
            if (tex != null) UnityEngine.Object.Destroy(tex);
            tex = null;
        }

        // ------------------------------------------------------------------ Public Triggers

        public bool HidesRadar => _introActive || _goalTimer > 0f;

        public void ClearShowcaseOverlays()
        {
            SkipIntro();
            _goalTimer = 0f;
            _cardTimer = 0f;
            if (_goalBanner != null) _goalBanner.gameObject.SetActive(false);
            if (_goalLower != null) _goalLower.gameObject.SetActive(false);
            if (_cardPlate != null) _cardPlate.gameObject.SetActive(false);
        }

        public void ShowMatchdayIntro(string weatherLabel, string timeOfDayLabel, TeamAIFormation homeForm, TeamAIFormation awayForm)
        {
            if (_introPlate == null) return;
            var home = _c.HomeClub;
            var away = _c.AwayClub;
            string stadium = home != null && !string.IsNullOrEmpty(home.StadiumName) ? home.StadiumName.ToUpperInvariant() : "OPENFOOTBALL ARENA";
            string cap = home != null && home.StadiumCapacity > 0 ? $"  •  {home.StadiumCapacity:N0} CAPACITY" : "";
            _introTop.text = $"MATCHDAY LIVE   |   {stadium}{cap}";
            _introHomeName.text = (home != null ? home.Name : "HOME FC").ToUpperInvariant();
            _introAwayName.text = (away != null ? away.Name : "AWAY FC").ToUpperInvariant();
            _introHomeForm.text = $"XI  {TeamAIFormations.Name(homeForm)}";
            _introAwayForm.text = $"XI  {TeamAIFormations.Name(awayForm)}";
            _introVsMeta.text = $"{weatherLabel.ToUpperInvariant()}  •  {timeOfDayLabel.ToUpperInvariant()}";

            UpdateCrestImage(home, _c.HomeColour, _introHomeCrest, _introHomeInit, ref _introHomeTex, "IntroHomeCrest");
            UpdateCrestImage(away, _c.AwayColour, _introAwayCrest, _introAwayInit, ref _introAwayTex, "IntroAwayCrest");

            _introActive = true;
            _introTimer = 3.2f;
            _introPlate.gameObject.SetActive(true);
            _introGroup.alpha = 0f;
        }

        public void SkipIntro()
        {
            _introActive = false;
            _introTimer = 0f;
            if (_introPlate != null) _introPlate.gameObject.SetActive(false);
        }

        public void ShowGoalSplash(SimTeam team, int scorerId, int assistId, int minute, int addedMin,
            bool ownGoal, float xg, float shotSpeedMs, IntentAction shotAction, KickStyle shotStyle,
            RestartType restart = RestartType.None, bool isHeader = false)
        {
            var club = team == SimTeam.Away ? _c.AwayClub : _c.HomeClub;
            Color teamCol = team == SimTeam.Away ? _c.AwayColour : _c.HomeColour;
            teamCol = new Color(teamCol.r, teamCol.g, teamCol.b, 1f);
            string teamShort = team == SimTeam.Away ? _c.AwayShort : _c.HomeShort;

            string scorerName = PlayerName(scorerId, "SCORER");
            int num = PlayerNumber(scorerId);
            string assistName = assistId >= 0 ? PlayerName(assistId, null) : null;

            _goalAccent.color = teamCol;
            _goalTeamChip.color = teamCol;
            _goalNumber.text = num > 0 ? num.ToString() : string.Empty;
            _goalNumber.color = teamCol.grayscale > 0.62f ? EaFcTheme.TextDark : Color.white;
            UpdateCrestImage(club, teamCol, _goalCrest, _goalCrestInit, ref _goalCrestTex, "GoalCrest");

            _goalTitle.text = ownGoal ? "OWN GOAL" : "GOAL!";
            _goalScorer.text = $"{scorerName.ToUpperInvariant()}   <color=#9BA8BF>({teamShort})</color>";
            _goalMinute.text = addedMin > 0 ? $"{minute}+{addedMin}'" : $"{minute}'";

            string styleStr = DescribeShotType(shotAction, shotStyle, ownGoal, restart, isHeader);
            string xgStr = xg > 0.005f ? (xg < 0.08f ? $"   •   {xg:F2} xG • CLINICAL" : $"   •   {xg:F2} xG") : string.Empty;
            float kmh = shotSpeedMs * 3.6f;
            string spdStr = kmh >= 40f ? $" • {Mathf.RoundToInt(kmh)} KM/H" : string.Empty;
            string assistStr = !string.IsNullOrEmpty(assistName) ? $"ASSIST: {assistName.ToUpperInvariant()}   •   " : string.Empty;
            _goalMeta.text = $"{assistStr}{styleStr}{xgStr}{spdStr}";

            _goalTimer = GoalDuration;
            _goalBanner.gameObject.SetActive(true);
            _goalLower.gameObject.SetActive(true);
        }

        public void ShowCardPlate(SimTeam team, int playerId, int minute, int addedMin, bool isRed, bool secondYellow)
        {
            Color cardCol = isRed ? EaFcTheme.AccentCrimson : EaFcTheme.AccentAmber;
            _cardGraphic.color = cardCol;
            _cardAccent.color = cardCol;

            string pName = PlayerName(playerId, "PLAYER");
            int num = PlayerNumber(playerId);
            string teamShort = team == SimTeam.Away ? _c.AwayShort : _c.HomeShort;
            string minText = addedMin > 0 ? $"{minute}+{addedMin}'" : $"{minute}'";

            _cardTitle.text = isRed ? (secondYellow ? "SECOND YELLOW — SENT OFF" : "RED CARD — SENT OFF") : "YELLOW CARD";
            _cardTitle.color = cardCol;
            _cardPlayer.text = $"#{num}  {pName.ToUpperInvariant()}";
            _cardSub.text = $"{teamShort}  •  {minText}";

            _cardTimer = CardDuration;
            _cardPlate.gameObject.SetActive(true);
        }

        public void TriggerDiagonalWipe()
        {
            _wipeTimer = 0.45f;
            if (_wipePanel != null) _wipePanel.gameObject.SetActive(true);
        }

        public void SetReplayOverlay(bool active, string angleName, float speed)
        {
            if (active != _wasReplayActive)
            {
                _wasReplayActive = active;
                TriggerDiagonalWipe();
            }
            if (_replayBug == null) return;
            _replayBug.gameObject.SetActive(active);
            if (active)
            {
                _replayBugGroup.alpha = 1f;
                string angle = EaFcTheme.FormatCameraAngle(angleName);
                _replayAngleText.text = $"{angle}  •  {speed:0.00}x";
            }
        }

        // ------------------------------------------------------------------ Frame Update

        public void Tick(SinglePlayerMatchSession session, EaFcScreenState screenState, EaFcInstantReplayBridge replayBridge)
        {
            float dt = (float)PresentationClock.FrameSeconds(Time.captureDeltaTime, Time.unscaledDeltaTime);

            if (!ReferenceEquals(_session, session))
            {
                _session = session;
                _lastGoalCount = session != null ? session.Stats.GoalTimeline.Count : 0;
                _lastCardCount = session != null ? session.Stats.CardTimeline.Count : 0;
                _lastToastShown = null;
                _lastShotAction[0] = _lastShotAction[1] = IntentAction.None;
                _lastShotStyle[0] = _lastShotStyle[1] = KickStyle.Default;
                _goalTimer = _cardTimer = 0f;
            }

            if (session != null) ObserveSessionEvents(session);

            TickIntro(dt, screenState);
            TickGoal(dt, screenState);
            TickCard(dt, screenState);
            TickQuickTactic(session, screenState);
            TickReplay(replayBridge, dt);
        }

        private readonly RestartType[] _lastShotRestart = new RestartType[2];
        private readonly bool[] _lastShotHeader = new bool[2];

        private void ObserveSessionEvents(SinglePlayerMatchSession session)
        {
            var events = session.FrameEvents;
            for (int i = 0; i < events.Count; i++)
            {
                var ev = events[i];
                if (ev.Type == MatchEventType.Shot)
                {
                    int tIdx = ev.Team == SimTeam.Away ? 1 : 0;
                    _lastShotAction[tIdx] = ev.Action;
                    _lastShotStyle[tIdx] = ev.Style;
                    _lastShotRestart[tIdx] = session.Sim.State.LastKickRestart;
                    _lastShotHeader[tIdx] = ev.Detail == 1;
                }
            }

            var goals = session.Stats.GoalTimeline;
            if (goals.Count > _lastGoalCount)
            {
                var g = goals[goals.Count - 1];
                _lastGoalCount = goals.Count;
                int tIdx = g.Team == SimTeam.Away ? 1 : 0;
                ShowGoalSplash(g.Team, g.ScorerId, g.AssistId, g.Minute, g.AddedMinute, g.IsOwnGoal, g.XG, g.ShotSpeed,
                    _lastShotAction[tIdx], _lastShotStyle[tIdx], _lastShotRestart[tIdx], _lastShotHeader[tIdx]);
            }

            var cards = session.Stats.CardTimeline;
            if (cards.Count > _lastCardCount)
            {
                var c = cards[cards.Count - 1];
                _lastCardCount = cards.Count;
                bool secondYellow = false;
                if (c.IsRed && c.PlayerId >= 0 && c.PlayerId < MatchSimState.PlayerCount)
                    secondYellow = session.Sim.State.Players[c.PlayerId].YellowCards >= 2;
                ShowCardPlate(c.Team, c.PlayerId, c.Minute, c.AddedMinute, c.IsRed, secondYellow);
            }
        }

        private void TickIntro(float dt, EaFcScreenState state)
        {
            if (!_introActive || _introPlate == null) return;
            if (state != EaFcScreenState.InMatch)
            {
                _introGroup.alpha = 0f;
                return;
            }
            if (SkipPressed())
            {
                SkipIntro();
                return;
            }
            _introTimer -= dt;
            if (_introTimer <= 0f)
            {
                SkipIntro();
                return;
            }
            float elapsed = 3.2f - _introTimer;
            float fadeIn = Mathf.Clamp01(elapsed / 0.35f);
            float fadeOut = Mathf.Clamp01(_introTimer / 0.35f);
            float a = Mathf.Min(fadeIn, fadeOut);
            _introGroup.alpha = a;
            float y = Mathf.Lerp(-80f, 138f, 1f - Mathf.Pow(1f - fadeIn, 3f));
            _introPlate.anchoredPosition = new Vector2(0f, y);
        }

        /// <summary>
        /// Keeps a top-anchored plate below a HUD element (bottom edge in HUD units from the top). This canvas is not enlarged on small phones but the HUD's is
        /// (<see cref="SinglePlayerHudCanvas.Scale"/>), so at a fixed offset the plate would cover the scorebug's lower edge.
        /// </summary>
        private void PlaceBelow(RectTransform plate, float hudBottom)
        {
            float top = HudScale.OverlayOffsetBelow(hudBottom, Hud != null ? Hud.Scale : 1f, BelowScorebugGap);
            var pos = new Vector2(plate.anchoredPosition.x, -top);
            if (plate.anchoredPosition != pos) plate.anchoredPosition = pos;
        }

        private void TickGoal(float dt, EaFcScreenState state)
        {
            if (_goalBanner == null) return;
            bool inKickoffRestart = _session != null && _session.Sim.State.Phase == SimMatchPhase.AwaitingRestart
                && _session.Sim.State.PendingRestart == RestartType.KickOff;
            bool show = _goalTimer > 0f && state == EaFcScreenState.InMatch && !_wasReplayActive;
            if (_goalTimer > 0f) _goalTimer = Mathf.Max(0f, _goalTimer - dt);
            if (!show)
            {
                if (_goalBanner.gameObject.activeSelf) _goalBanner.gameObject.SetActive(false);
                if (_goalLower.gameObject.activeSelf) _goalLower.gameObject.SetActive(false);
                return;
            }
            if (inKickoffRestart && _goalBanner.gameObject.activeSelf) _goalBanner.gameObject.SetActive(false);
            float elapsed = GoalDuration - _goalTimer;
            float inEase = 1f - Mathf.Pow(1f - Mathf.Clamp01(elapsed / 0.12f), 3f);
            float outAlpha = Mathf.Clamp01(_goalTimer / 0.35f);
            float alpha = Mathf.Min(inEase, outAlpha);
            PlaceBelow(_goalBanner, SinglePlayerHudCanvas.ScorebugBottom);
            _goalBannerGroup.alpha = alpha;
            _goalLowerGroup.alpha = alpha;
            _goalBanner.localScale = new Vector3(Mathf.Lerp(0.90f, 1f, inEase), 1f, 1f);
            _goalLower.anchoredPosition = new Vector2(0f, Mathf.Lerp(-40f, 138f, inEase));
        }

        private void TickCard(float dt, EaFcScreenState state)
        {
            if (_cardPlate == null) return;
            bool show = _cardTimer > 0f && state == EaFcScreenState.InMatch;
            if (_cardTimer > 0f) _cardTimer = Mathf.Max(0f, _cardTimer - dt);
            if (!show)
            {
                if (_cardPlate.gameObject.activeSelf) _cardPlate.gameObject.SetActive(false);
                return;
            }
            float elapsed = CardDuration - _cardTimer;
            float inEase = 1f - Mathf.Pow(1f - Mathf.Clamp01(elapsed / 0.22f), 3f);
            float outAlpha = Mathf.Clamp01(_cardTimer / 0.3f);
            _cardGroup.alpha = Mathf.Min(inEase, outAlpha);
            _cardPlate.anchoredPosition = new Vector2(Mathf.Lerp(320f, -20f, inEase), -20f);
        }

        private void TickQuickTactic(SinglePlayerMatchSession session, EaFcScreenState state)
        {
            if (_tacticPlate == null) return;
            string toast = session != null && state == EaFcScreenState.InMatch ? session.QuickTacticToast : null;
            bool trap = session != null && state == EaFcScreenState.InMatch && session.OffsideTrapActive;
            if (string.IsNullOrEmpty(toast) && trap) toast = "OFFSIDE TRAP ACTIVE";

            if (string.IsNullOrEmpty(toast))
            {
                if (_tacticPlate.gameObject.activeSelf) _tacticPlate.gameObject.SetActive(false);
                _lastToastShown = null;
                return;
            }
            if (!_tacticPlate.gameObject.activeSelf) _tacticPlate.gameObject.SetActive(true);
            if (!string.Equals(toast, _lastToastShown, StringComparison.Ordinal))
            {
                _lastToastShown = toast;
                _tacticText.text = toast.ToUpperInvariant();
                _tacticSub.text = "D-PAD QUICK TACTIC";
                _tacticAccent.color = trap ? EaFcTheme.AccentCyan : EaFcTheme.AccentVolt;
            }
            PlaceBelow(_tacticPlate, Hud != null ? Hud.TopLeftBottom : SinglePlayerHudCanvas.ScorebugBottom);
            _tacticGroup.alpha = 1f;
        }

        private void TickReplay(EaFcInstantReplayBridge bridge, float dt)
        {
            bool active = bridge != null && bridge.IsActive != null && bridge.IsActive();
            if (active)
            {
                string angle = bridge.GetAngleName != null ? bridge.GetAngleName() : "REPLAY CAM";
                float spd = bridge.GetPlaybackSpeed != null ? bridge.GetPlaybackSpeed() : 0.5f;
                SetReplayOverlay(true, angle, spd);
            }
            else if (_wasReplayActive)
            {
                SetReplayOverlay(false, null, 1f);
            }

            if (_wipeTimer > 0f && _wipePanel != null)
            {
                _wipeTimer = Mathf.Max(0f, _wipeTimer - dt);
                float u = 1f - (_wipeTimer / 0.45f);
                _wipePanel.anchoredPosition = new Vector2(Mathf.Lerp(-1600f, 1600f, u), 0f);
                _wipeGroup.alpha = Mathf.Sin(u * Mathf.PI) * 0.9f;
                if (_wipeTimer <= 0f) _wipePanel.gameObject.SetActive(false);
            }
        }

        // ------------------------------------------------------------------ Builders

        private void BuildIntro()
        {
            _introPlate = EaFcTheme.MakeRect(_root, "MatchdayIntro", new Vector2(0.5f, 0f), new Vector2(0.5f, 0f),
                new Vector2(0.5f, 0f), new Vector2(0f, 138f), new Vector2(720f, 92f));
            _introGroup = _introPlate.gameObject.AddComponent<CanvasGroup>();
            EaFcTheme.AddGlassCard(_introPlate, "Card", EaFcTheme.PanelDark, EaFcTheme.BorderBright, true);

            EaFcTheme.AddRectImage(_introPlate, "TopTrim", new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f),
                Vector2.zero, new Vector2(0f, 3f), EaFcTheme.AccentVolt);

            var topBar = EaFcTheme.MakeRect(_introPlate, "TopBar", new Vector2(0f, 1f), new Vector2(1f, 1f),
                new Vector2(0.5f, 1f), new Vector2(0f, -4f), new Vector2(-24f, 24f));
            _introTop = EaFcTheme.AddText(topBar, "Title", "MATCHDAY LIVE", 11.5f, FontStyles.Bold, EaFcTheme.AccentVolt, TextAlignmentOptions.Center);

            // Home side
            _introHomeCrest = EaFcTheme.AddRectImage(_introPlate, "HomeCrest", new Vector2(0f, 0.5f), new Vector2(0f, 0.5f),
                new Vector2(0f, 0.5f), new Vector2(18f, -10f), new Vector2(44f, 44f), Color.white);
            _introHomeCrest.preserveAspect = true;
            _introHomeInit = EaFcTheme.AddText(_introHomeCrest.rectTransform, "Init", "", 13f, FontStyles.Bold, Color.white, TextAlignmentOptions.Center);

            var hText = EaFcTheme.MakeRect(_introPlate, "HomeInfo", new Vector2(0f, 0.5f), new Vector2(0f, 0.5f),
                new Vector2(0f, 0.5f), new Vector2(70f, -10f), new Vector2(210f, 48f));
            _introHomeName = EaFcTheme.AddText(hText, "Name", "HOME", 16f, FontStyles.Bold, EaFcTheme.TextPrimary, TextAlignmentOptions.TopLeft, false, true, 11f);
            _introHomeForm = EaFcTheme.AddText(hText, "Form", "4-3-3", 12.5f, FontStyles.Bold, EaFcTheme.AccentCyan, TextAlignmentOptions.BottomLeft);

            // Center VS + weather
            var vsBox = EaFcTheme.MakeRect(_introPlate, "VsMeta", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
                new Vector2(0.5f, 0.5f), new Vector2(0f, -10f), new Vector2(160f, 44f));
            var vs = EaFcTheme.AddText(vsBox, "VS", "VS", 16f, FontStyles.Bold, EaFcTheme.TextPrimary, TextAlignmentOptions.Top);
            _introVsMeta = EaFcTheme.AddText(vsBox, "Meta", "CLEAR • DAYLIGHT", 10.5f, FontStyles.Bold, EaFcTheme.TextSecondary, TextAlignmentOptions.Bottom);
            _ = vs;

            // Away side
            _introAwayCrest = EaFcTheme.AddRectImage(_introPlate, "AwayCrest", new Vector2(1f, 0.5f), new Vector2(1f, 0.5f),
                new Vector2(1f, 0.5f), new Vector2(-18f, -10f), new Vector2(44f, 44f), Color.white);
            _introAwayCrest.preserveAspect = true;
            _introAwayInit = EaFcTheme.AddText(_introAwayCrest.rectTransform, "Init", "", 13f, FontStyles.Bold, Color.white, TextAlignmentOptions.Center);

            var aText = EaFcTheme.MakeRect(_introPlate, "AwayInfo", new Vector2(1f, 0.5f), new Vector2(1f, 0.5f),
                new Vector2(1f, 0.5f), new Vector2(-70f, -10f), new Vector2(210f, 48f));
            _introAwayName = EaFcTheme.AddText(aText, "Name", "AWAY", 16f, FontStyles.Bold, EaFcTheme.TextPrimary, TextAlignmentOptions.TopRight, false, true, 11f);
            _introAwayForm = EaFcTheme.AddText(aText, "Form", "4-3-3", 12.5f, FontStyles.Bold, EaFcTheme.AccentCyan, TextAlignmentOptions.BottomRight);

            _introPlate.gameObject.SetActive(false);
        }

        private void BuildGoalOverlay()
        {
            // Top splash ribbon (subtle broadcast dark-glass styling, no arcade neon border)
            _goalBanner = EaFcTheme.MakeRect(_root, "GoalSplash", new Vector2(0.5f, 1f), new Vector2(0.5f, 1f),
                new Vector2(0.5f, 1f), new Vector2(0f, -BelowScorebugTop), new Vector2(360f, 48f));
            _goalBannerGroup = _goalBanner.gameObject.AddComponent<CanvasGroup>();
            EaFcTheme.AddGlassCard(_goalBanner, "Card", EaFcTheme.PanelDark, EaFcTheme.BorderBright, true);
            _goalTitle = EaFcTheme.AddText(_goalBanner, "GoalText", "GOAL!", 26f, FontStyles.Bold, EaFcTheme.TextPrimary, TextAlignmentOptions.Center);
            _goalBanner.gameObject.SetActive(false);

            // Lower-left scorer plate anchored cleanly in the bottom-left broadcast safe area (never covering centre scorer/ball)
            _goalLower = EaFcTheme.MakeRect(_root, "GoalLowerThird", new Vector2(0f, 0f), new Vector2(0f, 0f),
                new Vector2(0f, 0f), new Vector2(24f, 24f), new Vector2(500f, 68f));
            _goalLowerGroup = _goalLower.gameObject.AddComponent<CanvasGroup>();
            EaFcTheme.AddGlassCard(_goalLower, "Card", EaFcTheme.PanelDark, EaFcTheme.BorderBright, true);
            _goalAccent = EaFcTheme.AddRectImage(_goalLower, "Accent", new Vector2(0f, 0f), new Vector2(0f, 1f),
                new Vector2(0f, 0.5f), Vector2.zero, new Vector2(8f, 0f), EaFcTheme.AccentVolt);

            _goalCrest = EaFcTheme.AddRectImage(_goalLower, "Crest", new Vector2(0f, 0.5f), new Vector2(0f, 0.5f),
                new Vector2(0f, 0.5f), new Vector2(20f, 0f), new Vector2(48f, 48f), Color.white);
            _goalCrest.preserveAspect = true;
            _goalCrestInit = EaFcTheme.AddText(_goalCrest.rectTransform, "Init", "", 13f, FontStyles.Bold, Color.white, TextAlignmentOptions.Center);

            _goalTeamChip = EaFcTheme.AddRectImage(_goalLower, "NumChip", new Vector2(0f, 0.5f), new Vector2(0f, 0.5f),
                new Vector2(0f, 0.5f), new Vector2(78f, 10f), new Vector2(36f, 28f), EaFcTheme.AccentVolt, EaFcTheme.ChamferFillSprite);
            _goalNumber = EaFcTheme.AddText(_goalTeamChip.rectTransform, "Num", "9", 16f, FontStyles.Bold, EaFcTheme.TextDark, TextAlignmentOptions.Center);

            var scorerRect = EaFcTheme.MakeRect(_goalLower, "Scorer", new Vector2(0f, 0.5f), new Vector2(1f, 0.5f),
                new Vector2(0f, 0.5f), new Vector2(124f, 12f), new Vector2(-210f, 30f));
            _goalScorer = EaFcTheme.AddText(scorerRect, "Text", "SCORER", 20f, FontStyles.Bold, EaFcTheme.TextPrimary, TextAlignmentOptions.MidlineLeft, false, true, 12f);
            _goalScorer.richText = true;

            var metaRect = EaFcTheme.MakeRect(_goalLower, "Meta", new Vector2(0f, 0.5f), new Vector2(1f, 0.5f),
                new Vector2(0f, 0.5f), new Vector2(78f, -18f), new Vector2(-110f, 24f));
            _goalMeta = EaFcTheme.AddText(metaRect, "Text", "FINESSE • 0.42 xG", 12.5f, FontStyles.Bold, EaFcTheme.AccentCyan, TextAlignmentOptions.MidlineLeft);

            var minRect = EaFcTheme.MakeRect(_goalLower, "Minute", new Vector2(1f, 0.5f), new Vector2(1f, 0.5f),
                new Vector2(1f, 0.5f), new Vector2(-16f, 8f), new Vector2(72f, 36f));
            _goalMinute = EaFcTheme.AddText(minRect, "Min", "34'", 22f, FontStyles.Bold, EaFcTheme.AccentVolt, TextAlignmentOptions.MidlineRight);

            _goalLower.gameObject.SetActive(false);
        }

        private void BuildCardOverlay()
        {
            _cardPlate = EaFcTheme.MakeRect(_root, "CardLowerThird", new Vector2(1f, 1f), new Vector2(1f, 1f),
                new Vector2(1f, 1f), new Vector2(-20f, -20f), new Vector2(310f, 64f));
            _cardGroup = _cardPlate.gameObject.AddComponent<CanvasGroup>();
            EaFcTheme.AddGlassCard(_cardPlate, "Card", EaFcTheme.PanelDark, EaFcTheme.BorderBright, true);
            _cardAccent = EaFcTheme.AddRectImage(_cardPlate, "Accent", new Vector2(0f, 0f), new Vector2(0f, 1f),
                new Vector2(0f, 0.5f), Vector2.zero, new Vector2(6f, 0f), EaFcTheme.AccentAmber);

            _cardGraphic = EaFcTheme.AddRectImage(_cardPlate, "CardIcon", new Vector2(0f, 0.5f), new Vector2(0f, 0.5f),
                new Vector2(0f, 0.5f), new Vector2(18f, 0f), new Vector2(24f, 34f), EaFcTheme.AccentAmber, EaFcTheme.SharpCardSprite);
            _cardGraphic.rectTransform.localRotation = Quaternion.Euler(0f, 0f, -8f);

            var textCol = EaFcTheme.MakeRect(_cardPlate, "Info", new Vector2(0f, 0f), new Vector2(1f, 1f),
                new Vector2(0f, 0.5f), new Vector2(52f, 0f), new Vector2(-62f, -10f));
            _cardTitle = EaFcTheme.AddText(textCol, "Title", "YELLOW CARD", 11.5f, FontStyles.Bold, EaFcTheme.AccentAmber, TextAlignmentOptions.TopLeft);
            _cardPlayer = EaFcTheme.AddText(textCol, "Player", "#4 DEFENDER", 16f, FontStyles.Bold, EaFcTheme.TextPrimary, TextAlignmentOptions.MidlineLeft, false, true, 11f);
            _cardSub = EaFcTheme.AddText(textCol, "Sub", "HOM • 52'", 11f, FontStyles.Bold, EaFcTheme.TextSecondary, TextAlignmentOptions.BottomLeft);

            _cardPlate.gameObject.SetActive(false);
        }

        private void BuildQuickTacticToast()
        {
            _tacticPlate = EaFcTheme.MakeRect(_root, "QuickTacticToast", new Vector2(0f, 1f), new Vector2(0f, 1f),
                new Vector2(0f, 1f), new Vector2(20f, -BelowScorebugTop), new Vector2(240f, 44f));
            _tacticGroup = _tacticPlate.gameObject.AddComponent<CanvasGroup>();
            EaFcTheme.AddGlassCard(_tacticPlate, "Card", EaFcTheme.PanelDark, EaFcTheme.BorderSubtle, true);
            _tacticAccent = EaFcTheme.AddRectImage(_tacticPlate, "Accent", new Vector2(0f, 0f), new Vector2(0f, 1f),
                new Vector2(0f, 0.5f), Vector2.zero, new Vector2(5f, 0f), EaFcTheme.AccentVolt);

            var col = EaFcTheme.MakeRect(_tacticPlate, "Col", new Vector2(0f, 0f), new Vector2(1f, 1f),
                new Vector2(0f, 0.5f), new Vector2(12f, 0f), new Vector2(-18f, -6f));
            _tacticSub = EaFcTheme.AddText(col, "Sub", "D-PAD QUICK TACTIC", 9.5f, FontStyles.Bold, EaFcTheme.TextSecondary, TextAlignmentOptions.TopLeft);
            _tacticText = EaFcTheme.AddText(col, "Text", "TEAM PRESS", 14.5f, FontStyles.Bold, EaFcTheme.AccentVolt, TextAlignmentOptions.BottomLeft);

            _tacticPlate.gameObject.SetActive(false);
        }

        private void BuildReplayBug()
        {
            _replayBug = EaFcTheme.MakeRect(_root, "ReplayBroadcastBug", new Vector2(1f, 1f), new Vector2(1f, 1f),
                new Vector2(1f, 1f), new Vector2(-24f, -20f), new Vector2(286f, 52f));
            _replayBugGroup = _replayBug.gameObject.AddComponent<CanvasGroup>();
            EaFcTheme.AddGlassCard(_replayBug, "Card", EaFcTheme.PanelDark, EaFcTheme.AccentCyan, true);
            EaFcTheme.AddRectImage(_replayBug, "Slash", new Vector2(0f, 0.5f), new Vector2(0f, 0.5f),
                new Vector2(0f, 0.5f), new Vector2(12f, 0f), new Vector2(16f, 28f), EaFcTheme.AccentVolt, EaFcTheme.DiagonalSlashSprite);
            var txtCol = EaFcTheme.MakeRect(_replayBug, "Col", new Vector2(0f, 0f), new Vector2(1f, 1f),
                new Vector2(0f, 0.5f), new Vector2(36f, 0f), new Vector2(-46f, -8f));
            _replayBugText = EaFcTheme.AddText(txtCol, "Title", "OPENFOOTBALL REPLAY", 13f, FontStyles.Bold, EaFcTheme.TextPrimary, TextAlignmentOptions.TopLeft);
            _replayAngleText = EaFcTheme.AddText(txtCol, "Angle", "BROADCAST SLOW-MO • 0.50x", 11f, FontStyles.Bold, EaFcTheme.AccentCyan, TextAlignmentOptions.BottomLeft, false, true, 9f);
            _replayBug.gameObject.SetActive(false);

            // Diagonal wipe bar
            _wipePanel = EaFcTheme.MakeRect(_root, "ReplayWipe", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
                new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(380f, 900f));
            _wipeGroup = _wipePanel.gameObject.AddComponent<CanvasGroup>();
            var wImg = _wipePanel.gameObject.AddComponent<Image>();
            wImg.sprite = EaFcTheme.DiagonalSlashSprite;
            wImg.color = EaFcTheme.PanelDark;
            wImg.raycastTarget = false;
            EaFcTheme.AddRectImage(_wipePanel, "VoltEdge", new Vector2(1f, 0.5f), new Vector2(1f, 0.5f),
                new Vector2(1f, 0.5f), Vector2.zero, new Vector2(22f, 900f), EaFcTheme.AccentVolt, EaFcTheme.DiagonalSlashSprite);
            _wipePanel.gameObject.SetActive(false);
        }

        // ------------------------------------------------------------------ Helpers

        private void UpdateCrestImage(RosterClub club, Color primaryOverride, Image img, TextMeshProUGUI initText, ref Texture2D tex, string texName)
        {
            if (img == null) return;
            EaFcTheme.ResolveCrestColors(club, primaryOverride, out var primary, out var secondary);
            string shortName = club != null ? club.ShortName : "FC";
            string clubName = club != null ? club.Name : "Club";
            if (tex == null)
            {
                tex = new Texture2D(64, 64, TextureFormat.RGBA32, false)
                {
                    name = texName,
                    wrapMode = TextureWrapMode.Clamp,
                    filterMode = FilterMode.Bilinear,
                };
            }
            EaFcTheme.FillCrestTexture(tex, shortName, primary, secondary);
            if (img.sprite == null)
                img.sprite = Sprite.Create(tex, new Rect(0, 0, 64, 64), new Vector2(0.5f, 0.5f), 100f);
            if (initText != null)
            {
                initText.text = ClubCrest.Initials(clubName);
                EaFcTheme.StyleCrestInitials(initText, primary);
            }
        }

        private string PlayerName(int id, string fallback)
        {
            if (_c != null && _c.Names != null && id >= 0 && id < _c.Names.Length && !string.IsNullOrEmpty(_c.Names[id]))
                return _c.Names[id];
            return fallback;
        }

        private int PlayerNumber(int id)
        {
            if (_c != null && _c.ShirtNumbers != null && id >= 0 && id < _c.ShirtNumbers.Length && _c.ShirtNumbers[id] > 0)
                return _c.ShirtNumbers[id];
            return id >= 0 ? (id % MatchSetup.PlayersPerTeam) + 1 : 0;
        }

        private static string DescribeShotType(IntentAction action, KickStyle style, bool ownGoal,
            RestartType restart = RestartType.None, bool isHeader = false)
        {
            if (ownGoal) return "OWN GOAL";
            if (restart == RestartType.Penalty) return "PENALTY";
            if (restart == RestartType.DirectFreeKick || restart == RestartType.IndirectFreeKick) return "FREE KICK";
            if (isHeader) return "HEADER";
            switch (style)
            {
                case KickStyle.PowerShot: return "POWER SHOT";
                case KickStyle.Trivela: return "TRIVELA";
                case KickStyle.Knuckle: return "KNUCKLEBALL";
                case KickStyle.Chip: return "CHIP SHOT";
                case KickStyle.Low: return "LOW DRIVEN";
            }
            switch (action)
            {
                case IntentAction.FinesseShot: return "FINESSE SHOT";
                case IntentAction.DrivenShot: return "DRIVEN SHOT";
                default: return "OPEN PLAY";
            }
        }

        private static bool SkipPressed()
        {
            var kb = Keyboard.current;
            if (kb != null && (kb.enterKey.wasPressedThisFrame || kb.spaceKey.wasPressedThisFrame)) return true;
            var pad = Gamepad.current;
            return pad != null && pad.buttonSouth.wasPressedThisFrame;
        }
    }
}
