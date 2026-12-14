using System;
using System.Collections.Generic;
using OpenFifa.Core;
using UnityEngine;
using UnityEngine.InputSystem;

namespace OpenFifa.Gameplay.SinglePlayer
{
    /// <summary>
    /// Directs automatic 2-angle slow-motion goal replays and Pause-menu / hotkey Instant Replay playback on top of
    /// <see cref="MatchReplayBuffer"/> and <see cref="ReplayCameraAngles"/>.
    /// Runs after <see cref="PlayerAnimationDriver"/> (100) and before <see cref="SinglePlayerCamera"/> (200).
    /// </summary>
    [DefaultExecutionOrder(150)]
    public sealed class MatchReplayDirector : MonoBehaviour
    {
        public const float DefaultGoalCelebrationDelaySeconds = 1.85f;
        public const float AutoBroadcastSpeed = 0.40f;
        public const float AutoBehindGoalSpeed = 0.35f;
        public const float ManualReplayWindowSeconds = 4.5f;

        private static readonly ReplayCameraMode[] AllCameraModes =
        {
            ReplayCameraMode.BroadcastSlowMo,
            ReplayCameraMode.BehindGoalLow,
            ReplayCameraMode.ReverseGoalLine,
            ReplayCameraMode.HeroOrbit,
        };

        private static readonly string[] CameraModeLabels =
        {
            "Broadcast",
            "Behind Goal",
            "Goal Line",
            "Player Orbit",
        };

        [Header("Auto Goal Replay")]
        public bool AutoGoalReplayEnabled = true;
        public float GoalCelebrationDelaySeconds = DefaultGoalCelebrationDelaySeconds;
        public bool ShowReplayHud = true;

        private SinglePlayerMatchController _mc;
        private SinglePlayerCamera _cam;
        private StadiumLayout _layout;

        private ReplayTickFrame _sampledFrame = ReplayTickFrame.Create();
        private readonly List<ReplayHighlightClip> _bookmarksScratch = new List<ReplayHighlightClip>(MatchReplayBuffer.MaxBookmarks);
        private readonly ReplayPlayerAnimSource[] _replayAnimSources = new ReplayPlayerAnimSource[MatchSimState.PlayerCount];
        private readonly PlayerAnimationDriver[] _drivers = new PlayerAnimationDriver[MatchSimState.PlayerCount];
        private readonly IPlayerAnimSource[] _savedSources = new IPlayerAnimSource[MatchSimState.PlayerCount];
        private readonly bool[] _savedHalted = new bool[MatchSimState.PlayerCount];
        private readonly bool[] _savedFreezePose = new bool[MatchSimState.PlayerCount];

        private bool _wasCapture;
        private int _lastSeenGoalBookmarkId = -1;
        private bool _pendingGoalReplay;
        private ReplayHighlightClip _pendingGoalClip;
        private float _pendingTimer;
        private int _autoGoalCounter;

        private bool _savedMcFrozen;
        private bool _hasCameraPose;
        private ReplayCameraPose _currentCameraPose;
        private float _angleCutTime;
        private ReplayCameraMode _secondAutoMode = ReplayCameraMode.BehindGoalLow;
        private int _focusPlayerId = -1;
        private int _replayActionCounter = 1;
        private readonly OffsideSkipGate _skipGate = new OffsideSkipGate(0.25f);
        private float _skipHoldGuard;
        private float _scrubSliderValue;

        public bool IsReplaying { get; private set; }
        public bool IsManualReplay { get; private set; }
        public bool IsPaused { get; private set; }
        public float PlaybackSpeed { get; private set; } = 0.5f;
        public float ClipStartTime { get; private set; }
        public float ClipEndTime { get; private set; }
        public float ReplayTime { get; private set; }
        public ReplayCameraMode ActiveCameraMode { get; private set; } = ReplayCameraMode.BroadcastSlowMo;
        public int ActiveAngleIndex => (int)ActiveCameraMode;
        public bool AutoSecondAngleActive { get; private set; }

