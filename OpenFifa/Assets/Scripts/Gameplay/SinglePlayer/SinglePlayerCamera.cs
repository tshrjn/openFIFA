using OpenFifa.Core;
using UnityEngine;
using UnityEngine.InputSystem;

namespace OpenFifa.Gameplay.SinglePlayer
{
    /// <summary>
    /// Side-on broadcast camera for the 11v11 sim pitch (length along Z). It sits beyond the +X touchline looking at
    /// -X, so +Z (where Home attacks in the first half) is screen-right. The yaw it reports is what the session uses to
    /// map the stick to the pitch. Extra modes exist for review stills.
    ///
    /// Broadcast framing: the camera aims at the framed point (ball, a little of the controlled player, plus a lead
    /// along the pitch from the ball's speed and towards the goal the team in possession attacks) and then pitches up
    /// so that point sits <see cref="BroadcastFraming.BallScreenFromTop"/> down the screen, which keeps the near-side
    /// grass from filling the bottom of the frame. The smoothed framing never trails the ball by more than
    /// <see cref="MaxBallOffset"/> (a hard dead-zone edge), so a fast break or a goalmouth scramble cannot leave shot.
    ///
    /// Rig (<see cref="BroadcastRig"/>): fixed height; the camera rides back towards the main stand when play is on
    /// the near side and forward when it is on the far side, and its tilt is clamped to 22-30 deg, so it never swings
    /// towards overhead on near-side play and players stay a steady size. Goals (<see cref="GoalCamera"/>): a smooth
    /// zoom-in while a shot is live near goal, and a hard cut to a low byline camera beside the goal during the pause
    /// after a goal (skippable, <see cref="SkipGoalCamera"/>), then a hard cut back with the follow eased in.
    /// Presentation only: nothing here feeds the sim except <see cref="YawRadians"/>, which stays the broadcast yaw
    /// during the goal camera.
    /// </summary>
    /// <remarks>
    /// Execution order: runs after the match controller (-50, which places the ball and sizes its visual in its own
    /// LateUpdate) and after the animation drivers (100, which move the players), so the framing reads this frame's ball
    /// and player, not last frame's.
    /// </remarks>
    [RequireComponent(typeof(Camera))]
    [DefaultExecutionOrder(200)]
    public sealed class SinglePlayerCamera : MonoBehaviour
    {
        public enum Mode
        {
            Broadcast = 0,
            Sideline = 1,
            CloseUp = 2,
            GoalArea = 3,
            TopDown = 4,
        }

        public enum BroadcastCameraPreset
        {
            BroadcastTele = 0,
            EaTele = 1,
            CoOpWide = 2,
            Dynamic = 3,
            EndToEnd = 4,
        }

        public const string CameraPresetPrefKey = "camera.preset";

