using System;
using OpenFifa.Core;
using UnityEngine;

namespace OpenFifa.Gameplay
{
    /// <summary>
    /// Presentation-only animation driver for one player. Reads sim state through <see cref="IPlayerAnimSource"/>,
    /// drives either the Animator blend tree or an <see cref="ILocomotionBackend"/> (motion matching), plays
    /// contact-synchronised actions planned by <see cref="AnimationSyncPlanner"/>, and applies warp offsets and
    /// foot/ball IK to the visual model. Root motion is always off: the sim owns the position.
    ///
    /// Hierarchy: PlayerRoot (this, follows the sim) / VisualRoot (warp offsets) / Model (Animator + PlayerAnimatorHooks).
    ///
    /// Units: the source reports yaw in radians (sim units); this class converts once, on read, with
    /// <see cref="SimYawToDegrees"/>, and works in degrees everywhere else (Unity, AnimMath, the sync planner).
    ///
    /// Smoothing: when an interpolation alpha is available (the source implements <see cref="IPlayerAnimInterpolation"/>,
    /// or code calls <see cref="SetInterpolation"/>), the root is rendered between the previous and the current sim
    /// snapshot with <see cref="AnimSnapshotInterpolator"/>, and the presentation clock used for action timing is the
    /// same interpolated time, so contact frames stay in step with an interpolated ball. Without an alpha the latest
    /// snapshot is shown as-is.
    ///
    /// Locomotion presentation: the root follows the sim exactly; the visual root carries (a) the shown facing from
    /// <see cref="BodyFacingSmoother"/> (human turn rate, faces the run direction on a forward run), (b) the action
    /// warp and (c) the lean from <see cref="LocomotionLean"/>. <see cref="LocomotionGaitSolver"/> picks the gait from
    /// the sim velocity and sets the playback rate from the measured clip speeds so the feet match the ground; it shows
    /// strafe/backpedal only when the SIM moves the player off its facing (jockey, short retreats).
    /// </summary>
    [DefaultExecutionOrder(100)]
    [DisallowMultipleComponent]
    public sealed class PlayerAnimationDriver : MonoBehaviour
    {
        [Header("Wiring")]
        [Tooltip("Component implementing IPlayerAnimSource. Can also be set from code via Source.")]
        [SerializeField] private MonoBehaviour sourceBehaviour;
        [SerializeField] private Animator animator;
        [Tooltip("Transform that receives the warp offset. Should be a child of this transform and the parent of the model.")]
        [SerializeField] private Transform visualRoot;
        [Tooltip("Copy the sim position/facing onto this transform every frame. Turn off if another component already does.")]
        [SerializeField] private bool followSimTransform = true;

        [Header("Locomotion (blend tree fallback)")]
        [Tooltip("Damping (s) of the blend-tree position: gait changes (walk/jog/sprint, start, stop) crossfade over about twice this.")]
        [SerializeField] private float parameterDampTime = 0.12f;
        [SerializeField] private float accelerationSmoothing = 0.1f;
        [Tooltip("Below this speed (m/s) the body keeps the sim facing; above it, a forward run faces its velocity.")]
        [SerializeField] private float faceVelocityAboveSpeed = 0.5f;
        [Tooltip("Turning on the spot faster than this (deg/s) adds a stepping cycle so the feet move round instead of spinning.")]
        [SerializeField] private float turnInPlaceStepRate = 150f;
        [SerializeField] private bool enableLean = true;

        [Header("Actions")]
        [SerializeField] private float actionCrossFade = 0.12f;
        [SerializeField] private int actionLayer = 0;

        [Header("IK")]
        [SerializeField] private bool enableContactIk = true;
        [SerializeField] private bool enableFootLock = true;
        [SerializeField] private bool enableInertializer = true;
        [SerializeField, Range(0f, 1f)] private float lookAtWeight = 0.8f;
        [SerializeField] private float ballRadius = ContactIkSolver.DefaultBallRadius;
        [Tooltip("Peak strike-foot IK weight of a running dribble touch (layered on locomotion). Below 1 keeps some of the run cycle in the leg.")]
        [SerializeField, Range(0f, 1f)] private float dribbleTouchIkWeight = 0.85f;
        [Tooltip("Look-at weight multiplier during a dribble touch (a glance at the ball, not a full head turn).")]
        [SerializeField, Range(0f, 1f)] private float dribbleTouchLookAtScale = 0.5f;

        [Header("Idle variety")]
        [Tooltip("Per-player idle phase/rate, weight-shift and ready-stance blends, and a head that follows the ball (IdleVariety).")]
        [SerializeField] private bool enableIdleVariety = true;
        [Tooltip("Seed for the idle variety; 0 = derive from the object name and sibling index.")]
        [SerializeField] private int idleSeed;

        [Header("Gait phase (dribble-touch foot)")]
        [Tooltip("Pick the touching foot from the Locomotion state's normalised time (measured cycle) instead of a nominal stride.")]
        [SerializeField] private bool useLocomotionPhase = true;
        [Tooltip("Normalised-time phase (0..1) at which the right foot strikes the ground in the locomotion clips; the left strikes half a cycle later.")]
        [SerializeField, Range(0f, 1f)] private float rightFootStrikePhase = LocomotionGaitTable.RightFootStrikePhase;
        [Tooltip("Fraction of the cycle each foot is on the ground.")]
        [SerializeField, Range(0.05f, 0.49f)] private float stanceFraction = DribbleTouchSolver.DefaultStanceFraction;
        [Tooltip("Touch IK weight multiplier while the touching foot is planted (0 = skip: never drag a grounded foot).")]
        [SerializeField, Range(0f, 1f)] private float plantedTouchIkScale = 0f;

        private static readonly int SpeedHash = Animator.StringToHash(AnimStateNames.ParamSpeed);
        private static readonly int ForwardHash = Animator.StringToHash(AnimStateNames.ParamForward);
        private static readonly int StrafeHash = Animator.StringToHash(AnimStateNames.ParamStrafe);
        private static readonly int TurnRateHash = Animator.StringToHash(AnimStateNames.ParamTurnRate);
        private static readonly int LocoRateHash = Animator.StringToHash(AnimStateNames.ParamLocoRate);
        private static readonly int ActionRateHash = Animator.StringToHash(AnimStateNames.ParamActionRate);
        private static readonly int MirrorHash = Animator.StringToHash(AnimStateNames.ParamMirror);
        private static readonly int LocomotionHash = Animator.StringToHash(AnimStateNames.Locomotion);
        private static readonly int IdleVariantHash = Animator.StringToHash(AnimStateNames.ParamIdleVariant);
        private static readonly int ReadyHash = Animator.StringToHash(AnimStateNames.ParamReady);
        private static readonly int GuardHash = Animator.StringToHash(AnimStateNames.ParamGuard);

        private IPlayerAnimSource _source;
        private readonly AnimSnapshotInterpolator _interpolator = new AnimSnapshotInterpolator();
        private bool _hasAlphaOverride;
        private float _alphaOverride;
        private float _fixedDtOverride;
        private ILocomotionBackend _backend;
        private AnimationSyncPlanner _planner;
        private readonly LocomotionGaitSolver _gaitSolver = new LocomotionGaitSolver();
        private readonly BodyFacingSmoother _facing = new BodyFacingSmoother();
        private readonly LocomotionLean _lean = new LocomotionLean();
        private float _simYaw;
        private Vector3 _lastPos;