        public float NormalizedTime
        {
            get
            {
                float span = ClipEndTime - ClipStartTime;
                return span > 1e-4f ? Mathf.Clamp01((ReplayTime - ClipStartTime) / span) : 0f;
            }
        }

        public bool HasPlayableBuffer =>
            _mc != null && _mc.Session != null && _mc.Session.ReplayBuffer != null && _mc.Session.ReplayBuffer.Count > 1;

        public event Action<bool> ReplayStateChanged;

        private void Awake()
        {
            _wasCapture = HasCommandLineArg("-spCapture");
            if (_wasCapture)
            {
                AutoGoalReplayEnabled = false;
                ShowReplayHud = false;
            }
            for (int i = 0; i < _replayAnimSources.Length; i++)
                _replayAnimSources[i] = new ReplayPlayerAnimSource();
        }

        private void OnDestroy()
        {
            if (IsReplaying) StopReplay();
        }

        public void Bind(SinglePlayerMatchController mc, SinglePlayerCamera cam)
        {
            _mc = mc;
            _cam = cam;
        }

        private void ResolveReferences()
        {
            if (_mc == null) _mc = GetComponent<SinglePlayerMatchController>() ?? FindFirstObjectByType<SinglePlayerMatchController>();
            if (_cam == null && _mc != null) _cam = _mc.BroadcastCamera;
            if (_cam == null) _cam = FindFirstObjectByType<SinglePlayerCamera>();
            if (_layout == null && _mc != null && _mc.Session != null)
                _layout = StadiumLayout.Create(_mc.Session.Sim.Config.Pitch);
        }

        private void Update()
        {
            ResolveReferences();
            if (_mc == null || _mc.Session == null) return;

            var kb = Keyboard.current;
            float dt = (float)PresentationClock.FrameSeconds(Time.captureDeltaTime, Time.unscaledDeltaTime);

            if (!IsReplaying)
            {
                PollGoalAutoTrigger(dt);
                if (!_wasCapture && kb != null && kb.f9Key.wasPressedThisFrame && _mc.Started && HasPlayableBuffer)
                    StartManualReplay();
                return;
            }

            if (IsManualReplay)
                HandleManualInput(kb);
            else
                HandleAutoGoalInput(kb, dt);

            if (!IsReplaying) return;

            if (!IsPaused)
            {
                ReplayTime += dt * PlaybackSpeed;
                if (!IsManualReplay)
                {
                    if (!AutoSecondAngleActive && ReplayTime >= _angleCutTime)
                    {
                        AutoSecondAngleActive = true;
                        ActiveCameraMode = _secondAutoMode;
                        PlaybackSpeed = AutoBehindGoalSpeed;
                        _hasCameraPose = false; // sharp director cut to 2nd angle
                    }
                    if (ReplayTime >= ClipEndTime)
                    {
                        StopReplay();
                        return;
                    }
                }
                else
                {
                    if (ReplayTime >= ClipEndTime)
                        ReplayTime = ClipStartTime;
                }
            }

            ApplyFrameAtCurrentTime(dt);
        }

        private void LateUpdate()
        {
            if (!IsReplaying || _mc == null || _mc.Session == null) return;
            float dt = (float)PresentationClock.FrameSeconds(Time.captureDeltaTime, Time.unscaledDeltaTime);
            ApplyVisualsAndCameraPose(dt);
        }

