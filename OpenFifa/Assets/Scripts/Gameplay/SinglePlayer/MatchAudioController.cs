using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using OpenFifa.Core;
using UnityEngine;

namespace OpenFifa.Gameplay.SinglePlayer
{
    /// <summary>
    /// Runtime 11v11 match audio controller: loads all 54 Resources/Audio WAV clips, drives an 8-channel
    /// stereo-panned SFX pool (plus <see cref="OffsidePresentation.OnWhistle"/>), a 4-layer dynamic crowd engine
    /// ducked by commentary and Stadium PA, weather ambience loops, menu ambience / UI broadcast stingers,
    /// PlayerPrefs volume persistence, and match_audio_cues.jsonl logging during -spCapture.
    /// </summary>
    [DefaultExecutionOrder(50)]
    public sealed class MatchAudioController : MonoBehaviour
    {
        public const int SfxPoolSize = 8;
        public const float OffsideWhistleCooldownSeconds = 1.0f;
        public const float MaxDuckFraction = 0.40f;

        public const string PrefMaster = "audio.master";
        public const string PrefCommentary = "audio.commentary";
        public const string PrefSfx = "audio.sfx";
        public const string PrefCrowd = "audio.crowd";
        public const string PrefMusic = "audio.music";

        public const float DefaultMasterVolume = 0.85f;
        public const float DefaultCommentaryVolume = 0.85f;
        public const float DefaultSfxVolume = 0.85f;
        public const float DefaultCrowdVolume = 0.85f;
        public const float DefaultMusicVolume = 0.65f;

        private const float CrowdCalmBedGain = 0.48f;
        private const float CrowdTenseBedGain = 0.56f;
        private const float RainAmbienceGain = 0.42f;
        private const float WindAmbienceGain = 0.35f;
        private const double BedLogIntervalSeconds = 0.25;
        private const float BedLogDeltaThreshold = 0.02f;

        /// <summary>All 54 pre-rendered WAV clip keys under Assets/Resources/Audio/.</summary>
        public static readonly string[] AllClipKeys =
        {
            // Ambient (2)
            "Ambient/ambient_rain",
            "Ambient/ambient_wind",
            // Crowd (11)
            "Crowd/crowd_applause_01",
            "Crowd/crowd_applause_02",
            "Crowd/crowd_bed_calm",
            "Crowd/crowd_bed_tense",
            "Crowd/crowd_boo_foul",
            "Crowd/crowd_chant_01",
            "Crowd/crowd_chant_02",
            "Crowd/crowd_groan_miss_01",
            "Crowd/crowd_groan_miss_02",
            "Crowd/crowd_roar_goal_01",
            "Crowd/crowd_roar_goal_02",
            // SFX (33)
            "SFX/ball_bounce_grass_01",
            "SFX/ball_bounce_grass_02",
            "SFX/ball_bounce_wet_01",
            "SFX/ball_bounce_wet_02",
            "SFX/gk_catch_01",
            "SFX/gk_catch_02",
            "SFX/gk_parry_01",
            "SFX/gk_parry_02",
            "SFX/kick_header_01",
            "SFX/kick_header_02",
            "SFX/kick_pass_01",
            "SFX/kick_pass_02",
            "SFX/kick_pass_03",
            "SFX/kick_power_01",
            "SFX/kick_power_02",
            "SFX/kick_shot_01",
            "SFX/kick_shot_02",
            "SFX/kick_shot_03",
            "SFX/kick_soft_01",
            "SFX/kick_soft_02",
            "SFX/kick_soft_03",
            "SFX/kick_soft_04",
            "SFX/net_swish_01",
            "SFX/net_swish_02",
            "SFX/post_clang_01",
            "SFX/post_clang_02",
            "SFX/tackle_slide_01",
            "SFX/tackle_slide_02",
            "SFX/tackle_stand_01",
            "SFX/tackle_stand_02",
            "SFX/whistle_foul",
            "SFX/whistle_freekick",
            "SFX/whistle_fulltime",
            "SFX/whistle_halftime",
            "SFX/whistle_kickoff",
            "SFX/whistle_offside",
            "SFX/whistle_restart",
            // UI (10)
            "UI/menu_ambience",
            "UI/stinger_goal",
            "UI/stinger_replay",
            "UI/stinger_var",
            "UI/timed_green",
            "UI/timed_red",
            "UI/ui_back",
            "UI/ui_confirm",
            "UI/ui_kickoff_whoosh",
            "UI/ui_navigate",
        };

        private readonly Dictionary<string, AudioClip> _clips = new Dictionary<string, AudioClip>(64, StringComparer.Ordinal);
        private readonly AudioSource[] _sfxPool = new AudioSource[SfxPoolSize];
        private readonly AudioSource[] _uiSources = new AudioSource[2];
        private readonly StringBuilder _jsonLine = new StringBuilder(256);
        private readonly double[] _simCommentaryActiveUntil = { -1.0, -1.0 };

        private AudioSource _crowdCalmSource;
        private AudioSource _crowdTenseSource;
        private AudioSource _crowdReactionSource;
        private AudioSource _crowdChantSource;
        private AudioSource _rainAmbienceSource;
        private AudioSource _windAmbienceSource;
        private AudioSource _menuAmbienceSource;

        private MatchAudioPlanner _planner;
        private SinglePlayerMatchController _controller;
        private SinglePlayerMatchSession _boundSession;
        private CommentaryAudioPlayer _commentaryAudio;
        private StadiumPAAudioPlayer _paAudio;

        private bool _initialized;
        private bool _sourcesCreated;
        private bool _captureRun;
        private string _captureDir;
        private bool _headlessMuted;
        private bool _audioPlaybackEnabled;
        private int _sfxPoolIndex;
        private int _uiPoolIndex;

        private double _presentationClock;
        private double _lastOffsideWhistleTime = -10.0;
        private double _goalRoarUntil = -10.0;
        private float _excitement = SinglePlayerMatchController.CrowdBaseline;
        private float _currentDuck;
        private float _menuAmbienceWeight = 1f;
        private float _matchBedWeight;
        private bool _matchWasStarted;
        private int _lastProcessFrameUnityFrame = -1;