        public Mode CameraMode = Mode.Broadcast;
        [Tooltip("Broadcast camera angle preset (saved/read via PlayerPrefs 'camera.preset' or cycled via F8).")]
        public BroadcastCameraPreset BroadcastPreset = BroadcastCameraPreset.EaTele;
        [Tooltip("Fixed attacking direction (+1 = +Z, -1 = -Z) used by EndToEnd preset (0 defaults to +1).")]
        public int EndToEndAttackSign = 0;
        [Tooltip("Ball, followed along the pitch.")] public Transform Ball;
        [Tooltip("Controlled player, blended in a little.")] public Transform Player;
        public float HalfWidth = 34f;
        public float HalfLength = 52.5f;
        // Broadcast ("tele") framing. New field names so values serialised by older scenes are not picked up.
        [Tooltip("Broadcast camera height (m); the stand fit may raise it.")] public float BroadcastRigHeight = BroadcastRig.DefaultHeight;
        [Tooltip("Broadcast camera depth behind the near touchline with play on the near touchline (m).")]
        public float BroadcastNearSetback = BroadcastRig.DefaultNearSetback;
        [Tooltip("Broadcast camera depth behind the near touchline with play on the far touchline (m).")]
        public float BroadcastFarSetback = BroadcastRig.DefaultFarSetback;
        [Tooltip("Broadcast vertical field of view (deg).")] public float BroadcastRigFov = BroadcastRig.DefaultFov;
        [Tooltip("Seconds of ball travel (along the pitch) the framing leads by.")] public float LeadSeconds = 0.5f;
        [Tooltip("Largest lead (m).")] public float MaxLead = 6f;
        [Tooltip("Smoothing time of the framed point (s).")] public float FollowDamping = 0.3f;
        [Tooltip("Largest distance (m) the framed point may be from the ball, along and across the pitch.")]
        public float MaxBallOffset = 9f;
        [Tooltip("Ball height on screen as a fraction from the top.")] public float BallFromTop = BroadcastFraming.BallScreenFromTop;
        /// <summary>Set each frame by the match: +1/-1 = the team in possession attacks +Z/-Z, 0 = loose ball (keeps the last lead).</summary>
        public int AttackDirection { get; set; }
        /// <summary>Live sim player array / owner / team fed from SinglePlayerMatchController for passing-lane framing bias.</summary>
        public SimPlayer[] PassingLanePlayers { get; set; }
        public int PassingLaneOwner { get; set; } = -1;
        public SimTeam PassingLaneTeam { get; set; } = SimTeam.None;
        /// <summary>Set each frame by the match: a shot is live (drives the zoom-in near goal).</summary>
        public bool ShotLive { get; set; }
        /// <summary>Set each frame by the match: +1/-1 = dead-ball pause after a goal in the +Z/-Z goal, 0 = otherwise.</summary>
        public int GoalStoppageSide { get; set; }
        /// <summary>The game is paused: the goal camera holds and its timer stops (set by the match controller).</summary>
        public bool Paused { get; set; }
        /// <summary>True while the goal camera holds the byline angle.</summary>
        public bool GoalCameraActive => _goalCam.Active;
        /// <summary>Fired when the goal camera cuts in (true) and back (false).</summary>
        public event System.Action<bool> GoalCameraChanged;
        /// <summary>Dedicated behind-the-taker penalty kick camera override (non-serialized C# properties).</summary>
        public bool PenaltyCameraActive { get; set; }
        public Vector3 PenaltySpot { get; set; }
        public int PenaltyAttackSign { get; set; } = 1;
        /// <summary>Dedicated behind-the-thrower touchline camera override framing overhead hold &amp; nearby receivers.</summary>
        public bool ThrowInCameraActive { get; set; }
        public Vector3 ThrowInSpot { get; set; }
        /// <summary>Dedicated behind-the-ball attacking direct free kick camera framing taker, 9.15 m wall, and goal.</summary>
        public bool FreeKickCameraActive { get; set; }
        public Vector3 FreeKickSpot { get; set; }
        public int FreeKickAttackSign { get; set; } = 1;
        /// <summary>Dedicated elevated corner-kick camera framing the taker, entire penalty box, aerial runners, and goal.</summary>
        public bool CornerCameraActive { get; set; }
        public Vector3 CornerSpot { get; set; }
        public int CornerAttackSign { get; set; } = 1;
        /// <summary>True while <see cref="MatchReplayDirector"/> or another cut holds an override camera pose.</summary>
        public bool HasCustomOverride { get; private set; }
        [Tooltip("Largest broadcast yaw towards a goal (deg).")] public float MaxYawDegrees = 25f;
        /// <summary>Which goal the GoalArea mode looks at (+1 = +Z).</summary>
        public int GoalSide = 1;

        private Vector3 _focus;
        private Vector3 _vel;
        private bool _snapped;
        private Vector3 _lastBall;
        private float _ballVz, _carryVx, _carryVz, _lead, _leadVel, _attackLead, _attackLeadVel, _attackSign;
        private float _sinceResume = float.MaxValue;
        private float _zoom, _zoomVel, _sinceShot = float.MaxValue;
        private readonly GoalCamera.Director _goalCam = new GoalCamera.Director();
        private float _broadcastYaw = float.NaN;
        private BroadcastFraming.BroadcastPoseSmoother _poseSmoother;
        private Vector3 _overridePos;
        private Vector3 _overrideLookAt;
        private float _overrideFov;
        private int _cachedPresetPref = -1;
        private float _prefPollTimer;
        private bool _systemsEnsured;
        private bool _netsAttached;
        private SinglePlayerMatchController _cachedController;
        private float _fittedHeightOverride = -1f;
        private BroadcastCameraPreset _fittedHeightPreset;

        private void Start()
        {
            RefreshPresetFromPrefs();
            EnsureMatchSystems();
        }