        private void PollGoalAutoTrigger(float dt)
        {
            var buf = _mc.Session.ReplayBuffer;
            if (buf == null || buf.Count < 2) return;

            if (AutoGoalReplayEnabled && !_wasCapture && buf.TryGetLatestBookmark(out var latest))
            {
                if (latest.Kind == ReplayHighlightKind.Goal && latest.Id != _lastSeenGoalBookmarkId)
                {
                    _lastSeenGoalBookmarkId = latest.Id;
                    _pendingGoalReplay = true;
                    _pendingGoalClip = latest;
                    _pendingTimer = Mathf.Max(0.25f, GoalCelebrationDelaySeconds);
                    _skipHoldGuard = 0.35f;
                }
            }

            if (!_pendingGoalReplay) return;

            // If play already restarted (or user skipped celebration), cancel auto goal replay cleanly.
            if (_mc.Session.Sim.Phase == SimMatchPhase.InPlay || _mc.Session.Paused)
            {
                _pendingGoalReplay = false;
                return;
            }

            _skipHoldGuard = Mathf.Max(0f, _skipHoldGuard - dt);
            if (_skipHoldGuard <= 0f && OffsidePresentation.SkipControlsDown() != 0UL)
            {
                _pendingGoalReplay = false;
                return;
            }

            _pendingTimer -= dt;
            if (_pendingTimer <= 0f)
            {
                _pendingGoalReplay = false;
                BeginReplayClip(_pendingGoalClip, manual: false);
            }
        }

        /// <summary>Triggers an automatic 2-angle slow-mo replay of the latest Goal bookmark (or recent window).</summary>
        public bool StartGoalReplay()
        {
            ResolveReferences();
            if (!HasPlayableBuffer) return false;

            var buf = _mc.Session.ReplayBuffer;
            buf.GetPlayableBookmarks(_bookmarksScratch);
            for (int i = _bookmarksScratch.Count - 1; i >= 0; i--)
            {
                if (_bookmarksScratch[i].Kind == ReplayHighlightKind.Goal)
                    return BeginReplayClip(_bookmarksScratch[i], manual: false);
            }
            if (buf.TryGetLatestBookmark(out var clip))
                return BeginReplayClip(clip, manual: false);

            return BeginFallbackWindow(manual: false);
        }

        /// <summary>Opens interactive Pause-menu / Instant Replay playback over the buffered highlights/recent seconds.</summary>
        public bool StartManualReplay()
        {
            ResolveReferences();
            if (!HasPlayableBuffer) return false;
            _pendingGoalReplay = false;

            var buf = _mc.Session.ReplayBuffer;
            buf.GetPlayableBookmarks(_bookmarksScratch);
            if (_bookmarksScratch.Count > 0)
            {
                // Prefer Goal bookmark if present, else highest importance / latest playable bookmark.
                ReplayHighlightClip best = _bookmarksScratch[_bookmarksScratch.Count - 1];
                for (int i = _bookmarksScratch.Count - 1; i >= 0; i--)
                {
                    if (_bookmarksScratch[i].Kind == ReplayHighlightKind.Goal)
                    {
                        best = _bookmarksScratch[i];
                        break;
                    }
                    if (_bookmarksScratch[i].Importance > best.Importance)
                        best = _bookmarksScratch[i];
                }
                return BeginReplayClip(best, manual: true);
            }

            return BeginFallbackWindow(manual: true);
        }

        private bool BeginFallbackWindow(bool manual)
        {
            var buf = _mc.Session.ReplayBuffer;
            float end = buf.LatestTime;
            float start = Mathf.Max(buf.EarliestTime, end - ManualReplayWindowSeconds);
            if (end - start <= 0.1f) return false;

            var synthetic = new ReplayHighlightClip
            {
                Kind = ReplayHighlightKind.Save,
                StartTime = start,
                EventTime = Mathf.Lerp(start, end, 0.7f),
                EndTime = end,
                PrimaryPlayerId = -1,
            };
            return BeginReplayClip(synthetic, manual);
        }

