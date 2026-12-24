using System;
using System.Collections.Generic;

namespace OpenFifa.Core
{
    /// <summary>Type of planned audio instruction produced by <see cref="MatchAudioPlanner"/>.</summary>
    public enum AudioCueKind
    {
        OneShotSfx = 0,
        CrowdReaction = 1,
        UiStinger = 2,
        BedMix = 3,
    }

    /// <summary>UI and broadcast stinger cue types.</summary>
    public enum UiAudioCueType
    {
        Navigate = 0,
        Confirm = 1,
        Back = 2,
        KickoffWhoosh = 3,
        GoalStinger = 4,
        ReplayStinger = 5,
        VarStinger = 6,
        MenuAmbience = 7,
    }

    /// <summary>Continuous crowd bed and weather ambience levels computed per frame.</summary>
    public struct MatchAudioMixState
    {
        public float CalmBedWeight;
        public float TenseBedWeight;
        public float CrowdBedDuckedVolume;
        public float RainAmbienceLevel;
        public float WindAmbienceLevel;
        public float Excitement;
        public float CommentaryDuckAmount;
    }

    /// <summary>Structured audio instruction ready for Unity playback or offline capture mixing.</summary>
    public struct AudioCueCommand
    {
        public AudioCueKind Kind;
        public AudioCategory Category;
        public string ClipKey;
        public float Volume;
        public float Pitch;
        public float StereoPan;
        public float CalmBedWeight;
        public float TenseBedWeight;
        public float RainAmbienceLevel;
        public float WindAmbienceLevel;
        public float CrowdBedDuckedVolume;
        public double Time;

        public bool IsOneShot => Kind != AudioCueKind.BedMix;

        /// <summary>Resources.Load path under Assets/Resources/ (e.g. "Audio/SFX/kick_pass_01").</summary>
        public string ResourcesPath => string.IsNullOrEmpty(ClipKey) ? null : "Audio/" + ClipKey;

        public override string ToString() =>
            $"{Kind} {ClipKey ?? "(bed)"} vol={Volume:F2} pitch={Pitch:F2} pan={StereoPan:F2} calm={CalmBedWeight:F2} tense={TenseBedWeight:F2}";
    }

    /// <summary>
    /// Deterministic pure-C# audio cue planner translating the match sim event stream, ball kinematics, weather,
    /// crowd excitement, and commentary ducking into structured <see cref="AudioCueCommand"/> cues.
    /// Zero UnityEngine dependency.
    /// </summary>
    public sealed class MatchAudioPlanner
    {
        public const float DefaultPitchHalfWidth = 34f;
        public const double DribbleMinIntervalSeconds = 0.22;
        public const double BounceMinIntervalSeconds = 0.08;
        public const double CrowdReactionCooldownSeconds = 2.0;
        public const double ChantIntervalSeconds = 24.0;
        public const float PowerShotSpeedThreshold = 25f;
        /// <summary>Post-goal broadcast crowd roar hold (unducked peak) and decay envelope durations (s).</summary>
        public const double GoalRoarHoldSeconds = 6.5;
        public const double GoalRoarDecaySeconds = 8.5;

        private static readonly string[] PassKeys = { "SFX/kick_pass_01", "SFX/kick_pass_02", "SFX/kick_pass_03" };
        private static readonly string[] ShotKeys = { "SFX/kick_shot_01", "SFX/kick_shot_02", "SFX/kick_shot_03" };
        private static readonly string[] PowerKeys = { "SFX/kick_power_01", "SFX/kick_power_02" };
        private static readonly string[] SoftKeys = { "SFX/kick_soft_01", "SFX/kick_soft_02", "SFX/kick_soft_03", "SFX/kick_soft_04" };
        private static readonly string[] HeaderKeys = { "SFX/kick_header_01", "SFX/kick_header_02" };
        private static readonly string[] PostKeys = { "SFX/post_clang_01", "SFX/post_clang_02" };
        private static readonly string[] NetKeys = { "SFX/net_swish_01", "SFX/net_swish_02" };
        private static readonly string[] CatchKeys = { "SFX/gk_catch_01", "SFX/gk_catch_02" };
        private static readonly string[] ParryKeys = { "SFX/gk_parry_01", "SFX/gk_parry_02" };
        private static readonly string[] SlideTackleKeys = { "SFX/tackle_slide_01", "SFX/tackle_slide_02" };
        private static readonly string[] StandTackleKeys = { "SFX/tackle_stand_01", "SFX/tackle_stand_02" };
        private static readonly string[] BounceGrassKeys = { "SFX/ball_bounce_grass_01", "SFX/ball_bounce_grass_02" };
        private static readonly string[] BounceWetKeys = { "SFX/ball_bounce_wet_01", "SFX/ball_bounce_wet_02" };
        private static readonly string[] RoarKeys = { "Crowd/crowd_roar_goal_01", "Crowd/crowd_roar_goal_02" };
        private static readonly string[] GroanKeys = { "Crowd/crowd_groan_miss_01", "Crowd/crowd_groan_miss_02" };
        private static readonly string[] ApplauseKeys = { "Crowd/crowd_applause_01", "Crowd/crowd_applause_02" };
        private static readonly string[] ChantKeys = { "Crowd/crowd_chant_01", "Crowd/crowd_chant_02" };