        private ActionSyncPlan _plan;
        private int _planActionId;
        private SkillMoveKind _planSkill;
        private bool _actionStarted;
        private bool _contactFired;
        private float _simTime;
        private float _ikDt = 1f / 60f;
        private bool _hasLastTouchFoot;
        private bool _touchSideOverride;
        private ActionSide _lastTouchFoot;
        private float _lastTouchEnd = float.NegativeInfinity;
        private float _tickSeconds;
        private readonly GaitPhaseEstimator _gait = new GaitPhaseEstimator();
        private BipedFootLock _footLock;
        private FootLockConfig _footLockConfig = FootLockConfig.Default;

        private AngleInertializer _yawInertializer = new AngleInertializer(0.10f);
        private ScalarInertializer _leanFwdInertializer = new ScalarInertializer(0.11f);
        private ScalarInertializer _leanRightInertializer = new ScalarInertializer(0.11f);
        private Vec3Inertializer _warpInertializer = new Vec3Inertializer(0.09f);
        private float _shownYaw, _prevShownYaw, _shownYawVel;
        private float _shownLeanFwd, _prevShownLeanFwd, _shownLeanFwdVel;
        private float _shownLeanRight, _prevShownLeanRight, _shownLeanRightVel;
        private Vector3 _shownWarp, _prevShownWarp, _shownWarpVel;
        private bool _hasShownPose;

        private Vector3 _prevVelocity;
        private Vector3 _acceleration;
        private float _yawRate;
        private bool _hasPrev;

        private bool _poseFrozen;
        private float _speedBeforeFreeze = 1f;

        private IdleVariety _idle;
        private bool _guardParam, _guardChecked;
        private float _guard = 1f;
        private bool _idleParams;
        private bool _idlePhaseApplied;
        private bool _actionLookAt;
        private static Transform s_sharedBall;
        private static float s_nextBallSearch;
        private Transform _ball;

        private readonly Vector3[] _extIkPos = new Vector3[4];
        private readonly float[] _extIkWeight = new float[4];

        /// <summary>Fired when an action clip starts playing.</summary>
        public event Action<PlayerAnimationDriver, ActionSyncPlan> ActionStarted;
        /// <summary>Fired on the clip's contact frame, with (presentation time - sim contact time) in seconds.</summary>
        public event Action<PlayerAnimationDriver, ActionSyncPlan, float> ContactReached;
        /// <summary>Fired inside OnAnimatorIK after contact IK: hook for dribble touches, foot locking, look-at.</summary>
        public event Action<Animator, int> IkPass;

        public IPlayerAnimSource Source
        {
            get => _source;
            set
            {
                if (!ReferenceEquals(_source, value)) _interpolator.Reset();
                _source = value;
            }
        }

        /// <summary>Converts a sim yaw (radians, 0 = +Z, positive toward +X) to the degrees Unity and AnimMath use.</summary>
        public static float SimYawToDegrees(float yawRad) => yawRad * AnimMath.Rad2Deg;

        /// <summary>
        /// Supplies the interpolation alpha (fixed-step accumulator remainder / fixedDt) for this frame, for sources
        /// that do not implement <see cref="IPlayerAnimInterpolation"/>. Overrides the source's value until cleared.
        /// </summary>
        public void SetInterpolation(float alpha, float fixedDt)
        {
            _hasAlphaOverride = true;
            _alphaOverride = alpha;
            _fixedDtOverride = fixedDt;
        }

        public void ClearInterpolation() => _hasAlphaOverride = false;

        private bool TryGetInterpolation(out float alpha, out float fixedDt)
        {
            if (_hasAlphaOverride)
            {
                alpha = _alphaOverride;
                fixedDt = _fixedDtOverride;
                return fixedDt > 0f;
            }
            if (_source is IPlayerAnimInterpolation interp)
            {
                alpha = interp.InterpolationAlpha;
                fixedDt = interp.FixedDeltaTime;
                return fixedDt > 0f;
            }
            alpha = 1f;
            fixedDt = 0f;
            return false;
        }

        public Animator Animator => animator;

        /// <summary>
        /// Ball transform for the idle look-at and ready stance. The match controller sets it on every driver. When unset,
        /// the driver falls back to the scene object named "Ball" (looked up at most once a second, shared by all
        /// drivers; no tag lookup, which throws when the tag is not defined).
        /// </summary>
        public Transform Ball
        {
            get => _ball != null ? _ball : FindSharedBall();
            set => _ball = value;
        }

        /// <summary>
        /// Radius (m) the ball is drawn at (the controller scales it up for readability). Contact IK is planned against
        /// the sim ball; the strike and plant targets are moved onto this ball's surface (<see cref="VisualBallContact"/>).
        /// Defaults to the sim radius.
        /// </summary>
        public float VisualBallRadius
        {
            get => _visualBallRadius > 0f ? _visualBallRadius : ballRadius;
            set => _visualBallRadius = value;
        }
        private float _visualBallRadius;

        /// <summary>Idle variety state (diagnostics, tests); null when disabled.</summary>
        public IdleVariety Idle => _idle;

        private static Transform FindSharedBall()
        {
            if (s_sharedBall != null) return s_sharedBall;
            if (Time.unscaledTime < s_nextBallSearch) return null;
            s_nextBallSearch = Time.unscaledTime + 1f; // retry at most once a second until the ball exists
            GameObject go = null;
            try { go = GameObject.Find("Ball"); } catch (Exception) { /* never let a lookup break the frame */ }
            s_sharedBall = go != null ? go.transform : null;
            return s_sharedBall;
        }

        /// <summary>
        /// The sim is not advancing (paused, frozen, half time, full time): locomotion gets zero speed, so players
        /// stand instead of running on the spot with the last sim velocity. Set by the match controller every frame.
        /// </summary>
        public bool Halted { get; set; }

        /// <summary>Hold the current pose (Animator.speed 0) while set, e.g. on the pause menu; restored when cleared.</summary>
        public bool FreezePose { get; set; }
        public ActionSyncPlan CurrentPlan => _plan;
        public bool IsActionActive => _plan != null;
        public BipedFootLock FootLock => _footLock;
        public FootLockConfig FootLockConfig { get => _footLockConfig; set => _footLockConfig = value; }
        /// <summary>True while a running dribble touch (IK layered on locomotion) is planned or playing.</summary>
        public bool IsLayeredActionActive => _plan != null && _plan.Profile.LayeredOnLocomotion;
        /// <summary>Last measured contact error (s): positive = the animation reached contact late.</summary>
        public float LastContactError { get; private set; }
        /// <summary>Current warp translation (world) of the visual relative to the sim root. Backends that place the body themselves (motion matching) add this.</summary>
        public Vector3 CurrentWarpOffset => _plan != null ? _plan.Warp.TranslationAt(_simTime).ToUnity() : Vector3.zero;
        /// <summary>Current warp yaw (deg) of the visual relative to the sim facing.</summary>
        public float CurrentWarpYaw => _plan != null ? _plan.Warp.YawAt(_simTime) : 0f;
        /// <summary>Current procedural horizontal dive roll (deg, signed by dive side) applied to visualRoot during GK dives.</summary>
        public float CurrentDiveRollDeg { get; private set; }
        /// <summary>Current procedural airborne lift (m) applied to visualRoot during GK dives to prevent turf clipping.</summary>
        public float CurrentDiveLiftY { get; private set; }