        private bool BeginReplayClip(in ReplayHighlightClip clip, bool manual)
        {
            var buf = _mc.Session.ReplayBuffer;
            if (buf == null || buf.Count < 2) return false;

            float minT = buf.EarliestTime;
            float maxT = buf.LatestTime;
            float start = Mathf.Clamp(Mathf.Max(minT, clip.StartTime), minT, maxT);
            float end = Mathf.Clamp(Mathf.Min(maxT, clip.EndTime), minT, maxT);
            if (end - start < 0.75f)
            {
                start = minT;
                end = maxT;
            }
            if (end - start <= 0.05f) return false;

            if (IsReplaying) RestoreDrivers();

            IsReplaying = true;
            IsManualReplay = manual;
            IsPaused = false;
            ClipStartTime = start;
            ClipEndTime = end;
            ReplayTime = start;
            _focusPlayerId = clip.PrimaryPlayerId;
            _hasCameraPose = false;
            AutoSecondAngleActive = false;

            if (manual)
            {
                ActiveCameraMode = ReplayCameraMode.BroadcastSlowMo;
                PlaybackSpeed = 0.5f;
            }
            else
            {
                ActiveCameraMode = ReplayCameraMode.BroadcastSlowMo;
                PlaybackSpeed = AutoBroadcastSpeed;
                _autoGoalCounter++;
                _secondAutoMode = (_autoGoalCounter & 1) == 1
                    ? ReplayCameraMode.BehindGoalLow
                    : ReplayCameraMode.ReverseGoalLine;
                float span = end - start;
                _angleCutTime = Mathf.Clamp(clip.EventTime - 0.85f, start + span * 0.38f, end - Mathf.Min(0.55f, span * 0.25f));
                _skipGate.Begin(OffsidePresentation.SkipControlsDown());
            }

            _savedMcFrozen = _mc.Frozen;
            _mc.Frozen = true;
            if (_cam != null && _cam.GoalCameraActive)
                _cam.SkipGoalCamera();

            AttachReplayDrivers();
            ApplyFrameAtCurrentTime(0f);
            ApplyVisualsAndCameraPose(0f);
            ReplayStateChanged?.Invoke(true);
            return true;
        }

        public void StopReplay()
        {
            if (!IsReplaying) return;

            IsReplaying = false;
            IsManualReplay = false;
            IsPaused = false;
            AutoSecondAngleActive = false;
            _hasCameraPose = false;

            RestoreDrivers();
            if (_cam != null)
            {
                _cam.ClearCustomOverridePose();
                _cam.ResumeFollow();
            }
            if (_mc != null)
            {
                _mc.Frozen = _savedMcFrozen;
                _mc.SyncVisuals();
            }

            ReplayStateChanged?.Invoke(false);
        }

        public void TogglePlayPause()
        {
            if (!IsReplaying) return;
            IsPaused = !IsPaused;
            UpdateDriverFreezeFlags();
        }

        public void SetPlaybackSpeed(float speed)
        {
            PlaybackSpeed = Mathf.Clamp(speed, 0.1f, 2.0f);
        }

        public void ScrubNormalized(float normalized)
        {
            if (!IsReplaying) return;
            ReplayTime = Mathf.Lerp(ClipStartTime, ClipEndTime, Mathf.Clamp01(normalized));
            ApplyFrameAtCurrentTime(0f);
            ApplyVisualsAndCameraPose(0f);
        }

        public void ScrubToTime(float replayTime)
        {
            if (!IsReplaying) return;
            ReplayTime = Mathf.Clamp(replayTime, ClipStartTime, ClipEndTime);
            ApplyFrameAtCurrentTime(0f);
            ApplyVisualsAndCameraPose(0f);
        }

        public void CycleCameraAngle()
        {
            int next = ((int)ActiveCameraMode + 1) % AllCameraModes.Length;
            SetCameraAngle(AllCameraModes[next]);
        }

        public void SetCameraAngle(ReplayCameraMode mode)
        {
            if (!IsReplaying) return;
            ActiveCameraMode = mode;
            _hasCameraPose = false;
            ApplyVisualsAndCameraPose(0f);
        }

        private void HandleAutoGoalInput(Keyboard kb, float dt)
        {
            if (_skipGate.Update(OffsidePresentation.SkipControlsDown(), dt)
                || (kb != null && (kb.escapeKey.wasPressedThisFrame || kb.spaceKey.wasPressedThisFrame || kb.enterKey.wasPressedThisFrame)))
            {
                StopReplay();
            }
        }