        private sealed class VariationCycle
        {
            private readonly string[] _keys;
            private int _last = -1;

            public VariationCycle(string[] keys) => _keys = keys;

            public string Next(ref uint rngState)
            {
                if (_keys.Length == 1) return _keys[0];
                if (_keys.Length == 2)
                {
                    _last = _last == 0 ? 1 : 0;
                    return _keys[_last];
                }
                int idx;
                do
                {
                    idx = (int)(NextUInt(ref rngState) % (uint)_keys.Length);
                } while (idx == _last);
                _last = idx;
                return _keys[idx];
            }
        }

        private readonly float _pitchHalfWidth;
        private readonly List<AudioCueCommand> _out = new List<AudioCueCommand>(8);
        private readonly System.Collections.ObjectModel.ReadOnlyCollection<AudioCueCommand> _outView;

        private readonly VariationCycle _passCycle = new VariationCycle(PassKeys);
        private readonly VariationCycle _shotCycle = new VariationCycle(ShotKeys);
        private readonly VariationCycle _powerCycle = new VariationCycle(PowerKeys);
        private readonly VariationCycle _softCycle = new VariationCycle(SoftKeys);
        private readonly VariationCycle _headerCycle = new VariationCycle(HeaderKeys);
        private readonly VariationCycle _postCycle = new VariationCycle(PostKeys);
        private readonly VariationCycle _netCycle = new VariationCycle(NetKeys);
        private readonly VariationCycle _catchCycle = new VariationCycle(CatchKeys);
        private readonly VariationCycle _parryCycle = new VariationCycle(ParryKeys);
        private readonly VariationCycle _slideTackleCycle = new VariationCycle(SlideTackleKeys);
        private readonly VariationCycle _standTackleCycle = new VariationCycle(StandTackleKeys);
        private readonly VariationCycle _bounceGrassCycle = new VariationCycle(BounceGrassKeys);
        private readonly VariationCycle _bounceWetCycle = new VariationCycle(BounceWetKeys);
        private readonly VariationCycle _roarCycle = new VariationCycle(RoarKeys);
        private readonly VariationCycle _groanCycle = new VariationCycle(GroanKeys);
        private readonly VariationCycle _applauseCycle = new VariationCycle(ApplauseKeys);
        private readonly VariationCycle _chantCycle = new VariationCycle(ChantKeys);

        private uint _rng;
        private double _lastDribbleTime = -10.0;
        private double _lastBounceTime = -10.0;
        private double _lastGroanTime = -10.0;
        private double _lastBooTime = -10.0;
        private double _lastApplauseTime = -10.0;
        private double _lastCrowdReactionTime = -10.0;
        private double _lastShotTime = -10.0;
        private double _goalRoarStartTime = -100.0;
        private bool _tackleSfxEmittedThisPlan;
        private bool _shotOutcomePending;
        private bool _hasPrevBall;
        private bool _prevGrounded;
        private float _prevBallVelY;

        public MatchAudioMixState CurrentMix { get; private set; }

        public MatchAudioPlanner(uint seed = 1u, float pitchHalfWidth = DefaultPitchHalfWidth)
        {
            _rng = seed == 0u ? 1u : seed;
            _pitchHalfWidth = pitchHalfWidth > 0.1f ? pitchHalfWidth : DefaultPitchHalfWidth;
            _outView = _out.AsReadOnly();
        }