        private StreamWriter _captureWriter;
        private int _captureLinesSinceFlush;
        private bool _hasLoggedBedMix;
        private double _lastBedMixLogTime = -10.0;
        private float _lastLoggedCalm = -1f;
        private float _lastLoggedTense = -1f;
        private float _lastLoggedRain = -1f;
        private float _lastLoggedWind = -1f;
        private float _lastLoggedDuck = -1f;

        private float _masterVolume = DefaultMasterVolume;
        private float _commentaryVolume = DefaultCommentaryVolume;
        private float _sfxVolume = DefaultSfxVolume;
        private float _crowdVolume = DefaultCrowdVolume;
        private float _musicVolume = DefaultMusicVolume;
        private float _lastPrefMaster = -1f;
        private float _lastPrefCommentary = -1f;
        private float _lastPrefSfx = -1f;
        private float _lastPrefCrowd = -1f;
        private float _lastPrefMusic = -1f;

        public float MasterVolume => _masterVolume;
        public float CommentaryVolume => _commentaryVolume;
        public float SfxVolume => _sfxVolume;
        public float CrowdVolume => _crowdVolume;
        public float MusicVolume => _musicVolume;

        public int LoadedClipCount => _clips.Count;
        public int SfxChannelCount => SfxPoolSize;
        public MatchAudioPlanner Planner => _planner;
        public MatchAudioMixState CurrentMix => _planner != null ? _planner.CurrentMix : default;
        public float EffectiveDuckAmount => _currentDuck;
        public float MenuAmbienceWeight => _menuAmbienceWeight;
        public bool AudioPlaybackEnabled => _audioPlaybackEnabled;
        public bool IsCapturing => !string.IsNullOrEmpty(_captureDir) && (_captureRun || _captureWriter != null);

        /// <summary>True when either live commentary or tracked capture-mode commentary cues are active.</summary>
        public bool IsCommentarySpeaking =>
            (_commentaryAudio != null && _commentaryAudio.IsSpeaking) ||
            _simCommentaryActiveUntil[0] > _presentationClock ||
            _simCommentaryActiveUntil[1] > _presentationClock;

        private void Awake()
        {
            _controller = GetComponent<SinglePlayerMatchController>();
            _commentaryAudio = GetComponent<CommentaryAudioPlayer>();
            _paAudio = GetComponent<StadiumPAAudioPlayer>();

            if (!_initialized)
            {
                ParseCommandLine(out bool capRun, out string capDir, out bool noAudio);
                bool muted = noAudio || Application.isBatchMode;
                Initialize(capRun, capDir, muted);
            }
        }

        private void Start()
        {
            if (_controller == null) _controller = GetComponent<SinglePlayerMatchController>();
            if (_commentaryAudio == null) _commentaryAudio = GetComponent<CommentaryAudioPlayer>();
            if (_paAudio == null) _paAudio = GetComponent<StadiumPAAudioPlayer>();
            if (_paAudio == null && _controller != null) _paAudio = gameObject.AddComponent<StadiumPAAudioPlayer>();

            if (_paAudio != null)
            {
                _paAudio.BindPeers(_commentaryAudio, this);
                if (_commentaryAudio != null && _commentaryAudio.Index != null)
                {
                    _paAudio.Initialize(_commentaryAudio.Index, null, _commentaryAudio, this, _audioPlaybackEnabled);
                }
                else
                {
                    _paAudio.Enabled = _audioPlaybackEnabled;
                }
            }
        }

        private void OnEnable()
        {
            OffsidePresentation.OnWhistle += HandleOffsideWhistle;
        }

        private void OnDisable()
        {
            OffsidePresentation.OnWhistle -= HandleOffsideWhistle;
            FlushCaptureLog();
        }

        private void OnApplicationQuit()
        {
            CloseCaptureLog();
        }

        private void OnDestroy()
        {
            OffsidePresentation.OnWhistle -= HandleOffsideWhistle;
            CloseCaptureLog();
        }

        /// <summary>
        /// Initializes clip banks, audio pools, PlayerPrefs volumes, and optional -spCapture cue logging.
        /// Safe in -batchmode or headless environments without an audio device.
        /// </summary>
        public void Initialize(bool captureRun, string captureDir, bool headlessMuted)
        {
            _initialized = true;
            _captureRun = captureRun;
            _captureDir = string.IsNullOrEmpty(captureDir) ? null : captureDir;
            _headlessMuted = headlessMuted;
            _audioPlaybackEnabled = !headlessMuted && !captureRun && CommentaryAudioPlayer.AudioOutputAvailable();

            if (_planner == null)
            {
                _planner = new MatchAudioPlanner(1u);
            }

            EnsureAudioSources();
            PreloadAllClips();
            ReloadVolumesFromPrefs();

            if (!string.IsNullOrEmpty(_captureDir))
            {
                OpenCaptureLog(_captureDir);
            }
            else
            {
                CloseCaptureLog();
            }

            if (_paAudio != null)
            {
                _paAudio.BindPeers(_commentaryAudio, this);
                _paAudio.Enabled = _audioPlaybackEnabled;
            }
        }

        /// <summary>Binds peer audio components explicitly if added across separate GameObjects.</summary>
        public void BindPeers(CommentaryAudioPlayer commentaryAudio, StadiumPAAudioPlayer paAudio)
        {
            if (commentaryAudio != null) _commentaryAudio = commentaryAudio;
            if (paAudio != null)
            {
                _paAudio = paAudio;
                _paAudio.BindPeers(_commentaryAudio, this);
            }
        }

        /// <summary>Resets planner, excitement, and commentary ducking state for a fresh match seed.</summary>
        public void ResetForMatch(uint seed = 1u)
        {
            _planner = new MatchAudioPlanner(seed == 0u ? 1u : seed);
            _excitement = SinglePlayerMatchController.CrowdBaseline;
            _currentDuck = 0f;
            _lastOffsideWhistleTime = -10.0;
            _goalRoarUntil = -10.0;
            _simCommentaryActiveUntil[0] = -1.0;
            _simCommentaryActiveUntil[1] = -1.0;
            _paAudio?.ResetForMatch();
        }