        private void HandleManualInput(Keyboard kb)
        {
            if (kb == null) return;
            if (kb.escapeKey.wasPressedThisFrame || kb.f9Key.wasPressedThisFrame)
            {
                StopReplay();
                return;
            }
            if (kb.spaceKey.wasPressedThisFrame) TogglePlayPause();
            if (kb.cKey.wasPressedThisFrame || kb.vKey.wasPressedThisFrame) CycleCameraAngle();
            if (kb.digit1Key.wasPressedThisFrame) SetPlaybackSpeed(0.25f);
            if (kb.digit2Key.wasPressedThisFrame) SetPlaybackSpeed(0.50f);
            if (kb.digit3Key.wasPressedThisFrame) SetPlaybackSpeed(1.00f);

            float scrubDir = 0f;
            if (kb.leftArrowKey.isPressed || kb.aKey.isPressed) scrubDir -= 1f;
            if (kb.rightArrowKey.isPressed || kb.dKey.isPressed) scrubDir += 1f;
            if (Mathf.Abs(scrubDir) > 0.01f)
            {
                float step = Time.unscaledDeltaTime * 1.1f * scrubDir;
                ReplayTime = Mathf.Clamp(ReplayTime + step, ClipStartTime, ClipEndTime);
            }
        }

        private void AttachReplayDrivers()
        {
            for (int i = 0; i < MatchSimState.PlayerCount; i++)
            {
                Transform pt = _mc.PlayerTransform(i);
                var drv = pt != null ? pt.GetComponent<PlayerAnimationDriver>() : null;
                _drivers[i] = drv;
                if (drv != null)
                {
                    _savedSources[i] = drv.Source;
                    _savedHalted[i] = drv.Halted;
                    _savedFreezePose[i] = drv.FreezePose;
                    drv.Source = _replayAnimSources[i];
                    drv.Halted = false;
                    drv.FreezePose = IsPaused;
                }
                else
                {
                    _savedSources[i] = null;
                }
            }
        }

        private void UpdateDriverFreezeFlags()
        {
            for (int i = 0; i < _drivers.Length; i++)
            {
                if (_drivers[i] != null)
                    _drivers[i].FreezePose = IsPaused;
            }
        }

        private void RestoreDrivers()
        {
            for (int i = 0; i < _drivers.Length; i++)
            {
                var drv = _drivers[i];
                if (drv != null)
                {
                    if (_savedSources[i] != null) drv.Source = _savedSources[i];
                    drv.Halted = _savedHalted[i];
                    drv.FreezePose = _savedFreezePose[i];
                }
                _drivers[i] = null;
                _savedSources[i] = null;
            }
        }

        private void ApplyFrameAtCurrentTime(float dt)
        {
            var buf = _mc.Session.ReplayBuffer;
            if (buf == null || !buf.SampleFrame(ReplayTime, ref _sampledFrame)) return;

            var ballPos = new Vector3(_sampledFrame.BallPosition.X, _sampledFrame.BallPosition.Y, _sampledFrame.BallPosition.Z);
            var players = _sampledFrame.Players;
            if (players == null) return;

            for (int i = 0; i < players.Length && i < _replayAnimSources.Length; i++)
            {
                ref readonly var pf = ref players[i];
                var drv = _drivers[i];
                if (drv != null)
                    drv.FreezePose = IsPaused;
                _replayAnimSources[i].UpdateFromSnapshot(ReplayTime, in pf, ballPos, _sampledFrame.PossessionTeam, i, ref _replayActionCounter);
            }
        }