        /// <summary>Reads <c>PlayerPrefs "camera.preset"</c> when present and updates <see cref="BroadcastPreset"/>.</summary>
        public void RefreshPresetFromPrefs()
        {
            if (!PlayerPrefs.HasKey(CameraPresetPrefKey)) return;
            int stored = Mathf.Clamp(PlayerPrefs.GetInt(CameraPresetPrefKey, (int)BroadcastCameraPreset.EaTele), 0, 4);
            if (stored != _cachedPresetPref)
            {
                _cachedPresetPref = stored;
                BroadcastPreset = (BroadcastCameraPreset)stored;
            }
        }

        /// <summary>Selects a broadcast camera preset and optionally writes <c>PlayerPrefs "camera.preset"</c>.</summary>
        public void SetBroadcastPreset(BroadcastCameraPreset preset, bool savePreference = true)
        {
            if (preset != _fittedHeightPreset)
                _fittedHeightOverride = -1f;
            BroadcastPreset = preset;
            if (savePreference)
            {
                _cachedPresetPref = (int)preset;
                PlayerPrefs.SetInt(CameraPresetPrefKey, _cachedPresetPref);
            }
        }

        /// <summary>Returns the active preset's rig height and across-pitch dolly setback range (m) for stand-clearance validation.</summary>
        public void GetActiveDollyRange(out float height, out float nearSetback, out float farSetback)
        {
            GetPresetRigParameters(BroadcastPreset, BroadcastRigHeight, BroadcastNearSetback, BroadcastFarSetback,
                BroadcastRigFov, MaxYawDegrees, BallFromTop,
                out height, out nearSetback, out farSetback, out _, out _, out _, out _, out _);
            if (_fittedHeightPreset == BroadcastPreset && _fittedHeightOverride > height)
                height = _fittedHeightOverride;
        }

        /// <summary>Applies a stand-clearance height adjustment for the active preset without mutating other presets' settings.</summary>
        public void SetActivePresetHeight(float height)
        {
            if (BroadcastPreset == BroadcastCameraPreset.BroadcastTele)
            {
                BroadcastRigHeight = height;
                _fittedHeightOverride = -1f;
            }
            else
            {
                _fittedHeightPreset = BroadcastPreset;
                _fittedHeightOverride = height;
            }
        }

        /// <summary>Cycles through the 5 broadcast camera presets and saves the selection.</summary>
        public BroadcastCameraPreset CycleBroadcastPreset()
        {
            var next = (BroadcastCameraPreset)(((int)BroadcastPreset + 1) % 5);
            SetBroadcastPreset(next, true);
            return next;
        }

        /// <summary>Overrides camera position, look-at point, and FOV (used by <see cref="MatchReplayDirector"/>).</summary>
        public void SetCustomOverridePose(Vector3 position, Vector3 lookAt, float fieldOfView)
        {
            HasCustomOverride = true;
            _overridePos = position;
            _overrideLookAt = lookAt;
            _overrideFov = Mathf.Clamp(fieldOfView, 15f, 95f);
        }

        /// <summary>Releases custom replay override so broadcast follow resumes smoothly.</summary>
        public void ClearCustomOverridePose()
        {
            HasCustomOverride = false;
        }

        private void EnsureMatchSystems()
        {
            if (!_systemsEnsured)
            {
                _systemsEnsured = true;
                _cachedController = FindFirstObjectByType<SinglePlayerMatchController>();
                if (_cachedController == null) return;

                if (_cachedController.GetComponent<StadiumAtmosphere>() == null && FindFirstObjectByType<StadiumAtmosphere>() == null)
                    _cachedController.gameObject.AddComponent<StadiumAtmosphere>();

                if (_cachedController.GetComponent<MatchVfxController>() == null && FindFirstObjectByType<MatchVfxController>() == null)
                    _cachedController.gameObject.AddComponent<MatchVfxController>();

                var replay = _cachedController.GetComponent<MatchReplayDirector>() ?? FindFirstObjectByType<MatchReplayDirector>();
                if (replay == null)
                    replay = _cachedController.gameObject.AddComponent<MatchReplayDirector>();
                replay.Bind(_cachedController, this);
            }

            if (_cachedController != null && !_netsAttached)
            {
                Transform ballTf = Ball != null ? Ball : _cachedController.BallTransform;
                Transform netPos = _cachedController.transform.Find("Goal +Z/Net") ?? GameObject.Find("Goal +Z")?.transform.Find("Net");
                Transform netNeg = _cachedController.transform.Find("Goal -Z/Net") ?? GameObject.Find("Goal -Z")?.transform.Find("Net");
                if (netPos != null) GoalNetDeformer.Attach(netPos.gameObject, ballTf, +1);
                if (netNeg != null) GoalNetDeformer.Attach(netNeg.gameObject, ballTf, -1);
                if (netPos != null && netNeg != null) _netsAttached = true;
            }
        }