        /// <summary>Resets capture cue timestamp to 0 and truncates pre-window log rows at the beginning of a capture clip window.</summary>
        public void BeginCaptureWindow()
        {
            _presentationClock = 0.0;
            _hasLoggedBedMix = false;
            _lastBedMixLogTime = -10.0;
            _lastOffsideWhistleTime = -10.0;
            _matchBedWeight = 1f;
            _menuAmbienceWeight = 0f;
            if (!string.IsNullOrEmpty(_captureDir))
                OpenCaptureLog(_captureDir);
        }

        /// <summary>Sets the exact presentation time (seconds) used for planner timestamps and capture logs.</summary>
        public void SetCaptureTime(double timeSeconds)
        {
            _presentationClock = timeSeconds >= 0.0 ? timeSeconds : 0.0;
        }

        /// <summary>Reloads all 5 volume channels from PlayerPrefs and updates active loops immediately.</summary>
        public void ReloadVolumesFromPrefs()
        {
            float master = Clamp01(PlayerPrefs.GetFloat(PrefMaster, DefaultMasterVolume));
            float commentary = Clamp01(PlayerPrefs.GetFloat(PrefCommentary, DefaultCommentaryVolume));
            float sfx = Clamp01(PlayerPrefs.GetFloat(PrefSfx, DefaultSfxVolume));
            float crowd = Clamp01(PlayerPrefs.GetFloat(PrefCrowd, DefaultCrowdVolume));
            float music = Clamp01(PlayerPrefs.GetFloat(PrefMusic, DefaultMusicVolume));

            _lastPrefMaster = master;
            _lastPrefCommentary = commentary;
            _lastPrefSfx = sfx;
            _lastPrefCrowd = crowd;
            _lastPrefMusic = music;

            _masterVolume = master;
            _commentaryVolume = commentary;
            _sfxVolume = sfx;
            _crowdVolume = crowd;
            _musicVolume = music;

            PropagateVolumes();
        }

        /// <summary>Sets all 5 volume channels, optionally persisting to PlayerPrefs, and updates live audio immediately.</summary>
        public void SetVolumes(float master, float commentary, float sfx, float crowd, float music, bool saveToPrefs = true)
        {
            _masterVolume = Clamp01(master);
            _commentaryVolume = Clamp01(commentary);
            _sfxVolume = Clamp01(sfx);
            _crowdVolume = Clamp01(crowd);
            _musicVolume = Clamp01(music);

            if (saveToPrefs)
            {
                PlayerPrefs.SetFloat(PrefMaster, _masterVolume);
                PlayerPrefs.SetFloat(PrefCommentary, _commentaryVolume);
                PlayerPrefs.SetFloat(PrefSfx, _sfxVolume);
                PlayerPrefs.SetFloat(PrefCrowd, _crowdVolume);
                PlayerPrefs.SetFloat(PrefMusic, _musicVolume);
                PlayerPrefs.Save();

                _lastPrefMaster = _masterVolume;
                _lastPrefCommentary = _commentaryVolume;
                _lastPrefSfx = _sfxVolume;
                _lastPrefCrowd = _crowdVolume;
                _lastPrefMusic = _musicVolume;
            }

            PropagateVolumes();
        }

        /// <summary>Plays a UI navigation sound or broadcast stinger by string kind ("navigate", "confirm", "back", "kickoff", "goal", "replay", "var").</summary>
        public void PlayUiCue(string kind, float volume = 0.9f)
        {
            if (!TryParseUiCue(kind, out var cueType)) return;
            PlayUiCue(cueType, volume);
        }

        /// <summary>Plays a UI navigation sound or broadcast stinger via <see cref="MatchAudioPlanner.PlanUi"/>.</summary>
        public void PlayUiCue(UiAudioCueType cueType, float volume = 0.9f)
        {
            if (_planner == null) _planner = new MatchAudioPlanner(1u);
            if (cueType == UiAudioCueType.MenuAmbience)
            {
                UpdateMenuAmbience(false, Time.unscaledDeltaTime);
                return;
            }

            var cmd = _planner.PlanUi(cueType, _presentationClock, volume);
            PlayUiCommand(cmd);
            LogCueIfCapturing(cmd, _currentDuck);
        }

        /// <summary>Records a Stadium PA cue row into match_audio_cues.jsonl during -spCapture.</summary>
        public void RecordPaCue(string clipId, float volume, float pan, double time)
        {
            if (string.IsNullOrEmpty(clipId) || _captureWriter == null) return;
            var mix = CurrentMix;
            WriteJsonRow(
                time,
                "pa",
                clipId,
                Clamp(pan, -1f, 1f),
                Clamp01(volume),
                1f,
                mix.CalmBedWeight,
                mix.TenseBedWeight,
                mix.RainAmbienceLevel,
                mix.WindAmbienceLevel,
                _currentDuck,
                forceFlush: true);
        }