        private void Awake()
        {
            if (animator == null) animator = GetComponentInChildren<Animator>();
            if (visualRoot == null && animator != null) visualRoot = animator.transform;
            if (_source == null) _source = sourceBehaviour as IPlayerAnimSource;
            if (_source == null) _source = GetComponent<IPlayerAnimSource>();
            _backend = GetComponent<ILocomotionBackend>();
            _planner = new AnimationSyncPlanner { BallRadius = ballRadius };
            if (enableIdleVariety)
            {
                int seed = idleSeed != 0 ? idleSeed : Animator.StringToHash(name) ^ (transform.GetSiblingIndex() * 7919);
                _idle = new IdleVariety(seed);
            }

            if (animator != null)
            {
                animator.applyRootMotion = false; // the sim owns position
                var hooks = animator.GetComponent<PlayerAnimatorHooks>();
                if (hooks == null) hooks = animator.gameObject.AddComponent<PlayerAnimatorHooks>();
                hooks.Driver = this;
            }
        }

        private static bool HasFloatParam(Animator a, int hash)
        {
            if (a.runtimeAnimatorController == null) return false;
            foreach (AnimatorControllerParameter p in a.parameters)
                if (p.nameHash == hash && p.type == AnimatorControllerParameterType.Float) return true;
            return false;
        }

        private void OnValidate()
        {
            if (sourceBehaviour != null && !(sourceBehaviour is IPlayerAnimSource))
            {
                Debug.LogWarning($"{name}: sourceBehaviour does not implement IPlayerAnimSource", this);
                sourceBehaviour = null;
            }
        }

        private void Update()
        {
            if (_source == null || animator == null) return;
            float dt = Time.deltaTime;
            if (dt <= 0f) return;
            _ikDt = Mathf.Min(dt, 0.1f);

            float rawTime = _source.SimTime;
            Vector3 rawPos = _source.Position;
            float rawYawRad = _source.FacingYaw;
            Vector3 pos;
            float yaw; // degrees from here on
            if (TryGetInterpolation(out float alpha, out float fixedDt))
            {
                _interpolator.Push(rawTime, rawPos.ToSim(), rawYawRad);
                AnimSnapshot snap = _interpolator.Sample(alpha, fixedDt);
                _simTime = snap.Time;
                _tickSeconds = fixedDt;
                pos = snap.Position.ToUnity();
                yaw = SimYawToDegrees(snap.YawRad);
            }
            else
            {
                _interpolator.Reset();
                _tickSeconds = 0f; // unknown: the policy assumes 60 Hz
                _simTime = rawTime;
                pos = rawPos;
                yaw = SimYawToDegrees(rawYawRad);
            }
            ApplyPoseFreeze();
            Vector3 vel = Halted ? Vector3.zero : _source.Velocity;
            vel.y = 0f;

            if (followSimTransform)
                transform.SetPositionAndRotation(pos, Quaternion.Euler(0f, yaw, 0f));

            if (Halted)
            {
                _acceleration = Vector3.zero;
            }
            else if (_hasPrev)
            {
                Vector3 rawAcc = (vel - _prevVelocity) / dt;
                float k = accelerationSmoothing > 0f ? 1f - Mathf.Exp(-dt / accelerationSmoothing) : 1f;
                _acceleration = Vector3.Lerp(_acceleration, rawAcc, k);
            }
            bool teleported = _hasPrev && (pos - _lastPos).sqrMagnitude > 9f; // kick-off reset, restart placement
            _prevVelocity = vel;
            _lastPos = pos;
            _hasPrev = true;
            _simYaw = yaw;

            SampleGait(dt);
            PollAction(pos, vel, yaw);
            // Gait first (it decides whether the SIM strafes), then the shown facing, then the Animator.
            SimVec3 simLocal = AnimMath.WorldToLocal(vel.ToSim(), yaw);
            _gaitSolver.Solve(simLocal.X, simLocal.Z, _source.IsSprinting, out float gaitStrafe, out float gaitForward);
            UpdateBodyFacing(dt, vel, yaw, teleported);
            UpdateIdleVariety(dt, pos, vel);
            DriveLocomotion(dt, pos, vel, yaw, gaitStrafe, gaitForward);
            UpdateActionPlayback();
            ApplyWarp(dt, teleported);
        }

        /// <summary>Yaw (deg) the body is shown at: the sim facing, turned at a human rate (see BodyFacingSmoother).</summary>
        public float VisualYaw => _facing.Yaw;

        /// <summary>Current gait mode (diagnostics).</summary>
        public LocomotionMode GaitMode => _gaitSolver.Mode;

        /// <summary>Playback rate applied to the locomotion state this frame (diagnostics).</summary>
        public float LocomotionRate { get; private set; } = 1f;

        /// <summary>
        /// Shown body yaw. A forward run faces its velocity (above <see cref="faceVelocityAboveSpeed"/>); strafing,
        /// standing and slow moves keep the sim facing (which faces the ball while jockeying); a full-body action hands
        /// the yaw back to the sim quickly because the sync planner's yaw warp is relative to it.
        /// </summary>
        private void UpdateBodyFacing(float dt, Vector3 vel, float simYaw, bool teleported)
        {
            float speed = Halted ? 0f : new Vector2(vel.x, vel.z).magnitude;
            bool actionOwnsYaw = _plan != null && !_plan.Profile.LayeredOnLocomotion;
            bool backend = _backend != null && _backend.IsActive;
            if (teleported || backend)
            {
                _facing.Snap(simYaw);
                _lean.Reset();
                _yawRate = 0f;
                if (teleported) _footLock.Reset();
                return;
            }
            float target = simYaw;
            if (!actionOwnsYaw && !Halted && _gaitSolver.Mode == LocomotionMode.Forward && speed > faceVelocityAboveSpeed)
                target = AnimMath.YawOf(vel.ToSim());
            _facing.Step(target, speed, dt, actionOwnsYaw ? 3f : 1f);
            _yawRate = _facing.YawRate;

            if (!enableLean || (actionOwnsYaw && _actionStarted))
            {
                _lean.Step(0f, 0f, 0f, dt);
                return;
            }
            Vector3 fwd = speed > 0.1f ? vel / speed : Vector3.zero;
            _lean.Step(speed, _facing.YawRate, Vector3.Dot(_acceleration, fwd), dt);
        }

        /// <summary>
        /// Idle variety: desynchronised idle phase (once), weight-shift and ready-stance blends (when the controller has
        /// the parameters; rebuild it with FootballAnimationBuilder), and the ball-following head (applied in IK).
        /// </summary>
        private void UpdateIdleVariety(float dt, Vector3 pos, Vector3 vel)
        {
            if (_idle == null) return;
            if (!_idlePhaseApplied && animator.isActiveAndEnabled && animator.HasState(0, LocomotionHash))
            {
                // Once, with the controller live: an older controller without the idle parameters still gets the phase.
                _idleParams = HasFloatParam(animator, IdleVariantHash) && HasFloatParam(animator, ReadyHash);
                animator.Play(LocomotionHash, 0, _idle.PhaseOffset);
                _idlePhaseApplied = true;
            }
            float speed = Halted ? 0f : new Vector2(vel.x, vel.z).magnitude;
            Transform ball = Ball;
            float dist = -1f, toBallYaw = _facing.Yaw;
            if (ball != null)
            {
                Vector3 d = ball.position - pos;
                d.y = 0f;
                dist = d.magnitude;
                if (dist > 1e-3f) toBallYaw = AnimMath.YawOf(d.ToSim());
            }
            _idle.Step(dt, speed, _facing.Yaw, toBallYaw, dist);
            if (_idleParams)
            {
                animator.SetFloat(IdleVariantHash, _idle.IdleVariant);
                animator.SetFloat(ReadyHash, _idle.Ready);
            }
        }