        private void ApplyVisualsAndCameraPose(float dt)
        {
            if (_mc.BallTransform != null)
            {
                float r = _mc.VisualBallRadius;
                SimVec3 bp = _sampledFrame.BallPosition;
                _mc.BallTransform.position = new Vector3(bp.X, Mathf.Max(bp.Y, r), bp.Z);

                SimVec3 w = _sampledFrame.BallSpin;
                float spinMag = Mathf.Sqrt(w.X * w.X + w.Y * w.Y + w.Z * w.Z);
                if (spinMag > 0.05f && !IsPaused)
                {
                    var axis = new Vector3(w.X, w.Y, w.Z) / spinMag;
                    float deg = spinMag * Mathf.Rad2Deg * dt * PlaybackSpeed;
                    _mc.BallTransform.rotation = Quaternion.AngleAxis(deg, axis) * _mc.BallTransform.rotation;
                }
            }

            // Ensure non-animated capsules or paused scrubbed poses match exact frame coordinates.
            var players = _sampledFrame.Players;
            if (players != null)
            {
                for (int i = 0; i < players.Length && i < MatchSimState.PlayerCount; i++)
                {
                    if (_drivers[i] != null && !IsPaused) continue;
                    Transform pt = _mc.PlayerTransform(i);
                    if (pt == null) continue;
                    ref readonly var pf = ref players[i];
                    pt.position = new Vector3(pf.Position.X, 0f, pf.Position.Z);
                    pt.rotation = Quaternion.Euler(0f, pf.Yaw * Mathf.Rad2Deg, 0f);
                }
            }

            if (_cam == null) return;

            PitchSpec pitch = _mc.Session.Sim.Config.Pitch;
            ReplayCameraPose target = ReplayCameraAngles.ComputePose(
                ActiveCameraMode, in _sampledFrame, _focusPlayerId, NormalizedTime, pitch, _layout);

            if (!_hasCameraPose || IsPaused || dt <= 0f)
            {
                _currentCameraPose = target;
                _hasCameraPose = true;
            }
            else
            {
                _currentCameraPose = ReplayCameraAngles.SmoothPose(in _currentCameraPose, in target, 0.22f, dt);
            }

            var camPos = new Vector3(_currentCameraPose.Position.X, _currentCameraPose.Position.Y, _currentCameraPose.Position.Z);
            var lookAt = new Vector3(_currentCameraPose.LookAt.X, _currentCameraPose.LookAt.Y, _currentCameraPose.LookAt.Z);
            _cam.SetCustomOverridePose(camPos, lookAt, _currentCameraPose.FieldOfView);
        }

        private void OnGUI()
        {
            if (!IsReplaying || !ShowReplayHud || _wasCapture) return;

            float sw = Screen.width;
            float sh = Screen.height;

            // Top-left EA FC broadcast replay badge
            var badgeRect = new Rect(28f, 24f, 260f, 34f);
            DrawSolidBox(badgeRect, new Color(0.05f, 0.07f, 0.12f, 0.86f));
            DrawSolidBox(new Rect(badgeRect.x, badgeRect.y, 5f, badgeRect.height), new Color(0.05f, 0.85f, 0.65f, 1f));
            string badgeTitle = IsManualReplay ? "INSTANT REPLAY" : "GOAL REPLAY";
            string angleName = CameraModeLabels[Mathf.Clamp((int)ActiveCameraMode, 0, CameraModeLabels.Length - 1)];
            GUI.Label(new Rect(badgeRect.x + 14f, badgeRect.y + 6f, badgeRect.width - 18f, 24f),
                $"{badgeTitle}  •  {PlaybackSpeed:0.00}x  •  {angleName}");

            if (!IsManualReplay)
            {
                var skipRect = new Rect(sw - 220f, sh - 52f, 192f, 30f);
                DrawSolidBox(skipRect, new Color(0.05f, 0.07f, 0.12f, 0.82f));
                if (GUI.Button(skipRect, "Skip Replay [Space / Esc]"))
                    StopReplay();
                return;
            }

            // Bottom transport bar for Manual Instant Replay
            float barW = Mathf.Min(740f, sw - 40f);
            float barH = 74f;
            var barRect = new Rect((sw - barW) * 0.5f, sh - barH - 22f, barW, barH);
            DrawSolidBox(barRect, new Color(0.05f, 0.07f, 0.12f, 0.90f));

            // Scrubber slider
            _scrubSliderValue = NormalizedTime;
            float newScrub = GUI.HorizontalSlider(new Rect(barRect.x + 16f, barRect.y + 12f, barW - 32f, 18f),
                _scrubSliderValue, 0f, 1f);
            if (Mathf.Abs(newScrub - _scrubSliderValue) > 0.002f)
            {
                IsPaused = true;
                UpdateDriverFreezeFlags();
                ScrubNormalized(newScrub);
            }

            float by = barRect.y + 36f;
            float bx = barRect.x + 16f;
            if (GUI.Button(new Rect(bx, by, 86f, 26f), IsPaused ? "Play" : "Pause"))
                TogglePlayPause();
            bx += 94f;

            if (GUI.Button(new Rect(bx, by, 54f, 26f), "0.25x")) SetPlaybackSpeed(0.25f);
            bx += 60f;
            if (GUI.Button(new Rect(bx, by, 54f, 26f), "0.5x")) SetPlaybackSpeed(0.50f);
            bx += 60f;
            if (GUI.Button(new Rect(bx, by, 54f, 26f), "1.0x")) SetPlaybackSpeed(1.00f);
            bx += 68f;

            if (GUI.Button(new Rect(bx, by, 150f, 26f), $"Angle: {angleName}"))
                CycleCameraAngle();

            if (GUI.Button(new Rect(barRect.xMax - 112f, by, 96f, 26f), "Exit [Esc]"))
                StopReplay();
        }