        /// <summary>
        /// Evaluates one match frame explicitly (events, ball kinematics, weather, excitement, commentary ducking),
        /// dispatches SFX/crowd/stinger/bed playback, and records capture cues when capturing.
        /// </summary>
        public void ProcessFrame(
            IReadOnlyList<MatchEvent> events,
            in SimBall ball,
            WeatherType weather,
            float excitement,
            double presentationTime,
            float dt,
            float pitchWetness = -1f,
            bool matchStarted = true,
            bool paused = false,
            IReadOnlyList<CommentaryCue> commentaryCues = null)
        {
            _lastProcessFrameUnityFrame = Time.frameCount;
            _presentationClock = presentationTime;
            RefreshVolumesFromPrefsIfChanged();

            if (commentaryCues != null) ObserveCommentaryCues(commentaryCues, presentationTime);

            float duck = ComputeDuckAmount(dt);
            _currentDuck = duck;

            if (!matchStarted)
            {
                _matchWasStarted = false;
                UpdateMenuAndMatchWeights(false, dt);
                ApplyLoopVolumes(default, 0f, false);
                return;
            }

            if (!_matchWasStarted)
            {
                _matchWasStarted = true;
                if (_captureRun)
                {
                    _matchBedWeight = 1f;
                    _menuAmbienceWeight = 0f;
                }
            }

            UpdateMenuAndMatchWeights(true, dt);

            if (_planner == null) _planner = new MatchAudioPlanner(1u);
            _planner.UseBroadcastScreenPan = true;
            if (_controller != null && _controller.BroadcastCamera != null)
            {
                var camT = _controller.BroadcastCamera.transform;
                var camComp = _controller.BroadcastCamera.GetComponent<Camera>();
                _planner.CameraFocusZ = camT.position.z;
                _planner.UseCamera3DPan = true;
                _planner.CameraPos = new SimVec3(camT.position.x, camT.position.y, camT.position.z);
                _planner.CameraRight = new SimVec3(camT.right.x, camT.right.y, camT.right.z);
                _planner.CameraForward = new SimVec3(camT.forward.x, camT.forward.y, camT.forward.z);
                float vFovDeg = camComp != null ? camComp.fieldOfView : BroadcastRig.EaTeleWideFov;
                float aspect = camComp != null && camComp.aspect > 0.1f ? camComp.aspect : (16f / 9f);
                _planner.CameraTanHalfHFov = Mathf.Tan(vFovDeg * 0.5f * Mathf.Deg2Rad) * aspect;
            }
            var cues = _planner.Plan(events, ball, weather, Clamp01(excitement), duck, presentationTime, pitchWetness, emitBedUpdate: true);

            float pauseScale = paused ? 0.35f : 1f;
            for (int i = 0; i < cues.Count; i++)
            {
                var cmd = cues[i];
                switch (cmd.Kind)
                {
                    case AudioCueKind.OneShotSfx:
                        if (string.Equals(cmd.ClipKey, "SFX/whistle_offside", StringComparison.Ordinal))
                        {
                            if (presentationTime - _lastOffsideWhistleTime < OffsideWhistleCooldownSeconds) break;
                            _lastOffsideWhistleTime = presentationTime;
                        }
                        PlaySfxCommand(cmd);
                        LogCueIfCapturing(cmd, duck);
                        break;

                    case AudioCueKind.CrowdReaction:
                        PlayCrowdReactionCommand(cmd);
                        LogCueIfCapturing(cmd, duck);
                        break;

                    case AudioCueKind.UiStinger:
                        PlayUiCommand(cmd);
                        LogCueIfCapturing(cmd, duck);
                        break;

                    case AudioCueKind.BedMix:
                        ApplyLoopVolumes(cmd, pauseScale, true);
                        MaybeLogBedMix(cmd, duck);
                        break;
                }
            }
        }

        /// <summary>Flushes any buffered match_audio_cues.jsonl rows to disk.</summary>
        public void FlushCaptureLog()
        {
            if (_captureWriter == null) return;
            try
            {
                _captureWriter.Flush();
                _captureLinesSinceFlush = 0;
            }
            catch (Exception)
            {
                // Ignore disk flush errors on teardown.
            }
        }

        private void Update()
        {
            RefreshVolumesFromPrefsIfChanged();

            if (_lastProcessFrameUnityFrame == Time.frameCount) return;

            if (_controller == null)
            {
                float standaloneDt = (float)PresentationClock.FrameSeconds(Time.captureDeltaTime, Time.unscaledDeltaTime);
                _presentationClock += standaloneDt;
                UpdateMenuAndMatchWeights(false, standaloneDt);
                return;
            }

            if (_controller.Frozen) return;

            float dt = (float)PresentationClock.FrameSeconds(Time.captureDeltaTime, Time.unscaledDeltaTime);
            _presentationClock += dt;

            if (!_controller.Started || _controller.Session == null)
            {
                _boundSession = null;
                UpdateMenuAndMatchWeights(false, dt);
                ApplyLoopVolumes(default, 0f, false);
                return;
            }

            var session = _controller.Session;
            if (!ReferenceEquals(_boundSession, session))
            {
                _boundSession = session;
                ResetForMatch((uint)(_controller.Seed == 0 ? 1 : _controller.Seed));
                if (_paAudio != null)
                {
                    if (_commentaryAudio != null && _commentaryAudio.Index != null && _paAudio.Index == null)
                    {
                        _paAudio.SetIndex(_commentaryAudio.Index, "en");
                    }
                    _paAudio.Enabled = _audioPlaybackEnabled;
                }
            }

            var frameEvents = session.FrameEvents;
            if (!session.Paused)
            {
                UpdateExcitement(frameEvents, _controller.SimAdvancing ? dt : 0f);
                _paAudio?.ProcessEvents(frameEvents, session.Sim, _presentationClock);
            }
            else
            {
                _paAudio?.Tick(_presentationClock);
            }

            float pitchWetness = _controller.WeatherVisuals != null && _controller.WeatherVisuals.Logic != null
                ? _controller.WeatherVisuals.Logic.PitchCondition.Wetness
                : -1f;

            ProcessFrame(
                session.Paused ? null : frameEvents,
                session.Sim.State.Ball,
                _controller.Weather,
                _excitement,
                _presentationClock,
                dt,
                pitchWetness,
                matchStarted: true,
                paused: session.Paused,
                commentaryCues: session.Paused ? null : session.FrameCues);
        }

        private void HandleOffsideWhistle()
        {
            if (_presentationClock - _lastOffsideWhistleTime < OffsideWhistleCooldownSeconds) return;
            _lastOffsideWhistleTime = _presentationClock;

            if (_planner == null) _planner = new MatchAudioPlanner(1u);
            float pan = 0f;
            if (_controller != null && _controller.Session != null)
            {
                pan = _planner.ComputeBroadcastPan(_controller.Session.Sim.State.Ball.Position);
            }

            var mix = CurrentMix;
            var cmd = new AudioCueCommand
            {
                Kind = AudioCueKind.OneShotSfx,
                Category = AudioCategory.SFX,
                ClipKey = "SFX/whistle_offside",
                Volume = 0.82f,
                Pitch = 1.0f,
                StereoPan = pan,
                CalmBedWeight = mix.CalmBedWeight,
                TenseBedWeight = mix.TenseBedWeight,
                RainAmbienceLevel = mix.RainAmbienceLevel,
                WindAmbienceLevel = mix.WindAmbienceLevel,
                CrowdBedDuckedVolume = mix.CrowdBedDuckedVolume,
                Time = _presentationClock,
            };

            PlaySfxCommand(cmd);
            LogCueIfCapturing(cmd, _currentDuck);
        }