        private void ApplyPoseFreeze()
        {
            if (FreezePose == _poseFrozen) return;
            if (FreezePose)
            {
                _speedBeforeFreeze = animator.speed;
                animator.speed = 0f;
            }
            else
            {
                animator.speed = _speedBeforeFreeze;
            }
            _poseFrozen = FreezePose;
        }

        // ------------------------------------------------------------------ actions

        /// <summary>
        /// Applies <see cref="ActionPlaybackPolicy"/>: the tracker refreshes a prediction under the same id and snaps it to
        /// the resolved tick, so a same-id report whose contact moved re-plans (a playing clip is re-timed, not restarted);
        /// a report withdrawn before its contact aborts the action; a new running touch waits for the previous one to
        /// finish blending out.
        /// </summary>
        private void PollAction(Vector3 pos, Vector3 vel, float yaw)
        {
            PlayerAnimAction a = _source.CurrentAction;
            if (_plan != null && _plan.Request.Kind == AnimActionKind.Shield && a.IsNone)
            {
                AbortAction();
                return;
            }
            bool layered = !a.IsNone && _planner.ProfileFor(a.Kind).LayeredOnLocomotion;
            var decision = ActionPlaybackPolicy.Decide(_plan, _planActionId, _actionStarted, a.IsNone, a.Id, a.ContactTime,
                a.BallAtContact.ToSim(), layered, _simTime, _tickSeconds);
            switch (decision)
            {
                case ActionPlaybackDecision.Start:
                    StartPlan(a, layered, pos, vel, yaw);
                    break;
                case ActionPlaybackDecision.Replan:
                    Replan(a, pos, vel, yaw);
                    break;
                case ActionPlaybackDecision.Abort:
                    AbortAction();
                    break;
                // Keep, Defer: the current plan continues (a deferred touch is picked up once the old one ends).
            }
        }

        private ActionSyncRequest RequestFor(in PlayerAnimAction a, ActionSide side, Vector3 pos, Vector3 vel, float yaw)
        {
            Vector3 rootAtContact = a.HasRootAtContact
                ? a.RootAtContact
                : pos + vel * Mathf.Max(0f, a.ContactTime - _simTime);
            float yawAtContact = a.HasRootAtContact ? SimYawToDegrees(a.YawAtContact) : yaw;
            return new ActionSyncRequest(a.Kind, side, _simTime, a.ContactTime, pos.ToSim(),
                rootAtContact.ToSim(), yawAtContact, a.BallAtContact.ToSim(), a.Direction.ToSim(), vel.magnitude,
                EstimateNextFootfall(), pos.y);
        }

        private void StartPlan(in PlayerAnimAction a, bool layered, Vector3 pos, Vector3 vel, float yaw)
        {
            ActionSide side = a.Side;
            _touchSideOverride = false;
            if (layered)
            {
                // A dribble without touches in between (another action, or a long gap) starts a new alternation.
                if (_plan == null || !_plan.Profile.LayeredOnLocomotion) _hasLastTouchFoot &= _simTime - _lastTouchEnd < 0.6f;
                float ttc = a.ContactTime - _simTime;
                if (useLocomotionPhase && _gait.Valid)
                {
                    // Measured cycle: the foot in late swing at the contact tick.
                    side = DribbleTouchSolver.ChooseFootFromPhase(_gait.Phase, _gait.CyclesPerSecond, ttc, rightFootStrikePhase);
                }
                else
                {
                    bool hasSwing = TryEstimateNextFootfall(out ActionSide swing);
                    side = DribbleTouchSolver.ChooseFoot(hasSwing, swing, ttc, vel.magnitude,
                        _hasLastTouchFoot, _lastTouchFoot, a.Side, _planner.Stride);
                }
                // The ball's side wins over the stride: a ball 0.35 m to the right is touched with the right foot, never
                // by the left leg crossing in front of a planted right foot.
                Vector3 rootC = a.HasRootAtContact ? a.RootAtContact : pos + vel * Mathf.Max(0f, ttc);
                float yawC = a.HasRootAtContact ? SimYawToDegrees(a.YawAtContact) : yaw;
                SimVec3 ballLocal = DribbleTouchSolver.BallLocal(a.BallAtContact.ToSim(), rootC.ToSim(), yawC);
                side = DribbleTouchSolver.ChooseTouchFoot(side, ballLocal.X, out _touchSideOverride);
                _hasLastTouchFoot = true;
                _lastTouchFoot = side;
            }

            var request = RequestFor(a, side, pos, vel, yaw);
            EndAction();
            _plan = _planner.Plan(request);
            _planActionId = a.Id;
            _planSkill = a.Skill;
            _actionStarted = false;
            _contactFired = false;
        }

        /// <summary>Same action, new contact (snapped to the resolved tick, or a refreshed prediction).</summary>
        private void Replan(in PlayerAnimAction a, Vector3 pos, Vector3 vel, float yaw)
        {
            ActionSyncPlan old = _plan;
            bool layered = old.Profile.LayeredOnLocomotion;
            // Keep the foot of a touch and the side of a clip already playing (no mid-clip mirror flip).
            ActionSide side = layered || _actionStarted ? old.Request.Side : a.Side;
            ActionSyncPlan fresh = _planner.Plan(RequestFor(a, side, pos, vel, yaw));
            _planSkill = a.Skill;
            if (_actionStarted && !layered)
            {
                if (old.Request.Kind != fresh.Request.Kind)
                {
                    int state = ResolveActionStateHash(fresh.Request.Kind, _planSkill, out _);
                    animator.SetFloat(ActionRateHash, fresh.Timing.PlaybackRate);
                    if (animator.HasState(actionLayer, state))
                        animator.CrossFadeInFixedTime(state, actionCrossFade, actionLayer, fresh.Timing.StartOffset);
                }
                else
                {
                    // Clip already playing: continue from the frame shown now at the rate that lands the new contact.
                    ActionTimingPlan timing = ActionPlaybackPolicy.Retime(old.Timing, fresh.Profile, _simTime, a.ContactTime);
                    fresh = new ActionSyncPlan(fresh.Request, fresh.Profile, timing, fresh.Warp, fresh.Ik, fresh.HasStridePlan, fresh.Stride);
                    animator.SetFloat(ActionRateHash, timing.PlaybackRate);
                }
            }
            _plan = fresh;
            // _actionStarted and _contactFired carry over: the same action is still playing.
        }

        /// <summary>The action was withdrawn before its contact (deflection, someone else got the ball): stop it.</summary>
        private void AbortAction()
        {
            if (_plan == null) return;
            if (_plan.Profile.LayeredOnLocomotion) _lastTouchEnd = _simTime;
            else if (_actionStarted && animator.HasState(actionLayer, LocomotionHash))
                animator.CrossFadeInFixedTime(LocomotionHash, actionCrossFade * 2f, actionLayer);
            EndAction();
        }

        /// <summary>Tracks the Locomotion state's normalised time for the touch-foot choice; reset outside it.</summary>
        private void SampleGait(float dt)
        {
            if (!useLocomotionPhase || Halted || (_backend != null && _backend.IsActive) || animator.IsInTransition(0))
            {
                _gait.Reset();
                return;
            }
            AnimatorStateInfo st = animator.GetCurrentAnimatorStateInfo(0);
            if (st.shortNameHash != LocomotionHash)
            {
                _gait.Reset();
                return;
            }
            _gait.Push(st.normalizedTime, dt);
        }