        /// <summary>
        /// Evaluates one frame's sim events, ball kinematics, weather, crowd excitement (0..1), and commentary ducking (0..1),
        /// returning all one-shot cues plus a <see cref="AudioCueKind.BedMix"/> command reflecting continuous bed/ambience levels.
        /// </summary>
        public IReadOnlyList<AudioCueCommand> Plan(
            IReadOnlyList<MatchEvent> events,
            in SimBall ball,
            WeatherType weather,
            float excitement,
            float commentaryDuckAmount,
            double now,
            float pitchWetness = -1f,
            bool emitBedUpdate = true)
        {
            _out.Clear();
            _tackleSfxEmittedThisPlan = false;
            if (events != null)
            {
                for (int i = 0; i < events.Count; i++)
                {
                    if (events[i].Type == MatchEventType.Goal)
                    {
                        _goalRoarStartTime = now;
                        break;
                    }
                }
            }
            float effExc = excitement;
            float effDuck = commentaryDuckAmount;
            // Final-third attacking build-up organically raises stadium crowd anticipation (0..0.45 tension).
            float absBallZ = ball.Position.Z >= 0f ? ball.Position.Z : -ball.Position.Z;
            if (absBallZ > 26f)
            {
                float buildup = Clamp01((absBallZ - 26f) / 24f) * 0.45f;
                if (effExc < buildup) effExc = buildup;
            }
            ApplyGoalRoarEnvelope(now, ref effExc, ref effDuck);
            var mix = ComputeMix(weather, effExc, effDuck);
            CurrentMix = mix;

            if (events != null)
            {
                for (int i = 0; i < events.Count; i++)
                    ProcessEvent(events[i], mix, now);
            }

            ProcessBallKinematics(ball, weather, pitchWetness, mix, now);
            MaybeTriggerChant(effExc, mix, now);

            if (emitBedUpdate)
            {
                _out.Add(new AudioCueCommand
                {
                    Kind = AudioCueKind.BedMix,
                    Category = AudioCategory.Crowd,
                    ClipKey = null,
                    Volume = mix.CrowdBedDuckedVolume,
                    Pitch = 1f,
                    StereoPan = 0f,
                    CalmBedWeight = mix.CalmBedWeight,
                    TenseBedWeight = mix.TenseBedWeight,
                    RainAmbienceLevel = mix.RainAmbienceLevel,
                    WindAmbienceLevel = mix.WindAmbienceLevel,
                    CrowdBedDuckedVolume = mix.CrowdBedDuckedVolume,
                    Time = now,
                });
            }

            return _outView;
        }

        /// <summary>Produces a UI or broadcast stinger cue directly (navigation, confirm, kickoff, goal, replay, VAR).</summary>
        public AudioCueCommand PlanUi(UiAudioCueType cueType, double now, float volume = 0.9f)
        {
            string key;
            switch (cueType)
            {
                case UiAudioCueType.Navigate: key = "UI/ui_navigate"; break;
                case UiAudioCueType.Confirm: key = "UI/ui_confirm"; break;
                case UiAudioCueType.Back: key = "UI/ui_back"; break;
                case UiAudioCueType.KickoffWhoosh: key = "UI/ui_kickoff_whoosh"; break;
                case UiAudioCueType.GoalStinger: key = "UI/stinger_goal"; break;
                case UiAudioCueType.ReplayStinger: key = "UI/stinger_replay"; break;
                case UiAudioCueType.VarStinger: key = "UI/stinger_var"; break;
                case UiAudioCueType.MenuAmbience: key = "UI/menu_ambience"; break;
                default: key = "UI/ui_navigate"; break;
            }
            var mix = CurrentMix;
            return new AudioCueCommand
            {
                Kind = AudioCueKind.UiStinger,
                Category = AudioCategory.UI,
                ClipKey = key,
                Volume = Clamp01(volume),
                Pitch = 1f,
                StereoPan = 0f,
                CalmBedWeight = mix.CalmBedWeight,
                TenseBedWeight = mix.TenseBedWeight,
                RainAmbienceLevel = mix.RainAmbienceLevel,
                WindAmbienceLevel = mix.WindAmbienceLevel,
                CrowdBedDuckedVolume = mix.CrowdBedDuckedVolume,
                Time = now,
            };
        }