        private void UpdateExcitement(IReadOnlyList<MatchEvent> events, float dt)
        {
            if (events != null)
            {
                for (int i = 0; i < events.Count; i++)
                {
                    switch (events[i].Type)
                    {
                        case MatchEventType.Goal:
                            _excitement = 1f;
                            _goalRoarUntil = _presentationClock + MatchAudioPlanner.GoalRoarHoldSeconds;
                            break;
                        case MatchEventType.PostHit:
                        case MatchEventType.CrossbarHit:
                        case MatchEventType.Save:
                            _excitement = Mathf.Max(_excitement, 0.75f);
                            break;
                        case MatchEventType.Shot:
                            _excitement = Mathf.Max(_excitement, 0.55f);
                            break;
                        case MatchEventType.Foul:
                        case MatchEventType.YellowCard:
                        case MatchEventType.RedCard:
                            _excitement = Mathf.Max(_excitement, 0.45f);
                            break;
                    }
                }
            }
            if (dt > 0f)
            {
                if (_presentationClock < _goalRoarUntil)
                {
                    _excitement = 1f;
                }
                else
                {
                    float decayRate = (_presentationClock < _goalRoarUntil + MatchAudioPlanner.GoalRoarDecaySeconds)
                        ? 0.085f
                        : SinglePlayerMatchController.CrowdDecay;
                    _excitement = Mathf.MoveTowards(_excitement, SinglePlayerMatchController.CrowdBaseline, decayRate * dt);
                }
            }
        }

        private void ObserveCommentaryCues(IReadOnlyList<CommentaryCue> cues, double now)
        {
            for (int i = 0; i < cues.Count; i++)
            {
                var cue = cues[i];
                var u = cue.Utterance;
                if (u == null) continue;
                int v = u.Voice == CommentaryVoice.Analyst ? 1 : 0;
                if (cue.Kind == CommentaryCueKind.Stop)
                {
                    _simCommentaryActiveUntil[v] = now;
                }
                else
                {
                    double dur = Math.Min(1.85, Math.Max(0.25, u.EndTime - u.StartTime));
                    _simCommentaryActiveUntil[v] = now + dur;
                    if (_captureWriter != null)
                    {
                        var commCmd = new AudioCueCommand
                        {
                            Kind = AudioCueKind.OneShotSfx,
                            Category = AudioCategory.UI,
                            ClipKey = "COMM/" + (u.Category != null && !string.IsNullOrEmpty(u.Category.Id) ? u.Category.Id : "line"),
                            Volume = _commentaryVolume,
                            Pitch = 1f,
                            StereoPan = 0f,
                            Time = now,
                        };
                        LogCueIfCapturing(commCmd, _currentDuck);
                    }
                }
            }
        }

        private float ComputeDuckAmount(float dt)
        {
            // Never duck the stadium crowd roar during the post-goal roar hold window.
            if (_presentationClock < _goalRoarUntil)
                return 0f;
            // Only duck the crowd bed when audible commentary/PA playback is actually enabled (never duck for silent catalog-only subtitles).
            bool commAudible = _commentaryAudio != null && _commentaryAudio.Enabled && _commentaryAudio.IsSpeaking;
            float liveCommDuck = commAudible ? Clamp01(_commentaryAudio.DuckAmount) : 0f;
            bool liveVoiceActive = commAudible || (_paAudio != null && _paAudio.IsSpeaking);
            float target = liveVoiceActive ? 1f : 0f;
            float rate = liveVoiceActive ? 5.5f : 2.2f; // ~180 ms attack / ~450 ms release envelope
            float stepDt = dt > 0f ? Mathf.Min(dt, 0.25f) : 0f;
            float smoothed = stepDt > 0f ? Mathf.MoveTowards(_currentDuck, target, stepDt * rate) : target;
            float raw = Clamp01(Mathf.Max(liveCommDuck, smoothed));
            if (_presentationClock < _goalRoarUntil + MatchAudioPlanner.GoalRoarDecaySeconds)
            {
                float u = (float)((_presentationClock - _goalRoarUntil) / MatchAudioPlanner.GoalRoarDecaySeconds);
                return raw * Clamp01(u);
            }
            return raw;
        }

        private void UpdateMenuAndMatchWeights(bool matchStarted, float dt)
        {
            float step = dt > 0f ? dt : 0.016f;
            if (matchStarted)
            {
                _menuAmbienceWeight = Mathf.MoveTowards(_menuAmbienceWeight, 0f, step * 1.0f);
                _matchBedWeight = Mathf.MoveTowards(_matchBedWeight, 1f, step * 1.25f);
            }
            else
            {
                _menuAmbienceWeight = Mathf.MoveTowards(_menuAmbienceWeight, 1f, step * 1.5f);
                _matchBedWeight = Mathf.MoveTowards(_matchBedWeight, 0f, step * 1.5f);
            }
            UpdateMenuAmbience(matchStarted, dt);
        }

        private void UpdateMenuAmbience(bool matchStarted, float dt)
        {
            if (_menuAmbienceSource == null) return;
            float targetVol = _menuAmbienceWeight * _masterVolume * _musicVolume * 0.65f;
            if (!_audioPlaybackEnabled || targetVol <= 0.001f)
            {
                _menuAmbienceSource.volume = 0f;
                if (_menuAmbienceSource.isPlaying && (matchStarted && _menuAmbienceWeight <= 0.001f || !_audioPlaybackEnabled))
                {
                    _menuAmbienceSource.Stop();
                }
                return;
            }

            if (_menuAmbienceSource.clip == null)
            {
                _menuAmbienceSource.clip = GetOrLoadClip("UI/menu_ambience");
            }
            if (_menuAmbienceSource.clip != null)
            {
                _menuAmbienceSource.loop = true;
                _menuAmbienceSource.volume = Clamp01(targetVol);
                if (!_menuAmbienceSource.isPlaying) _menuAmbienceSource.Play();
            }
        }