        /// <summary>
        /// Camera yaw in radians, same convention as the sim (0 = +Z, +pi/2 = +X). In broadcast mode this is the
        /// broadcast yaw even while the goal camera holds another angle, so the stick mapping never jumps.
        /// </summary>
        public float YawRadians => CameraMode == Mode.Broadcast && !float.IsNaN(_broadcastYaw)
            ? _broadcastYaw
            : Mathf.Atan2(transform.forward.x, transform.forward.z);

        /// <summary>Ends the goal camera now (any input); hard cut back to the live broadcast framing.</summary>
        public void SkipGoalCamera()
        {
            if (!_goalCam.Active) return;
            _goalCam.Skip();
            EndGoalCamera();
        }

        private void EndGoalCamera()
        {
            ResumeFollow();
            GoalCameraChanged?.Invoke(false);
        }

        /// <summary>
        /// Presentation time: real time live, the fixed capture frame time when recording (wall-clock time in a slow
        /// capture made the follow snap and timed the goal camera out after a few frames).
        /// </summary>
        private void LateUpdate()
        {
            if (_cachedController != null && !_netsAttached)
                EnsureMatchSystems();

            float dt = (float)PresentationClock.FrameSeconds(Time.captureDeltaTime, Time.unscaledDeltaTime);
            _prefPollTimer += dt;
            if (_prefPollTimer >= 0.25f)
            {
                _prefPollTimer = 0f;
                RefreshPresetFromPrefs();
            }

            var kb = Keyboard.current;
            if (kb != null && kb.f8Key.wasPressedThisFrame && CameraMode == Mode.Broadcast && !HasCustomOverride)
                CycleBroadcastPreset();

            UpdateNow(dt, false);
        }

        public void Snap() => UpdateNow(0f, true);

        /// <summary>
        /// Hand-back from a presentation cut (offside camera cut): keep the framed point (no re-snap), but restart the
        /// follow from rest — spring velocity and carried ball speed zeroed, ball-speed estimate restarted from the
        /// ball's current position — and ease the follow back in over <see cref="BroadcastFraming.ResumeEaseSeconds"/>,
        /// so play resuming after the freeze does not jerk the framing.
        /// </summary>
        public void ResumeFollow()
        {
            _vel = Vector3.zero;
            _carryVx = _carryVz = 0f;
            if (Ball != null) _lastBall = Ball.position;
            _sinceResume = 0f;
        }

