using System;
using System.Collections.Generic;
using System.IO;
using OpenFifa.Core;
using OpenFifa.Gameplay.SinglePlayer.UI;
using UnityEngine;
using UnityEngine.InputSystem;

namespace OpenFifa.Gameplay.SinglePlayer
{
    /// <summary>
    /// Runtime entry point for OpenFootball single player. Builds the 105 x 68 m pitch (PitchBuilder), goals, ball,
    /// 22 player visuals (the Quaternius mannequin with <see cref="PlayerAnimationDriver"/> when a model is assigned,
    /// capsules otherwise), the broadcast camera and the HUD, then runs a <see cref="SinglePlayerMatchSession"/> every
    /// frame. Rosters come from StreamingAssets (plus user files in persistentDataPath); commentary is shown as subtitles.
    ///
    /// Command line (player or batch editor): -spLevel 0..6, -spSeed N, -spHalf seconds, -spAutoStart, -spAiVsAi,
    /// -spHome clubId, -spAway clubId, -spLeague leagueId (ids from the roster JSON; both clubs from one league),
    /// -spCapture dir (see <see cref="SinglePlayerCapture"/>), -spForceOffside (capture: centre the clip on an offside).
    ///
    /// Offside: the sim owns the rule, the stoppage and the indirect free kick. Every frame's sim events go through a
    /// <see cref="SimOffsideDecisionSource"/>; its decisions only drive <see cref="OffsidePresentation"/> (flag, whistle
    /// event, slow motion into a freeze, the camera cut with the two lines, the HUD banner). Presentation only: the sim
    /// still steps the same ticks, just later in real time.
    /// </summary>
    [DefaultExecutionOrder(-50)]
    public sealed class SinglePlayerMatchController : MonoBehaviour
    {
        public const string ProductName = "OpenFootball";

        [Header("Visuals")]
        [Tooltip("Player model (e.g. Assets/Animations/Quaternius/UAL2/UAL2_Standard.fbx). Empty = Resources/OpenFootball/PlayerModel, else capsules.")]
        [SerializeField] private GameObject _playerModelPrefab;
        [Tooltip("Footballer.controller built by OpenFootball > Animation > Build Footballer Animator.")]
        [SerializeField] private RuntimeAnimatorController _animatorController;

        [Header("Match")]
        [SerializeField] private TeamAIDifficultyLevel _level = TeamAIDifficultyLevel.Professional;
        [SerializeField] private ulong _seed = 1;
        [Tooltip("Sim seconds per half (360 = a 12-minute match).")]
        [SerializeField] private float _halfSeconds = 360f;
        [Tooltip("Match weather; sets the pitch condition for ball roll and bounce (rain = wet, snow = heavy).")]
        [SerializeField] private WeatherType _weather = WeatherType.Clear;
        [Tooltip("Force a pitch condition instead of the weather's (Normal = use the weather's).")]
        [SerializeField] private PitchSurface _surfaceOverride = PitchSurface.Normal;
        [Tooltip("Stadium lighting preset (Daylight, Dusk, Night); overridable via -spTimeOfDay.")]
        [SerializeField] private StadiumTimeOfDay _timeOfDay = StadiumTimeOfDay.Daylight;
        [Tooltip("Skip the difficulty picker.")]
        [SerializeField] private bool _autoStart;
        [Tooltip("Attract mode: the team AI also controls the user's player.")]
        [SerializeField] private bool _aiVsAi;
        [SerializeField] private SimTeam _humanTeam = SimTeam.Home;
        [Tooltip("Drive the user's player with the deterministic ScriptedGamepadBot (soak runs, captures).")]
        [SerializeField] private bool _scriptedHuman;

        public GameObject PlayerModelPrefab { get => _playerModelPrefab; set => _playerModelPrefab = value; }
        public RuntimeAnimatorController AnimatorController { get => _animatorController; set => _animatorController = value; }
        public TeamAIDifficultyLevel Level { get => _level; set => _level = value; }
        public ulong Seed { get => _seed; set => _seed = value; }
        public float HalfSeconds { get => _halfSeconds; set => _halfSeconds = value; }
        public WeatherType Weather { get => _weather; set => _weather = value; }
        public PitchSurface SurfaceOverride { get => _surfaceOverride; set => _surfaceOverride = value; }
        public StadiumTimeOfDay TimeOfDay { get => _timeOfDay; set => _timeOfDay = value; }
        public bool AutoStart { get => _autoStart; set => _autoStart = value; }
        public bool AiVsAi { get => _aiVsAi; set => _aiVsAi = value; }
        public SimTeam HumanTeam { get => _humanTeam; set => _humanTeam = value; }
        public bool ScriptedHuman { get => _scriptedHuman; set => _scriptedHuman = value; }

        public SinglePlayerMatchSession Session { get; private set; }
        public SinglePlayerInput Input { get; private set; }
        public SinglePlayerCamera BroadcastCamera { get; private set; }
        public List<RosterLeague> Leagues { get; } = new List<RosterLeague>();
        public List<string> RosterProblems { get; } = new List<string>();
        public int HomeClubIndex { get; set; }
        public int AwayClubIndex { get; set; } = 1;
        /// <summary>League the clubs are picked from (index into <see cref="Leagues"/>; -spLeague/-spHome/-spAway set it).</summary>
        public int LeagueIndex { get; set; }
        /// <summary>Club ids asked for on the command line (null = default), resolved after the rosters load.</summary>
        public string ArgLeague, ArgHome, ArgAway;
        /// <summary>
        /// -spHomeStyle / -spAwayStyle: force a team style (e.g. park-the-bus, high-press) over the club's own. The preset
        /// is used as written (TeamAITactics.FromStyle): the club's reputation offset (RosterMatchBuilder.TacticsFor) is
        /// dropped, so two clubs forced to one style press and hold their line identically. Meant for captures and tests.
        /// </summary>
        public string ArgHomeStyle, ArgAwayStyle;
        private int _defaultLeague, _defaultHome, _defaultAway = 1;
        public RosterClub HomeClub { get; private set; }
        public RosterClub AwayClub { get; private set; }
        public string[] Names { get; private set; } = new string[MatchSimState.PlayerCount];
        /// <summary>Squad numbers per sim id (roster shirt numbers, else 1-11).</summary>
        public int[] ShirtNumbers { get; private set; } = new int[MatchSimState.PlayerCount];
        /// <summary>Team colours of the current match (HUD accents).</summary>
        public Color HomeColour { get; private set; } = new Color(0.75f, 0.1f, 0.15f);
        public Color AwayColour { get; private set; } = new Color(0.95f, 0.95f, 0.97f);
        public bool Started => Session != null;
        /// <summary>Hold the match without showing the pause menu (review captures).</summary>
        public bool Frozen { get; set; }

        /// <summary>Offside presentation (lines, camera cut, flag, HUD banner); null before Awake.</summary>
        public OffsidePresentation Offside { get; private set; }
        /// <summary>Bridges the sim's Offside events to <see cref="Offside"/>.</summary>
        public SimOffsideDecisionSource OffsideSource { get; } = new SimOffsideDecisionSource();
        /// <summary>The offside presentation is in its freeze-frame (players hold their pose, the sim steps nothing).</summary>
        public bool OffsideHold { get; private set; }
        /// <summary>
        /// The freeze-frame shows the moment the ball was played (players and ball posed from
        /// <see cref="OffsidePassHistory"/>), not the moment the offender touched it.
        /// </summary>
        public bool OffsidePassPoseShown { get; private set; }
        /// <summary>Sim tick the offside freeze-frame shows (-1 when none).</summary>
        public int OffsidePassPoseTick { get; private set; } = -1;
        /// <summary>Recent sim positions per tick, for the offside freeze-frame at the pass moment.</summary>
        public OffsidePassMomentHistory OffsidePassHistory { get; } = new OffsidePassMomentHistory();
        private int _passPoseSlot = -1;
        private OffsideDecision _offsideDecision;
        /// <summary>Capture/review: -spForceOffside (see <see cref="SinglePlayerCapture"/>). Inert in normal play.</summary>
        public bool ForceOffsideCapture { get; set; }

        /// <summary>Latest commentary line (play-by-play or analyst) for subtitles.</summary>
        public string Subtitle { get; private set; } = string.Empty;
        public float SubtitleUntil { get; private set; }

        private CommentaryLineBank _commentaryBank;
        private CommentaryEngine _commentary;
        /// <summary>Commentary lines said in this play session (all matches since launch).</summary>
        private readonly CommentaryLineMemory _lineMemory = new CommentaryLineMemory();
        private int _matchesStarted;
        private CommentaryAudioPlayer _commentaryAudio;
        private bool _wasPaused;
        /// <summary>Voiced commentary (clips in StreamingAssets/Commentary/audio); subtitles show either way.</summary>
        public CommentaryAudioPlayer CommentaryAudio => _commentaryAudio;
        private Transform _playersRoot;
        private float _ballRadius = 0.11f;
        private float _ballMeshNativeRadius = 0.5f;
        private Material _ballMat;
        private Texture2D _ballDryDetailTex, _ballWetDetailTex;
        private TeamAIDifficultyLevel _defaultLevel;
        /// <summary>Capture: keep Session.CameraYaw at the value the session was built with (matches the headless probe).</summary>
        public bool PinCameraYaw { get; set; }
        private readonly Transform[] _players = new Transform[MatchSimState.PlayerCount];
        private readonly PlayerAnimationDriver[] _drivers = new PlayerAnimationDriver[MatchSimState.PlayerCount];
        private readonly Transform[] _officials = new Transform[3];
        private readonly Animator[] _officialAnimators = new Animator[3];
        private readonly Vector3[] _officialVel = new Vector3[3];
        private static readonly int OfficialSpeedHash = Animator.StringToHash(AnimStateNames.ParamSpeed);
        private static readonly int OfficialForwardHash = Animator.StringToHash(AnimStateNames.ParamForward);
        private Transform _ball;
        private Transform _marker;
        private Transform _pitchRoot;
        private double _realClock;
        private MatchAudioController _matchAudio;
        private StadiumPAAudioPlayer _stadiumPa;
        private StadiumAtmosphere _atmosphere;
        private MatchVfxController _vfx;
        private MatchReplayDirector _replayDirector;
        private EaFcUiDirector _uiDirector;
        private Light _sun;
        private Transform _ballShadow;
        private Transform _ballSunShadow;
        private Material _ballShadowMat;
        private Material _ballSunShadowMat;
        private Texture2D _ballTex, _ballNormalTex, _ballShadowTex;
        private Mesh _ballShadowQuad;
        private Mesh _playerAoMesh;
        private Material _playerAoMat;
        private Texture2D _playerAoTex;
        private bool _uiDirectorWired;
        private bool _cliHalf, _cliWeather, _cliTimeOfDay;
        private string _captureDir;
        private bool _kitsReady;
        private readonly GameObject[] _playerModels = new GameObject[MatchSimState.PlayerCount];
        private double _goalWindowUntil = -10.0;
        private double _foulWindowUntil = -10.0;
        private int _goalScoringTeam = -1;
        private int _lastGoalScorerId = -1;
        private int _lastFoulPlayerId = -1;

        public MatchAudioController MatchAudio => _matchAudio;
        public StadiumPAAudioPlayer StadiumPA => _stadiumPa;
        public StadiumAtmosphere Atmosphere => _atmosphere;
        public MatchVfxController Vfx => _vfx;
        public MatchReplayDirector ReplayDirector => _replayDirector;
        public EaFcUiDirector UiDirector => _uiDirector;

        /// <summary>When capturing, synchronized video timestamp provided by <see cref="SinglePlayerCapture"/>.</summary>
        public bool CaptureVideoActive { get; set; }
        public double CaptureVideoTime { get; set; }

        private void Awake()
        {
            _defaultLevel = Level;
            ParseCommandLine();
            BuildEnvironment();
            LoadRosters();
            ApplyClubSelection();
            LoadCommentary();
            SetupOffside();
            // The index is read in every mode: it is the engine's catalog, so a seed's commentary is the same with or
            // without sound. Loading and playback only happen with a real audio output outside captures. Clip timing
            // comes from the index, never from playback (no NotifyFinished), for the same reason.
            _commentaryAudio = gameObject.AddComponent<CommentaryAudioPlayer>();
            bool indexed = _commentaryAudio.LoadIndex("en");
            _commentaryAudio.Enabled = !_muteCommentary && !_captureRun && CommentaryAudioPlayer.AudioOutputAvailable();
            if (indexed)
                Debug.Log("[" + ProductName + "] commentary audio: " + _commentaryAudio.Index.Count + " clips" +
                          (_commentaryAudio.Enabled ? "" : " (catalog only, not played)"));
            EnsureAndWireHubs();
        }

        private void Start()
        {
            WireUiDirector();
            if (AutoStart) StartMatch(Level);
        }

        private bool _muteCommentary;
        private bool _captureRun;
        private CommentaryUtterance _subtitleUtterance;

        private void ClearSubtitle()
        {
            Subtitle = string.Empty;
            SubtitleUntil = 0f;
            _subtitleUtterance = null;
        }

        private void ParseCommandLine()
        {
            var args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                string next = i + 1 < args.Length ? args[i + 1] : null;
                if (a == "-spLevel" && int.TryParse(next, out int lv)) Level = (TeamAIDifficultyLevel)Mathf.Clamp(lv, 0, 6);
                else if (a == "-spSeed" && ulong.TryParse(next, out ulong sd)) Seed = sd;
                else if (a == "-spHalf" && float.TryParse(next, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float h))
                {
                    HalfSeconds = h;
                    _cliHalf = true;
                }
                else if (a == "-spWeather")
                {
                    if (MatchWeatherOption.TryParse(next, out var w, out var surface))
                    {
                        Weather = w;
                        SurfaceOverride = surface ?? PitchSurface.Normal;
                        _cliWeather = true;
                    }
                    else Debug.LogWarning("[" + ProductName + "] -spWeather expects " + MatchWeatherOption.Values + ", got '" + next + "'");
                }
                else if (a == "-spTimeOfDay")
                {
                    if (StadiumAtmosphere.TryParseTimeOfDay(next, out var tod))
                    {
                        TimeOfDay = tod;
                        _cliTimeOfDay = true;
                    }
                    else Debug.LogWarning("[" + ProductName + "] -spTimeOfDay expects daylight|dusk|night, got '" + next + "'");
                }
                else if (a == "-spAutoStart") AutoStart = true;
                else if (a == "-spAiVsAi") AiVsAi = true;
                else if (a == "-spBot") ScriptedHuman = true;
                else if (a == "-spHome" && next != null) ArgHome = next;
                else if (a == "-spAway" && next != null) ArgAway = next;
                else if (a == "-spLeague" && next != null) ArgLeague = next;
                else if (a == "-spHomeStyle" && next != null) ArgHomeStyle = next;
                else if (a == "-spAwayStyle" && next != null) ArgAwayStyle = next;
                else if (a == "-spNoCommentary") _muteCommentary = true;
                else if (a == "-spCapture")
                {
                    _captureRun = true;
                    _captureDir = next;
                }
                else if (a == "-spForceOffside") ForceOffsideCapture = true;
            }
        }

        // ------------------------------------------------------------------ setup

        /// <summary>
        /// Offside presentation for the sim pitch (length along Z, broadcast camera beyond the +X touchline). The
        /// camera cut overrides <see cref="SinglePlayerCamera"/> after it each frame and lets go on the cut back, so the
        /// broadcast framing carries on from live state. The assistant referee stands on the far touchline, in view of
        /// the broadcast camera. Skippable with any button, key, click or tap.
        /// </summary>
        private void SetupOffside()
        {
            var go = new GameObject("OffsidePresentation");
            go.transform.SetParent(transform, false);
            Offside = go.AddComponent<OffsidePresentation>();
            var banner = GetComponent<SinglePlayerOffsideBanner>() ?? gameObject.AddComponent<SinglePlayerOffsideBanner>();
            var config = OffsidePresentationConfig.CreateDefault();
            banner.SlideDuration = config.BannerSlideDuration;
            Offside.Initialize(config, OffsidePitchFrame.ForSimPitch(PitchSpec.Standard),
                BroadcastCamera != null ? BroadcastCamera.GetComponent<Camera>() : Camera.main,
                suspendCameraDriver: null, assistantOnFarSide: true, bannerView: banner);
            Offside.SkipOnAnyInput = true;
            // Cut back: hard cut to the live broadcast framing, whose follow restarts from rest and eases in.
            if (BroadcastCamera != null) Offside.CameraCut.OnRestored += BroadcastCamera.ResumeFollow;
            Offside.OnCue += HandleOffsideCue;
            OffsideSource.OnOffence += PlayOffside;
        }