        /// <summary>
        /// Touch IK multiplier for the strike foot now: 1 in swing, down to <see cref="plantedTouchIkScale"/> while it is
        /// planted, so the IK never drags a grounded foot (foot skate). Uses the measured gait when available, otherwise
        /// the pose (the strike foot is the lower foot and at ground height).
        /// </summary>
        private float StrikeFootSwingScale(ContactEffector strike)
        {
            if (strike != ContactEffector.LeftFoot && strike != ContactEffector.RightFoot) return 1f;
            ActionSide foot = strike == ContactEffector.LeftFoot ? ActionSide.Left : ActionSide.Right;
            if (useLocomotionPhase && _gait.Valid && !animator.IsInTransition(0))
            {
                AnimatorStateInfo st = animator.GetCurrentAnimatorStateInfo(0);
                if (st.shortNameHash == LocomotionHash)
                {
                    float w = DribbleTouchSolver.SwingWeight(foot, DribbleTouchSolver.Wrap01(st.normalizedTime),
                        rightFootStrikePhase, stanceFraction);
                    return Mathf.Lerp(PlantedTouchFloor, 1f, w);
                }
            }
            if (!animator.isHuman) return 1f;
            Transform lf = animator.GetBoneTransform(HumanBodyBones.LeftFoot);
            Transform rf = animator.GetBoneTransform(HumanBodyBones.RightFoot);
            if (lf == null || rf == null) return 1f;
            Transform me = foot == ActionSide.Left ? lf : rf, other = foot == ActionSide.Left ? rf : lf;
            bool planted = me.position.y <= other.position.y
                           && me.position.y - transform.position.y <= ContactIkSolver.DefaultAnkleHeight + 0.05f;
            return planted ? PlantedTouchFloor : 1f;
        }

        /// <summary>IK floor for a planted strike foot: none normally; a ball-side foot chosen over the stride still pushes.</summary>
        private float PlantedTouchFloor => _touchSideOverride
            ? Mathf.Max(plantedTouchIkScale, DribbleTouchSolver.SideOverridePlantedScale)
            : plantedTouchIkScale;

        private void UpdateActionPlayback()
        {
            if (_plan == null) return;
            ActionTimingPlan timing = _plan.Timing;

            if (_plan.Profile.LayeredOnLocomotion)
            {
                UpdateLayeredAction();
                return;
            }

            if (!_actionStarted && _simTime >= timing.StartTime)
            {
                // Compensate for frame granularity: we may already be slightly past the planned start.
                float clipOffset = timing.StartOffset + (_simTime - timing.StartTime) * timing.PlaybackRate;
                int state = ResolveActionStateHash(_plan.Request.Kind, _planSkill, out string stateName);
                animator.SetFloat(ActionRateHash, timing.PlaybackRate);
                animator.SetBool(MirrorHash, _plan.Request.Side == ActionSide.Left);
                if (animator.HasState(actionLayer, state))
                    animator.CrossFadeInFixedTime(state, actionCrossFade, actionLayer, clipOffset);
                else
                    Debug.LogWarning($"{name}: Animator has no state '{stateName}'", this);
                _actionStarted = true;
                TriggerInertializeEntry();
                if (_backend != null && _backend.IsActive) _backend.SetActionOverride(true, _plan.Request.Kind);
                ActionStarted?.Invoke(this, _plan);
            }

            if (_simTime > _plan.EndTime) EndAction();
        }

        private int ResolveActionStateHash(AnimActionKind kind, SkillMoveKind skill, out string stateName)
        {
            if (kind == AnimActionKind.SkillMove && skill != SkillMoveKind.None)
            {
                stateName = SimAnimActionTracker.SkillStateFor(skill);
                int skillHash = Animator.StringToHash(stateName);
                if (animator.HasState(actionLayer, skillHash)) return skillHash;
            }
            stateName = AnimStateNames.StateFor(kind);
            return Animator.StringToHash(stateName);
        }

        /// <summary>
        /// Running dribble touch: the Animator (or motion-matching backend) stays in locomotion; the touch is only the
        /// strike-foot IK envelope applied in <see cref="HandleAnimatorIK"/>. There is no clip contact event, so the
        /// contact is reported on the first frame at or past the contact tick.
        /// </summary>
        private void UpdateLayeredAction()
        {
            if (!_actionStarted && _simTime >= _plan.Ik.StrikeRampStart)
            {
                _actionStarted = true;
                ActionStarted?.Invoke(this, _plan);
            }
            if (_actionStarted && !_contactFired && _simTime >= _plan.Request.ContactTime) HandleContactEvent();
            if (_simTime > _plan.EndTime)
            {
                _lastTouchEnd = _simTime;
                EndAction();
            }
        }

        private void EndAction()
        {
            if (_plan == null) return;
            bool wasStarted = _actionStarted;
            bool wasLayered = _plan.Profile.LayeredOnLocomotion;
            if (wasStarted && !wasLayered && _backend != null && _backend.IsActive)
                _backend.SetActionOverride(false, _plan.Request.Kind);
            _plan = null;
            _planSkill = SkillMoveKind.None;
            _actionStarted = false;
            if (wasStarted && !wasLayered) TriggerInertializeExit();
            else if (!enableInertializer) ResetVisualRoot();
        }

        private void TriggerInertializeEntry()
        {
            if (!enableInertializer || !_hasShownPose || _plan == null) return;
            float targetYaw = AnimMath.WrapAngle(_facing.Yaw + _plan.Warp.YawAt(_simTime));
            Vector3 targetWarp = _plan.Warp.TranslationAt(_simTime).ToUnity();
            _yawInertializer.TransitionFromOutput(_shownYaw, _shownYawVel, targetYaw, 0f);
            _leanFwdInertializer.TransitionFromOutput(_shownLeanFwd, _shownLeanFwdVel, _lean.ForwardDeg, 0f);
            _leanRightInertializer.TransitionFromOutput(_shownLeanRight, _shownLeanRightVel, _lean.RightDeg, 0f);
            _warpInertializer.TransitionFromOutput(_shownWarp.ToSim(), _shownWarpVel.ToSim(), targetWarp.ToSim(), SimVec3.Zero);
        }

        private void TriggerInertializeExit()
        {
            if (!enableInertializer || !_hasShownPose)
            {
                ResetVisualRoot();
                return;
            }
            _yawInertializer.TransitionFromOutput(_shownYaw, _shownYawVel, _facing.Yaw, _facing.YawRate);
            _leanFwdInertializer.TransitionFromOutput(_shownLeanFwd, _shownLeanFwdVel, _lean.ForwardDeg, 0f);
            _leanRightInertializer.TransitionFromOutput(_shownLeanRight, _shownLeanRightVel, _lean.RightDeg, 0f);
            _warpInertializer.TransitionFromOutput(_shownWarp.ToSim(), _shownWarpVel.ToSim(), SimVec3.Zero, SimVec3.Zero);
        }

        private void ResetVisualRoot()
        {
            if (visualRoot == null || visualRoot == transform) return;
            visualRoot.localPosition = Vector3.zero;
            visualRoot.localRotation = BodyRotation(0f);
        }

        /// <summary>
        /// Visual-root rotation relative to the sim root: the shown-facing offset (smoothed turn) plus the action yaw
        /// warp, then the lean (pitch forward, bank right) about the feet.
        /// </summary>
        private Quaternion BodyRotation(float warpYaw)
        {
            float yawOffset = AnimMath.DeltaAngle(_simYaw, _facing.Yaw) + warpYaw;
            return Quaternion.Euler(0f, yawOffset, 0f) * Quaternion.Euler(_lean.ForwardDeg, 0f, -_lean.RightDeg);
        }