        /// <summary>When true, stereo pan maps camera-relative horizontal screen offset clamped to [-0.55,+0.55].</summary>
        public bool UseBroadcastScreenPan;
        public float CameraFocusZ;
        public float VisibleHalfWidth = 26f;
        /// <summary>When true, ComputeBroadcastPan uses full 3D camera projection (handles BroadcastTele, PenaltyCam, ThrowInCam, FreeKickCam, GoalCam).</summary>
        public bool UseCamera3DPan;
        public SimVec3 CameraPos;
        public SimVec3 CameraRight = new SimVec3(0f, 0f, 1f);
        public SimVec3 CameraForward = new SimVec3(-1f, 0f, 0f);
        public float CameraTanHalfHFov = 0.35f;

        /// <summary>Computes stereo pan (-1..+1) from pitch world X coordinate (X / 34f clamped).</summary>
        public float ComputeStereoPan(float worldX) => Clamp(worldX / _pitchHalfWidth, -1f, 1f);

        /// <summary>Computes camera-relative broadcast stereo pan from world position (screen-centre = 0.0, clamped [-0.55,+0.55]).</summary>
        public float ComputeBroadcastPan(SimVec3 pos)
        {
            if (!UseBroadcastScreenPan) return ComputeStereoPan(pos.X);
            if (UseCamera3DPan && CameraTanHalfHFov > 1e-3f)
            {
                SimVec3 rel = pos - CameraPos;
                float depth = SimVec3.Dot(rel, CameraForward);
                if (depth > 0.5f)
                {
                    float lateral = SimVec3.Dot(rel, CameraRight);
                    float ndcX = lateral / (depth * CameraTanHalfHFov);
                    return Clamp(ndcX * 0.85f, -0.55f, 0.55f);
                }
            }
            return Clamp((pos.Z - CameraFocusZ) / (VisibleHalfWidth > 1f ? VisibleHalfWidth : 26f), -0.55f, 0.55f);
        }