        /// <summary>Presentation for one sim offside call. No stoppage or free kick here: the sim already did both.</summary>
        private void PlayOffside(OffsideDecision decision)
        {
            if (Offside == null || Offside.IsPlaying || Session == null) return;
            var content = OffsideBannerContent.FromSimDecision(decision, Names, ShirtNumbers, HomeShort, AwayShort);
            var info = OffsideBannerInfo.From(content, HomeColour, AwayColour);
            Debug.Log($"[{ProductName}] offside: {decision.OffenderTeam} #{content.ShirtNumber} {content.PlayerName} " +
                      $"(sim id {decision.OffenderId}) attacker z {decision.AttackerLineX:F2}, defender z {decision.DefenderLineX:F2}");
            if (Offside.Play(decision, info, null)) _offsideDecision = decision;
        }

        private void HandleOffsideCue(OffsideCue cue)
        {
            // The presentation sets Time.timeScale (slow motion, then 0); this mirrors the freeze onto the players so
            // they hold their pose like any other held frame. Restored at TimeRestore, or by Complete on a skip.
            if (cue == OffsideCue.FreezeStart)
            {
                OffsideHold = true;
                BeginPassPose();
            }
            else if (cue == OffsideCue.TimeRestore || cue == OffsideCue.Complete)
            {
                OffsideHold = false;
                EndPassPose();
            }
        }

        /// <summary>
        /// The freeze cuts back to the moment the ball was played: the lines are drawn from the players' positions at the
        /// pass, so the frozen picture has to be that moment too (by the offender's touch the sim has already stopped
        /// play for the free kick). Players and ball are posed from the per-tick history in LateUpdate (after the
        /// animation drivers, which do not move anything while time is frozen); TimeRestore hands them back to the sim.
        /// Without a history entry for the pass (it happened before a capture's fast-forward window) the live frame stays.
        /// </summary>
        private void BeginPassPose()
        {
            _passPoseSlot = -1;
            OffsidePassPoseTick = -1;
            if (_offsideDecision != null && OffsidePassHistory.TryFindPassMoment(_offsideDecision, out int slot, out int tick))
            {
                _passPoseSlot = slot;
                OffsidePassPoseTick = tick;
                Debug.Log($"[{ProductName}] offside freeze-frame: pass moment tick {tick} " +
                          $"(now {(Session != null ? Session.Sim.Tick : -1)})");
            }
            else
            {
                Debug.LogWarning($"[{ProductName}] offside freeze-frame: pass moment not in history, showing the live frame");
            }
            OffsidePassPoseShown = _passPoseSlot >= 0;
            ApplyPassPose();
        }

        private void EndPassPose()
        {
            OffsidePassPoseShown = false;
            _passPoseSlot = -1;
            // The drivers only move players when time runs; put everyone back on the live sim at once.
            SyncLiveTransforms();
        }

        private void ApplyPassPose()
        {
            if (!OffsidePassPoseShown || Session == null) return;
            for (int id = 0; id < MatchSimState.PlayerCount; id++)
            {
                if (_players[id] == null) continue;
                OffsidePassHistory.GetPlayer(_passPoseSlot, id, out var pos, out float facing, out bool sentOff);
                if (sentOff) continue;
                _players[id].SetPositionAndRotation(new Vector3(pos.X, 0f, pos.Z),
                    Quaternion.Euler(0f, PlayerAnimationDriver.SimYawToDegrees(facing), 0f));
            }
            var b = OffsidePassHistory.GetBall(_passPoseSlot);
            _ball.position = new Vector3(b.X, Mathf.Max(_ballRadius, b.Y), b.Z);
        }

        private void SyncLiveTransforms()
        {
            if (Session == null) return;
            var s = Session.Sim.State;
            for (int id = 0; id < MatchSimState.PlayerCount; id++)
            {
                if (_players[id] == null) continue;
                var p = s.Players[id];
                _players[id].SetPositionAndRotation(new Vector3(p.Position.X, 0f, p.Position.Z),
                    Quaternion.Euler(0f, PlayerAnimationDriver.SimYawToDegrees(p.Facing), 0f));
            }
            SyncVisuals();
        }

        private void BuildEnvironment()
        {
            var pitch = PitchSpec.Standard;
            // PitchBuilder lays the length along X; rotate its root so the length runs along Z like the sim.
            _pitchRoot = new GameObject("Pitch (PitchBuilder)").transform;
            _pitchRoot.SetParent(transform, false);
            var builder = _pitchRoot.gameObject.AddComponent<PitchBuilder>();
            builder.RunOffMetres = RunOffMetres; // grass beyond the lines instead of a dark void at the touchline
            builder.BuildPitch(new PitchConfigData(pitch.Length, pitch.Width, pitch.GoalWidth, 9.15f, 5.5f, pitch.GoalHeight, 1f, 0.5f));
            // Rotate after building: PitchBuilder parents with worldPositionStays, so a pre-rotated root would be undone.
            _pitchRoot.localRotation = Quaternion.Euler(0f, 90f, 0f);

            BuildGoal(+1, pitch);
            BuildGoal(-1, pitch);
            // Procedural stadium (stands, crowd, roofs, floodlights, LED ring 4.5 m back on the run-off).
            _stadium = ProceduralStadium.Build(transform, pitch, new Color(0.75f, 0.1f, 0.15f), new Color(0.1f, 0.3f, 0.8f));

            if (FindFirstObjectByType<Light>() == null)
            {
                var sun = new GameObject("Sun").AddComponent<Light>();
                sun.type = LightType.Directional;
                sun.intensity = 1.2f;
                sun.shadows = LightShadows.Soft;
            }
            // Light from the camera side and high, so the far stand's shadow falls behind it, not on the pitch.
            foreach (var l in FindObjectsByType<Light>(FindObjectsSortMode.None))
                if (l.type == LightType.Directional)
                {
                    _sun = l;
                    BroadcastLighting.ConfigureSun(l, TimeOfDay, 1f, 1f, rotateSun: true);
                }
            BroadcastLighting.ApplyAmbient(TimeOfDay); // trilight fill so shaded sides are not black
            BroadcastLighting.ApplyQualityTier(); // iPad/mobile (or -spQuality low): lighter AA, shadows, no SSAO

            var cam = Camera.main;
            if (cam == null)
            {
                cam = new GameObject("Broadcast Camera").AddComponent<Camera>();
                cam.tag = "MainCamera";
            }
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0.09f, 0.11f, 0.16f);
            cam.farClipPlane = 600f;
            cam.nearClipPlane = 0.5f; // better depth precision for the lines and ring at broadcast distance
            var camData = cam.GetComponent<UnityEngine.Rendering.Universal.UniversalAdditionalCameraData>()
                          ?? cam.gameObject.AddComponent<UnityEngine.Rendering.Universal.UniversalAdditionalCameraData>();
            camData.renderPostProcessing = true; // ACES tonemapping / grade from the scene's global volume
            BroadcastLighting.ConfigureAntialiasing(camData); // SMAA on top of MSAA 4x
            BroadcastCamera = cam.GetComponent<SinglePlayerCamera>() ?? cam.gameObject.AddComponent<SinglePlayerCamera>();
            BroadcastCamera.HalfLength = pitch.HalfLength;
            BroadcastCamera.HalfWidth = pitch.HalfWidth;
            BroadcastCamera.BroadcastPreset = SinglePlayerCamera.BroadcastCameraPreset.EaTele;
            if (!_captureRun) BroadcastCamera.RefreshPresetFromPrefs();
            FitBroadcastCameraToStand();
            if (_stadium != null)
            {
                // Dugouts / tunnel canopy are hidden while they fill the bottom of the broadcast frame.
                var culler = cam.GetComponent<NearSideOccluderCuller>() ?? cam.gameObject.AddComponent<NearSideOccluderCuller>();
                culler.Stadium = _stadium;
                culler.Rig = BroadcastCamera;
            }

            _ball = CreateMatchBallVisual();
            _ball.name = "Ball";
            SetBallRadius(new BallSimConfig().Radius);
            BroadcastCamera.Ball = _ball;
            _ballShadow = BuildBallShadow("BallContactShadow", 3052);
            _ballSunShadow = BuildBallShadow("BallSunShadow", 3048);