        private void ApplyLoopVolumes(in AudioCueCommand bedCmd, float pauseScale, bool matchActive)
        {
            if (!_audioPlaybackEnabled)
            {
                StopLoops();
                return;
            }

            float duckFactor = 1f - MaxDuckFraction * _currentDuck;
            float fadeScale = _matchBedWeight * pauseScale;

            if (!matchActive || fadeScale <= 0.001f)
            {
                FadeOrStopLoop(_crowdCalmSource, 0f);
                FadeOrStopLoop(_crowdTenseSource, 0f);
                FadeOrStopLoop(_rainAmbienceSource, 0f);
                FadeOrStopLoop(_windAmbienceSource, 0f);
                return;
            }

            float crowdBus = _masterVolume * _crowdVolume * fadeScale * duckFactor;
            float baseExcitementScale = 0.55f + 0.45f * Clamp01(_excitement);
            float calmVol = crowdBus * bedCmd.CalmBedWeight * baseExcitementScale * CrowdCalmBedGain;
            float tenseVol = crowdBus * bedCmd.TenseBedWeight * baseExcitementScale * CrowdTenseBedGain;

            EnsureLoopPlaying(_crowdCalmSource, "Crowd/crowd_bed_calm", calmVol);
            EnsureLoopPlaying(_crowdTenseSource, "Crowd/crowd_bed_tense", tenseVol);

            float ambientBus = _masterVolume * _sfxVolume * fadeScale;
            EnsureLoopPlaying(_rainAmbienceSource, "Ambient/ambient_rain", ambientBus * bedCmd.RainAmbienceLevel * RainAmbienceGain);
            EnsureLoopPlaying(_windAmbienceSource, "Ambient/ambient_wind", ambientBus * bedCmd.WindAmbienceLevel * WindAmbienceGain);
        }

        private void EnsureLoopPlaying(AudioSource src, string clipKey, float volume)
        {
            if (src == null) return;
            float clamped = Clamp01(volume);
            if (clamped <= 0.001f)
            {
                FadeOrStopLoop(src, 0f);
                return;
            }

            if (src.clip == null) src.clip = GetOrLoadClip(clipKey);
            if (src.clip == null) return;

            src.loop = true;
            src.volume = clamped;
            if (!src.isPlaying) src.Play();
        }

        private static void FadeOrStopLoop(AudioSource src, float target)
        {
            if (src == null) return;
            src.volume = target;
            if (target <= 0.001f && src.isPlaying) src.Stop();
        }

        private void StopLoops()
        {
            FadeOrStopLoop(_crowdCalmSource, 0f);
            FadeOrStopLoop(_crowdTenseSource, 0f);
            FadeOrStopLoop(_rainAmbienceSource, 0f);
            FadeOrStopLoop(_windAmbienceSource, 0f);
            FadeOrStopLoop(_menuAmbienceSource, 0f);
        }

        private void PlaySfxCommand(in AudioCueCommand cmd)
        {
            if (!_audioPlaybackEnabled) return;
            var clip = GetOrLoadClip(cmd.ClipKey);
            if (clip == null) return;

            var src = AcquireSfxSource();
            if (src == null) return;

            src.clip = clip;
            src.panStereo = BroadcastPan(cmd.StereoPan);
            src.pitch = Clamp(cmd.Pitch, 0.5f, 2f);
            src.volume = Clamp01(cmd.Volume * _masterVolume * _sfxVolume);
            src.Play();
        }

        private void PlayCrowdReactionCommand(in AudioCueCommand cmd)
        {
            if (!_audioPlaybackEnabled) return;
            var clip = GetOrLoadClip(cmd.ClipKey);
            if (clip == null) return;

            bool isChant = cmd.ClipKey != null && cmd.ClipKey.StartsWith("Crowd/crowd_chant_", StringComparison.Ordinal);
            var src = isChant ? _crowdChantSource : _crowdReactionSource;
            if (src == null) return;

            // Major crowd reactions (roar, groan, boo) supersede ambient chants so they don't muddle together.
            if (!isChant && _crowdChantSource != null && _crowdChantSource.isPlaying &&
                cmd.ClipKey != null && !cmd.ClipKey.StartsWith("Crowd/crowd_applause_", StringComparison.Ordinal))
            {
                _crowdChantSource.Stop();
            }

            src.clip = clip;
            src.panStereo = BroadcastPan(cmd.StereoPan);
            src.pitch = Clamp(cmd.Pitch, 0.5f, 2f);
            src.volume = Clamp01(cmd.Volume * _masterVolume * _crowdVolume);
            src.Play();
        }

        private void PlayUiCommand(in AudioCueCommand cmd)
        {
            if (!_audioPlaybackEnabled) return;
            var clip = GetOrLoadClip(cmd.ClipKey);
            if (clip == null) return;

            var src = AcquireUiSource();
            if (src == null) return;

            src.clip = clip;
            src.panStereo = 0f;
            src.pitch = Clamp(cmd.Pitch, 0.5f, 2f);
            src.volume = Clamp01(cmd.Volume * _masterVolume * _sfxVolume);
            src.Play();
        }

        private AudioSource AcquireSfxSource()
        {
            for (int i = 0; i < _sfxPool.Length; i++)
            {
                int idx = (_sfxPoolIndex + i) % _sfxPool.Length;
                if (_sfxPool[idx] != null && !_sfxPool[idx].isPlaying)
                {
                    _sfxPoolIndex = (idx + 1) % _sfxPool.Length;
                    return _sfxPool[idx];
                }
            }
            var fallback = _sfxPool[_sfxPoolIndex];
            _sfxPoolIndex = (_sfxPoolIndex + 1) % _sfxPool.Length;
            return fallback;
        }

        private AudioSource AcquireUiSource()
        {
            for (int i = 0; i < _uiSources.Length; i++)
            {
                int idx = (_uiPoolIndex + i) % _uiSources.Length;
                if (_uiSources[idx] != null && !_uiSources[idx].isPlaying)
                {
                    _uiPoolIndex = (idx + 1) % _uiSources.Length;
                    return _uiSources[idx];
                }
            }
            var fallback = _uiSources[_uiPoolIndex];
            _uiPoolIndex = (_uiPoolIndex + 1) % _uiSources.Length;
            return fallback;
        }