        private void ProcessEvent(in MatchEvent e, in MatchAudioMixState mix, double now)
        {
            float pan = ComputeBroadcastPan(e.Position);
            switch (e.Type)
            {
                case MatchEventType.KickOff:
                    EmitOneShot(AudioCueKind.OneShotSfx, AudioCategory.SFX, "SFX/whistle_kickoff", 0.85f, 1.0f, 0f, mix, now);
                    EmitApplause(0.45f, mix, now);
                    break;

                case MatchEventType.RestartTaken:
                    if (e.Detail == (int)RestartType.KickOff)
                    {
                        EmitOneShot(AudioCueKind.OneShotSfx, AudioCategory.SFX, "SFX/whistle_kickoff", 0.80f,
                            JitterPitch(0.98f, 1.02f), pan * 0.5f, mix, now);
                    }
                    else if (e.Detail == (int)RestartType.DirectFreeKick || e.Detail == (int)RestartType.IndirectFreeKick)
                    {
                        EmitOneShot(AudioCueKind.OneShotSfx, AudioCategory.SFX, "SFX/whistle_freekick", 0.78f,
                            JitterPitch(0.98f, 1.02f), pan * 0.5f, mix, now);
                    }
                    else if (e.Detail == (int)RestartType.Penalty)
                    {
                        EmitOneShot(AudioCueKind.OneShotSfx, AudioCategory.SFX, "SFX/whistle_restart", 0.82f,
                            JitterPitch(0.98f, 1.02f), pan * 0.5f, mix, now);
                    }
                    break;

                case MatchEventType.Pass:
                {
                    string key = e.Detail == 1
                        ? _headerCycle.Next(ref _rng)
                        : (e.Speed > 0f && e.Speed < 10f ? _softCycle.Next(ref _rng) : _passCycle.Next(ref _rng));
                    float vol = e.Speed > 0f ? Clamp(0.45f + e.Speed / 40f, 0.45f, 0.92f) : 0.72f;
                    EmitOneShot(AudioCueKind.OneShotSfx, AudioCategory.SFX, key, vol, JitterPitch(0.94f, 1.06f), pan, mix, now);
                    break;
                }

                case MatchEventType.Shot:
                {
                    _lastShotTime = now;
                    _shotOutcomePending = true;
                    string key;
                    float vol;
                    if (e.Detail == 1)
                    {
                        key = _headerCycle.Next(ref _rng);
                        vol = 0.82f;
                    }
                    else if (e.Speed >= PowerShotSpeedThreshold || e.Action == IntentAction.DrivenShot || e.Style == KickStyle.Knuckle)
                    {
                        key = _powerCycle.Next(ref _rng);
                        vol = e.Speed > 0f ? Clamp(0.42f + e.Speed / 64f, 0.44f, 1.00f) : 0.92f;
                    }
                    else
                    {
                        key = _shotCycle.Next(ref _rng);
                        vol = e.Speed > 0f ? Clamp(0.42f + e.Speed / 64f, 0.44f, 1.00f) : 0.85f;
                    }
                    EmitOneShot(AudioCueKind.OneShotSfx, AudioCategory.SFX, key, vol, JitterPitch(0.94f, 1.05f), pan, mix, now);
                    break;
                }

                case MatchEventType.DribbleTouch:
                case MatchEventType.FirstTouch:
                case MatchEventType.SkillMove:
                    if (now - _lastDribbleTime >= DribbleMinIntervalSeconds)
                    {
                        _lastDribbleTime = now;
                        float vol = e.Type == MatchEventType.FirstTouch
                            ? Clamp(0.35f + e.Speed / 30f, 0.32f, 0.62f)
                            : Clamp(0.28f + e.Speed / 35f, 0.28f, 0.50f);
                        EmitOneShot(AudioCueKind.OneShotSfx, AudioCategory.SFX, _softCycle.Next(ref _rng),
                            vol * JitterPitch(0.90f, 1.10f), JitterPitch(0.88f, 1.14f), pan, mix, now);
                    }
                    break;

                case MatchEventType.Deflection:
                    if (e.Speed >= 5f && now - _lastDribbleTime >= DribbleMinIntervalSeconds)
                    {
                        _lastDribbleTime = now;
                        EmitOneShot(AudioCueKind.OneShotSfx, AudioCategory.SFX, _softCycle.Next(ref _rng),
                            Clamp(0.35f + e.Speed / 35f, 0.35f, 0.65f), JitterPitch(0.92f, 1.06f), pan, mix, now);
                    }
                    break;

                case MatchEventType.PostHit:
                case MatchEventType.CrossbarHit:
                    _shotOutcomePending = false;
                    EmitOneShot(AudioCueKind.OneShotSfx, AudioCategory.SFX, _postCycle.Next(ref _rng),
                        e.Speed > 0f ? Clamp(0.75f + e.Speed / 40f, 0.75f, 1.0f) : 0.92f,
                        JitterPitch(0.97f, 1.03f), pan, mix, now);
                    EmitGroan(0.85f, mix, now);
                    break;

                case MatchEventType.Save:
                {
                    _shotOutcomePending = false;
                    string key = e.Detail == 1 ? _catchCycle.Next(ref _rng) : _parryCycle.Next(ref _rng);
                    float vol = e.Speed > 0f ? Clamp(0.65f + e.Speed / 40f, 0.65f, 0.95f) : 0.82f;
                    EmitOneShot(AudioCueKind.OneShotSfx, AudioCategory.SFX, key, vol, JitterPitch(0.95f, 1.05f), pan, mix, now);
                    if (e.Speed >= 15f || mix.Excitement >= 0.55f)
                        EmitApplause(0.68f, mix, now);
                    break;
                }

                case MatchEventType.Goal:
                {
                    _shotOutcomePending = false;
                    _goalRoarStartTime = now;
                    EmitOneShot(AudioCueKind.OneShotSfx, AudioCategory.SFX, _netCycle.Next(ref _rng),
                        0.92f, JitterPitch(0.96f, 1.04f), pan, mix, now);
                    // Broadcast rule: NEVER duck the stadium goal roar under commentary!
                    EmitOneShot(AudioCueKind.CrowdReaction, AudioCategory.Crowd, _roarCycle.Next(ref _rng),
                        0.98f, JitterPitch(0.98f, 1.02f), 0f, mix, now);
                    _lastCrowdReactionTime = now;
                    EmitOneShot(AudioCueKind.UiStinger, AudioCategory.UI, "UI/stinger_goal", 0.85f, 1.0f, 0f, mix, now);
                    break;
                }

                case MatchEventType.Tackle:
                    if (!_tackleSfxEmittedThisPlan)
                    {
                        _tackleSfxEmittedThisPlan = true;
                        if (e.Action == IntentAction.SlideTackle)
                        {
                            EmitOneShot(AudioCueKind.OneShotSfx, AudioCategory.SFX, _slideTackleCycle.Next(ref _rng),
                                0.78f, JitterPitch(0.94f, 1.06f), pan, mix, now);
                        }
                        else if (e.Detail == 1)
                        {
                            EmitOneShot(AudioCueKind.OneShotSfx, AudioCategory.SFX, _standTackleCycle.Next(ref _rng),
                                0.72f, JitterPitch(0.94f, 1.06f), pan, mix, now);
                        }
                        else
                        {
                            // Missed standing tackle: subtle lunge / turf scrape so every challenge has physical audio feedback.
                            EmitOneShot(AudioCueKind.OneShotSfx, AudioCategory.SFX, _softCycle.Next(ref _rng),
                                0.36f, JitterPitch(0.86f, 0.96f), pan, mix, now);
                        }
                    }
                    break;

                case MatchEventType.BodyContact:
                    if (e.Detail >= 1 && !_tackleSfxEmittedThisPlan)
                    {
                        _tackleSfxEmittedThisPlan = true;
                        float thudVol = Clamp(0.42f + e.Speed * 0.04f, 0.42f, 0.72f);
                        EmitOneShot(AudioCueKind.OneShotSfx, AudioCategory.SFX, _standTackleCycle.Next(ref _rng),
                            thudVol, JitterPitch(0.82f, 0.94f), pan, mix, now);
                    }
                    break;

                case MatchEventType.TimedFinish:
                    if (e.Detail == (int)TimedFinishGrade.Green)
                    {
                        EmitOneShot(AudioCueKind.UiStinger, AudioCategory.UI, "UI/timed_green",
                            0.62f, 1.08f, pan * 0.3f, mix, now);
                    }
                    else if (e.Detail == (int)TimedFinishGrade.Red)
                    {
                        EmitOneShot(AudioCueKind.UiStinger, AudioCategory.UI, "UI/timed_red",
                            0.55f, 0.84f, pan * 0.3f, mix, now);
                    }
                    break;

                case MatchEventType.Foul:
                    // When Value > 0.5f, Law 12 advantage is played on: crowd reacts with a boo/groan, no whistle!
                    if (e.Value <= 0.5f)
                        EmitOneShot(AudioCueKind.OneShotSfx, AudioCategory.SFX, "SFX/whistle_foul",
                            0.85f, JitterPitch(0.98f, 1.02f), pan * 0.5f, mix, now);
                    EmitBoo(e.Value > 0.5f ? 0.56f : 0.72f, mix, now);
                    break;

                case MatchEventType.Advantage:
                    // MatchSim.Rules contract: Detail 0 = Advantage Started (play-on, NO whistle!),
                    // Detail 1 = Advantage Realized (attack capitalizes -> crowd swells),
                    // Detail 2 = Advantage Recalled (play brought back -> referee blows foul whistle!).
                    if (e.Detail == 1)
                        EmitApplause(0.52f, mix, now);
                    else if (e.Detail == 2)
                        EmitOneShot(AudioCueKind.OneShotSfx, AudioCategory.SFX, "SFX/whistle_foul",
                            0.85f, JitterPitch(0.98f, 1.02f), pan * 0.5f, mix, now);
                    break;

                case MatchEventType.YellowCard:
                case MatchEventType.RedCard:
                    EmitBoo(e.Type == MatchEventType.RedCard ? 0.88f : 0.68f, mix, now);
                    break;

                case MatchEventType.Offside:
                    EmitOneShot(AudioCueKind.OneShotSfx, AudioCategory.SFX, "SFX/whistle_offside",
                        0.82f, JitterPitch(0.98f, 1.02f), pan * 0.5f, mix, now);
                    break;

                case MatchEventType.OutOfPlay:
                case MatchEventType.GoalKick:
                    if (_shotOutcomePending && now - _lastShotTime <= 2.5)
                    {
                        _shotOutcomePending = false;
                        EmitGroan(0.75f, mix, now);
                    }
                    break;

                case MatchEventType.HalfTime:
                    _shotOutcomePending = false;
                    EmitOneShot(AudioCueKind.OneShotSfx, AudioCategory.SFX, "SFX/whistle_halftime", 0.88f, 1.0f, 0f, mix, now);
                    EmitApplause(0.65f, mix, now);
                    break;

                case MatchEventType.FullTime:
                {
                    _shotOutcomePending = false;
                    EmitOneShot(AudioCueKind.OneShotSfx, AudioCategory.SFX, "SFX/whistle_fulltime", 0.92f, 1.0f, 0f, mix, now);
                    float cheerVol = Clamp(0.84f * (1f - 0.30f * mix.CommentaryDuckAmount), 0.50f, 1.0f);
                    EmitOneShot(AudioCueKind.CrowdReaction, AudioCategory.Crowd, _roarCycle.Next(ref _rng),
                        cheerVol, 1.0f, 0f, mix, now);
                    _lastCrowdReactionTime = now;
                    break;
                }
            }
        }