        public void UpdateNow(float dt, bool snap)
        {
            var cam = GetComponent<Camera>();
            if (HasCustomOverride)
            {
                cam.fieldOfView = _overrideFov;
                transform.position = _overridePos;
                transform.LookAt(_overrideLookAt);
                return;
            }

            if (PenaltyCameraActive && CameraMode == Mode.Broadcast)
            {
                cam.fieldOfView = BroadcastRig.PenaltyCamFov;
                int psign = PenaltyAttackSign >= 0 ? 1 : -1;
                Vector3 penPos = new Vector3(
                    PenaltySpot.x + psign * BroadcastRig.PenaltyCamSideOffset,
                    BroadcastRig.PenaltyCamHeight,
                    PenaltySpot.z - psign * BroadcastRig.PenaltyCamBack);
                Vector3 penLook = new Vector3(PenaltySpot.x, BroadcastRig.PenaltyCamLookHeight, psign * HalfLength);
                transform.position = penPos;
                transform.LookAt(penLook);
                _broadcastYaw = psign > 0 ? 0f : Mathf.PI;
                return;
            }

            if (CornerCameraActive && CameraMode == Mode.Broadcast)
            {
                cam.fieldOfView = BroadcastRig.CornerCamFov;
                int csign = CornerAttackSign >= 0 ? 1 : -1;
                float xSign = CornerSpot.x >= 0f ? 1f : -1f;
                // Position behind/outside the corner quadrant so the corner flag, ball on arc, taker, 18-yard box, and both goalposts are all cleanly framed.
                Vector3 cPos = new Vector3(
                    CornerSpot.x + xSign * BroadcastRig.CornerCamBackX,
                    BroadcastRig.CornerCamHeight,
                    CornerSpot.z + csign * BroadcastRig.CornerCamBackZ);
                Vector3 cLook = new Vector3(
                    xSign * BroadcastRig.CornerCamLookXOffset,
                    BroadcastRig.CornerCamLookHeight,
                    csign * (HalfLength - BroadcastRig.CornerCamLookZInset));
                transform.position = cPos;
                transform.LookAt(cLook);
                Vector3 toBox = cLook - cPos;
                _broadcastYaw = Mathf.Atan2(toBox.x, toBox.z);
                return;
            }

            if (FreeKickCameraActive && CameraMode == Mode.Broadcast)
            {
                cam.fieldOfView = BroadcastRig.FreeKickCamFov;
                int fsign = FreeKickAttackSign >= 0 ? 1 : -1;
                Vector3 goalCenter = new Vector3(0f, 0f, fsign * HalfLength);
                Vector3 toGoal = goalCenter - new Vector3(FreeKickSpot.x, 0f, FreeKickSpot.z);
                toGoal.y = 0f;
                Vector3 fwd = toGoal.sqrMagnitude > 0.1f ? toGoal.normalized : new Vector3(0f, 0f, fsign);
                Vector3 right = Vector3.Cross(Vector3.up, fwd).normalized;
                Vector3 fkPos = new Vector3(FreeKickSpot.x, 0f, FreeKickSpot.z)
                    - fwd * BroadcastRig.FreeKickCamBack
                    + right * BroadcastRig.FreeKickCamSideOffset
                    + Vector3.up * BroadcastRig.FreeKickCamHeight;
                Vector3 fkLook = new Vector3(goalCenter.x * 0.65f + FreeKickSpot.x * 0.35f, BroadcastRig.FreeKickCamLookHeight, goalCenter.z);
                transform.position = fkPos;
                transform.LookAt(fkLook);
                _broadcastYaw = Mathf.Atan2(fwd.x, fwd.z);
                return;
            }

            if (ThrowInCameraActive && CameraMode == Mode.Broadcast)
            {
                cam.fieldOfView = BroadcastRig.ThrowInCamFov;
                float sideSign = ThrowInSpot.x >= 0f ? 1f : -1f;
                Vector3 tiPos = new Vector3(
                    ThrowInSpot.x + sideSign * BroadcastRig.ThrowInCamBack,
                    BroadcastRig.ThrowInCamHeight,
                    ThrowInSpot.z - 2.2f);
                Vector3 tiLook = new Vector3(
                    ThrowInSpot.x - sideSign * BroadcastRig.ThrowInCamLookInfield,
                    BroadcastRig.ThrowInCamLookHeight,
                    ThrowInSpot.z + 1.5f);
                transform.position = tiPos;
                transform.LookAt(tiLook);
                _broadcastYaw = sideSign > 0f ? -Mathf.PI * 0.5f : Mathf.PI * 0.5f;
                return;
            }

            Vector3 ball = Ball != null ? Ball.position : Vector3.zero;
            Vector3 player = Player != null ? Player.position : ball;
            GetEffectiveFollowTuning(out float leadSeconds, out float maxLead, out float maxBallOffset);
            // Lead in the direction of play: smoothed ball speed along the pitch, damped so it does not jitter on touches.
            if (snap || !_snapped || dt <= 0f)
            {
                _lastBall = ball;
                _carryVx = 0f;
                _carryVz = 0f;
                if (!_snapped) { _ballVz = 0f; _lead = 0f; _leadVel = 0f; _attackLead = 0f; _attackLeadVel = 0f; _attackSign = 0f; }
                if (AttackDirection != 0) _attackSign = AttackDirection;
                _attackLead = _attackSign * BroadcastFraming.AttackLeadMetres;
            }
            else
            {
                float vz = (ball.z - _lastBall.z) / dt;
                float vx = (ball.x - _lastBall.x) / dt;
                _lastBall = ball;
                _ballVz = Mathf.Lerp(_ballVz, Mathf.Clamp(vz, -30f, 30f), 1f - Mathf.Exp(-dt * 3f));
                // Lightly smoothed ball velocity (frame-time noise only), carried by the framing out of the dead-zone edge.
                float kc = 1f - Mathf.Exp(-dt * 15f);
                _carryVx = Mathf.Lerp(_carryVx, Mathf.Clamp(vx, -BroadcastFraming.MaxFollowSpeed, BroadcastFraming.MaxFollowSpeed), kc);
                _carryVz = Mathf.Lerp(_carryVz, Mathf.Clamp(vz, -BroadcastFraming.MaxFollowSpeed, BroadcastFraming.MaxFollowSpeed), kc);
                _lead = Mathf.SmoothDamp(_lead, Mathf.Clamp(_ballVz * leadSeconds, -maxLead, maxLead), ref _leadVel, 0.5f, Mathf.Infinity, dt);
                // Lead towards the goal being attacked; a loose ball keeps the last direction (no swing on every touch).
                if (AttackDirection != 0) _attackSign = AttackDirection;
                _attackLead = Mathf.SmoothDamp(_attackLead, _attackSign * BroadcastFraming.AttackLeadMetres, ref _attackLeadVel, 1.2f, Mathf.Infinity, dt);
            }
            Vector3 target = Vector3.Lerp(ball, player, 0.15f);
            target.y = 0f;
            float laneBiasX = 0f, laneBiasZ = 0f;
            if (PassingLanePlayers != null && PassingLaneTeam != SimTeam.None && AttackDirection != 0)
            {
                BroadcastFraming.ComputePassingLaneBias(new SimVec3(ball.x, ball.y, ball.z), PassingLaneOwner,
                    PassingLaneTeam, PassingLanePlayers, AttackDirection, 5.5f, 3.5f, out laneBiasX, out laneBiasZ);
            }
            // Ends: the framed point may go to 3 m short of the goal line (it stopped 8 m short, so play on the line
            // sat at the frame edge).
            target.z = Mathf.Clamp(target.z + _lead + _attackLead + laneBiasZ, -HalfLength + 3f, HalfLength - 3f);
            target.x = Mathf.Clamp(target.x + laneBiasX, -HalfWidth, HalfWidth);
            if (snap || !_snapped || dt <= 0f)
            {
                _focus = target;
                _snapped = true;
                _vel = Vector3.zero;
                // Hard dead-zone edge around the ball itself: never more than maxBallOffset behind it.
                _focus.z = BroadcastFraming.ClampFollow(_focus.z, ball.z, maxBallOffset);
                _focus.x = BroadcastFraming.ClampFollow(_focus.x, Mathf.Clamp(ball.x, -HalfWidth, HalfWidth), maxBallOffset * 0.7f);
            }
            else
            {
                // Smooth follow plus the hard dead-zone edge; while the edge holds the framing it moves at the ball's
                // speed, and keeps that speed when the edge lets go (no dead stop after a long ball). Right after a
                // presentation cut hands back (ResumeFollow) the smoothing starts slower and eases back in.
                float damping = BroadcastFraming.ResumeSmoothTime(FollowDamping, _sinceResume);
                if (_sinceResume < float.MaxValue) _sinceResume += dt;
                _focus.z = BroadcastFraming.FollowAxis(_focus.z, ref _vel.z, target.z, ball.z, _carryVz, maxBallOffset, damping, dt);
                _focus.x = BroadcastFraming.FollowAxis(_focus.x, ref _vel.x, target.x, Mathf.Clamp(ball.x, -HalfWidth, HalfWidth), _carryVx,
                    maxBallOffset * 0.7f, damping, dt);
                _focus.y = 0f;
            }

            // Shot zoom (smooth, held briefly after the shot ends) and the goal camera director. Presentation time.
            bool snapNow = snap || dt <= 0f;
            if (ShotLive || GoalStoppageSide != 0) _sinceShot = 0f;
            else if (_sinceShot < float.MaxValue) _sinceShot += Mathf.Max(0f, dt);
            float zoomTarget = GoalCamera.ShotZoomAmount(_sinceShot <= GoalCamera.ShotZoomHoldSeconds, ball.z, HalfLength);
            if (snapNow) { _zoom = zoomTarget; _zoomVel = 0f; }
            else _zoom = BroadcastFraming.SmoothDamp(_zoom, zoomTarget, ref _zoomVel, GoalCamera.ShotZoomSmoothSeconds, dt);
            bool goalWasActive = _goalCam.Active;
            if (_goalCam.Update(GoalStoppageSide != 0, GoalStoppageSide, Mathf.Max(0f, dt), Paused)) GoalCameraChanged?.Invoke(true);
            else if (goalWasActive && !_goalCam.Active) EndGoalCamera();

            Vector3 pos;
            Vector3 look;
            switch (CameraMode)
            {
                case Mode.Sideline:
                    cam.fieldOfView = 48f;
                    pos = new Vector3(HalfWidth + 6f, 4.5f, _focus.z);
                    look = new Vector3(_focus.x, 0.8f, _focus.z);
                    break;
                case Mode.CloseUp:
                    cam.fieldOfView = 40f;
                    pos = player + new Vector3(6f, 2.6f, -4f);
                    look = player + Vector3.up * 1.0f;
                    break;
                case Mode.GoalArea:
                    cam.fieldOfView = 55f;
                    // Just behind the net, in front of the stadium's LED ring and stand (14 m back put it inside the stand).
                    pos = new Vector3(0f, 6f, GoalSide * (HalfLength + 4f));
                    look = new Vector3(0f, 0.5f, GoalSide * (HalfLength - 14f));
                    break;
                case Mode.TopDown:
                    cam.fieldOfView = 60f;
                    pos = new Vector3(0f, 105f, 0f);
                    look = Vector3.zero;
                    transform.SetPositionAndRotation(pos, Quaternion.Euler(90f, -90f, 0f));
                    return;
                default:
                {
                    if (BroadcastPreset == BroadcastCameraPreset.EndToEnd)
                    {
                        float e2eFov = GoalCamera.ZoomedFov(Mathf.Clamp(BroadcastRigFov + 9f, 32f, 52f), _zoom);
                        int sign = EndToEndAttackSign != 0 ? (EndToEndAttackSign > 0 ? 1 : -1) : 1;
                        // Sits inside the bowl (10.5m behind goal line, below roof overhang and above lower-tier wall).
                        float ex = Mathf.Clamp(_focus.x * 0.35f, -HalfWidth * 0.35f, HalfWidth * 0.35f);
                        float ey = 14.5f;
                        float ez = -sign * (HalfLength + 10.5f);
                        Vector3 eLook = new Vector3(_focus.x * 0.85f, 0f, _focus.z + sign * 4.5f);
                        _broadcastYaw = Mathf.Atan2(eLook.x - ex, eLook.z - ez);

                        if (_goalCam.Active)
                        {
                            GoalCamera.Pose(_goalCam.GoalSign, ball.x, HalfWidth, HalfLength,
                                out float gx, out float gy, out float gz, out float lx, out float ly, out float lz);
                            cam.fieldOfView = GoalCamera.GoalCamFov;
                            transform.position = new Vector3(gx, gy, gz);
                            transform.LookAt(new Vector3(lx, ly, lz));
                            return;
                        }

                        cam.fieldOfView = e2eFov;
                        transform.position = new Vector3(ex, ey, ez);
                        transform.LookAt(eLook);
                        return;
                    }

                    GetPresetRigParameters(BroadcastPreset, BroadcastRigHeight, BroadcastNearSetback, BroadcastFarSetback,
                        BroadcastRigFov, MaxYawDegrees, BallFromTop,
                        out float rigHeight, out float nearSetback, out float farSetback, out float rigFov,
                        out float maxYaw, out float minPitch, out float maxPitch, out float ballFromTop);
                    if (_fittedHeightPreset == BroadcastPreset && _fittedHeightOverride > rigHeight)
                        rigHeight = _fittedHeightOverride;

                    // Gantry behind the near touchline that slides along the pitch (stopping short of the ends, where
                    // the camera turns towards the goal) and rides back/forward with the play across the pitch, at a
                    // fixed height. Tilt puts the framed point ballFromTop down the frame, clamped to [minPitch, maxPitch].
                    float fov = GoalCamera.ZoomedFov(rigFov, _zoom);
                    BroadcastRig.Pose(_focus.x, _focus.z, HalfWidth, HalfLength, rigHeight, nearSetback,
                        farSetback, fov, ballFromTop, maxYaw, minPitch, maxPitch,
                        out float cx, out float cy, out float cz, out float yawDeg, out float pitchDeg);
                    float hDist = Mathf.Sqrt((cx - _focus.x) * (cx - _focus.x) + (cz - _focus.z) * (cz - _focus.z));
                    pitchDeg = BroadcastRig.SoftKneePitchDegrees(cy, hDist, fov, ballFromTop, minPitch, maxPitch);
                    // Sim-facing yaw: atan2 of the horizontal aim in single precision, exactly as the old rig's
                    // atan2(forward) gave it, so a straight-across camera reports the same yaw bit for bit (the capture
                    // probe builds its session from it; a one-ulp change reshuffles the whole bot match).
                    BroadcastRig.HorizontalAim(cx, cz, _focus.x, _focus.z, maxYaw, out float across, out float aimDz);
                    _broadcastYaw = Mathf.Atan2(-across, aimDz);
                    if (_goalCam.Active)
                    {
                        GoalCamera.Pose(_goalCam.GoalSign, ball.x, HalfWidth, HalfLength,
                            out float gx, out float gy, out float gz, out float lx, out float ly, out float lz);
                        cam.fieldOfView = GoalCamera.GoalCamFov;
                        transform.position = new Vector3(gx, gy, gz);
                        transform.LookAt(new Vector3(lx, ly, lz));
                        return;
                    }
                    var followCfg = BroadcastFraming.BroadcastFollowConfig.EaTeleDefault;
                    if (snapNow || !_poseSmoother.Initialized)
                        _poseSmoother.SnapContainingBall(cx, cy, cz, yawDeg, pitchDeg, ball.x, ball.y, ball.z, fov, cam.aspect);
                    else
                        _poseSmoother.Step(cx, cy, cz, yawDeg, pitchDeg, dt, followCfg.PoseSmoothTime, ball.x, ball.y, ball.z, fov, cam.aspect);
                    cam.fieldOfView = _poseSmoother.DynamicFovDeg > 1f ? _poseSmoother.DynamicFovDeg : fov;
                    transform.SetPositionAndRotation(new Vector3(_poseSmoother.X, _poseSmoother.Y, _poseSmoother.Z),
                        Quaternion.Euler(_poseSmoother.PitchDeg, _poseSmoother.YawDeg, 0f));
                    return;
                }
            }
            transform.position = pos;
            transform.LookAt(look);
        }