        private void EnsureAudioSources()
        {
            if (_sourcesCreated) return;
            _sourcesCreated = true;

            for (int i = 0; i < SfxPoolSize; i++)
            {
                _sfxPool[i] = CreateSource(loop: false, priority: 64);
            }

            _crowdCalmSource = CreateSource(loop: true, priority: 128);
            _crowdTenseSource = CreateSource(loop: true, priority: 124);
            _crowdReactionSource = CreateSource(loop: false, priority: 72);
            _crowdChantSource = CreateSource(loop: false, priority: 96);

            _rainAmbienceSource = CreateSource(loop: true, priority: 132);
            _windAmbienceSource = CreateSource(loop: true, priority: 134);

            _menuAmbienceSource = CreateSource(loop: true, priority: 120);
            for (int i = 0; i < _uiSources.Length; i++)
            {
                _uiSources[i] = CreateSource(loop: false, priority: 24);
            }
        }

        private AudioSource CreateSource(bool loop, int priority)
        {
            var src = gameObject.AddComponent<AudioSource>();
            src.playOnAwake = false;
            src.loop = loop;
            src.spatialBlend = 0f;
            src.priority = priority;
            src.bypassReverbZones = true;
            return src;
        }

        private void PreloadAllClips()
        {
            for (int i = 0; i < AllClipKeys.Length; i++)
            {
                GetOrLoadClip(AllClipKeys[i]);
            }
        }

        private AudioClip GetOrLoadClip(string clipKey)
        {
            if (string.IsNullOrEmpty(clipKey)) return null;
            string cleanKey = clipKey.StartsWith("Audio/", StringComparison.Ordinal)
                ? clipKey.Substring("Audio/".Length)
                : clipKey;

            if (_clips.TryGetValue(cleanKey, out var cached)) return cached;

            AudioClip loaded = null;
            try
            {
                loaded = Resources.Load<AudioClip>("Audio/" + cleanKey);
            }
            catch (Exception)
            {
                loaded = null;
            }

            if (loaded != null) _clips[cleanKey] = loaded;
            return loaded;
        }

        private void PropagateVolumes()
        {
            _commentaryAudio?.SetVolume(_masterVolume, _commentaryVolume);
            _paAudio?.SetVolume(_masterVolume, _crowdVolume);

            if (_menuAmbienceSource != null && _menuAmbienceSource.isPlaying)
            {
                _menuAmbienceSource.volume = Clamp01(_menuAmbienceWeight * _masterVolume * _musicVolume * 0.65f);
            }
            if (_planner != null && _matchWasStarted)
            {
                var mix = _planner.CurrentMix;
                ApplyLoopVolumes(new AudioCueCommand
                {
                    Kind = AudioCueKind.BedMix,
                    CalmBedWeight = mix.CalmBedWeight,
                    TenseBedWeight = mix.TenseBedWeight,
                    RainAmbienceLevel = mix.RainAmbienceLevel,
                    WindAmbienceLevel = mix.WindAmbienceLevel,
                    CrowdBedDuckedVolume = mix.CrowdBedDuckedVolume,
                }, 1f, true);
            }
        }

        private void RefreshVolumesFromPrefsIfChanged()
        {
            float m = Clamp01(PlayerPrefs.GetFloat(PrefMaster, DefaultMasterVolume));
            float c = Clamp01(PlayerPrefs.GetFloat(PrefCommentary, DefaultCommentaryVolume));
            float s = Clamp01(PlayerPrefs.GetFloat(PrefSfx, DefaultSfxVolume));
            float cr = Clamp01(PlayerPrefs.GetFloat(PrefCrowd, DefaultCrowdVolume));
            float mu = Clamp01(PlayerPrefs.GetFloat(PrefMusic, DefaultMusicVolume));

            if (Mathf.Abs(m - _lastPrefMaster) > 1e-4f ||
                Mathf.Abs(c - _lastPrefCommentary) > 1e-4f ||
                Mathf.Abs(s - _lastPrefSfx) > 1e-4f ||
                Mathf.Abs(cr - _lastPrefCrowd) > 1e-4f ||
                Mathf.Abs(mu - _lastPrefMusic) > 1e-4f)
            {
                _lastPrefMaster = m;
                _lastPrefCommentary = c;
                _lastPrefSfx = s;
                _lastPrefCrowd = cr;
                _lastPrefMusic = mu;

                _masterVolume = m;
                _commentaryVolume = c;
                _sfxVolume = s;
                _crowdVolume = cr;
                _musicVolume = mu;
                PropagateVolumes();
            }
        }