        private void ProcessBallKinematics(in SimBall ball, WeatherType weather, float pitchWetness, in MatchAudioMixState mix, double now)
        {
            if (!_hasPrevBall)
            {
                _hasPrevBall = true;
                _prevGrounded = ball.Grounded;
                _prevBallVelY = ball.Velocity.Y;
                return;
            }

            bool landed = !_prevGrounded && ball.Grounded;
            bool verticalRebound = _prevBallVelY < -1.1f && ball.Velocity.Y > 0.25f && ball.Position.Y <= 0.65f;
            float impactSpeed = Math.Max(-_prevBallVelY, ball.Velocity.Y);
            if ((landed || verticalRebound) && (impactSpeed >= 1.0f || ball.Velocity.Magnitude >= 2.0f))
            {
                if (now - _lastBounceTime >= BounceMinIntervalSeconds)
                {
                    _lastBounceTime = now;
                    bool wet = weather == WeatherType.LightRain || weather == WeatherType.HeavyRain || pitchWetness >= 0.35f;
                    string key = wet ? _bounceWetCycle.Next(ref _rng) : _bounceGrassCycle.Next(ref _rng);
                    float vol = Clamp(0.28f + impactSpeed / 14f, 0.28f, 0.90f);
                    EmitOneShot(AudioCueKind.OneShotSfx, AudioCategory.SFX, key, vol,
                        JitterPitch(0.93f, 1.07f), UseBroadcastScreenPan ? ComputeBroadcastPan(ball.Position) : ComputeStereoPan(ball.Position.X) * 0.55f, mix, now);
                }
            }

            _prevGrounded = ball.Grounded;
            _prevBallVelY = ball.Velocity.Y;
        }