        private void GetEffectiveFollowTuning(out float leadSeconds, out float maxLead, out float maxBallOffset)
        {
            if (BroadcastPreset == BroadcastCameraPreset.EaTele || BroadcastPreset == BroadcastCameraPreset.Dynamic)
            {
                var cfg = BroadcastFraming.BroadcastFollowConfig.EaTeleDefault;
                leadSeconds = Mathf.Min(LeadSeconds, cfg.LeadSeconds);
                maxLead = Mathf.Min(MaxLead, cfg.MaxLead);
                maxBallOffset = Mathf.Min(MaxBallOffset, cfg.MaxBallOffset);
            }
            else
            {
                leadSeconds = LeadSeconds;
                maxLead = MaxLead;
                maxBallOffset = MaxBallOffset;
            }
        }

        private static void GetPresetRigParameters(BroadcastCameraPreset preset,
            float baseHeight, float baseNear, float baseFar, float baseFov, float baseMaxYaw, float baseBallFromTop,
            out float height, out float near, out float far, out float fov, out float maxYaw,
            out float minPitch, out float maxPitch, out float ballFromTop)
        {
            switch (preset)
            {
                case BroadcastCameraPreset.EaTele:
                    // Single source of truth in OpenFifa.Core.BroadcastRig (shared identically with GameplayBench).
                    height = BroadcastRig.EaTeleWideHeight;
                    near = BroadcastRig.EaTeleWideNearSetback;
                    far = BroadcastRig.EaTeleWideFarSetback;
                    fov = BroadcastRig.EaTeleWideFov;
                    maxYaw = BroadcastRig.EaTeleMaxYawDegrees;
                    minPitch = BroadcastRig.EaTeleMinPitchDegrees;
                    maxPitch = BroadcastRig.EaTeleMaxPitchDegrees;
                    ballFromTop = BroadcastRig.EaTeleBallScreenFromTop;
                    break;
                case BroadcastCameraPreset.CoOpWide:
                    height = baseHeight + 5.0f;
                    near = baseNear + 4.0f;
                    far = baseFar + 4.0f;
                    fov = Mathf.Clamp(baseFov + 3.0f, 20f, 48f);
                    maxYaw = baseMaxYaw * 0.75f;
                    minPitch = 18f;
                    maxPitch = 30f;
                    ballFromTop = baseBallFromTop;
                    break;
                case BroadcastCameraPreset.Dynamic:
                    height = 14.5f;
                    near = 22.0f;
                    far = 8.5f;
                    fov = 21.0f;
                    maxYaw = 29f;
                    minPitch = 14.0f;
                    maxPitch = 30.5f;
                    ballFromTop = 0.57f;
                    break;
                default: // BroadcastTele (exact baseline defaults)
                    height = baseHeight;
                    near = baseNear;
                    far = baseFar;
                    fov = baseFov;
                    maxYaw = baseMaxYaw;
                    minPitch = BroadcastRig.MinPitchDegrees;
                    maxPitch = BroadcastRig.MaxPitchDegrees;
                    ballFromTop = baseBallFromTop;
                    break;
            }
        }
    }
}