        private void ApplyWarp(float dt, bool teleported)
        {
            float targetWarpYaw = _plan != null ? _plan.Warp.YawAt(_simTime) : 0f;
            float targetYaw = AnimMath.WrapAngle(_facing.Yaw + targetWarpYaw);
            float targetLeanFwd = _lean.ForwardDeg;
            float targetLeanRight = _lean.RightDeg;
            Vector3 targetWarp = _plan != null ? _plan.Warp.TranslationAt(_simTime).ToUnity() : Vector3.zero;

            if (!_hasShownPose || teleported || Halted)
            {
                _yawInertializer.Reset();
                _leanFwdInertializer.Reset();
                _leanRightInertializer.Reset();
                _warpInertializer.Reset();
                _shownYaw = _prevShownYaw = targetYaw;
                _shownLeanFwd = _prevShownLeanFwd = targetLeanFwd;
                _shownLeanRight = _prevShownLeanRight = targetLeanRight;
                _shownWarp = _prevShownWarp = targetWarp;
                _shownYawVel = _shownLeanFwdVel = _shownLeanRightVel = 0f;
                _shownWarpVel = Vector3.zero;
                _hasShownPose = true;
            }
            else if (enableInertializer)
            {
                float yawHl = _plan != null ? 0.05f : 0.11f;
                float warpHl = _plan != null ? 0.04f : 0.09f;
                _shownYaw = _yawInertializer.Step(targetYaw, dt, yawHl);
                _shownLeanFwd = _leanFwdInertializer.Step(targetLeanFwd, dt, 0.11f);
                _shownLeanRight = _leanRightInertializer.Step(targetLeanRight, dt, 0.11f);
                _shownWarp = _warpInertializer.Step(targetWarp.ToSim(), dt, warpHl).ToUnity();
                if (dt > 1e-4f)
                {
                    _shownYawVel = AnimMath.DeltaAngle(_prevShownYaw, _shownYaw) / dt;
                    _shownLeanFwdVel = (_shownLeanFwd - _prevShownLeanFwd) / dt;
                    _shownLeanRightVel = (_shownLeanRight - _prevShownLeanRight) / dt;
                    _shownWarpVel = (_shownWarp - _prevShownWarp) / dt;
                }
                _prevShownYaw = _shownYaw;
                _prevShownLeanFwd = _shownLeanFwd;
                _prevShownLeanRight = _shownLeanRight;
                _prevShownWarp = _shownWarp;
            }
            else
            {
                _shownYaw = targetYaw;
                _shownLeanFwd = targetLeanFwd;
                _shownLeanRight = targetLeanRight;
                _shownWarp = targetWarp;
            }

            if (visualRoot == null || visualRoot == transform)
            {
                // No separate visual: show the smoothed facing on the root itself.
                if (followSimTransform) transform.rotation = Quaternion.Euler(0f, _shownYaw, 0f);
                return;
            }

            float diveRollDeg = 0f;
            float diveLiftY = 0f;
            float diveLatShiftX = 0f;
            if (_plan != null && _actionStarted && IsGoalkeeperDiveKind(_plan.Request.Kind))
            {
                ComputeDivePose(_plan.Request, _plan.Timing, _simTime, _shownYaw, out diveRollDeg, out diveLiftY, out diveLatShiftX);
            }
            CurrentDiveRollDeg = diveRollDeg;
            CurrentDiveLiftY = diveLiftY;

            float yawOffset = AnimMath.DeltaAngle(_simYaw, _shownYaw);
            Vector3 diveLocalOffset = Quaternion.Euler(0f, yawOffset, 0f) * new Vector3(diveLatShiftX, diveLiftY, 0f);
            visualRoot.localPosition = transform.InverseTransformVector(_shownWarp) + diveLocalOffset;
            visualRoot.localRotation = Quaternion.Euler(0f, yawOffset, 0f)
                * Quaternion.Euler(_shownLeanFwd, 0f, -_shownLeanRight + diveRollDeg);
        }

        private void LateUpdate()
        {
            // Full-body bone-floor clearance guard: during full-body dives, post-dive drops, or ground slides, prevent
            // Animator RootT.y drops from burying feet, toes, knees, hips, torso, arms, or hands below pitch turf.
            if (animator == null || !animator.isHuman || visualRoot == null || visualRoot == transform) return;
            bool checkFloor = (_plan != null && !_plan.Profile.LayeredOnLocomotion && _actionStarted)
                || CurrentDiveLiftY > 0.01f
                || animator.GetCurrentAnimatorStateInfo(actionLayer).shortNameHash != LocomotionHash;
            if (!checkFloor) return;
            float minY = float.MaxValue;
            HumanBodyBones[] floorBones = s_floorBones;
            for (int i = 0; i < floorBones.Length; i++)
            {
                Transform b = animator.GetBoneTransform(floorBones[i]);
                if (b != null && b.position.y < minY) minY = b.position.y;
            }
            float lift = ComputeFloorLiftY(minY, transform.position.y, 0.07f);
            if (lift > 0f) visualRoot.position += Vector3.up * lift;
        }

        /// <summary>Pure testable floor-clearance lift (m) keeping the lowest tracked skeleton bone above turf.</summary>
        public static float ComputeFloorLiftY(float minBoneY, float rootGroundY, float clearance = 0.07f)
        {
            float targetY = rootGroundY + clearance;
            if (minBoneY < targetY && minBoneY > targetY - 1.5f) return targetY - minBoneY;
            return 0f;
        }

        private static readonly HumanBodyBones[] s_floorBones =
        {
            HumanBodyBones.Hips, HumanBodyBones.Spine, HumanBodyBones.Chest, HumanBodyBones.Head,
            HumanBodyBones.LeftUpperLeg, HumanBodyBones.RightUpperLeg,
            HumanBodyBones.LeftLowerLeg, HumanBodyBones.RightLowerLeg,
            HumanBodyBones.LeftFoot, HumanBodyBones.RightFoot,
            HumanBodyBones.LeftToes, HumanBodyBones.RightToes,
            HumanBodyBones.LeftUpperArm, HumanBodyBones.RightUpperArm,
            HumanBodyBones.LeftHand, HumanBodyBones.RightHand,
        };

        private static bool IsGoalkeeperDiveKind(AnimActionKind kind) =>
            kind == AnimActionKind.GoalkeeperDive || kind == AnimActionKind.GkDiveHigh || kind == AnimActionKind.GkDiveLow;