        private void OpenCaptureLog(string dir)
        {
            CloseCaptureLog();
            try
            {
                Directory.CreateDirectory(dir);
                string path = Path.Combine(dir, "match_audio_cues.jsonl");
                _captureWriter = new StreamWriter(path, append: false, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                _captureLinesSinceFlush = 0;
                _hasLoggedBedMix = false;
                _lastBedMixLogTime = -10.0;
            }
            catch (Exception e)
            {
                Debug.LogWarning("[MatchAudio] cannot open capture cue log: " + e.Message);
                _captureWriter = null;
            }
        }

        private void CloseCaptureLog()
        {
            if (_captureWriter == null) return;
            try
            {
                _captureWriter.Flush();
                _captureWriter.Dispose();
            }
            catch (Exception)
            {
                // Ignore close failures on shutdown.
            }
            _captureWriter = null;
        }

        private float BroadcastPan(float rawPan) =>
            _planner != null && _planner.UseBroadcastScreenPan
                ? Mathf.Clamp(rawPan, -0.55f, 0.55f)
                : Mathf.Clamp(rawPan * 0.55f, -0.55f, 0.55f);

        private void LogCueIfCapturing(in AudioCueCommand cmd, float duck)
        {
            if (_captureWriter == null) return;
            string kindStr;
            switch (cmd.Kind)
            {
                case AudioCueKind.CrowdReaction: kindStr = "crowd"; break;
                case AudioCueKind.UiStinger: kindStr = "stinger"; break;
                case AudioCueKind.BedMix: kindStr = "bedmix"; break;
                default: kindStr = "sfx"; break;
            }
            bool important = cmd.Kind == AudioCueKind.CrowdReaction || cmd.Kind == AudioCueKind.UiStinger;
            WriteJsonRow(
                cmd.Time,
                kindStr,
                cmd.ClipKey,
                BroadcastPan(cmd.StereoPan),
                cmd.Volume,
                cmd.Pitch,
                cmd.CalmBedWeight,
                cmd.TenseBedWeight,
                cmd.RainAmbienceLevel,
                cmd.WindAmbienceLevel,
                duck,
                forceFlush: important);
        }

        private void MaybeLogBedMix(in AudioCueCommand cmd, float duck)
        {
            if (_captureWriter == null) return;
            bool first = !_hasLoggedBedMix;
            bool delta =
                Mathf.Abs(cmd.CalmBedWeight - _lastLoggedCalm) >= BedLogDeltaThreshold ||
                Mathf.Abs(cmd.TenseBedWeight - _lastLoggedTense) >= BedLogDeltaThreshold ||
                Mathf.Abs(cmd.RainAmbienceLevel - _lastLoggedRain) >= BedLogDeltaThreshold ||
                Mathf.Abs(cmd.WindAmbienceLevel - _lastLoggedWind) >= BedLogDeltaThreshold ||
                Mathf.Abs(duck - _lastLoggedDuck) >= BedLogDeltaThreshold;
            bool elapsed = cmd.Time - _lastBedMixLogTime >= BedLogIntervalSeconds;
            if (!first && !delta && !elapsed) return;

            _hasLoggedBedMix = true;
            _lastBedMixLogTime = cmd.Time;
            _lastLoggedCalm = cmd.CalmBedWeight;
            _lastLoggedTense = cmd.TenseBedWeight;
            _lastLoggedRain = cmd.RainAmbienceLevel;
            _lastLoggedWind = cmd.WindAmbienceLevel;
            _lastLoggedDuck = duck;

            WriteJsonRow(
                cmd.Time,
                "bedmix",
                null,
                0f,
                cmd.CrowdBedDuckedVolume,
                1f,
                cmd.CalmBedWeight,
                cmd.TenseBedWeight,
                cmd.RainAmbienceLevel,
                cmd.WindAmbienceLevel,
                duck,
                forceFlush: false);
        }

        private void WriteJsonRow(
            double time,
            string kind,
            string clip,
            float pan,
            float volume,
            float pitch,
            float calm,
            float tense,
            float rain,
            float wind,
            float duck,
            bool forceFlush)
        {
            if (_captureWriter == null) return;
            var ic = CultureInfo.InvariantCulture;
            _jsonLine.Clear();
            _jsonLine.Append("{\"t\":").Append(time.ToString("0.000", ic));
            _jsonLine.Append(",\"kind\":\"").Append(kind).Append('"');
            if (string.IsNullOrEmpty(clip))
            {
                _jsonLine.Append(",\"clip\":null");
            }
            else
            {
                _jsonLine.Append(",\"clip\":\"");
                AppendEscaped(_jsonLine, clip);
                _jsonLine.Append('"');
            }
            _jsonLine.Append(",\"pan\":").Append(pan.ToString("0.000", ic));
            _jsonLine.Append(",\"volume\":").Append(volume.ToString("0.000", ic));
            _jsonLine.Append(",\"pitch\":").Append(pitch.ToString("0.000", ic));
            _jsonLine.Append(",\"calm\":").Append(calm.ToString("0.000", ic));
            _jsonLine.Append(",\"tense\":").Append(tense.ToString("0.000", ic));
            _jsonLine.Append(",\"rain\":").Append(rain.ToString("0.000", ic));
            _jsonLine.Append(",\"wind\":").Append(wind.ToString("0.000", ic));
            _jsonLine.Append(",\"duck\":").Append(duck.ToString("0.000", ic));
            _jsonLine.Append('}');

            _captureWriter.WriteLine(_jsonLine.ToString());
            _captureLinesSinceFlush++;
            if (forceFlush || _captureLinesSinceFlush >= 30)
            {
                FlushCaptureLog();
            }
        }

        private static void AppendEscaped(StringBuilder sb, string s)
        {
            for (int i = 0; i < s.Length; i++)
            {
                char ch = s[i];
                if (ch == '\\' || ch == '"') sb.Append('\\');
                sb.Append(ch);
            }
        }

        private static bool TryParseUiCue(string kind, out UiAudioCueType cueType)
        {
            cueType = UiAudioCueType.Navigate;
            if (string.IsNullOrEmpty(kind)) return false;
            switch (kind.Trim().ToLowerInvariant())
            {
                case "navigate":
                    cueType = UiAudioCueType.Navigate;
                    return true;
                case "confirm":
                    cueType = UiAudioCueType.Confirm;
                    return true;
                case "back":
                    cueType = UiAudioCueType.Back;
                    return true;
                case "kickoff":
                case "kickoff_whoosh":
                    cueType = UiAudioCueType.KickoffWhoosh;
                    return true;
                case "goal":
                case "stinger_goal":
                    cueType = UiAudioCueType.GoalStinger;
                    return true;
                case "replay":
                case "stinger_replay":
                    cueType = UiAudioCueType.ReplayStinger;
                    return true;
                case "var":
                case "offside":
                case "stinger_var":
                    cueType = UiAudioCueType.VarStinger;
                    return true;
                case "menu":
                case "menu_ambience":
                    cueType = UiAudioCueType.MenuAmbience;
                    return true;
                default:
                    return false;
            }
        }

        private static void ParseCommandLine(out bool captureRun, out string captureDir, out bool noAudio)
        {
            captureRun = false;
            captureDir = null;
            noAudio = false;
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                string next = i + 1 < args.Length ? args[i + 1] : null;
                if (a == "-spCapture" && next != null)
                {
                    captureRun = true;
                    captureDir = next;
                }
                else if (a == "-spNoAudio")
                {
                    noAudio = true;
                }
            }
        }

        private static float Clamp01(float v) => v < 0f ? 0f : (v > 1f ? 1f : v);
        private static float Clamp(float v, float min, float max) => v < min ? min : (v > max ? max : v);
    }
}