        private void MaybeTriggerChant(float excitement, in MatchAudioMixState mix, double now)
        {
            if (now < 12.0) return;
            if (excitement < 0.15f || excitement > 0.72f) return;
            if (now - _lastCrowdReactionTime < ChantIntervalSeconds) return;
            _lastCrowdReactionTime = now;
            float vol = Clamp(0.45f * (1f - 0.38f * mix.CommentaryDuckAmount), 0.18f, 0.60f);
            EmitOneShot(AudioCueKind.CrowdReaction, AudioCategory.Crowd, _chantCycle.Next(ref _rng),
                vol, 1.0f, 0f, mix, now);
        }

        private void EmitGroan(float baseVol, in MatchAudioMixState mix, double now)
        {
            if (now - _lastGroanTime < CrowdReactionCooldownSeconds) return;
            _lastGroanTime = now;
            _lastCrowdReactionTime = now;
            float vol = Clamp(baseVol * (1f - 0.32f * mix.CommentaryDuckAmount), 0.25f, 1.0f);
            EmitOneShot(AudioCueKind.CrowdReaction, AudioCategory.Crowd, _groanCycle.Next(ref _rng),
                vol, JitterPitch(0.97f, 1.03f), 0f, mix, now);
        }

        private void EmitBoo(float baseVol, in MatchAudioMixState mix, double now)
        {
            if (now - _lastBooTime < CrowdReactionCooldownSeconds) return;
            _lastBooTime = now;
            _lastCrowdReactionTime = now;
            float vol = Clamp(baseVol * (1f - 0.32f * mix.CommentaryDuckAmount), 0.25f, 1.0f);
            EmitOneShot(AudioCueKind.CrowdReaction, AudioCategory.Crowd, "Crowd/crowd_boo_foul",
                vol, JitterPitch(0.97f, 1.03f), 0f, mix, now);
        }