        /// <summary>
        /// Computes physically grounded lateral dive roll, airborne pelvis lift, and reach-scaled lateral launch shift
        /// derived directly from the ball's signed local-X offset in the keeper's visual facing frame so head and
        /// outstretched gloves always launch TOWARD the ball rather than rolling away.
        /// </summary>
        public static void ComputeDivePose(in ActionSyncRequest req, in ActionTimingPlan timing, float simTime,
            float shownYawDeg, out float rollDeg, out float liftY, out float latShiftX)
        {
            rollDeg = 0f;
            liftY = 0f;
            latShiftX = 0f;
            float dx = req.BallAtContact.X - req.RootAtContact.X;
            float dz = req.BallAtContact.Z - req.RootAtContact.Z;
            float horizReach = Mathf.Sqrt(dx * dx + dz * dz);
            if (horizReach <= 0.85f && req.Kind != AnimActionKind.GkDiveHigh && req.Kind != AnimActionKind.GkDiveLow)
                return;

            float launchDur = Mathf.Max(0.14f, req.ContactTime - timing.StartTime);
            float tSinceStart = simTime - timing.StartTime;
            float uLaunch = Mathf.Clamp01(tSinceStart / launchDur);
            float launchArc = Mathf.Sin(uLaunch * Mathf.PI * 0.5f);
            float post = Mathf.Max(0f, simTime - req.ContactTime);
            float holdFade = post <= 0.22f ? 1f : Mathf.Clamp01(1f - (post - 0.22f) / 0.48f);
            float env = launchArc * holdFade;
            if (env <= 0.001f) return;

            bool highDive = req.Kind == AnimActionKind.GkDiveHigh || req.BallAtContact.Y >= 1.00f;
            // Unity left-handed yaw around +Y: right = (cos(yaw), 0, -sin(yaw)).
            float yawRad = shownYawDeg * Mathf.Deg2Rad;
            float ballLocalX = dx * Mathf.Cos(yawRad) - dz * Mathf.Sin(yawRad);
            float sideSign = Mathf.Abs(ballLocalX) > 0.05f
                ? (ballLocalX >= 0f ? 1f : -1f)
                : (req.Side == ActionSide.Right ? 1f : -1f);
            // Negative Z euler rolls local +Y (head & outstretched gloves) toward local +X (keeper's right).
            float peakRoll = highDive ? 74f : 66f;
            rollDeg = -sideSign * peakRoll * env;
            liftY = (highDive ? 0.56f : 0.30f) * env;
            float absLat = Mathf.Abs(ballLocalX);
            float reachShift = Mathf.Clamp(absLat - 0.55f, highDive ? 0.35f : 0.25f, 1.35f);
            latShiftX = sideSign * reachShift * env;
        }

        /// <summary>Called by <see cref="PlayerAnimatorHooks"/> on the clip's contact frame.</summary>
        public void HandleContactEvent()
        {
            if (_plan == null || _contactFired) return;
            _contactFired = true;
            LastContactError = _simTime - _plan.Request.ContactTime;
            ContactReached?.Invoke(this, _plan, LastContactError);
        }

        // ------------------------------------------------------------------ locomotion

        /// <summary>
        /// Ground distance this body's feet cover per locomotion cycle relative to the UAL2 mannequin the gait table was
        /// measured on (1 = mannequin). Set at spawn, e.g. <see cref="AthleteBody.GaitScale"/> for the Blender athlete.
        /// </summary>
        public float GaitScale { get; set; } = 1f;

        private void DriveLocomotion(float dt, Vector3 pos, Vector3 vel, float yaw, float gaitStrafe, float gaitForward)
        {
            float speed = Halted ? 0f : vel.magnitude;
            Vector3 desired = Halted ? Vector3.zero : _source.DesiredVelocity;
            desired.y = 0f;

            if (_backend != null && _backend.IsActive)
            {
                var frame = new LocomotionFrame(_simTime, dt, pos, vel, _acceleration, desired, yaw, _yawRate,
                    _source.IsSprinting, 1f);
                _backend.DriveLocomotion(frame);
                return;
            }

            if (Halted)
            {
                // Stopped clock (whistle, half time): settle to idle over a short blend instead of popping upright.
                gaitStrafe = 0f;
                gaitForward = 0f;
            }
            else if (_gaitSolver.Mode == LocomotionMode.Idle && Mathf.Abs(_facing.YawRate) > turnInPlaceStepRate)
            {
                // Turning on the spot: a short stepping cycle (slow walk) so the feet go round with the body.
                float k = Mathf.Clamp01((Mathf.Abs(_facing.YawRate) - turnInPlaceStepRate) / 300f);
                gaitForward = Mathf.Max(gaitForward, 0.55f * LocomotionGaitTable.WalkSpeed * k);
            }

            float damp = Halted ? parameterDampTime * 1.5f : parameterDampTime;
            animator.SetFloat(SpeedHash, speed, damp, dt);
            animator.SetFloat(ForwardHash, gaitForward, damp, dt);
            animator.SetFloat(StrafeHash, gaitStrafe, damp, dt);
            animator.SetFloat(TurnRateHash, Halted ? 0f : _yawRate, damp, dt);
            if (!_guardChecked && animator.runtimeAnimatorController != null)
            {
                _guardParam = HasFloatParam(animator, GuardHash); // controllers built before the side-step clip lack it
                _guardChecked = true;
            }
            if (_guardParam)
            {
                // Side-on posture: the defensive jockey only out of possession, an upright side-step otherwise.
                bool defending = !(_source is IPlayerAnimPossession possession) || possession.OutOfPossession;
                _guard = StrafePosture.Step(_guard, defending, dt);
                animator.SetFloat(GuardHash, _guard);
            }

            // Rate from the blend the tree shows NOW (damped), so the feet match the ground through every transition.
            float shownF = animator.GetFloat(ForwardHash), shownS = animator.GetFloat(StrafeHash);
            float shown = Mathf.Sqrt(shownF * shownF + shownS * shownS);
            // The tree position is in the gait table's m/s (clips measured on the UAL2 mannequin); on another body the same
            // blend covers GaitScale times that ground speed, so the rate is solved against the scaled speed.
            float rate = speed < _gaitSolver.IdleSpeed ? (_idle != null ? _idle.IdleRate : 1f) : _gaitSolver.RateFor(speed, shown * GaitScale);
            if (!Halted && _plan != null && _plan.HasStridePlan && !_actionStarted && _simTime < _plan.Ik.PlantTime)
                rate = _plan.Stride.CadenceScale; // run-up: land the plant foot on time
            animator.SetFloat(LocoRateHash, rate);
            LocomotionRate = rate;
        }

        private ActionSide EstimateNextFootfall() => TryEstimateNextFootfall(out ActionSide next) ? next : ActionSide.Right;

        /// <summary>The foot in the air now (lands next), read from the pose; false when the rig has no humanoid feet.</summary>
        private bool TryEstimateNextFootfall(out ActionSide next)
        {
            next = ActionSide.Right;
            if (animator == null || !animator.isHuman) return false;
            Transform lf = animator.GetBoneTransform(HumanBodyBones.LeftFoot);
            Transform rf = animator.GetBoneTransform(HumanBodyBones.RightFoot);
            if (lf == null || rf == null) return false;
            // The lower foot is in stance; the other one lands next.
            next = lf.position.y <= rf.position.y ? ActionSide.Right : ActionSide.Left;
            return true;
        }

        // ------------------------------------------------------------------ IK

        /// <summary>Set an external IK goal (dribble touch, foot lock). Weight 0 clears it.</summary>
        public void SetExternalIkGoal(AvatarIKGoal goal, Vector3 position, float weight)
        {
            int i = (int)goal;
            _extIkPos[i] = position;
            _extIkWeight[i] = Mathf.Clamp01(weight);
        }

        public void ClearExternalIkGoals()
        {
            for (int i = 0; i < _extIkWeight.Length; i++) _extIkWeight[i] = 0f;
        }