        private static void DrawSolidBox(Rect r, Color c)
        {
            Color prev = GUI.color;
            GUI.color = c;
            GUI.DrawTexture(r, Texture2D.whiteTexture);
            GUI.color = prev;
        }

        private static bool HasCommandLineArg(string argName)
        {
            var args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length; i++)
                if (string.Equals(args[i], argName, StringComparison.Ordinal))
                    return true;
            return false;
        }

        /// <summary>
        /// Lightweight <see cref="IPlayerAnimSource"/> driven by sampled <see cref="ReplayPlayerFrame"/> records.
        /// </summary>
        private sealed class ReplayPlayerAnimSource : IPlayerAnimSource, IPlayerAnimPossession
        {
            private float _simTime;
            private Vector3 _pos;
            private Vector3 _vel;
            private float _yaw;
            private bool _sprinting;
            private bool _outOfPossession;
            private PlayerAnimAction _action = PlayerAnimAction.None;
            private AnimActionKind _prevKind = AnimActionKind.None;

            public float SimTime => _simTime;
            public Vector3 Position => _pos;
            public Vector3 Velocity => _vel;
            public Vector3 DesiredVelocity => _vel;
            public float FacingYaw => _yaw;
            public bool IsSprinting => _sprinting;
            public PlayerAnimAction CurrentAction => _action;
            public bool OutOfPossession => _outOfPossession;

            public void UpdateFromSnapshot(float replayTime, in ReplayPlayerFrame pf, Vector3 ballPos,
                SimTeam possessionTeam, int playerId, ref int actionIdCounter)
            {
                _simTime = replayTime;
                _pos = new Vector3(pf.Position.X, 0f, pf.Position.Z);
                float sin = Mathf.Sin(pf.Yaw);
                float cos = Mathf.Cos(pf.Yaw);
                _vel = new Vector3(sin * pf.Speed, 0f, cos * pf.Speed);
                _yaw = pf.Yaw;
                _sprinting = pf.Speed > 5.8f;

                int teamIdx = playerId < 11 ? 0 : 1;
                int possIdx = possessionTeam == SimTeam.Home ? 0 : (possessionTeam == SimTeam.Away ? 1 : -1);
                _outOfPossession = possIdx >= 0 && possIdx != teamIdx;

                if (pf.ActionKind != AnimActionKind.None)
                {
                    if (pf.ActionKind != _prevKind)
                    {
                        actionIdCounter++;
                        _action = new PlayerAnimAction(actionIdCounter, pf.ActionKind, ActionSide.Right,
                            replayTime + 0.08f, ballPos, _vel.sqrMagnitude > 0.1f ? _vel.normalized : new Vector3(sin, 0f, cos));
                    }
                }
                else
                {
                    _action = PlayerAnimAction.None;
                }
                _prevKind = pf.ActionKind;
            }
        }
    }
}