            _marker = BuildMarkerRing();
            _marker.gameObject.SetActive(false);
            ApplyWeatherVisuals(cam);
            BroadcastCamera.Snap();
        }

        /// <summary>The match's weather visuals (rain/snow particles, fog, pitch wetness); null in clear weather.</summary>
        public WeatherSystem WeatherVisuals { get; private set; }

        /// <summary>
        /// Drives the visuals from <see cref="Weather"/> (-spWeather): the existing <see cref="WeatherSystem"/> for
        /// precipitation and fog, kept in front of the broadcast camera, plus a cloudier sky and softer sun from
        /// <see cref="MatchWeatherOption.LookFor"/>. Clear weather leaves the broadcast look untouched.
        /// </summary>
        private void ApplyWeatherVisuals(Camera cam)
        {
            if (Weather == WeatherType.Clear) return;
            var look = MatchWeatherOption.LookFor(Weather);
            foreach (var l in FindObjectsByType<Light>(FindObjectsSortMode.None))
                if (l.type == LightType.Directional)
                {
                    l.intensity *= look.SunScale;
                    l.shadowStrength *= look.ShadowScale;
                }
            BroadcastLighting.ApplyAmbient(look.AmbientScale); // trilight colours scaled (ambientIntensity is ignored under Trilight)
            var cloud = new Color(0.42f, 0.45f, 0.5f);
            cam.backgroundColor = Color.Lerp(cam.backgroundColor, cloud, look.SkyGrey);

            var go = new GameObject("Weather (" + Weather + ")");
            go.transform.SetParent(transform, false);
            WeatherVisuals = go.AddComponent<WeatherSystem>(); // Awake builds the rain and snow emitters
            WeatherVisuals.FollowCamera = cam.transform;
            WeatherVisuals.EmissionScale = 4f; // the preset rates are tuned for a close camera
            // Fog solved for the far touchline (near ~34 m, far ~98 m from the camera) instead of the close-camera
            // presets; precipitation reaches past the far touchline even at the camera's widest yaw.
            float pitchWidth = 2f * BroadcastCamera.HalfWidth;
            BroadcastCamera.GetActiveDollyRange(out float rigH, out float nearSb, out _);
            // The camera rides between its far and near setbacks: solve for the farthest far-touchline distance.
            WeatherVisuals.FogReferenceDistance = BroadcastFog.FarTouchlineDistance(rigH, nearSb, pitchWidth);
            WeatherVisuals.FarReach = (nearSb + pitchWidth)
                                      / Mathf.Cos(Mathf.Clamp(BroadcastCamera.MaxYawDegrees, 0f, 60f) * Mathf.Deg2Rad);
            var q = BroadcastLighting.Quality;
            _weatherParticleMaterial = CreateWeatherParticleMaterial();
            WeatherVisuals.ConfigureForBroadcast(_weatherParticleMaterial, q.MaxRainParticles, q.MaxSnowParticles);
            var builder = _pitchRoot != null ? _pitchRoot.GetComponent<PitchBuilder>() : null;
            if (builder != null) WeatherVisuals.PitchRenderer = builder.SurfaceRenderer; // wet turf look
            WeatherVisuals.SetWeatherImmediate(Weather);
            Debug.Log("[" + ProductName + "] weather visuals: " + Weather + " (sun x" + look.SunScale + ", sky grey " + look.SkyGrey + ")");
        }

        /// <summary>Template for the rain/snow material: keeps URP Particles/Unlit (alpha blended) in player builds.</summary>
        public const string WeatherParticleTemplateResource = "OpenFootball/ShaderKeep/KeepParticlesUnlit";

        private Material _weatherParticleMaterial;

        /// <summary>Rebuilds live weather visuals and re-syncs atmosphere lighting after a runtime settings change.</summary>
        public void ReapplyWeatherVisuals()
        {
            if (WeatherVisuals != null)
            {
                WeatherVisuals.SetWeatherImmediate(WeatherType.Clear);
                Destroy(WeatherVisuals.gameObject);
                WeatherVisuals = null;
            }
            if (_weatherParticleMaterial != null)
            {
                Destroy(_weatherParticleMaterial);
                _weatherParticleMaterial = null;
            }
            RenderSettings.fog = false;
            if (_atmosphere != null)
            {
                _atmosphere.SetTimeOfDay(TimeOfDay, persist: false);
            }
            else
            {
                foreach (var l in FindObjectsByType<Light>(FindObjectsSortMode.None))
                    if (l.type == LightType.Directional)
                    {
                        l.transform.rotation = Quaternion.Euler(40f, -75f, 0f);
                        BroadcastLighting.ConfigureSun(l);
                    }
                BroadcastLighting.ApplyAmbient();
            }
            var cam = BroadcastCamera != null ? BroadcastCamera.GetComponent<Camera>() : Camera.main;
            if (cam != null)
            {
                cam.backgroundColor = new Color(0.09f, 0.11f, 0.16f);
                ApplyWeatherVisuals(cam);
            }
            if (_atmosphere != null)
                _atmosphere.SetTimeOfDay(TimeOfDay, persist: false);
            Session?.SetWeather(Weather);
            ApplyBallWeatherMaterial();
        }

        private void EnsureAndWireHubs()
        {
            _matchAudio = GetComponent<MatchAudioController>() ?? gameObject.AddComponent<MatchAudioController>();
            _stadiumPa = GetComponent<StadiumPAAudioPlayer>() ?? gameObject.AddComponent<StadiumPAAudioPlayer>();
            _atmosphere = GetComponent<StadiumAtmosphere>() ?? FindFirstObjectByType<StadiumAtmosphere>() ?? gameObject.AddComponent<StadiumAtmosphere>();
            _vfx = GetComponent<MatchVfxController>() ?? FindFirstObjectByType<MatchVfxController>() ?? gameObject.AddComponent<MatchVfxController>();
            _replayDirector = GetComponent<MatchReplayDirector>() ?? FindFirstObjectByType<MatchReplayDirector>() ?? gameObject.AddComponent<MatchReplayDirector>();

            bool liveOutput = !_muteCommentary && !_captureRun && CommentaryAudioPlayer.AudioOutputAvailable();
            _matchAudio.Initialize(_captureRun, _captureDir, _muteCommentary || Application.isBatchMode);
            _matchAudio.BindPeers(_commentaryAudio, _stadiumPa);
            _stadiumPa.Initialize(_commentaryAudio != null ? _commentaryAudio.Index : null, null, _commentaryAudio, _matchAudio, liveOutput);

            _replayDirector.Bind(this, BroadcastCamera);
            _vfx.Initialize(_ball, PlayerTransform, BroadcastCamera);

            if (!_cliTimeOfDay)
                TimeOfDay = _captureRun ? StadiumTimeOfDay.Daylight : StadiumAtmosphere.ResolveInitialTimeOfDay();
            _atmosphere.SetTimeOfDay(TimeOfDay, persist: false);
            WireUiDirector();
        }

        private void WireUiDirector()
        {
            if (_uiDirector == null) _uiDirector = GetComponent<EaFcUiDirector>() ?? FindFirstObjectByType<EaFcUiDirector>();
            if (_uiDirector == null) return;
            if (_replayDirector != null) _replayDirector.ShowReplayHud = false;

            if (_captureRun)
            {
                if (!_cliWeather && Weather != WeatherType.Clear)
                {
                    Weather = WeatherType.Clear;
                    ReapplyWeatherVisuals();
                }
                _uiDirector.Settings.Weather = Weather;
                _uiDirector.Settings.TimeOfDay = (EaFcTimeOfDay)(int)TimeOfDay;
                if (!_cliHalf) HalfSeconds = _uiDirector.Settings.HalfLengthMinutes * 60f;
            }
            else if (_cliTimeOfDay)
            {
                _uiDirector.Settings.TimeOfDay = (EaFcTimeOfDay)(int)TimeOfDay;
            }
            else
            {
                TimeOfDay = (StadiumTimeOfDay)(int)_uiDirector.Settings.TimeOfDay;
            }

            if (_atmosphere != null)
                _atmosphere.SetTimeOfDay(TimeOfDay, persist: false);

            if (!string.IsNullOrEmpty(_uiDirector.HomeKitSlot) || !string.IsNullOrEmpty(_uiDirector.AwayKitSlot))
            {
                SinglePlayerKitDresser.HomeKitSlotOverride = _uiDirector.HomeKitSlot;
                SinglePlayerKitDresser.AwayKitSlotOverride = _uiDirector.AwayKitSlot;
            }

            if (_uiDirectorWired) return;
            _uiDirectorWired = true;
            _uiDirector.OnUiSound += HandleUiSound;
            _uiDirector.OnAudioSettingsChanged += HandleUiAudioSettings;
            _uiDirector.OnCameraPresetChanged += HandleUiCameraPreset;
            _uiDirector.OnTimeOfDayChanged += HandleUiTimeOfDay;
            _uiDirector.OnWeatherChanged += HandleUiWeather;
            _uiDirector.OnKitSlotsChanged += HandleUiKitSlots;
            _uiDirector.OnQualityTierChanged += HandleUiQualityTier;

            _uiDirector.InstantReplayBridge = new EaFcInstantReplayBridge
            {
                IsAvailable = () => _replayDirector != null && _replayDirector.HasPlayableBuffer,
                IsActive = () => _replayDirector != null && _replayDirector.IsReplaying,
                IsPaused = () => _replayDirector != null && _replayDirector.IsPaused,
                GetPlaybackSpeed = () => _replayDirector != null ? _replayDirector.PlaybackSpeed : 0.5f,
                GetNormalizedTime = () => _replayDirector != null ? _replayDirector.NormalizedTime : 0f,
                GetAngleName = () => _replayDirector != null ? _replayDirector.ActiveCameraMode.ToString() : string.Empty,
                StartReplay = () => _replayDirector?.StartManualReplay(),
                StopReplay = () => _replayDirector?.StopReplay(),
                TogglePlayPause = () => _replayDirector?.TogglePlayPause(),
                CycleSpeed = () =>
                {
                    if (_replayDirector == null) return;
                    float s = _replayDirector.PlaybackSpeed;
                    float next = s < 0.35f ? 0.5f : (s < 0.75f ? 1.0f : 0.25f);
                    _replayDirector.SetPlaybackSpeed(next);
                },
                CycleAngle = () => _replayDirector?.CycleCameraAngle(),
                SeekNormalized = n => _replayDirector?.ScrubNormalized(n),
            };
        }

        private void UnwireUiDirector()
        {
            if (_uiDirector == null || !_uiDirectorWired) return;
            _uiDirectorWired = false;
            _uiDirector.OnUiSound -= HandleUiSound;
            _uiDirector.OnAudioSettingsChanged -= HandleUiAudioSettings;
            _uiDirector.OnCameraPresetChanged -= HandleUiCameraPreset;
            _uiDirector.OnTimeOfDayChanged -= HandleUiTimeOfDay;
            _uiDirector.OnWeatherChanged -= HandleUiWeather;
            _uiDirector.OnKitSlotsChanged -= HandleUiKitSlots;
            _uiDirector.OnQualityTierChanged -= HandleUiQualityTier;
        }

        private void HandleUiSound(string cue) => _matchAudio?.PlayUiCue(cue);

        private void HandleUiAudioSettings(EaFcAudioSettings a)
        {
            _matchAudio?.SetVolumes(a.Master, a.Commentary, a.Sfx, a.Crowd, a.MenuMusic, saveToPrefs: false);
            _stadiumPa?.SetVolume(a.Master, a.Crowd);
        }

        private void HandleUiCameraPreset(EaFcCameraPreset preset)
        {
            BroadcastCamera?.SetBroadcastPreset((SinglePlayerCamera.BroadcastCameraPreset)(int)preset, savePreference: true);
        }

        private void HandleUiTimeOfDay(EaFcTimeOfDay tod)
        {
            TimeOfDay = (StadiumTimeOfDay)(int)tod;
            _atmosphere?.SetTimeOfDay(TimeOfDay, persist: !_captureRun);
        }

        private void HandleUiWeather(WeatherType w)
        {
            Weather = w;
            ReapplyWeatherVisuals();
        }

        private void HandleUiKitSlots(string homeSlot, string awaySlot)
        {
            SinglePlayerKitDresser.HomeKitSlotOverride = homeSlot;
            SinglePlayerKitDresser.AwayKitSlotOverride = awaySlot;
        }

        private void HandleUiQualityTier(RenderQualityTier tier)
        {
            if (tier == RenderQualityTier.High)
                BroadcastLighting.RestoreQualityTier();
            else
                BroadcastLighting.ApplyQualityTier();
            var cam = BroadcastCamera != null ? BroadcastCamera.GetComponent<Camera>() : Camera.main;
            var camData = cam != null ? cam.GetComponent<UnityEngine.Rendering.Universal.UniversalAdditionalCameraData>() : null;
            if (camData != null) BroadcastLighting.ConfigureAntialiasing(camData);
        }

        private void OnDestroy()
        {
            UnwireUiDirector();
            if (_weatherParticleMaterial != null) Destroy(_weatherParticleMaterial);
            _weatherParticleMaterial = null;
            if (_ballMat != null) Destroy(_ballMat);
            if (_ballTex != null) Destroy(_ballTex);
            if (_ballNormalTex != null) Destroy(_ballNormalTex);
            if (_ballShadowTex != null) Destroy(_ballShadowTex);
            if (_ballShadowQuad != null) Destroy(_ballShadowQuad);
            if (_ballShadowMat != null) Destroy(_ballShadowMat);
            if (_ballSunShadowMat != null) Destroy(_ballSunShadowMat);
            if (_playerAoMesh != null) Destroy(_playerAoMesh);
            if (_playerAoMat != null) Destroy(_playerAoMat);
            if (_playerAoTex != null) Destroy(_playerAoTex);
        }

        /// <summary>
        /// Rain/snow material: a copy of the Resources template (always in the build, so the shader and its transparent
        /// variant are too), else Shader.Find in the editor. The caller owns (and destroys) the copy.
        /// </summary>
        private static Material CreateWeatherParticleMaterial()
        {
            var template = Resources.Load<Material>(WeatherParticleTemplateResource);
            if (template != null) return new Material(template) { name = "WeatherParticleMaterial" };
            var shader = Shader.Find("Universal Render Pipeline/Particles/Unlit");
            bool urp = shader != null;
            if (!urp) shader = Shader.Find("Sprites/Default");
            if (shader == null) return null;
            var mat = new Material(shader) { name = "WeatherParticleMaterial" };
            if (urp)
            {
                mat.SetFloat("_Surface", 1f); // Transparent
                mat.SetFloat("_Blend", 0f);   // Alpha
                mat.SetFloat("_SrcBlend", (float)UnityEngine.Rendering.BlendMode.SrcAlpha);
                mat.SetFloat("_DstBlend", (float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
                mat.SetFloat("_ZWrite", 0f);
                mat.SetOverrideTag("RenderType", "Transparent");
                mat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
                mat.renderQueue = (int)UnityEngine.Rendering.RenderQueue.Transparent;
            }
            return mat;
        }

        /// <summary>
        /// Scales the visual ball mesh by <c>r / _ballMeshNativeRadius</c> so both the native FIFA-sized
        /// <c>MatchBall_Pro.fbx</c> (r = 0.11 m -> scale 1.0) and fallback Unity Sphere (r = 0.50 m -> scale 0.22)
        /// render at exact physical diameter 2*r resting flush on the grass at y = r.
        /// </summary>
        private void SetBallRadius(float r)
        {
            _ballRadius = r;
            float nativeR = Mathf.Max(0.01f, _ballMeshNativeRadius);
            _ball.localScale = Vector3.one * (r / nativeR);
        }

        private static readonly int BaseMapId = Shader.PropertyToID("_BaseMap");
        private static readonly int MainTexId = Shader.PropertyToID("_MainTex");
        private static readonly int BumpMapId = Shader.PropertyToID("_BumpMap");
        private static readonly int MetallicGlossMapId = Shader.PropertyToID("_MetallicGlossMap");
        private static readonly int OcclusionMapId = Shader.PropertyToID("_OcclusionMap");
        private static readonly int OcclusionStrengthId = Shader.PropertyToID("_OcclusionStrength");
        private static readonly int ClearCoatMaskId = Shader.PropertyToID("_ClearCoatMask");
        private static readonly int ClearCoatSmoothnessId = Shader.PropertyToID("_ClearCoatSmoothness");
        private static readonly int DetailNormalMapId = Shader.PropertyToID("_DetailNormalMap");
        private static readonly int DetailNormalMapScaleId = Shader.PropertyToID("_DetailNormalMapScale");

        private static string ToResourcePath(string assetPath)
        {
            if (string.IsNullOrEmpty(assetPath)) return assetPath;
            const string prefix = "Resources/";
            string p = assetPath.StartsWith(prefix, System.StringComparison.OrdinalIgnoreCase)
                ? assetPath.Substring(prefix.Length)
                : assetPath;
            int dot = p.LastIndexOf('.');
            return dot > p.LastIndexOf('/') ? p.Substring(0, dot) : p;
        }

        /// <summary>
        /// Instantiates the photoreal thermally-bonded 12-panel curved <c>MatchBall_Pro</c> mesh (native FIFA 0.22 m
        /// diameter, r = 0.11 m, strictly 3-way bonded junctions) using paths from <see cref="BallModelConfig.CreateMatchBallPro"/>
        /// and the pre-authored URP Complex Lit <c>MatchBall_Pro_URP.mat</c> (distinct stem from <c>MatchBall_Pro.fbx</c> to
        /// avoid Unity Resources sub-asset collision while preserving shader variants in player builds), with physically
        /// clamped smoothness (&lt;= 1.0) and continuous <c>WaterFilm</c>-driven clear-coat and hydrophobic droplet response.
        /// </summary>
        private Transform CreateMatchBallVisual()
        {
            var proCfg = BallModelConfig.CreateMatchBallPro();
            var prefab = Resources.Load<GameObject>(ToResourcePath(proCfg.ModelPath));
            if (prefab != null)
            {
                var go = Instantiate(prefab);
                foreach (var col in go.GetComponentsInChildren<Collider>(true)) Destroy(col);

                // Measure native mesh radius from bounds so FIFA-scale FBX (r=0.11 m) renders at 1:1 (never 0.22x shrunk).
                _ballMeshNativeRadius = proCfg.SphereColliderRadius;
                var mf = go.GetComponentInChildren<MeshFilter>(true);
                if (mf != null && mf.sharedMesh != null)
                {
                    Vector3 ext = mf.sharedMesh.bounds.extents;
                    float measured = Mathf.Max(ext.x, Mathf.Max(ext.y, ext.z));
                    if (measured > 0.01f) _ballMeshNativeRadius = measured;
                }

                // Prefer the saved URP Complex Lit material asset so player builds keep _CLEARCOAT/_NORMALMAP variants.
                Material mat = null;
                var templateMat = Resources.Load<Material>(ToResourcePath(proCfg.MaterialPath));
                if (templateMat != null)
                {
                    mat = new Material(templateMat) { name = "MAT_MatchBall_Pro_URP" };
                }
                else
                {
                    var shader = Shader.Find(proCfg.ShaderName)
                                 ?? Shader.Find("Universal Render Pipeline/Complex Lit")
                                 ?? Shader.Find("Universal Render Pipeline/Lit")
                                 ?? Shader.Find("Standard");
                    if (shader != null) mat = new Material(shader) { name = "MAT_MatchBall_Pro_URP" };
                }

                if (mat != null)
                {
                    _ballMat = mat;
                    var alb = Resources.Load<Texture2D>(ToResourcePath(proCfg.PBRTextures.AlbedoPath));
                    var nrm = Resources.Load<Texture2D>(ToResourcePath(proCfg.PBRTextures.NormalPath));
                    var metSmooth = Resources.Load<Texture2D>(ToResourcePath(proCfg.PBRTextures.MetallicPath));
                    var ao = Resources.Load<Texture2D>(ToResourcePath(proCfg.PBRTextures.AOPath));
                    _ballDryDetailTex = !string.IsNullOrEmpty(proCfg.PBRTextures.DetailNormalPath)
                        ? Resources.Load<Texture2D>(ToResourcePath(proCfg.PBRTextures.DetailNormalPath))
                        : null;
                    _ballWetDetailTex = !string.IsNullOrEmpty(proCfg.PBRTextures.WetDetailNormalPath)
                        ? Resources.Load<Texture2D>(ToResourcePath(proCfg.PBRTextures.WetDetailNormalPath))
                        : null;

                    if (alb != null)
                    {
                        if (mat.HasProperty(BaseMapId)) mat.SetTexture(BaseMapId, alb);
                        if (mat.HasProperty(MainTexId)) mat.SetTexture(MainTexId, alb);
                    }
                    if (nrm != null && mat.HasProperty(BumpMapId))
                    {
                        mat.SetTexture(BumpMapId, nrm);
                        if (mat.HasProperty("_BumpScale")) mat.SetFloat("_BumpScale", 1.0f);
                        mat.EnableKeyword("_NORMALMAP");
                    }
                    if (metSmooth != null && mat.HasProperty(MetallicGlossMapId))
                    {
                        mat.SetTexture(MetallicGlossMapId, metSmooth);
                        mat.EnableKeyword("_METALLICSPECGLOSSMAP");
                        if (mat.HasProperty("_Metallic")) mat.SetFloat("_Metallic", 1f);
                        // Physically valid multiplier (strictly <= 1.0); wet film sheen is driven by Complex Lit ClearCoat.
                        if (mat.HasProperty("_Smoothness")) mat.SetFloat("_Smoothness", 1.0f);
                    }
                    else
                    {
                        if (mat.HasProperty("_Metallic")) mat.SetFloat("_Metallic", 0f);
                        if (mat.HasProperty("_Smoothness")) mat.SetFloat("_Smoothness", proCfg.Smoothness);
                    }
                    if (ao != null && mat.HasProperty(OcclusionMapId))
                    {
                        mat.SetTexture(OcclusionMapId, ao);
                        if (mat.HasProperty(OcclusionStrengthId)) mat.SetFloat(OcclusionStrengthId, 0.80f);
                        mat.EnableKeyword("_OCCLUSIONMAP");
                    }
                    ApplyBallWeatherMaterial();
                    foreach (var mr in go.GetComponentsInChildren<Renderer>(true))
                    {
                        mr.sharedMaterial = mat;
                        mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;
                        mr.receiveShadows = true;
                    }
                }
                return go.transform;
            }

            _ballMeshNativeRadius = 0.5f;
            var fallback = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            Destroy(fallback.GetComponent<Collider>());
            Tint(fallback, Color.white);
            ApplyBallPattern(fallback);
            return fallback.transform;
        }

        private float _lastAppliedWaterFilm = -1f;
        private readonly PBRTextureSet _ballPbrCfg = BallModelConfig.CreateMatchBallPro().PBRTextures;

        /// <summary>
        /// Continuously updates the live <c>MatchBall_Pro</c> URP Complex Lit clear-coat, wet-film albedo darkening,
        /// and stochastic micro-pebble vs hydrophobic rain-droplet detail normal map from the simulation's scalar
        /// <see cref="BallSimConfig.WaterFilm"/> (sharing every material constant with <see cref="BallModelConfig"/>).
        /// </summary>
        private void ApplyBallWeatherMaterial()
        {
            if (_ballMat == null) return;
            float waterFilm = Session != null && Session.Sim != null
                ? Mathf.Clamp01(Session.Sim.Config.Ball.WaterFilm)
                : Mathf.Clamp01(MatchSimConfig.WaterFilmFor(Weather));
            if (Mathf.Abs(waterFilm - _lastAppliedWaterFilm) < 0.005f) return;
            _lastAppliedWaterFilm = waterFilm;

            var pbr = _ballPbrCfg;
            float tint = Mathf.Lerp(1.0f, pbr.WetAlbedoDarkenFactor, waterFilm);
            if (_ballMat.HasProperty("_BaseColor"))
                _ballMat.SetColor("_BaseColor", new Color(tint, tint * (1f + 0.012f * waterFilm), tint * (1f + 0.028f * waterFilm), 1f));
            if (_ballMat.HasProperty(ClearCoatMaskId))
            {
                _ballMat.SetFloat(ClearCoatMaskId, Mathf.Lerp(pbr.DryClearCoatMask, pbr.WetClearCoatMask, waterFilm));
                if (_ballMat.HasProperty(ClearCoatSmoothnessId))
                    _ballMat.SetFloat(ClearCoatSmoothnessId, Mathf.Lerp(pbr.DryClearCoatSmoothness, pbr.WetClearCoatSmoothness, waterFilm));
                _ballMat.EnableKeyword("_CLEARCOAT");
            }
            bool useWet = waterFilm >= pbr.WetDetailSwitchThreshold && _ballWetDetailTex != null;
            var detailTex = useWet ? _ballWetDetailTex : _ballDryDetailTex;
            if (detailTex != null && _ballMat.HasProperty(DetailNormalMapId))
            {
                _ballMat.SetTexture(DetailNormalMapId, detailTex);
                float tVal = useWet ? pbr.WetDetailTiling : pbr.DryDetailTiling;
                Vector2 tile = new Vector2(tVal, tVal);
                // Unity 6 URP Complex Lit transforms _DetailNormalMap UVs via _DetailAlbedoMap_ST (LitInput.hlsl:239,285).
                if (_ballMat.HasProperty("_DetailAlbedoMap"))
                    _ballMat.SetTextureScale("_DetailAlbedoMap", tile);
                _ballMat.SetTextureScale(DetailNormalMapId, tile);
                if (_ballMat.HasProperty("_DetailAlbedoMapScale")) _ballMat.SetFloat("_DetailAlbedoMapScale", 0f);
                if (_ballMat.HasProperty(DetailNormalMapScaleId))
                {
                    float wetFrac = Mathf.Clamp01((waterFilm - pbr.WetDetailSwitchThreshold) / Mathf.Max(0.01f, 1f - pbr.WetDetailSwitchThreshold));
                    float scale = useWet ? Mathf.Lerp(pbr.DryDetailNormalScale, pbr.WetDetailNormalScale, wetFrac) : pbr.DryDetailNormalScale;
                    _ballMat.SetFloat(DetailNormalMapScaleId, scale);
                }
                _ballMat.EnableKeyword("_DETAIL_MULX2");
            }
        }

        /// <summary>
        /// Procedural 32-panel thermal-bonded match ball texture + tangent-space seam/pebble normal map
        /// so spin, panel chevrons, and floodlight specular read sharply both on broadcast camera and close-up.
        /// </summary>
        private void ApplyBallPattern(GameObject go)
        {
            var r = go.GetComponent<Renderer>();
            if (r == null || r.sharedMaterial == null) return;
            const int W = 512, H = 256;
            float phi = (1f + Mathf.Sqrt(5f)) * 0.5f;
            var ico = new Vector3[12];
            int n = 0;
            for (int a = -1; a <= 1; a += 2)
            for (int b = -1; b <= 1; b += 2)
            {
                ico[n++] = new Vector3(0f, a, b * phi).normalized;
                ico[n++] = new Vector3(a, b * phi, 0f).normalized;
                ico[n++] = new Vector3(b * phi, 0f, a).normalized;
            }
            var seeds = new Vector3[32];
            for (int i = 0; i < 12; i++) seeds[i] = ico[i];
            int sIdx = 12;
            for (int i = 0; i < 12; i++)
            for (int j = i + 1; j < 12; j++)
            {
                if (Vector3.Dot(ico[i], ico[j]) < 0.4f) continue;
                for (int k = j + 1; k < 12; k++)
                {
                    if (Vector3.Dot(ico[i], ico[k]) < 0.4f || Vector3.Dot(ico[j], ico[k]) < 0.4f) continue;
                    if (sIdx < 32) seeds[sIdx++] = (ico[i] + ico[j] + ico[k]).normalized;
                }
            }

            var px = new Color32[W * H];
            var nxPx = new Color32[W * H];
            for (int y = 0; y < H; y++)
            {
                float lat = ((y + 0.5f) / H - 0.5f) * Mathf.PI;
                float clat = Mathf.Cos(lat), slat = Mathf.Sin(lat);
                for (int x = 0; x < W; x++)
                {
                    float lon = (x + 0.5f) / W * 2f * Mathf.PI;
                    float clon = Mathf.Cos(lon), slon = Mathf.Sin(lon);
                    var d = new Vector3(clat * clon, slat, clat * slon);
                    var tVec = new Vector3(-slon, 0f, clon);
                    var bVec = new Vector3(-slat * clon, clat, -slat * slon);

                    float best1 = -2f, best2 = -2f;
                    int i1 = 0, i2 = 1;
                    for (int k = 0; k < sIdx; k++)
                    {
                        float dot = Vector3.Dot(d, seeds[k]);
                        if (dot > best1) { best2 = best1; i2 = i1; best1 = dot; i1 = k; }
                        else if (dot > best2) { best2 = dot; i2 = k; }
                    }
                    Vector3 planeN = (seeds[i1] - seeds[i2]).normalized;
                    float seamDist = Vector3.Dot(d, planeN);

                    // Thermal-bonded panel seam groove + chamfer bevel
                    float groove = 1f - Mathf.SmoothStep(0.012f, 0.024f, seamDist);
                    float bevelSlope = Mathf.SmoothStep(0.010f, 0.020f, seamDist) * (1f - Mathf.SmoothStep(0.022f, 0.042f, seamDist));
                    Vector3 nPerturb = planeN * (bevelSlope * 0.45f);

                    // Subtle polyurethane leather micro-pebble grain
                    uint h = (uint)(x * 73856093 ^ y * 19349663) * 0x9E3779B1u;
                    h ^= h >> 15;
                    float gx = ((h & 255) / 255f - 0.5f) * 0.07f;
                    float gy = (((h >> 8) & 255) / 255f - 0.5f) * 0.07f;
                    float tx = Mathf.Clamp(Vector3.Dot(nPerturb, tVec) + gx, -0.8f, 0.8f);
                    float ty = Mathf.Clamp(Vector3.Dot(nPerturb, bVec) + gy, -0.8f, 0.8f);
                    float tz = Mathf.Sqrt(Mathf.Max(0.05f, 1f - tx * tx - ty * ty));
                    nxPx[y * W + x] = new Color32(
                        (byte)Mathf.RoundToInt((tx * 0.5f + 0.5f) * 255f),
                        (byte)Mathf.RoundToInt((ty * 0.5f + 0.5f) * 255f),
                        (byte)Mathf.RoundToInt((tz * 0.5f + 0.5f) * 255f),
                        255);

                    // Panel colorway: bright broadcast match-ball white base (~85% white) with sleek modern graphic accents
                    Color col = new Color(0.975f, 0.982f, 0.992f);
                    if (i1 < 12)
                    {
                        float starTrim = Mathf.SmoothStep(0.018f, 0.028f, seamDist) * (1f - Mathf.SmoothStep(0.056f, 0.068f, seamDist));
                        Color graphic = (i1 % 2 == 0) ? new Color(0.18f, 0.44f, 0.88f) : new Color(0.92f, 0.16f, 0.28f);
                        float core = 1f - Mathf.SmoothStep(0.045f, 0.085f, seamDist);
                        col = Color.Lerp(col, new Color(0.12f, 0.17f, 0.28f), core * 0.42f);
                        col = Color.Lerp(col, graphic, starTrim * 0.92f);
                    }
                    else if ((i1 + i2) % 3 == 0 && seamDist < 0.042f)
                    {
                        float band = Mathf.SmoothStep(0.018f, 0.025f, seamDist) * (1f - Mathf.SmoothStep(0.036f, 0.042f, seamDist));
                        col = Color.Lerp(col, new Color(0.16f, 0.22f, 0.34f), band * 0.48f);
                    }
                    col = Color.Lerp(col, new Color(0.24f, 0.26f, 0.30f), groove * 0.55f);
                    px[y * W + x] = col;
                }
            }
            _ballTex = new Texture2D(W, H, TextureFormat.RGBA32, true) { wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Trilinear, anisoLevel = 8, name = "MatchBallPro" };
            _ballTex.SetPixels32(px);
            _ballTex.Apply(true, true);

            _ballNormalTex = new Texture2D(W, H, TextureFormat.RGBA32, true, true) { wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Trilinear, anisoLevel = 8, name = "MatchBallNormal" };
            _ballNormalTex.SetPixels32(nxPx);
            _ballNormalTex.Apply(true, true);

            var m = r.sharedMaterial;
            if (m.HasProperty(BaseMapId)) m.SetTexture(BaseMapId, _ballTex);
            if (m.HasProperty(MainTexId)) m.SetTexture(MainTexId, _ballTex);
            if (m.HasProperty(BumpMapId))
            {
                m.SetTexture(BumpMapId, _ballNormalTex);
                if (m.HasProperty("_BumpScale")) m.SetFloat("_BumpScale", 0.65f);
                m.EnableKeyword("_NORMALMAP");
            }
            if (m.HasProperty("_Smoothness")) m.SetFloat("_Smoothness", 0.72f);
            if (m.HasProperty("_Metallic")) m.SetFloat("_Metallic", 0.0f);
        }

        private void BuildGoal(int side, PitchSpec pitch)
        {
            var root = new GameObject(side > 0 ? "Goal +Z" : "Goal -Z").transform;
            root.SetParent(transform, false);
            float z = side * pitch.HalfLength;
            float hw = pitch.GoalWidth * 0.5f, h = pitch.GoalHeight, r = 0.06f;
            // The Blender frame's rear D-stanchions replace the procedural back bars; its depth is fitted so the rear
            // ground bar meets the net's bottom edge at NetBottomDepth.
            bool hasProGoal = HyperrealAssetBinder.TryInstantiateGoalFrame(root, side, z, pitch.GoalWidth, pitch.GoalHeight,
                NetBottomDepth) != null;
            if (!hasProGoal)
            {
                Post(root, new Vector3(-hw, h * 0.5f, z), new Vector3(r * 2f, h * 0.5f, r * 2f), Quaternion.identity);
                Post(root, new Vector3(hw, h * 0.5f, z), new Vector3(r * 2f, h * 0.5f, r * 2f), Quaternion.identity);
                Post(root, new Vector3(0f, h, z), new Vector3(r * 2f, hw, r * 2f), Quaternion.Euler(0f, 0f, 90f));
            }
            var netMat = BuildNet(root, side, z, hw, h, includeBackFrame: !hasProGoal);
            var netTf = root.Find("Net");
            if (netTf != null) GoalNetDeformer.Attach(netTf.gameObject, _ball, side);
            _netMaterials.Add(netMat);
            _netMouths.Add(new Vector3(0f, h * 0.5f, z));
        }

        /// <summary>Net depth at the roof (from the goal line) and at the ground (m).</summary>
        public const float NetTopDepth = 1.0f, NetBottomDepth = 2.0f;
        /// <summary>Net mesh cell size (m).</summary>
        public const float NetCell = 0.14f;
        /// <summary>Grass beyond the touch and goal lines (m).</summary>
        public const float RunOffMetres = 5f;

        private static Material _netMaterial;

        /// <summary>
        /// Net box behind the goal: roof, sloping back and two sides, drawn with a procedural cutout grid so the
        /// keeper and the far pitch stay visible through it. Sprites/Default is in the always-included shader list, so
        /// it blends in the player build without depending on a URP keyword variant being kept; it renders both faces.
        /// </summary>
        private static Material BuildNet(Transform root, int side, float z, float hw, float h, bool includeBackFrame = true)
        {
            float zt = z + side * NetTopDepth, zb = z + side * NetBottomDepth;
            var verts = new List<Vector3>();
            var uvs = new List<Vector2>();
            var tris = new List<int>();
            // Roof: crossbar to the top back bar.
            NetQuad(verts, uvs, tris, new Vector3(-hw, h, z), new Vector3(hw, h, z), new Vector3(hw, h, zt), new Vector3(-hw, h, zt), 0);
            // Back: top back bar down to the ground bar.
            NetQuad(verts, uvs, tris, new Vector3(-hw, h, zt), new Vector3(hw, h, zt), new Vector3(hw, 0f, zb), new Vector3(-hw, 0f, zb), 1);
            // Sides: post, top, slope, ground.
            for (int sx = -1; sx <= 1; sx += 2)
                NetQuad(verts, uvs, tris, new Vector3(sx * hw, 0f, z), new Vector3(sx * hw, h, z), new Vector3(sx * hw, h, zt), new Vector3(sx * hw, 0f, zb), 2);

            var mesh = new Mesh { name = "GoalNet" };
            mesh.SetVertices(verts);
            mesh.SetUVs(0, uvs);
            var cols = new Color[verts.Count];
            for (int i = 0; i < cols.Length; i++) cols[i] = Color.white;
            mesh.colors = cols;
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();

            var net = new GameObject("Net").transform;
            net.SetParent(root, false);
            net.gameObject.AddComponent<MeshFilter>().sharedMesh = mesh;
            var mr = net.gameObject.AddComponent<MeshRenderer>();
            var mat = new Material(NetMaterial()) { name = "GoalNet " + (side > 0 ? "+Z" : "-Z") };
            mr.sharedMaterial = mat;
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            mr.receiveShadows = false;

            if (!includeBackFrame) return mat;

            // Back frame: the top back bar and the ground bars that hold the net (thin, grey).
            var frame = new Color(0.78f, 0.78f, 0.8f);
            float r = 0.03f;
            Bar(root, new Vector3(-hw, h, zt), new Vector3(hw, h, zt), r, frame);
            Bar(root, new Vector3(-hw, 0.02f, zb), new Vector3(hw, 0.02f, zb), r, frame);
            for (int sx = -1; sx <= 1; sx += 2)
            {
                Bar(root, new Vector3(sx * hw, h, zt), new Vector3(sx * hw, 0.02f, zb), r, frame);
                Bar(root, new Vector3(sx * hw, 0.02f, z), new Vector3(sx * hw, 0.02f, zb), r, frame);
            }
            return mat;
        }

        /// <summary>Quad a-b-c-d with UVs in net cells (axis 0: x/z, 1: x/slope, 2: z/y).</summary>
        private static void NetQuad(List<Vector3> v, List<Vector2> uv, List<int> t, Vector3 a, Vector3 b, Vector3 c, Vector3 d, int plane)
        {
            int i = v.Count;
            foreach (var p in new[] { a, b, c, d })
            {
                v.Add(p);
                Vector2 q;
                if (plane == 0) q = new Vector2(p.x, p.z);
                else if (plane == 1) q = new Vector2(p.x, p.y * 1.08f); // slope is ~8% longer than its height
                else q = new Vector2(p.z, p.y);
                uv.Add(q / NetCell);
            }
            t.Add(i); t.Add(i + 1); t.Add(i + 2);
            t.Add(i); t.Add(i + 2); t.Add(i + 3);
        }

        private static void Bar(Transform parent, Vector3 from, Vector3 to, float radius, Color c)
        {
            var b = GameObject.CreatePrimitive(PrimitiveType.Cylinder).transform;
            b.SetParent(parent, false);
            Vector3 d = to - from;
            b.localPosition = (from + to) * 0.5f;
            b.localRotation = Quaternion.FromToRotation(Vector3.up, d.normalized);
            b.localScale = new Vector3(radius * 2f, d.magnitude * 0.5f, radius * 2f);
            Destroy(b.GetComponent<Collider>());
            Tint(b.gameObject, c);
        }

        /// <summary>Procedural net: white 2-texel strands on a 16-texel cell, transparent between; mipmaps fade it to a light veil at distance.</summary>
        private static Material NetMaterial()
        {
            if (_netMaterial != null) return _netMaterial;
            const int N = 16;
            var px = new Color32[N * N];
            for (int y = 0; y < N; y++)
                for (int x = 0; x < N; x++)
                {
                    bool strand = x < 2 || y < 2;
                    px[y * N + x] = strand ? new Color32(240, 240, 240, 190) : new Color32(255, 255, 255, 0);
                }
            var tex = new Texture2D(N, N, TextureFormat.RGBA32, true)
            {
                name = "NetGrid", wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Trilinear, anisoLevel = 4,
            };
            tex.SetPixels32(px);
            tex.Apply(true, true);
            var shader = Shader.Find("Sprites/Default") ?? Shader.Find("Universal Render Pipeline/Unlit");
            _netMaterial = new Material(shader) { name = "GoalNet", mainTexture = tex };
            return _netMaterial;
        }

        /// <summary>
        /// Marker ring radii (m) and its lift above the grass surface (the pitch cube's top is at 0.05 m). About 35%
        /// smaller than the first version (0.62 / 0.8), which dominated the player silhouette at broadcast distance.
        /// </summary>
        public const float RingInner = 0.4f, RingOuter = 0.52f, RingY = 0.09f;

        /// <summary>
        /// Controlled-player ring: a flat annulus mesh, unlit (Sprites/Default, transparent queue, no z-write, no shadows),
        /// 4 cm above the grass. The old marker was a 1.6 m cylinder whose top sat exactly on the pitch surface (y 0.05),
        /// so it z-fought with the grass and showed as flickering yellow shards.
        /// </summary>
        private static Transform BuildMarkerRing()
        {
            const int seg = 64;
            var verts = new Vector3[seg * 2];
            var cols = new Color[seg * 2];
            var tris = new int[seg * 6];
            for (int i = 0; i < seg; i++)
            {
                float a = i * Mathf.PI * 2f / seg;
                var d = new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a));
                verts[i * 2] = d * RingOuter;
                verts[i * 2 + 1] = d * RingInner;
                cols[i * 2] = cols[i * 2 + 1] = Color.white;
                int j = (i + 1) % seg;
                // Clockwise seen from above (front face up); the shader is double-sided anyway.
                tris[i * 6] = i * 2; tris[i * 6 + 1] = i * 2 + 1; tris[i * 6 + 2] = j * 2;
                tris[i * 6 + 3] = j * 2; tris[i * 6 + 4] = i * 2 + 1; tris[i * 6 + 5] = j * 2 + 1;
            }
            var mesh = new Mesh { name = "MarkerRing", vertices = verts, colors = cols, triangles = tris };
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            var go = new GameObject("ControlledMarker");
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var mr = go.AddComponent<MeshRenderer>();
            var shader = Shader.Find("Sprites/Default") ?? Shader.Find("Universal Render Pipeline/Unlit");
            var m = new Material(shader) { name = "MarkerRing", color = new Color(1f, 0.85f, 0.1f, 0.95f) };
            m.renderQueue = 3100; // after the grass, lines and net
            mr.sharedMaterial = m;
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            mr.receiveShadows = false;
            return go.transform;
        }

        private static void Post(Transform parent, Vector3 pos, Vector3 scale, Quaternion rot)
        {
            var p = GameObject.CreatePrimitive(PrimitiveType.Cylinder).transform;
            p.SetParent(parent, false);
            p.localPosition = pos;
            p.localRotation = rot;
            p.localScale = scale;
            Destroy(p.GetComponent<Collider>());
            Tint(p.gameObject, Color.white);
        }

        private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        private static readonly int ColorId = Shader.PropertyToID("_Color");

        /// <summary>Colours a primitive with a fresh URP/Lit (or fallback) material.</summary>
        public static void Tint(GameObject go, Color c)
        {
            var r = go.GetComponent<Renderer>();
            if (r == null) return;
            var shader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard") ?? Shader.Find("Sprites/Default");
            var m = new Material(shader);
            if (m.HasProperty(BaseColorId)) m.SetColor(BaseColorId, c);
            if (m.HasProperty(ColorId)) m.SetColor(ColorId, c);
            r.sharedMaterial = m;
        }

        private void LoadRosters()
        {
            Leagues.Clear();
            RosterProblems.Clear();
            try
            {
                Leagues.AddRange(RosterMatchBuilder.LoadLeagues(Application.streamingAssetsPath, Application.persistentDataPath, RosterProblems));
            }
            catch (Exception e)
            {
                RosterProblems.Add("Roster load failed: " + e.Message);
            }
            foreach (var p in RosterProblems) Debug.LogWarning("[" + ProductName + "] " + p);
        }

        /// <summary>Applies -spLeague/-spHome/-spAway; these become the defaults the menu returns to.</summary>
        private void ApplyClubSelection()
        {
            int l = LeagueIndex, h = HomeClubIndex, w = AwayClubIndex;
            if (RosterSelection.TryResolve(Leagues, ArgLeague, ArgHome, ArgAway, ref l, ref h, ref w, RosterProblems))
            {
                LeagueIndex = l;
                HomeClubIndex = h;
                AwayClubIndex = w;
            }
            else
            {
                Debug.LogWarning("[" + ProductName + "] club selection ignored: " + RosterProblems[RosterProblems.Count - 1] +
                                 "\n" + RosterSelection.Describe(Leagues));
            }
            _defaultLeague = LeagueIndex;
            _defaultHome = HomeClubIndex;
            _defaultAway = AwayClubIndex;
        }

        private void LoadCommentary()
        {
            try
            {
                string path = Path.Combine(Application.streamingAssetsPath, "Commentary", "lines.en.json");
                if (!File.Exists(path)) return;
                var bank = CommentaryLineBank.Load(File.ReadAllText(path), out var errors);
                if (bank == null)
                {
                    Debug.LogWarning("[" + ProductName + "] commentary bank rejected: " + string.Join("; ", errors));
                    return;
                }
                _commentaryBank = bank; // a fresh engine is made per match (StartMatch), seeded from the match seed
            }
            catch (Exception e)
            {
                Debug.LogWarning("[" + ProductName + "] commentary unavailable: " + e.Message);
            }
        }

        public IReadOnlyList<RosterClub> Clubs => Leagues.Count > 0 ? Leagues[Mathf.Clamp(LeagueIndex, 0, Leagues.Count - 1)].Clubs : null;

        // ------------------------------------------------------------------ match

        /// <summary>Session camera yaw at kick-off: the broadcast camera looking straight across (-X), sim convention.</summary>
        public static readonly float KickoffCameraYaw = Mathf.Atan2(-1f, 0f);

        /// <summary>Session options for a level with the currently selected clubs (deterministic for a given seed).</summary>
        public SinglePlayerMatchOptions BuildOptions(TeamAIDifficultyLevel level, out Color homeColor, out Color awayColor)
        {
            bool liveHold = !_captureRun && !AiVsAi && !ScriptedHuman;
            var options = new SinglePlayerMatchOptions
            {
                Level = level,
                Seed = Seed,
                HumanTeam = HumanTeam,
                Config = MatchSimConfig.CreateBroadcast(HalfSeconds, liveHold, liveHold),
                Weather = Weather,
                Surface = SurfaceOverride != PitchSurface.Normal ? SurfaceOverride : (PitchSurface?)null,
                // Straight across the pitch from the +X side, not the camera's live yaw: the capture probe replays the
                // match from these options, and a live yaw (which depends on camera geometry and on how many frames
                // ran first) would make the recorded match depend on presentation. Live play updates it every frame.
                CameraYaw = KickoffCameraYaw,
            };
            homeColor = new Color(0.75f, 0.1f, 0.15f);
            awayColor = new Color(0.95f, 0.95f, 0.97f);
            var clubs = Clubs;
            if (clubs != null && clubs.Count >= 2)
            {
                HomeClub = clubs[Mathf.Clamp(HomeClubIndex, 0, clubs.Count - 1)];
                AwayClub = clubs[Mathf.Clamp(AwayClubIndex, 0, clubs.Count - 1)];
                if (AwayClub == HomeClub) AwayClub = clubs[(HomeClubIndex + 1) % clubs.Count];

                TeamAIFormation? homeForm = null, awayForm = null;
                int[] homeStarters = null, awayStarters = null;
                if (_uiDirector != null && _uiDirector.PreMatchSheet != null)
                {
                    bool humanHome = HumanTeam == SimTeam.Home;
                    var sheet = _uiDirector.PreMatchSheet;
                    var targetClub = humanHome ? HomeClub : AwayClub;
                    if (sheet.Club != null && ReferenceEquals(sheet.Club, targetClub))
                    {
                        var indices = ExtractStarterIndices(targetClub, sheet);
                        var form = _uiDirector.PreMatchTactics != null ? _uiDirector.PreMatchTactics.Formation : sheet.Tactics.Formation;
                        if (humanHome) { homeForm = form; homeStarters = indices; }
                        else { awayForm = form; awayStarters = indices; }
                    }
                }

                var plan = RosterMatchBuilder.BuildMatchPlan(HomeClub, AwayClub, Seed, homeForm, homeStarters, awayForm, awayStarters);
                options.MatchPlan = plan;
                options.Setup = plan.Setup;
                options.HomeTactics = plan.HomeSheet.Tactics;
                options.AwayTactics = plan.AwaySheet.Tactics;
                options.PlayerNames = plan.PlayerNames;
                options.TeamNames = plan.TeamNames;
                options.PlayerIds = plan.PlayerIds;
                options.HomeBenchNames = plan.HomeBenchNames;
                options.HomeBenchIds = plan.HomeBenchIds;
                options.AwayBenchNames = plan.AwayBenchNames;
                options.AwayBenchIds = plan.AwayBenchIds;
                Names = plan.PlayerNames;
                // Per sim id from each side's own sheet (two clubs can both field a No. 11: that is roster data, not a bug).
                ShirtNumbers = MatchSheetNumbers.Build(plan.HomeSheet, plan.AwaySheet);
                if (_uiDirector != null && (!string.IsNullOrEmpty(_uiDirector.HomeKitSlot) || !string.IsNullOrEmpty(_uiDirector.AwayKitSlot)))
                {
                    SinglePlayerKitDresser.HomeKitSlotOverride = _uiDirector.HomeKitSlot;
                    SinglePlayerKitDresser.AwayKitSlotOverride = _uiDirector.AwayKitSlot;
                }
                // Stadium, crowd and HUD colours follow the kits actually worn (KitBroadcastContrast, the same rule
                // that picks the away kit), not a separate RGB clash rule that could disagree with the pitch.
                var kits = SinglePlayerKitDresser.Prepare(HomeClub, AwayClub) ? MatchKitBinder.Selection : null;
                KitBroadcastContrast.TeamColours(kits, HomeClub.PrimaryColour, AwayClub.PrimaryColour, AwayClub.AwayColour,
                    ToSimple(homeColor), ToSimple(awayColor), out var homeTint, out var awayTint);
                homeColor = new Color(homeTint.R, homeTint.G, homeTint.B);
                awayColor = new Color(awayTint.R, awayTint.G, awayTint.B);
            }
            else
            {
                Names = new string[MatchSimState.PlayerCount];
                for (int i = 0; i < Names.Length; i++) Names[i] = (i < 11 ? "H" : "A") + (i % 11 + 1);
                ShirtNumbers = MatchSheetNumbers.Default();
            }
            options.HomeTactics = StyleOverride(ArgHomeStyle, options.HomeTactics, options.Setup, true);
            options.AwayTactics = StyleOverride(ArgAwayStyle, options.AwayTactics, options.Setup, false);
            HomeColour = homeColor;
            AwayColour = awayColor;
            return options;
        }

        private static int[] ExtractStarterIndices(RosterClub club, RosterTeamSheet sheet)
        {
            if (club == null || club.Players == null || sheet == null || sheet.Starters == null) return null;
            var indices = new int[MatchSetup.PlayersPerTeam];
            for (int s = 0; s < indices.Length; s++)
            {
                var p = sheet.Starters[s];
                if (p == null) return null;
                int found = -1;
                for (int k = 0; k < club.Players.Count; k++)
                {
                    if (ReferenceEquals(club.Players[k], p) || string.Equals(club.Players[k].Id, p.Id, StringComparison.Ordinal))
                    {
                        found = k;
                        break;
                    }
                }
                if (found < 0) return null;
                indices[s] = found;
            }
            return indices;
        }

        /// <summary>
        /// Tactics for a forced style (-spHomeStyle / -spAwayStyle), keeping the side's formation (the club's, or the
        /// default setup's best fit); the given tactics when no style was asked for or the name is unknown.
        /// </summary>
        private TeamAITactics StyleOverride(string styleName, TeamAITactics current, MatchSetup setup, bool home)
        {
            if (string.IsNullOrEmpty(styleName)) return current;
            if (!TeamAITactics.TryParseStyle(styleName, out var style))
            {
                Debug.LogWarning("[" + ProductName + "] unknown team style '" + styleName + "'");
                return current;
            }
            var spots = setup != null ? (home ? setup.HomeFormation : setup.AwayFormation)
                : (home ? MatchSetup.CreateDefault(Seed).HomeFormation : MatchSetup.CreateDefault(Seed).AwayFormation);
            var formation = current != null ? current.Formation : SimFormationMapper.BestFit(spots);
            Debug.Log("[" + ProductName + "] " + (home ? "home" : "away") + " style forced to " + style);
            return TeamAITactics.FromStyle(style, formation);
        }

        /// <summary>Input for the user's seat: null in AI vs AI, the scripted bot, or the device reader.</summary>
        public IHumanInputSource CreateHumanInput() =>
            AiVsAi ? null : ScriptedHuman ? (IHumanInputSource)new ScriptedGamepadBot() : Input;

        public void StartMatch(TeamAIDifficultyLevel level)
        {
            if (Session != null) EndMatch();
            Level = level;
            var options = BuildOptions(level, out var homeColor, out var awayColor);
            if (_stadium != null)
            {
                _stadium.SetTeamColours(homeColor, awayColor);
                if (HomeClub != null && AwayClub != null) _stadium.SetClubNames(HomeClub.Name, AwayClub.Name, HomeShort, AwayShort);
            }
            Session = new SinglePlayerMatchSession(options);
            ApplyBallWeatherMaterial();
            Input = new SinglePlayerInput(Session.Profile.PassAssist);
            Session.HumanSlots[0].Input = CreateHumanInput();
            // Seeded by the fixture as well as the match seed, and sharing one line memory across the session, so the
            // analyst does not repeat the last match's goal line.
            _commentary = _commentaryBank != null
                ? new CommentaryEngine(_commentaryBank, null,
                    CommentaryLineMemory.MatchSeed(Seed, HomeClub?.Id, AwayClub?.Id, _matchesStarted++))
                : null;
            if (_commentary != null)
            {
                _commentary.SessionMemory = _lineMemory;
                _commentary.Catalog = _commentaryAudio != null ? _commentaryAudio.Index : null;
                Session.AttachCommentaryEngine(_commentary);
                _commentaryAudio?.Preload(Names, options.TeamNames);
            }
            _matchAudio?.ResetForMatch((uint)(Seed & 0xFFFFFFFFUL));
            _stadiumPa?.ResetForMatch();
            _stadiumPa?.AttachEngine(_commentary);
            _stadiumPa?.Preload();
            _goalWindowUntil = -10.0;
            _foulWindowUntil = -10.0;
            _goalScoringTeam = -1;
            _lastGoalScorerId = -1;
            _lastFoulPlayerId = -1;
            SetBallRadius(Session.Sim.Config.Ball.Radius);
            _ball.rotation = Quaternion.identity;

            SpawnPlayers(homeColor, awayColor);
            BroadcastCamera.Snap();
            Debug.Log($"[{ProductName}] kick-off: {TeamAIDifficultyLadder.DisplayName(level)}, seed {Seed}, " +
                      $"{(HomeClub != null ? HomeClub.Name + " v " + AwayClub.Name : "default squads")}, " +
                      $"{(AiVsAi ? "AI vs AI" : ScriptedHuman ? "scripted human" : "user = " + HumanTeam)}");
        }

        /// <summary>Tears the match down and returns to the picker (selections kept). No-op without a match.</summary>
        public void EndMatch()
        {
            if (Session == null) return;
            if (_replayDirector != null && _replayDirector.IsReplaying) _replayDirector.StopReplay();
            if (Offside != null) Offside.Skip(); // never leave time frozen or the camera cut in
            OffsideHold = false;
            OffsidePassPoseShown = false;
            _offsideDecision = null;
            OffsidePassHistory.Clear();
            if (_playersRoot != null)
            {
                _playersRoot.gameObject.SetActive(false);
                Destroy(_playersRoot.gameObject);
            }
            _playersRoot = null;
            Array.Clear(_players, 0, _players.Length);
            Array.Clear(_drivers, 0, _drivers.Length);
            Array.Clear(_playerModels, 0, _playerModels.Length);
            _kitsReady = false;
            Session = null;
            Input = null;
            _commentary = null;
            if (_commentaryAudio != null)
            {
                _commentaryAudio.StopAll();
                _commentaryAudio.UnloadMatchClips();
            }
            _stadiumPa?.StopAll();
            _subtitleUtterance = null;
            Frozen = false;
            PinCameraYaw = false;
            Subtitle = string.Empty;
            SubtitleUntil = 0f;
            _marker.gameObject.SetActive(false);
            BroadcastCamera.Player = null;
            BroadcastCamera.ShotLive = false;
            BroadcastCamera.GoalStoppageSide = 0;
        }

        /// <summary>Same clubs and level, next seed (deterministic: an LCG step of the current seed).</summary>
        public void Rematch()
        {
            var level = Level;
            EndMatch();
            Seed = NextSeed(Seed);
            StartMatch(level);
        }

        /// <summary>Back to the picker with the launch defaults (level, the command-line clubs or the first two).</summary>
        public void QuitToMenu()
        {
            EndMatch();
            Level = _defaultLevel;
            LeagueIndex = _defaultLeague;
            HomeClubIndex = _defaultHome;
            AwayClubIndex = _defaultAway;
        }

        public static ulong NextSeed(ulong seed) => seed * 6364136223846793005UL + 1442695040888963407UL;

        /// <summary>Runs the match without rendering up to <paramref name="tick"/> (captures, skipping ahead).</summary>
        public void FastForwardTo(int tick)
        {
            if (Session == null) return;
            // Commentary keeps one monotonic clock across the skip (the engine sees the skipped minutes go by);
            // an offside right after the skip still finds its pass.
            _realClock = Session.FastForward(tick, _realClock, OffsidePassHistory.Record);
            SyncVisuals();
            UpdateControlledMarker();
            BroadcastCamera.Snap();
        }

        private static SimpleColor ToSimple(Color c) => new SimpleColor(c.r, c.g, c.b);

        private void SpawnPlayers(Color home, Color away)
        {
            var prefab = PlayerModelPrefab != null ? PlayerModelPrefab : Resources.Load<GameObject>("OpenFootball/PlayerModel");
            var root = new GameObject("Players").transform;
            root.SetParent(transform, false);
            _playersRoot = root;
            bool kits = prefab != null && SinglePlayerKitDresser.Prepare(HomeClub, AwayClub);
            _kitsReady = kits;
            EnsurePlayerAoResources();
            for (int id = 0; id < MatchSimState.PlayerCount; id++)
            {
                bool homeTeam = id < MatchSetup.PlayersPerTeam;
                bool keeper = id == 0 || id == MatchSetup.PlayersPerTeam;
                Color c = keeper ? (homeTeam ? new Color(0.1f, 0.75f, 0.3f) : new Color(0.95f, 0.75f, 0.1f)) : (homeTeam ? home : away);
                var p = new GameObject($"P{id:00} {Names[id]}").transform;
                p.SetParent(root, false);
                _players[id] = p;
                AttachPlayerAoShadow(p);

                if (prefab != null)
                {
                    var visual = new GameObject("Visual").transform;
                    visual.SetParent(p, false);
                    var model = Instantiate(prefab, visual);
                    model.name = "Model";
                    _playerModels[id] = model;
                    var animator = model.GetComponentInChildren<Animator>();
                    if (animator == null) animator = model.AddComponent<Animator>();
                    if (AnimatorController != null) animator.runtimeAnimatorController = AnimatorController;
                    animator.applyRootMotion = false;
                    if (!SinglePlayerKitDresser.Dress(model, Session, HomeClub, AwayClub, id, kits))
                    foreach (var r in model.GetComponentsInChildren<Renderer>())
                    {
                        var block = new MaterialPropertyBlock();
                        r.GetPropertyBlock(block);
                        block.SetColor(BaseColorId, c);
                        block.SetColor(ColorId, c);
                        r.SetPropertyBlock(block);
                    }
                    var driver = p.gameObject.AddComponent<PlayerAnimationDriver>();
                    if (AthleteBody.IsAthlete(model)) driver.GaitScale = AthleteBody.GaitScale;
                    driver.Source = new SimPlayerAnimSource(Session, id);
                    driver.Ball = _ball; // explicit: no scene lookup by name or tag
                    driver.VisualBallRadius = VisualBallRadius;
                    _drivers[id] = driver;
                }
                else
                {
                    var body = GameObject.CreatePrimitive(PrimitiveType.Capsule).transform;
                    body.SetParent(p, false);
                    body.localPosition = new Vector3(0f, 0.9f, 0f);
                    body.localScale = new Vector3(0.6f, 0.9f, 0.6f);
                    Destroy(body.GetComponent<Collider>());
                    Tint(body.gameObject, c);
                    var nose = GameObject.CreatePrimitive(PrimitiveType.Cube).transform; // facing indicator
                    nose.SetParent(p, false);
                    nose.localPosition = new Vector3(0f, 1.45f, 0.32f);
                    nose.localScale = new Vector3(0.18f, 0.12f, 0.2f);
                    Destroy(nose.GetComponent<Collider>());
                    Tint(nose.gameObject, Color.black);
                }
            }
            SpawnMatchOfficials(prefab, root);
            SyncVisuals();
            UpdateMatchOfficials(0f);
            UpdateControlledMarker();
        }

        private void SpawnMatchOfficials(GameObject prefab, Transform root)
        {
            if (prefab == null || root == null) return;
            var pitch = PitchSpec.Standard;
            var refKitData = new KitDefinitionData
            {
                Id = "match-official-ref",
                TeamId = "officials",
                Variant = KitVariant.Home.ToString(),
                Pattern = JerseyPattern.Solid.ToString(),
                Collar = CollarStyle.Round.ToString(),
                PrimaryColor = "#1A1D24",
                SecondaryColor = "#E8F028",
                TertiaryColor = "#E8F028",
                ShortsColor = "#14161B",
                SocksColor = "#14161B",
                NumberColor = "#E8F028",
                NumberOutlineColor = "#14161B",
            };
            var refKit = KitDefinition.CreateRuntime(refKitData);
            string[] names = { "MatchReferee", "AssistantRefereeFar", "AssistantRefereeNear" };
            string[] ids = { "official-ref-main", "official-ar-far", "official-ar-near" };
            Vector3[] startPos =
            {
                new Vector3(-7.5f, 0f, -6.5f),
                new Vector3(-(pitch.HalfWidth + 1.35f), 0f, 18f),
                new Vector3(pitch.HalfWidth + 1.35f, 0f, -18f),
            };
            float[] startYaw = { 35f, 90f, -90f };

            for (int i = 0; i < 3; i++)
            {
                var go = new GameObject(names[i]);
                go.transform.SetParent(root, false);
                go.transform.position = startPos[i];
                go.transform.rotation = Quaternion.Euler(0f, startYaw[i], 0f);
                _officials[i] = go.transform;
                AttachPlayerAoShadow(go.transform);

                var visual = new GameObject("Visual").transform;
                visual.SetParent(go.transform, false);
                var model = Instantiate(prefab, visual);
                model.name = "Model";
                var anim = model.GetComponentInChildren<Animator>();
                if (anim == null) anim = model.AddComponent<Animator>();
                if (AnimatorController != null) anim.runtimeAnimatorController = AnimatorController;
                anim.applyRootMotion = false;
                _officialAnimators[i] = anim;

                var look = PlayerLook.ForPlayer(ids[i], null);
                var jr = model.GetComponent<JerseyRenderer>() ?? model.AddComponent<JerseyRenderer>();
                jr.SetSkinTone(new Color(look.Skin.R, look.Skin.G, look.Skin.B, 1f));
                jr.SetBootColours(new Color(0.08f, 0.08f, 0.10f), new Color(0.85f, 0.88f, 0.16f));
                jr.SetHead(look.Hair, look.Facial, new Color(look.HairColour.R, look.HairColour.G, look.HairColour.B, 1f), look.EyeTone);
                jr.SetFaceMorph(JerseyRenderer.ComputeFaceMorph(ids[i]));
                jr.ApplyKit(refKit, "", 0, "REF");
                if (jr.IsApplied && jr.MappingMode == KitMappingMode.SkinnedBody)
                {
                    HairCapBuilder.Attach(model, look.Hair, new Color(look.HairColour.R, look.HairColour.G, look.HairColour.B, 1f));
                    EarBuilder.Attach(model, new Color(look.Skin.R, look.Skin.G, look.Skin.B, 1f));
                }

                // Give both assistant referees a crisp checkered touchline flag in their right hand.
                if (i > 0 && anim != null && anim.isHuman)
                {
                    var hand = anim.GetBoneTransform(HumanBodyBones.RightHand);
                    if (hand != null) AttachLinesmanFlag(hand);
                }
            }
        }

        private static void AttachLinesmanFlag(Transform hand)
        {
            var flagRoot = new GameObject("LinesmanFlag").transform;
            flagRoot.SetParent(hand, false);
            flagRoot.localPosition = new Vector3(0f, 0.04f, 0.03f);
            flagRoot.localRotation = Quaternion.Euler(20f, 0f, 0f);

            var pole = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            pole.name = "Pole";
            Destroy(pole.GetComponent<Collider>());
            pole.transform.SetParent(flagRoot, false);
            pole.transform.localPosition = new Vector3(0f, 0.24f, 0f);
            pole.transform.localScale = new Vector3(0.016f, 0.26f, 0.016f);
            var poleMr = pole.GetComponent<MeshRenderer>();
            if (poleMr != null)
            {
                poleMr.sharedMaterial = new Material(Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Sprites/Default")) { color = new Color(0.92f, 0.92f, 0.94f) };
                poleMr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            }

            var cloth = GameObject.CreatePrimitive(PrimitiveType.Cube);
            cloth.name = "Cloth";
            Destroy(cloth.GetComponent<Collider>());
            cloth.transform.SetParent(flagRoot, false);
            cloth.transform.localPosition = new Vector3(0f, 0.40f, 0.14f);
            cloth.transform.localScale = new Vector3(0.008f, 0.22f, 0.28f);
            var clothMr = cloth.GetComponent<MeshRenderer>();
            if (clothMr != null)
            {
                clothMr.sharedMaterial = new Material(Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Sprites/Default")) { color = new Color(1f, 0.78f, 0.05f) };
                clothMr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            }
        }

        private void UpdateMatchOfficials(float dt)
        {
            if (Session == null) return;
            var s = Session.Sim.State;
            var pitch = PitchSpec.Standard;
            var ballPos = new Vector3(s.Ball.Position.X, 0f, s.Ball.Position.Z);
            var refCfg = Session.Sim.Config.RefereePositioning;
            RefereePositioning.ComputeTargets(s, pitch, out var rt, out var farAr, out var nearAr, refCfg);

            Vector3[] targets =
            {
                new Vector3(rt.X, 0f, rt.Z),
                new Vector3(farAr.X, 0f, farAr.Z),
                new Vector3(nearAr.X, 0f, nearAr.Z),
            };
            float[] maxSpeeds = { refCfg.RefereeMaxSpeedMetresPerSecond, refCfg.AssistantMaxSpeedMetresPerSecond, refCfg.AssistantMaxSpeedMetresPerSecond };

            for (int i = 0; i < 3; i++)
            {
                var t = _officials[i];
                if (t == null) continue;
                Vector3 pos = t.position;
                Vector3 delta = targets[i] - pos;
                delta.y = 0f;
                float dist = delta.magnitude;
                float speed = 0f;
                if (dt > 1e-4f && dist > 0.25f)
                {
                    speed = Mathf.Min(maxSpeeds[i], dist * 1.8f);
                    pos += (delta / dist) * (speed * dt);
                    t.position = pos;
                }
                else if (dt <= 0f)
                {
                    t.position = targets[i];
                }

                // Face play (main ref faces ball; assistant refs face inward toward pitch / ball).
                Vector3 lookDir = i == 0 ? (ballPos - t.position) : (i == 1 ? Vector3.right : Vector3.left);
                lookDir.y = 0f;
                if (lookDir.sqrMagnitude > 0.01f)
                {
                    Quaternion desired = Quaternion.LookRotation(lookDir.normalized, Vector3.up);
                    t.rotation = dt > 1e-4f ? Quaternion.Slerp(t.rotation, desired, Mathf.Clamp01(dt * 8f)) : desired;
                }

                var anim = _officialAnimators[i];
                if (anim != null && anim.runtimeAnimatorController != null)
                {
                    float normSpeed = Mathf.Clamp01(speed / 6.5f);
                    anim.SetFloat(OfficialSpeedHash, normSpeed);
                    anim.SetFloat(OfficialForwardHash, normSpeed);
                }
            }
        }

        /// <summary>
        /// False while the match clock is held: paused, frozen for a capture still, half time or full time.
        /// Drivers get zero speed then, and touches are cancelled.
        /// </summary>
        public bool SimAdvancing =>
            Session != null && !Frozen && !OffsideHold && !Session.Paused
            && (_replayDirector == null || !_replayDirector.IsReplaying)
            && Session.Sim.Phase != SimMatchPhase.HalfTime && Session.Sim.Phase != SimMatchPhase.FullTime;

        private void Update()
        {
            double dt = PresentationClock.FrameSeconds(Time.captureDeltaTime, Time.unscaledDeltaTime);
            // Commentary & audio run on presentation time: real time live, fixed frame time in capture (or aligned video time).
            _realClock += dt;
            double audioTime = _captureRun && CaptureVideoActive ? CaptureVideoTime : _realClock;

            if (Session == null)
            {
                _matchAudio?.ProcessFrame(null, default, Weather, CrowdBaseline, audioTime, (float)dt, 0f,
                    matchStarted: false, paused: false, commentaryCues: null);
                _stadiumPa?.Tick(audioTime);
                return;
            }

            bool replaying = _replayDirector != null && _replayDirector.IsReplaying;
            // While the offside sequence plays, every button skips it (OffsidePresentation) instead of pausing.
            bool offsidePlaying = Offside != null && Offside.IsPlaying;
            bool suppressPauseToggle = replaying || (_uiDirector != null
                && (_uiDirector.State == EaFcScreenState.SquadTactics
                    || _uiDirector.State == EaFcScreenState.Settings
                    || _uiDirector.State == EaFcScreenState.HalfTime
                    || _uiDirector.State == EaFcScreenState.FullTime
                    || _uiDirector.State == EaFcScreenState.Replay));
            if (!offsidePlaying && !suppressPauseToggle && PausePressed() && !Session.IsFinished) Session.TogglePause();
            // Touch edges are queued every frame and drained per sim tick (SinglePlayerInput.Read).
            Input?.PollFrame(SimAdvancing);
            if (!Frozen && !replaying)
            {
                // The offside cut moves the camera; the stick keeps the broadcast camera's yaw meanwhile.
                bool offsideCut = Offside != null && Offside.CameraCut != null && Offside.CameraCut.IsCut;
                if (!PinCameraYaw && !offsideCut) Session.CameraYaw = BroadcastCamera.YawRadians;
                BroadcastCamera.AttackDirection = BroadcastFraming.AttackDirection(Session.Sim);
                BroadcastCamera.PassingLanePlayers = Session.Sim.State.Players;
                BroadcastCamera.PassingLaneOwner = Session.Sim.State.Owner;
                BroadcastCamera.PassingLaneTeam = Session.Sim.State.PossessionTeam;
                // Goal presentation (read-only): shot zoom near goal, goal camera in the pause after a goal.
                BroadcastCamera.ShotLive = Session.Sim.State.ShotLive;
                // Only a goal (kick-off pending): an indirect free kick or throw-in straight into the net is a goal kick.
                BroadcastCamera.GoalStoppageSide = Session.Sim.Phase == SimMatchPhase.Stoppage
                    && Session.Sim.State.PendingRestart == RestartType.KickOff ? Session.Sim.State.Ball.InNet : 0;
                bool isPenaltyRestart = Session.Sim.Phase == SimMatchPhase.AwaitingRestart
                    && Session.Sim.State.PendingRestart == RestartType.Penalty;
                BroadcastCamera.PenaltyCameraActive = isPenaltyRestart;
                if (isPenaltyRestart)
                {
                    BroadcastCamera.PenaltySpot = new Vector3(Session.Sim.State.RestartSpot.X, 0f, Session.Sim.State.RestartSpot.Z);
                    BroadcastCamera.PenaltyAttackSign = Session.Sim.AttackSign(Session.Sim.State.RestartTeam);
                }
                bool isThrowInRestart = Session.Sim.Phase == SimMatchPhase.AwaitingRestart
                    && Session.Sim.State.PendingRestart == RestartType.ThrowIn;
                BroadcastCamera.ThrowInCameraActive = isThrowInRestart;
                if (isThrowInRestart)
                {
                    BroadcastCamera.ThrowInSpot = new Vector3(Session.Sim.State.RestartSpot.X, 0f, Session.Sim.State.RestartSpot.Z);
                }
                int fkSign = Session.Sim.AttackSign(Session.Sim.State.RestartTeam);
                float fkDistToGoal = Session.Sim.Config.Pitch.HalfLength - Session.Sim.State.RestartSpot.Z * fkSign;
                bool isAttackFkRestart = Session.Sim.Phase == SimMatchPhase.AwaitingRestart
                    && Session.Sim.State.PendingRestart == RestartType.DirectFreeKick
                    && fkDistToGoal <= 34f;
                BroadcastCamera.FreeKickCameraActive = isAttackFkRestart;
                if (isAttackFkRestart)
                {
                    BroadcastCamera.FreeKickSpot = new Vector3(Session.Sim.State.RestartSpot.X, 0f, Session.Sim.State.RestartSpot.Z);
                    BroadcastCamera.FreeKickAttackSign = fkSign;
                }
                bool isCornerRestart = Session.Sim.Phase == SimMatchPhase.AwaitingRestart
                    && Session.Sim.State.PendingRestart == RestartType.Corner;
                BroadcastCamera.CornerCameraActive = isCornerRestart;
                if (isCornerRestart)
                {
                    BroadcastCamera.CornerSpot = new Vector3(Session.Sim.State.RestartSpot.X, 0f, Session.Sim.State.RestartSpot.Z);
                    BroadcastCamera.CornerAttackSign = fkSign;
                }
                // The goal camera holds through a pause (its timer stops; the pause key is not a skip).
                BroadcastCamera.Paused = Session.Paused;
                UpdateGoalCameraSkip();
                _commentary?.SetCrowdIntensity(_excitement);
                // Time.deltaTime is scaled: the offside slow motion / freeze steps fewer (or no) ticks per frame;
                // the tick sequence itself is unchanged.
                Session.Advance(Time.deltaTime, null, _realClock);
                OffsidePassHistory.Record(Session.Sim.State);
                var frameEvents = Session.FrameEvents;
                for (int i = 0; i < frameEvents.Count; i++)
                {
                    var fe = frameEvents[i];
                    OffsideSource.Process(fe);
                    if (fe.Type == MatchEventType.Goal)
                    {
                        _goalWindowUntil = audioTime + 3.5;
                        _goalScoringTeam = fe.Team == SimTeam.Home ? 0 : 1;
                        _lastGoalScorerId = fe.PlayerId;
                    }
                    else if (fe.Type == MatchEventType.Foul || fe.Type == MatchEventType.YellowCard || fe.Type == MatchEventType.RedCard)
                    {
                        _foulWindowUntil = audioTime + 2.0;
                        _lastFoulPlayerId = fe.PlayerId;
                    }
                    else if (fe.Type == MatchEventType.Substitution)
                    {
                        RefreshSubstitutedPlayerVisual(fe.PlayerId);
                    }
                }

                var cues = Session.FrameCues;
                if (_commentaryAudio != null)
                {
                    if (Session.Paused != _wasPaused)
                    {
                        _wasPaused = Session.Paused;
                        if (_wasPaused)
                        {
                            _commentaryAudio.StopAll();
                            ClearSubtitle();
                        }
                    }
                    if (!Session.Paused) _commentaryAudio.Handle(cues);
                }
                for (int i = 0; i < cues.Count; i++)
                {
                    var cue = cues[i];
                    var u = cue.Utterance;
                    if (u == null) continue;
                    if (cue.Kind == CommentaryCueKind.Stop)
                    {
                        if (ReferenceEquals(u, _subtitleUtterance)) ClearSubtitle();
                        continue;
                    }
                    if (Session.Paused) continue;
                    _subtitleUtterance = u;
                    Subtitle = u.Transcript.Replace(" | ", " ");
                    SubtitleUntil = Time.unscaledTime + Mathf.Max(2.5f, (float)(u.EndTime - u.StartTime) + 1.2f);
                }
            }

            if (!Frozen)
            {
                bool feedAudioWindow = !_captureRun || CaptureVideoActive;
                if (feedAudioWindow)
                {
                    float pitchWetness = WeatherVisuals != null && WeatherVisuals.Logic != null
                        ? WeatherVisuals.Logic.PitchCondition.Wetness
                        : -1f;
                    var audioEvents = !replaying && !Session.Paused ? Session.FrameEvents : null;
                    var audioCues = !replaying && !Session.Paused ? Session.FrameCues : null;
                    _matchAudio?.ProcessFrame(audioEvents, Session.Sim.State.Ball, Weather, _excitement,
                        audioTime, (float)dt, pitchWetness, matchStarted: true, paused: Session.Paused || replaying,
                        commentaryCues: audioCues);
                    if (!replaying && !Session.Paused)
                        _stadiumPa?.ProcessEvents(Session.FrameEvents, Session.Sim, audioTime);
                    else
                        _stadiumPa?.Tick(audioTime);
                }
            }

            // After Advance, so a whistle this frame already stops the legs; drivers run later (order 100).
            bool advancing = SimAdvancing;
            bool freezePose = Frozen || OffsideHold || Session.Paused;
            if (!replaying)
            {
                for (int id = 0; id < _drivers.Length; id++)
                {
                    if (_drivers[id] == null) continue;
                    _drivers[id].Halted = !advancing;
                    _drivers[id].FreezePose = freezePose;
                }
                if (Frozen) SyncVisualTransformsImmediate();
                else SyncVisuals();
                UpdateMatchOfficials(advancing ? Time.deltaTime : 0f);
                UpdateBallScale(Time.unscaledDeltaTime);
                RotateBall(advancing ? Time.deltaTime : 0f);
            }
            UpdatePlayerDynamicAppearances(audioTime);
            // Crowd excitement settles in real time (not slowed by the offside slow motion); held frames stop it.
            if (!Frozen && !replaying) UpdateCrowd(advancing ? Time.unscaledDeltaTime : 0f);
        }

        private void RefreshSubstitutedPlayerVisual(int playerId)
        {
            if (playerId < 0 || playerId >= _playerModels.Length) return;
            var model = _playerModels[playerId];
            if (model == null || Session == null) return;
            if (Names != null && Session.Options.PlayerNames != null && playerId < Session.Options.PlayerNames.Length)
            {
                Names[playerId] = Session.Options.PlayerNames[playerId];
            }
            if (_players[playerId] != null && Names != null && playerId < Names.Length)
                _players[playerId].name = $"P{playerId:00} {Names[playerId]}";
            SinglePlayerKitDresser.Dress(model, Session, HomeClub, AwayClub, playerId, _kitsReady);
        }

        private void UpdatePlayerDynamicAppearances(double audioTime)
        {
            if (Session == null) return;
            var s = Session.Sim.State;
            float matchClock01 = Mathf.Clamp01(s.Clock / Mathf.Max(60f, Session.Sim.Config.HalfDurationSeconds));
            bool inGoal = audioTime < _goalWindowUntil;
            bool inFoul = audioTime < _foulWindowUntil;
            for (int id = 0; id < _playerModels.Length; id++)
            {
                var model = _playerModels[id];
                if (model == null) continue;
                ref readonly var sp = ref s.Players[id];
                if (sp.SentOff) continue;
                float fatigue = 1f - Mathf.Clamp01(sp.Stamina);
                float sweat01 = Mathf.Clamp01(fatigue * 0.75f + matchClock01 * 0.35f + (Weather == WeatherType.HeavyRain ? 0.35f : Weather == WeatherType.LightRain ? 0.2f : 0f));
                if (Frozen)
                {
                    // Composed resting athletic expression in frozen stills / close-up portraits
                    SinglePlayerKitDresser.UpdateDynamicAppearance(model, sweat01, false, 0f, 0f, 0f);
                    continue;
                }
                double blinkPhase = (_realClock + id * 0.37) % 4.1;
                bool blink = blinkPhase < 0.14;
                bool activeAction = sp.Sprinting || sp.ActionState == SimPlayerActionState.WindUp || sp.ActionState == SimPlayerActionState.Sliding;
                float effort = activeAction ? 0.12f : 0f;
                int team = id < MatchSetup.PlayersPerTeam ? 0 : 1;
                float smile = inGoal && _goalScoringTeam == team ? (id == _lastGoalScorerId ? 0.45f : 0.25f) : 0f;
                float shout = (inFoul && id == _lastFoulPlayerId) ? 0.24f
                    : (inGoal && id == _lastGoalScorerId ? 0.28f : 0f);
                if (inFoul && id == _lastFoulPlayerId) effort = Mathf.Max(effort, 0.38f);
                SinglePlayerKitDresser.UpdateDynamicAppearance(model, sweat01, blink, effort, shout, smile);
            }
        }

        /// <summary>
        /// Spins the ball mesh from the sim's true angular velocity (scaled to VisualBallRadius when grounded so pure
        /// rolling stays slip-free while skidding driven passes, checking backspin, and sidespin remain visible).
        /// </summary>
        private void RotateBall(float dt)
        {
            if (dt <= 0f) return;
            var b = Session.Sim.State.Ball;
            SimVec3 w = b.Spin;
            float scale = b.Grounded ? (_ballRadius / Mathf.Max(0.01f, VisualBallRadius)) : 1f;
            float mag = w.Magnitude * scale;
            if (mag < 1e-3f) return;
            float rawMag = w.Magnitude;
            var axis = new Vector3(w.X / rawMag, w.Y / rawMag, w.Z / rawMag);
            _ball.rotation = Quaternion.AngleAxis(mag * dt * Mathf.Rad2Deg, axis) * _ball.rotation;
        }

        /// <summary>The controlled-player ring follows the player after the animation drivers (order 100) moved it.</summary>
        private void LateUpdate()
        {
            if (Session == null) return;
            bool replaying = _replayDirector != null && _replayDirector.IsReplaying;
            if (replaying)
            {
                if (_marker != null) _marker.gameObject.SetActive(false);
                UpdateBallVisual();
                UpdateNetFade();
                return;
            }
            if (OffsideHold) ApplyPassPose(); // after the drivers and SyncVisuals, before the marker and ball visuals
            UpdateControlledMarker();
            UpdateBallVisual();
            UpdateNetFade();
        }

        private ProceduralStadium _stadium;
        private readonly GoalCamera.SkipInput _goalCamSkip = new GoalCamera.SkipInput();

        /// <summary>
        /// The goal camera is skippable with any new button, key, click or tap (held input from the shot does not
        /// count, nor anything in the first <see cref="GoalCamera.GoalCamSkipGraceSeconds"/>). Pausing and resuming do
        /// not skip it (<see cref="GoalCamera.SkipInput"/>); runs after this frame's pause toggle.
        /// </summary>
        private void UpdateGoalCameraSkip()
        {
            bool active = BroadcastCamera != null && BroadcastCamera.GoalCameraActive;
            ulong down = active ? OffsidePresentation.SkipControlsDown() : 0UL;
            if (_goalCamSkip.Update(active, down, Session.Paused, Time.unscaledDeltaTime)) BroadcastCamera.SkipGoalCamera();
        }

        /// <summary>
        /// The broadcast camera rides above the main (near) stand. Lift it until, over its whole dolly range, it is
        /// outside the stand and roof and has a clear line to the near touchline (the stand's rows rise to ~17 m at
        /// 30 m back, so a 15 m camera at that depth sat inside the seating and showed its underside).
        /// </summary>
        private void FitBroadcastCameraToStand()
        {
            if (_stadium == null || _stadium.Layout == null || BroadcastCamera == null) return;
            var stand = _stadium.Layout.MainStand;
            BroadcastCamera.GetActiveDollyRange(out float h, out float nearSb, out float farSb);
            float near = Mathf.Min(farSb, nearSb);
            float far = Mathf.Max(farSb, nearSb);
            for (int k = 0; k < 40; k++)
            {
                bool ok = true;
                for (float d = near; d <= far + 0.01f && ok; d += 0.5f)
                    ok = !stand.Contains(d, h, true) && stand.SegmentClear(d, h, 0f, 0f, true, 0.25f)
                         && h <= stand.RoofUndersideAt(d) - 1f;
                if (ok) break;
                h += 0.5f;
            }
            BroadcastCamera.SetActivePresetHeight(h);
        }
        private float _excitement = CrowdBaseline;
        /// <summary>Crowd excitement at rest and how fast it settles back (per second).</summary>
        public const float CrowdBaseline = 0.25f, CrowdDecay = 0.12f;

        /// <summary>
        /// Crowd reaction from this frame's sim events: a goal peaks it, shots/saves/woodwork lift it, fouls stir it,
        /// then it settles back to the baseline. Allocation-free.
        /// </summary>
        private void UpdateCrowd(float dt)
        {
            if (_stadium == null || Session == null) return;
            var ev = Session.FrameEvents;
            for (int i = 0; i < ev.Count; i++)
            {
                switch (ev[i].Type)
                {
                    case MatchEventType.Goal: _excitement = 1f; break;
                    case MatchEventType.PostHit:
                    case MatchEventType.CrossbarHit:
                    case MatchEventType.Save: _excitement = Mathf.Max(_excitement, 0.75f); break;
                    case MatchEventType.Shot: _excitement = Mathf.Max(_excitement, 0.55f); break;
                    case MatchEventType.Foul:
                    case MatchEventType.YellowCard:
                    case MatchEventType.RedCard: _excitement = Mathf.Max(_excitement, 0.45f); break;
                }
            }
            _excitement = Mathf.MoveTowards(_excitement, CrowdBaseline, CrowdDecay * dt);
            _stadium.SetExcitement(_excitement);
        }

        private readonly List<Material> _netMaterials = new List<Material>(2);
        private readonly List<Vector3> _netMouths = new List<Vector3>(2);

        /// <summary>
        /// Smallest on-screen ball diameter (px at the current resolution) before the visual is scaled up. Set above the
        /// 6 px target because the shaded underside and MSAA eat about a pixel (6 px requested measured 3-5 px).
        /// </summary>
        /// <remarks>
        /// The cap was 3x: a 0.33 m ball next to feet whose IK aimed at the 0.11 m sim ball. 1.8x keeps it readable on
        /// the broadcast camera (the camera is 30-50 m away) without dwarfing the boots.
        /// </remarks>
        public const float MinBallPixels = 6.0f, MaxBallScale = 1.0f;
        /// <summary>Time constant (s) of the visual ball scale: the camera dollying and zooming no longer makes it pulse.</summary>
        public const float BallScaleSmoothing = 0.6f;

        private float _ballScale = 1f;
        private bool _ballScaleInit;

        /// <summary>Radius (m) the ball is drawn at: the sim radius times the readability scale. Foot IK aims at this surface.</summary>
        public float VisualBallRadius => _ballRadius * _ballScale;

        /// <summary>
        /// Visual ball scale for readability (never below true size, at most <see cref="MaxBallScale"/>), smoothed over
        /// time. Runs in Update, before the animation drivers' IK, so the feet aim at the ball as it is drawn this frame.
        /// </summary>
        private void UpdateBallScale(float dt)
        {
            var cam = BroadcastCamera != null ? BroadcastCamera.GetComponent<Camera>() : null;
            if (cam == null || _ball == null) return;
            float d = Vector3.Distance(cam.transform.position, _ball.position);
            float px = 2f * _ballRadius * Screen.height / (2f * Mathf.Max(0.1f, d) * Mathf.Tan(cam.fieldOfView * 0.5f * Mathf.Deg2Rad));
            float k = BroadcastFraming.BallScale(px, MinBallPixels, MaxBallScale);
            if (!_ballScaleInit) { _ballScale = k; _ballScaleInit = true; }
            else if (dt > 0f) _ballScale += (k - _ballScale) * (1f - Mathf.Exp(-dt / BallScaleSmoothing));
            float r = VisualBallRadius;
            for (int id = 0; id < _drivers.Length; id++)
                if (_drivers[id] != null) _drivers[id].VisualBallRadius = r;
        }

        /// <summary>
        /// Ball readability at broadcast distance: draws the ball at the smoothed scale (<see cref="UpdateBallScale"/>),
        /// keeps it resting on the grass, and drives dual grounded AO + sun-projected shadows for clear 3D height cueing.
        /// </summary>
        private void UpdateBallVisual()
        {
            if (_ball == null) return;
            Vector3 p = _ball.position;
            float r = VisualBallRadius;
            float nativeR = Mathf.Max(0.01f, _ballMeshNativeRadius);
            _ball.localScale = Vector3.one * (r / nativeR);
            if (p.y < r) _ball.position = new Vector3(p.x, r, p.z);
            ApplyBallWeatherMaterial();

            float h = Mathf.Max(0f, p.y - _ballRadius);
            if (_ballShadow != null && _ballShadowMat != null)
            {
                float aoSize = Mathf.Max(0.42f, 2.1f * r) * (1f + h * 0.08f);
                _ballShadow.position = new Vector3(p.x, 0.058f, p.z);
                _ballShadow.localScale = new Vector3(aoSize, 1f, aoSize);
                _ballShadowMat.color = new Color(0f, 0f, 0f, 0.72f * Mathf.Clamp01(1f - h / 0.85f));
            }
            if (_ballSunShadow != null && _ballSunShadowMat != null)
            {
                if (_sun == null)
                {
                    foreach (var l in FindObjectsByType<Light>(FindObjectsSortMode.None))
                        if (l.type == LightType.Directional) { _sun = l; break; }
                }
                Vector3 sunDir = _sun != null ? _sun.transform.forward : Quaternion.Euler(31f, -54f, 0f) * Vector3.forward;
                float proj = h / Mathf.Max(0.35f, -sunDir.y);
                float sx = sunDir.x * proj;
                float sz = sunDir.z * proj;
                float sunSize = Mathf.Max(0.45f, 2.3f * r) * (1f + h * 0.16f);
                _ballSunShadow.position = new Vector3(p.x + sx, 0.057f, p.z + sz);
                _ballSunShadow.localScale = new Vector3(sunSize, 1f, sunSize);
                float weatherShadow = _sun != null ? Mathf.Clamp01(_sun.shadowStrength) : 0.8f;
                _ballSunShadowMat.color = new Color(0f, 0f, 0f, Mathf.Lerp(0.55f, 0.16f, Mathf.Clamp01(h / 7f)) * weatherShadow);
            }
        }

        private Transform BuildBallShadow(string goName, int queue)
        {
            if (_ballShadowTex == null)
            {
                const int N = 64;
                var px = new Color32[N * N];
                float c = (N - 1) * 0.5f;
                for (int y = 0; y < N; y++)
                    for (int x = 0; x < N; x++)
                    {
                        float d = Mathf.Sqrt((x - c) * (x - c) + (y - c) * (y - c)) / c;
                        float a = Mathf.Clamp01((1f - d) / 0.58f);
                        px[y * N + x] = new Color32(255, 255, 255, (byte)(a * a * (3f - 2f * a) * 255f));
                    }
                _ballShadowTex = new Texture2D(N, N, TextureFormat.RGBA32, true) { wrapMode = TextureWrapMode.Clamp, name = "BallShadow" };
                _ballShadowTex.SetPixels32(px);
                _ballShadowTex.Apply(true, true);
            }
            if (_ballShadowQuad == null)
            {
                _ballShadowQuad = new Mesh
                {
                    name = "BallShadowQuad",
                    vertices = new[] { new Vector3(-0.5f, 0f, -0.5f), new Vector3(-0.5f, 0f, 0.5f), new Vector3(0.5f, 0f, 0.5f), new Vector3(0.5f, 0f, -0.5f) },
                    uv = new[] { new Vector2(0f, 0f), new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(1f, 0f) },
                    colors = new[] { Color.white, Color.white, Color.white, Color.white },
                    triangles = new[] { 0, 1, 2, 0, 2, 3 },
                };
                _ballShadowQuad.RecalculateBounds();
            }
            var go = new GameObject(goName);
            go.transform.SetParent(transform, false);
            go.AddComponent<MeshFilter>().sharedMesh = _ballShadowQuad;
            var mr = go.AddComponent<MeshRenderer>();
            var shader = Shader.Find("Sprites/Default") ?? Shader.Find("Universal Render Pipeline/Unlit");
            var mat = new Material(shader) { name = goName, mainTexture = _ballShadowTex, color = new Color(0f, 0f, 0f, 0.5f) };
            mat.renderQueue = queue;
            mr.sharedMaterial = mat;
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            mr.receiveShadows = false;
            if (queue >= 3050) _ballShadowMat = mat;
            else _ballSunShadowMat = mat;
            return go.transform;
        }

        private void EnsurePlayerAoResources()
        {
            if (_playerAoTex == null)
            {
                const int N = 64;
                var px = new Color32[N * N];
                float c = (N - 1) * 0.5f;
                for (int y = 0; y < N; y++)
                    for (int x = 0; x < N; x++)
                    {
                        float d = Mathf.Sqrt((x - c) * (x - c) + (y - c) * (y - c)) / c;
                        float a = Mathf.Clamp01((1f - d) / 0.72f);
                        px[y * N + x] = new Color32(255, 255, 255, (byte)(a * a * (3f - 2f * a) * 255f));
                    }
                _playerAoTex = new Texture2D(N, N, TextureFormat.RGBA32, true) { wrapMode = TextureWrapMode.Clamp, name = "PlayerContactAO" };
                _playerAoTex.SetPixels32(px);
                _playerAoTex.Apply(true, true);
            }
            if (_playerAoMesh == null)
            {
                _playerAoMesh = new Mesh
                {
                    name = "PlayerAoQuad",
                    vertices = new[] { new Vector3(-0.5f, 0f, -0.5f), new Vector3(-0.5f, 0f, 0.5f), new Vector3(0.5f, 0f, 0.5f), new Vector3(0.5f, 0f, -0.5f) },
                    uv = new[] { new Vector2(0f, 0f), new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(1f, 0f) },
                    colors = new[] { Color.white, Color.white, Color.white, Color.white },
                    triangles = new[] { 0, 1, 2, 0, 2, 3 },
                };
                _playerAoMesh.RecalculateBounds();
            }
            if (_playerAoMat == null)
            {
                var shader = Shader.Find("Sprites/Default") ?? Shader.Find("Universal Render Pipeline/Unlit");
                _playerAoMat = new Material(shader) { name = "PlayerContactAOMat", mainTexture = _playerAoTex, color = new Color(0f, 0f, 0f, 0.40f) };
                _playerAoMat.renderQueue = 3040;
            }
        }

        private void AttachPlayerAoShadow(Transform playerRoot)
        {
            if (playerRoot == null || _playerAoMesh == null || _playerAoMat == null) return;
            var go = new GameObject("ContactAO");
            go.transform.SetParent(playerRoot, false);
            go.transform.localPosition = new Vector3(0f, 0.054f, 0f);
            go.transform.localScale = new Vector3(0.84f, 1f, 0.70f);
            go.AddComponent<MeshFilter>().sharedMesh = _playerAoMesh;
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = _playerAoMat;
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            mr.receiveShadows = false;
        }

        /// <summary>Fades a goal's net when the camera is close behind it (goal-area views), so it does not wall off play.</summary>
        private void UpdateNetFade()
        {
            var cam = BroadcastCamera != null ? BroadcastCamera.transform : null;
            if (cam == null) return;
            for (int i = 0; i < _netMaterials.Count; i++)
            {
                Vector3 mouth = _netMouths[i];
                float d = Vector3.Distance(cam.position, mouth);
                bool behind = Mathf.Sign(cam.position.z) == Mathf.Sign(mouth.z) && Mathf.Abs(cam.position.z) > Mathf.Abs(mouth.z);
                float a = behind ? Mathf.Lerp(0.3f, 1f, Mathf.InverseLerp(10f, 30f, d)) : 1f;
                _netMaterials[i].color = new Color(1f, 1f, 1f, a);
            }
        }

        private void UpdateControlledMarker()
        {
            int controlled = AiVsAi ? -1 : Session.ControlledId;
            bool show = controlled >= 0 && _players[controlled] != null && _players[controlled].gameObject.activeSelf;
            bool useVfxRing = _vfx != null && _vfx.enabled;
            _marker.gameObject.SetActive(show && !useVfxRing);
            if (show)
            {
                var pp = _players[controlled].position;
                _marker.position = new Vector3(pp.x, RingY, pp.z);
                BroadcastCamera.Player = _players[controlled];
            }
            else
            {
                BroadcastCamera.Player = null;
            }
        }

        private static bool PausePressed()
        {
            var pad = Gamepad.current;
            if (pad != null && pad.startButton.wasPressedThisFrame) return true;
            var kb = Keyboard.current;
            return kb != null && (kb.escapeKey.wasPressedThisFrame || kb.pKey.wasPressedThisFrame);
        }

        /// <summary>
        /// Copies sim state to the scene, rendering between the previous and the current fixed-step snapshot (alpha =
        /// accumulator remainder), the same scheme <see cref="PlayerAnimationDriver"/> uses for animated players, so the
        /// ball and the feet line up at contact. Players with a driver are moved by it.
        /// </summary>
        /// <summary>Immediately synchronizes all 22 player transforms, the ball transform (including two-handed overhead throw-in IK), and set-piece camera poses from current sim state.</summary>
        public void SyncVisualTransformsImmediate()
        {
            if (Session == null) return;
            Session.SnapInterpolationToCurrent();
            var s = Session.Sim.State;
            bool isGoalCeleb = s.Phase == SimMatchPhase.Stoppage && s.PendingRestart == RestartType.KickOff && s.Tick > 60;
            for (int id = 0; id < MatchSimState.PlayerCount; id++)
            {
                if (_players == null || id >= _players.Length || _players[id] == null) continue;
                _players[id].gameObject.SetActive(!s.Players[id].SentOff);
                var cur = s.Players[id].Position;
                float yaw = s.Players[id].Facing * Mathf.Rad2Deg;
                _players[id].SetPositionAndRotation(new Vector3(cur.X, 0f, cur.Z), Quaternion.Euler(0f, yaw, 0f));
                if (_drivers != null && id < _drivers.Length && _drivers[id] != null)
                    _drivers[id].ClearExternalIkGoals();
            }
            var b = s.Ball.Position;
            if (s.Phase == SimMatchPhase.AwaitingRestart && s.PendingRestart == RestartType.ThrowIn
                && s.RestartTakerId >= 0 && s.RestartTakerId < MatchSimState.PlayerCount)
            {
                PositionThrowInBallAndHands(s.RestartTakerId, s.Players[s.RestartTakerId]);
            }
            else
            {
                _ball.position = new Vector3(b.X, Mathf.Max(_ballRadius, b.Y), b.Z);
            }
            if (BroadcastCamera != null)
            {
                bool isPenalty = s.Phase == SimMatchPhase.AwaitingRestart && s.PendingRestart == RestartType.Penalty;
                BroadcastCamera.PenaltyCameraActive = isPenalty;
                if (isPenalty)
                {
                    BroadcastCamera.PenaltySpot = new Vector3(s.RestartSpot.X, 0f, s.RestartSpot.Z);
                    BroadcastCamera.PenaltyAttackSign = Session.Sim.AttackSign(s.RestartTeam);
                }
                bool isThrowIn = s.Phase == SimMatchPhase.AwaitingRestart && s.PendingRestart == RestartType.ThrowIn;
                BroadcastCamera.ThrowInCameraActive = isThrowIn;
                if (isThrowIn)
                    BroadcastCamera.ThrowInSpot = new Vector3(s.RestartSpot.X, 0f, s.RestartSpot.Z);
                int fkSign = Session.Sim.AttackSign(s.RestartTeam);
                float fkDistToGoal = Session.Sim.Config.Pitch.HalfLength - s.RestartSpot.Z * fkSign;
                bool isAttackFk = s.Phase == SimMatchPhase.AwaitingRestart && s.PendingRestart == RestartType.DirectFreeKick && fkDistToGoal <= 34f;
                BroadcastCamera.FreeKickCameraActive = isAttackFk;
                if (isAttackFk)
                {
                    BroadcastCamera.FreeKickSpot = new Vector3(s.RestartSpot.X, 0f, s.RestartSpot.Z);
                    BroadcastCamera.FreeKickAttackSign = fkSign;
                }
                bool isCorner = s.Phase == SimMatchPhase.AwaitingRestart && s.PendingRestart == RestartType.Corner;
                BroadcastCamera.CornerCameraActive = isCorner;
                if (isCorner)
                {
                    BroadcastCamera.CornerSpot = new Vector3(s.RestartSpot.X, 0f, s.RestartSpot.Z);
                    BroadcastCamera.CornerAttackSign = fkSign;
                }
                BroadcastCamera.GoalStoppageSide = isGoalCeleb ? s.Ball.InNet : 0;
            }
        }

        private void PositionThrowInBallAndHands(int takerId, in SimPlayer taker)
        {
            var tp = taker.Position;
            float yaw = taker.Facing;
            Vector3 fwd = new Vector3(Mathf.Sin(yaw), 0f, Mathf.Cos(yaw));
            Vector3 right = new Vector3(fwd.z, 0f, -fwd.x);
            Vector3 holdPos = new Vector3(tp.X, 1.84f, tp.Z) + fwd * 0.16f;
            _ball.position = holdPos;
            if (_drivers != null && takerId >= 0 && takerId < _drivers.Length && _drivers[takerId] != null)
            {
                _drivers[takerId].SetExternalIkGoal(AvatarIKGoal.LeftHand, holdPos - right * 0.11f - Vector3.up * 0.03f, 1f);
                _drivers[takerId].SetExternalIkGoal(AvatarIKGoal.RightHand, holdPos + right * 0.11f - Vector3.up * 0.03f, 1f);
            }
        }

        /// <summary>Count of active Unity player GameObjects under the match players root (verifies zero ghost duplicates on rematch).</summary>
        public int ActivePlayerViewCount()
        {
            if (_players == null) return 0;
            int n = 0;
            for (int i = 0; i < _players.Length; i++)
                if (_players[i] != null && _players[i].gameObject.activeInHierarchy) n++;
            return n;
        }

        public void SyncVisuals()
        {
            if (Session == null) return;
            var s = Session.Sim.State;
            float alpha = Mathf.Clamp01(Session.InterpolationAlpha);
            bool isGoalCeleb = s.Phase == SimMatchPhase.Stoppage && s.PendingRestart == RestartType.KickOff && s.Tick > 60;
            int scorerId = s.LastTouchPlayer;
            for (int id = 0; id < MatchSimState.PlayerCount; id++)
            {
                _players[id].gameObject.SetActive(!s.Players[id].SentOff);
                if (_drivers[id] != null && _drivers[id].Animator != null) continue;
                var prev = Session.PreviousPositions[id];
                var cur = s.Players[id].Position;
                float px = Mathf.Lerp(prev.X, cur.X, alpha);
                float pz = Mathf.Lerp(prev.Z, cur.Z, alpha);
                float yaw = Mathf.LerpAngle(Session.PreviousFacing[id] * Mathf.Rad2Deg, s.Players[id].Facing * Mathf.Rad2Deg, alpha);
                if (isGoalCeleb && scorerId >= 0 && scorerId < MatchSimState.PlayerCount && id == scorerId)
                {
                    float cornerX = cur.X >= 0f ? 26f : -26f;
                    float cornerZ = cur.Z >= 0f ? 48f : -48f;
                    Vector3 dir = new Vector3(cornerX - px, 0f, cornerZ - pz);
                    if (dir.sqrMagnitude > 1f)
                    {
                        dir.Normalize();
                        px += dir.x * 4.5f;
                        pz += dir.z * 4.5f;
                        yaw = Mathf.Atan2(dir.x, dir.z) * Mathf.Rad2Deg;
                    }
                }
                _players[id].SetPositionAndRotation(new Vector3(px, 0f, pz), Quaternion.Euler(0f, yaw, 0f));
            }
            for (int id = 0; id < MatchSimState.PlayerCount; id++)
                if (_drivers != null && id < _drivers.Length && _drivers[id] != null)
                    _drivers[id].ClearExternalIkGoals();
            var pb = Session.PreviousBall;
            var b = s.Ball.Position;
            if (s.Phase == SimMatchPhase.AwaitingRestart && s.PendingRestart == RestartType.ThrowIn
                && s.RestartTakerId >= 0 && s.RestartTakerId < MatchSimState.PlayerCount)
            {
                PositionThrowInBallAndHands(s.RestartTakerId, s.Players[s.RestartTakerId]);
            }
            else
            {
                _ball.position = new Vector3(Mathf.Lerp(pb.X, b.X, alpha), Mathf.Max(_ballRadius, Mathf.Lerp(pb.Y, b.Y, alpha)), Mathf.Lerp(pb.Z, b.Z, alpha));
            }
        }

        public Transform PlayerTransform(int id) => _players[id];
        public PlayerAnimationDriver PlayerDriver(int id) => (_drivers != null && id >= 0 && id < _drivers.Length) ? _drivers[id] : null;
        public Transform BallTransform => _ball;

        // ------------------------------------------------------------------ HUD helpers

        public string ClockText()
        {
            int t = ClockSeconds();
            return $"{t / 60:00}:{t % 60:00}";
        }

        /// <summary>Displayed match clock in whole seconds (90-minute scale). Allocation-free; the HUD caches the string.</summary>
        public int ClockSeconds()
        {
            if (Session == null) return 0;
            var s = Session.Sim.State;
            float minutes = s.Clock / Session.Sim.Config.HalfDurationSeconds * 45f + (s.Half >= 2 ? 45f : 0f);
            int m = Mathf.FloorToInt(minutes);
            int sec = Mathf.FloorToInt((minutes - m) * 60f);
            return m * 60 + sec;
        }

        public string HomeShort => HomeClub != null ? HomeClub.ShortName : "HOM";
        public string AwayShort => AwayClub != null ? AwayClub.ShortName : "AWY";
    }
}