        /// <summary>Called by <see cref="PlayerAnimatorHooks"/>. Requires "IK Pass" on the layer.</summary>
        public void HandleAnimatorIK(int layerIndex)
        {
            if (animator == null) return;

            for (int i = 0; i < 4; i++)
            {
                animator.SetIKPositionWeight((AvatarIKGoal)i, 0f);
                animator.SetIKRotationWeight((AvatarIKGoal)i, 0f);
            }
            animator.SetLookAtWeight(0f);
            _actionLookAt = false;

            bool contactLeftFoot = false;
            bool contactRightFoot = false;

            if (enableContactIk && _plan != null && _actionStarted)
            {
                ContactIkTargets ik = _plan.Ik;
                bool layered = _plan.Profile.LayeredOnLocomotion;
                // Dribble touch: short in/out envelope around the contact tick, capped so the run cycle still shows.
                float ws = ik.StrikeWeightAt(_simTime) * (layered ? dribbleTouchIkWeight : 1f);
                if (layered && ws > 0f) ws *= StrikeFootSwingScale(ik.StrikeEffector);
                // Aim at the ball as drawn (scaled up and resting on the grass), not inside it at the sim ball's surface.
                SimVec3 simBall = _plan.Request.BallAtContact;
                float vr = VisualBallRadius;
                bool foot = ik.StrikeEffector == ContactEffector.LeftFoot || ik.StrikeEffector == ContactEffector.RightFoot;
                SimVec3 strike = foot ? VisualBallContact.StrikeTarget(ik.StrikeTarget, simBall, ballRadius, vr) : ik.StrikeTarget;
                if (ws > 0f)
                {
                    ApplyEffector(ik.StrikeEffector, strike.ToUnity(), ws);
                    if (ik.StrikeEffector == ContactEffector.LeftFoot) contactLeftFoot = true;
                    else if (ik.StrikeEffector == ContactEffector.RightFoot) contactRightFoot = true;
                }
                float wp = ik.PlantWeightAt(_simTime);
                SimVec3 plant = VisualBallContact.PlantTarget(ik.PlantTarget, simBall, ballRadius, vr);
                if (wp > 0f)
                {
                    ApplyEffector(ik.PlantEffector, plant.ToUnity(), wp);
                    if (ik.PlantEffector == ContactEffector.LeftFoot) contactLeftFoot = true;
                    else if (ik.PlantEffector == ContactEffector.RightFoot) contactRightFoot = true;
                }
                if (_plan.Request.Kind != AnimActionKind.Header && ws > 0f)
                {
                    animator.SetLookAtWeight(ws * lookAtWeight * (layered ? dribbleTouchLookAtScale : 1f), 0.2f, 0.9f, 0f, 0.5f);
                    animator.SetLookAtPosition(VisualBallContact.VisualCentre(simBall, ballRadius, vr).ToUnity());
                    _actionLookAt = true;
                }
            }

            ApplyFootLock(contactLeftFoot, contactRightFoot);

            // Idle/slow look-around: the head follows the ball in saccades (IdleVariety), when no action owns the head.
            if (!_actionLookAt && _idle != null && !Halted && _idle.LookWeight > 0.01f &&
                (_plan == null || _plan.Profile.LayeredOnLocomotion))
            {
                Transform head = animator.isHuman ? animator.GetBoneTransform(HumanBodyBones.Head) : null;
                Vector3 eye = head != null ? head.position : transform.position + Vector3.up * 1.6f;
                SimVec3 f = AnimMath.Forward(_facing.Yaw + _idle.LookYaw);
                Vector3 target = eye + new Vector3(f.X, -0.12f, f.Z) * 10f;
                animator.SetLookAtWeight(_idle.LookWeight * lookAtWeight, 0.05f, 0.8f, 0f, 0.6f);
                animator.SetLookAtPosition(target);
            }

            for (int i = 0; i < 4; i++)
            {
                if (_extIkWeight[i] <= 0f) continue;
                animator.SetIKPositionWeight((AvatarIKGoal)i, _extIkWeight[i]);
                animator.SetIKPosition((AvatarIKGoal)i, _extIkPos[i]);
            }

            IkPass?.Invoke(animator, layerIndex);
        }

        private void ApplyFootLock(bool contactLeftFoot, bool contactRightFoot)
        {
            if (!enableFootLock || !animator.isHuman) return;
            if (Halted || (_backend != null && _backend.IsActive))
            {
                _footLock.Reset();
                return;
            }

            bool fullBodyAction = _plan != null && !_plan.Profile.LayeredOnLocomotion && _actionStarted;
            bool extL = _extIkWeight[(int)AvatarIKGoal.LeftFoot] > 0f;
            bool extR = _extIkWeight[(int)AvatarIKGoal.RightFoot] > 0f;
            bool allowL = !fullBodyAction && !contactLeftFoot && !extL;
            bool allowR = !fullBodyAction && !contactRightFoot && !extR;

            Vector3 animL = animator.GetIKPosition(AvatarIKGoal.LeftFoot);
            Vector3 animR = animator.GetIKPosition(AvatarIKGoal.RightFoot);
            float groundY = transform.position.y;
            bool lockL = false, lockR = false;

            if (!fullBodyAction && useLocomotionPhase && _gait.Valid && !animator.IsInTransition(0))
            {
                AnimatorStateInfo st = animator.GetCurrentAnimatorStateInfo(0);
                if (st.shortNameHash == LocomotionHash)
                {
                    float phase = DribbleTouchSolver.Wrap01(st.normalizedTime);
                    float maxH = _footLockConfig.AnkleHeight + 0.14f;
                    lockL = allowL && DribbleTouchSolver.IsPlanted(ActionSide.Left, phase, rightFootStrikePhase, stanceFraction) && (animL.y - groundY <= maxH);
                    lockR = allowR && DribbleTouchSolver.IsPlanted(ActionSide.Right, phase, rightFootStrikePhase, stanceFraction) && (animR.y - groundY <= maxH);
                }
            }
            else if (!fullBodyAction)
            {
                float speed = _prevVelocity.magnitude;
                bool turningInPlace = speed < _gaitSolver.IdleSpeed && Mathf.Abs(_facing.YawRate) > turnInPlaceStepRate;
                if (!turningInPlace)
                {
                    float maxH = _footLockConfig.AnkleHeight + 0.06f;
                    if (allowL && animL.y - groundY <= maxH && (animL.y <= animR.y + 0.01f || speed < _gaitSolver.IdleSpeed))
                        lockL = true;
                    if (allowR && animR.y - groundY <= maxH && (animR.y <= animL.y + 0.01f || speed < _gaitSolver.IdleSpeed))
                        lockR = true;
                }
            }

            SimVec3 rootPos = transform.position.ToSim();
            SimVec3 targetL = _footLock.UpdateFoot(ActionSide.Left, lockL, animL.ToSim(), rootPos, groundY, _ikDt, _footLockConfig, out float wL);
            SimVec3 targetR = _footLock.UpdateFoot(ActionSide.Right, lockR, animR.ToSim(), rootPos, groundY, _ikDt, _footLockConfig, out float wR);
            if (allowL && wL > 0.001f) SetGoal(AvatarIKGoal.LeftFoot, targetL.ToUnity(), wL);
            if (allowR && wR > 0.001f) SetGoal(AvatarIKGoal.RightFoot, targetR.ToUnity(), wR);
        }

        private void ApplyEffector(ContactEffector effector, Vector3 target, float weight)
        {
            switch (effector)
            {
                case ContactEffector.LeftFoot: SetGoal(AvatarIKGoal.LeftFoot, target, weight); break;
                case ContactEffector.RightFoot: SetGoal(AvatarIKGoal.RightFoot, target, weight); break;
                case ContactEffector.LeftHand: SetGoal(AvatarIKGoal.LeftHand, target, weight); break;
                case ContactEffector.RightHand: SetGoal(AvatarIKGoal.RightHand, target, weight); break;
                case ContactEffector.Head:
                    // Mecanim has no head position goal: aim head and torso at the ball; the warp moves the body under it.
                    animator.SetLookAtWeight(weight * lookAtWeight, 0.4f, 1f, 0f, 0.5f);
                    animator.SetLookAtPosition(target);
                    break;
            }
        }

        private void SetGoal(AvatarIKGoal goal, Vector3 target, float weight)
        {
            animator.SetIKPositionWeight(goal, weight);
            animator.SetIKPosition(goal, target);
        }
    }
}