        private void EmitApplause(float baseVol, in MatchAudioMixState mix, double now)
        {
            if (now - _lastApplauseTime < CrowdReactionCooldownSeconds) return;
            _lastApplauseTime = now;
            _lastCrowdReactionTime = now;
            float vol = Clamp(baseVol * (1f - 0.35f * mix.CommentaryDuckAmount), 0.20f, 1.0f);
            EmitOneShot(AudioCueKind.CrowdReaction, AudioCategory.Crowd, _applauseCycle.Next(ref _rng),
                vol, JitterPitch(0.97f, 1.03f), 0f, mix, now);
        }

        private void EmitOneShot(AudioCueKind kind, AudioCategory cat, string clipKey, float vol, float pitch,
            float pan, in MatchAudioMixState mix, double now)
        {
            _out.Add(new AudioCueCommand
            {
                Kind = kind,
                Category = cat,
                ClipKey = clipKey,
                Volume = Clamp01(vol),
                Pitch = pitch,
                StereoPan = pan,
                CalmBedWeight = mix.CalmBedWeight,
                TenseBedWeight = mix.TenseBedWeight,
                RainAmbienceLevel = mix.RainAmbienceLevel,
                WindAmbienceLevel = mix.WindAmbienceLevel,
                CrowdBedDuckedVolume = mix.CrowdBedDuckedVolume,
                Time = now,
            });
        }

        private void ApplyGoalRoarEnvelope(double now, ref float excitement, ref float duck)
        {
            double sinceGoal = now - _goalRoarStartTime;
            if (sinceGoal < 0.0 || sinceGoal >= GoalRoarHoldSeconds + GoalRoarDecaySeconds) return;
            if (sinceGoal < GoalRoarHoldSeconds)
            {
                // Full stadium roar hold: keep crowd excitement high and exempt from commentary ducking.
                if (excitement < 0.94f) excitement = 0.94f;
                duck = 0f;
            }
            else
            {
                float u = (float)((sinceGoal - GoalRoarHoldSeconds) / GoalRoarDecaySeconds);
                float envExc = 0.94f * (1f - u) + 0.25f * u;
                if (excitement < envExc) excitement = envExc;
                duck *= u;
            }
        }

        private static MatchAudioMixState ComputeMix(WeatherType weather, float excitement, float commentaryDuckAmount)
        {
            float exc = Clamp01(excitement);
            float duck = Clamp01(commentaryDuckAmount);
            float tense = SmoothStep(0.20f, 0.90f, exc);
            float calm = Clamp01(1.0f - tense * 0.78f);
            float crowdDuck = Clamp01((0.60f + 0.40f * exc) * (1.0f - 0.36f * duck));

            float rainBase = weather == WeatherType.HeavyRain ? 0.90f : (weather == WeatherType.LightRain ? 0.45f : 0f);
            float windBase;
            switch (weather)
            {
                case WeatherType.HeavyRain: windBase = 0.78f; break;
                case WeatherType.Snow: windBase = 0.52f; break;
                case WeatherType.LightRain:
                case WeatherType.Overcast:
                case WeatherType.Fog: windBase = 0.30f; break;
                default: windBase = 0.12f; break;
            }
            float ambDuckFactor = 1.0f - 0.42f * duck;

            return new MatchAudioMixState
            {
                CalmBedWeight = calm,
                TenseBedWeight = tense,
                CrowdBedDuckedVolume = crowdDuck,
                RainAmbienceLevel = Clamp01(rainBase * ambDuckFactor),
                WindAmbienceLevel = Clamp01(windBase * ambDuckFactor),
                Excitement = exc,
                CommentaryDuckAmount = duck,
            };
        }

        private float JitterPitch(float min, float max)
        {
            float t = (NextUInt(ref _rng) & 0xFFFFu) / 65535f;
            return min + (max - min) * t;
        }

        private static uint NextUInt(ref uint state)
        {
            uint x = state;
            x ^= x << 13;
            x ^= x >> 17;
            x ^= x << 5;
            state = x == 0u ? 1u : x;
            return state;
        }

        private static float SmoothStep(float e0, float e1, float x)
        {
            float t = Clamp01((x - e0) / (e1 - e0));
            return t * t * (3f - 2f * t);
        }

        private static float Clamp01(float v) => v < 0f ? 0f : (v > 1f ? 1f : v);
        private static float Clamp(float v, float min, float max) => v < min ? min : (v > max ? max : v);
    }
}
