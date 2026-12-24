using System;
using System.Collections.Generic;
using OpenFifa.Core;
using UnityEngine;
using UnityEngine.Rendering;

namespace OpenFifa.Gameplay.SinglePlayer
{
    /// <summary>
    /// Pure-sim 11v11 VFX controller (zero <see cref="Rigidbody"/> dependency):
    /// consumes <see cref="MatchSimState"/>, <see cref="MatchEvent"/> streams, and player/ball world transforms directly.
    /// Drives:
    /// - Subtle photorealistic motion streaks on high-velocity shots (>= 21-25 m/s, zero arcade embers or glow);
    /// - Turf kickups &amp; slide tackle divots;
    /// - Wet / rain pitch rooster-tail water sprays &amp; splash rings;
    /// - Woodwork contact feedback (zero broadcast camera shake, zero sparks/fireworks);
    /// - Upgraded EA FC directional ground ring with stamina/sprint arc and next-switch teammate chevron.
    /// </summary>
    [DefaultExecutionOrder(180)]
    public sealed class MatchVfxController : MonoBehaviour
    {
        private SinglePlayerMatchController _mc;
        private SinglePlayerCamera _cam;
        private WeatherSystem _weather;
        private MatchReplayDirector _replayDirector;

        private Transform _ballTransform;
        private Func<int, Transform> _playerLookup;

        // Ball trail
        private Transform _trailProxy;
        private TrailRenderer _ballTrail;
        private Material _trailMat;
        private bool _isPowerTrail;
        private bool _isFinesseTrail;
        private float _trailBoostUntil;
        private bool _wasAirborne;
        private float _wetSprayAccum;
        private readonly float[] _lastCutBurstTime = new float[MatchSimState.PlayerCount];
        private readonly Vector3[] _prevPlayerDir = new Vector3[MatchSimState.PlayerCount];
        private readonly float[] _lastSlideDivotTime = new float[MatchSimState.PlayerCount];

        // Particle systems & procedural resources
        private ParticleSystem _turfDivotPs;
        private ParticleSystem _waterSprayPs;
        private ParticleSystem _splashRingPs;

        private Texture2D _softDotTex;
        private Texture2D _ringTex;
        private Material _alphaParticleMat;
        private Material _additiveParticleMat;
        private Material _ringParticleMat;

        // Upgraded player ground ring
        private GameObject _playerRingRoot;
        private Mesh _controlledRingMesh;
        private Mesh _staminaArcMesh;
        private Mesh _switchRingMesh;
        private GameObject _switchRingGo;
        private Material _controlledRingMat;
        private Material _staminaArcMat;
        private Material _switchRingMat;
        private Renderer _legacyMarkerRenderer;
        private bool _legacyMarkerSearched;
        private float _lastStaminaFill = -1f;

        private Gradient _normalShotGrad;
        private Gradient _finesseGrad;
        private Gradient _powerShotGrad;

        private readonly List<ParticleSystem> _ownedPs = new List<ParticleSystem>(8);
        private bool _built;

        private void Awake()
        {
            _mc = GetComponent<SinglePlayerMatchController>() ?? FindFirstObjectByType<SinglePlayerMatchController>();
            BuildVfxHierarchy();
        }

        /// <summary>Optional explicit wiring for standalone test harnesses.</summary>
        public void Initialize(Transform ballTransform, Func<int, Transform> playerTransformLookup = null, SinglePlayerCamera cam = null)
        {
            _ballTransform = ballTransform;
            if (playerTransformLookup != null) _playerLookup = playerTransformLookup;
            if (cam != null) _cam = cam;
            if (!_built) BuildVfxHierarchy();
        }

        private void Start()
        {
            RefreshSceneRefs();
        }

        private void RefreshSceneRefs()
        {
            if (_mc == null) _mc = FindFirstObjectByType<SinglePlayerMatchController>();
            if (_cam == null) _cam = _mc != null && _mc.BroadcastCamera != null ? _mc.BroadcastCamera : FindFirstObjectByType<SinglePlayerCamera>();
            if (_weather == null) _weather = _mc != null && _mc.WeatherVisuals != null ? _mc.WeatherVisuals : FindFirstObjectByType<WeatherSystem>();
            if (_replayDirector == null) _replayDirector = GetComponent<MatchReplayDirector>() ?? FindFirstObjectByType<MatchReplayDirector>();
            if (_ballTransform == null && _mc != null) _ballTransform = _mc.BallTransform;
            if (_playerLookup == null && _mc != null) _playerLookup = _mc.PlayerTransform;
        }

        private void Update()
        {
            if (_mc == null || !_mc.Started || _mc.Session == null)
            {
                HideMatchVisuals();
                return;
            }

            if (_ballTransform == null) _ballTransform = _mc.BallTransform;
            if (_cam == null) _cam = _mc.BroadcastCamera;
            if (_weather == null && _mc.WeatherVisuals != null) _weather = _mc.WeatherVisuals;

            bool replaying = _replayDirector != null && _replayDirector.IsReplaying;
            if (replaying || _mc.Frozen || _mc.Session.Paused)
            {
                return;
            }

            var session = _mc.Session;
            int nextSwitch = ComputeNextSwitchCandidate(session);
            ProcessStep(
                session.Sim.State,
                session.FrameEvents,
                session.Options.EffectiveSurface,
                session.Options.Weather,
                _mc.AiVsAi ? -1 : session.ControlledId,
                nextSwitch,
                _mc.HomeColour,
                _mc.AwayColour);
        }

        private void LateUpdate()
        {
            if (_mc == null || !_mc.Started || _mc.Session == null) return;
            if (_replayDirector != null && _replayDirector.IsReplaying)
            {
                SetRingActive(false);
                return;
            }

            if (_ballTransform != null && _trailProxy != null)
                _trailProxy.position = _ballTransform.position;

            var state = _mc.Session.Sim.State;
            int controlled = _mc.AiVsAi ? -1 : _mc.Session.ControlledId;
            int nextSwitch = ComputeNextSwitchCandidate(_mc.Session);
            UpdatePlayerGroundRings(state, controlled, nextSwitch);
        }

        /// <summary>Processes a single sim snapshot and event list without touching Unity Physics.</summary>
        public void ProcessStep(
            MatchSimState state,
            IReadOnlyList<MatchEvent> events,
            PitchSurface surface,
            WeatherType weather,
            int controlledId,
            int nextSwitchId,
            Color homeColor,
            Color awayColor)
        {
            if (state == null) return;

            float dt = Time.deltaTime;
            bool isWet = surface == PitchSurface.Wet
                         || weather == WeatherType.LightRain
                         || weather == WeatherType.HeavyRain
                         || (_weather != null && _weather.IsWetOrRainy);

            HandleEvents(state, events, homeColor, awayColor, isWet);
            UpdateBallEffects(state.Ball, state.ShotLive, isWet, dt);
            UpdatePlayerTurfAndWetEffects(state, isWet, dt);
        }

        private void HandleEvents(MatchSimState state, IReadOnlyList<MatchEvent> events, Color homeColor, Color awayColor, bool isWet)
        {
            if (events == null) return;
            for (int i = 0; i < events.Count; i++)
            {
                var ev = events[i];
                switch (ev.Type)
                {
                    case MatchEventType.Shot:
                    {
                        Vector3 pos = ev.Position.ToUnity();
                        Vector3 kickDir = new Vector3(state.Ball.Velocity.X, 0f, state.Ball.Velocity.Z);
                        if (kickDir.sqrMagnitude < 0.1f) kickDir = Vector3.forward;
                        EmitTurfKickup(pos, -kickDir.normalized, 12, isWet);

                        bool isPower = ev.Style == KickStyle.PowerShot;
                        bool isFinesse = ev.Style == KickStyle.Trivela || state.Ball.Spin.Magnitude > 14f;
                        if (isPower)
                        {
                            _isPowerTrail = true;
                            _trailBoostUntil = Time.time + 1.1f;
                        }
                        else if (isFinesse)
                        {
                            _isFinesseTrail = true;
                            _trailBoostUntil = Time.time + 1.0f;
                        }
                        break;
                    }

                    case MatchEventType.TimedFinish:
                    {
                        var grade = (TimedFinishGrade)ev.Detail;
                        if (grade == TimedFinishGrade.Green || ev.Style == KickStyle.PowerShot)
                        {
                            _isPowerTrail = true;
                            _trailBoostUntil = Time.time + 1.2f;
                        }
                        break;
                    }

                    case MatchEventType.Pass:
                    {
                        if (ev.Speed >= 15f)
                        {
                            Vector3 kickDir = new Vector3(state.Ball.Velocity.X, 0f, state.Ball.Velocity.Z);
                            if (kickDir.sqrMagnitude > 0.1f)
                                EmitTurfKickup(ev.Position.ToUnity(), -kickDir.normalized, 7, isWet);
                        }
                        break;
                    }

                    case MatchEventType.Tackle:
                    {
                        if (ev.Action == IntentAction.SlideTackle)
                        {
                            Vector3 dir = Vector3.forward;
                            if (ev.PlayerId >= 0 && ev.PlayerId < MatchSimState.PlayerCount)
                            {
                                var v = state.Players[ev.PlayerId].Velocity;
                                if (v.SqrMagnitude > 0.1f) dir = new Vector3(v.X, 0f, v.Z).normalized;
                            }
                            EmitTurfKickup(ev.Position.ToUnity(), -dir, 14, isWet);
                        }
                        break;
                    }

                    case MatchEventType.PostHit:
                    case MatchEventType.CrossbarHit:
                    {
                        // Photoreal broadcast: woodwork rattle is carried by physical ball rebound + metallic clang audio,
                        // never arcade welding sparks or gantry camera shake.
                        _isPowerTrail = false;
                        _isFinesseTrail = false;
                        break;
                    }

                    case MatchEventType.Goal:
                    {
                        // Photoreal broadcast: goal drama comes from net ripple, player celebration, and crowd roar,
                        // never arcade fireworks or TV gantry camera shake.
                        _isPowerTrail = false;
                        _isFinesseTrail = false;
                        break;
                    }

                    case MatchEventType.OutOfPlay:
                    case MatchEventType.Save:
                    {
                        _isPowerTrail = false;
                        _isFinesseTrail = false;
                        break;
                    }
                }
            }
        }

        private void UpdateBallEffects(in SimBall ball, bool isLiveShot, bool isWet, float dt)
        {
            Vector3 ballPos = _ballTransform != null ? _ballTransform.position : new Vector3(ball.Position.X, ball.Position.Y, ball.Position.Z);
            if (_trailProxy != null) _trailProxy.position = ballPos;

            float speed = ball.Velocity.Magnitude;
            float spin = ball.Spin.Magnitude;

            if (Time.time > _trailBoostUntil || speed < 14f)
            {
                _isPowerTrail = false;
                _isFinesseTrail = false;
            }

            if (_ballTrail != null)
            {
                // Broadcast photorealism: show subtle motion-blur air-streak ONLY on actual high-velocity shots
                // (never an arcade neon cone on routine ground passes).
                bool emitPower = _isPowerTrail && speed >= 22f;
                bool emitFinesse = !emitPower && _isFinesseTrail && speed >= 21f;
                bool emitShot = !emitPower && !emitFinesse && isLiveShot && speed >= 25f;

                bool shouldEmit = emitPower || emitFinesse || emitShot;
                _ballTrail.emitting = shouldEmit;
                if (emitPower)
                {
                    _ballTrail.time = 0.20f;
                    _ballTrail.startWidth = 0.16f;
                    _ballTrail.endWidth = 0.02f;
                    _ballTrail.colorGradient = _powerShotGrad;
                }
                else if (emitFinesse)
                {
                    _ballTrail.time = 0.26f;
                    _ballTrail.startWidth = 0.22f;
                    _ballTrail.endWidth = 0.02f;
                    _ballTrail.colorGradient = _finesseGrad;
                }
                else if (emitShot)
                {
                    _ballTrail.time = 0.20f;
                    _ballTrail.startWidth = 0.18f;
                    _ballTrail.endWidth = 0.02f;
                    _ballTrail.colorGradient = _normalShotGrad;
                }
            }

            // Wet pitch rooster-tail spray & bounce splash rings
            if (isWet && dt > 0f)
            {
                if (ball.Grounded && speed >= 8f && _waterSprayPs != null)
                {
                    _wetSprayAccum += Mathf.Lerp(14f, 68f, Mathf.InverseLerp(8f, 28f, speed)) * dt;
                    int count = Mathf.Min(6, Mathf.FloorToInt(_wetSprayAccum));
                    if (count > 0)
                    {
                        _wetSprayAccum -= count;
                        Vector3 back = -new Vector3(ball.Velocity.X, 0f, ball.Velocity.Z).normalized;
                        for (int k = 0; k < count; k++)
                        {
                            Vector3 vel = back * (speed * 0.22f) + Vector3.up * UnityEngine.Random.Range(1.2f, 2.8f) + UnityEngine.Random.insideUnitSphere * 0.8f;
                            var ep = new ParticleSystem.EmitParams
                            {
                                position = new Vector3(ballPos.x, 0.09f, ballPos.z),
                                velocity = vel,
                                startSize = UnityEngine.Random.Range(0.07f, 0.14f),
                                startLifetime = UnityEngine.Random.Range(0.22f, 0.38f),
                                startColor = new Color(0.84f, 0.92f, 0.98f, 0.65f),
                            };
                            _waterSprayPs.Emit(ep, 1);
                        }
                    }
                }

                if (_wasAirborne && ball.Grounded && _splashRingPs != null)
                {
                    var ep = new ParticleSystem.EmitParams
                    {
                        position = new Vector3(ballPos.x, 0.075f, ballPos.z),
                        velocity = Vector3.zero,
                        startSize = 0.55f,
                        startLifetime = 0.32f,
                        startColor = new Color(0.86f, 0.94f, 1f, 0.65f),
                    };
                    _splashRingPs.Emit(ep, 1);
                    EmitWaterBurst(new Vector3(ballPos.x, 0.09f, ballPos.z), 8);
                }
            }
            _wasAirborne = !ball.Grounded && ball.Position.Y > 0.28f;
        }

        private void UpdatePlayerTurfAndWetEffects(MatchSimState state, bool isWet, float dt)
        {
            if (dt <= 0f) return;
            float now = Time.time;

            for (int i = 0; i < MatchSimState.PlayerCount; i++)
            {
                ref readonly var sp = ref state.Players[i];
                if (sp.SentOff) continue;

                Vector3 vel = new Vector3(sp.Velocity.X, 0f, sp.Velocity.Z);
                float speed = vel.magnitude;
                Vector3 pos = new Vector3(sp.Position.X, 0.07f, sp.Position.Z);

                if (sp.ActionState == SimPlayerActionState.Sliding && now - _lastSlideDivotTime[i] >= 0.075f)
                {
                    _lastSlideDivotTime[i] = now;
                    Vector3 back = speed > 0.2f ? -vel / speed : Vector3.back;
                    EmitTurfKickup(pos, back, 5, isWet);
                }
                else if (sp.Sprinting && speed > 4.8f)
                {
                    Vector3 dir = vel / speed;
                    if (_prevPlayerDir[i].sqrMagnitude > 0.5f && Vector3.Dot(_prevPlayerDir[i], dir) < 0.72f && now - _lastCutBurstTime[i] > 0.28f)
                    {
                        _lastCutBurstTime[i] = now;
                        EmitTurfKickup(pos, -dir, 4, isWet);
                    }
                    else if (isWet && now - _lastCutBurstTime[i] > 0.14f)
                    {
                        _lastCutBurstTime[i] = now;
                        EmitWaterBurst(pos, 2);
                    }
                    _prevPlayerDir[i] = dir;
                }
                else if (speed > 0.5f)
                {
                    _prevPlayerDir[i] = vel / speed;
                }
            }
        }

        private void EmitTurfKickup(Vector3 pos, Vector3 backDir, int count, bool isWet)
        {
            if (_turfDivotPs != null)
            {
                Vector3 b = backDir.sqrMagnitude > 0.01f ? backDir.normalized : Vector3.back;
                for (int i = 0; i < count; i++)
                {
                    bool blade = (i & 1) == 0;
                    Vector3 vel = b * UnityEngine.Random.Range(1.8f, 4.6f)
                                  + Vector3.up * UnityEngine.Random.Range(1.4f, 3.6f)
                                  + UnityEngine.Random.insideUnitSphere * 1.1f;
                    vel.y = Mathf.Max(0.8f, vel.y);
                    var ep = new ParticleSystem.EmitParams
                    {
                        position = new Vector3(pos.x, 0.08f, pos.z) + UnityEngine.Random.insideUnitSphere * 0.12f,
                        velocity = vel,
                        startSize = UnityEngine.Random.Range(0.05f, 0.11f),
                        startLifetime = UnityEngine.Random.Range(0.28f, 0.52f),
                        startColor = blade
                            ? new Color(0.24f, 0.48f, 0.16f, 0.90f)
                            : new Color(0.32f, 0.24f, 0.14f, 0.85f),
                    };
                    _turfDivotPs.Emit(ep, 1);
                }
            }
            if (isWet) EmitWaterBurst(pos, Mathf.Max(2, count / 2));
        }

        private void EmitWaterBurst(Vector3 pos, int count)
        {
            if (_waterSprayPs == null) return;
            for (int i = 0; i < count; i++)
            {
                Vector3 vel = new Vector3(UnityEngine.Random.Range(-1.8f, 1.8f), UnityEngine.Random.Range(1.2f, 3.2f), UnityEngine.Random.Range(-1.8f, 1.8f));
                var ep = new ParticleSystem.EmitParams
                {
                    position = new Vector3(pos.x, 0.09f, pos.z),
                    velocity = vel,
                    startSize = UnityEngine.Random.Range(0.06f, 0.13f),
                    startLifetime = UnityEngine.Random.Range(0.20f, 0.36f),
                    startColor = new Color(0.84f, 0.93f, 1f, 0.65f),
                };
                _waterSprayPs.Emit(ep, 1);
            }
        }

        // ------------------------------------------------------------------ Upgraded Player Ground Ring

        private int ComputeNextSwitchCandidate(SinglePlayerMatchSession session)
        {
            if (session == null || _mc.AiVsAi) return -1;
            int controlled = session.ControlledId;
            if (controlled < 0) return -1;
            var s = session.Sim.State;
            var team = session.HumanTeam;
            if (s.PossessionTeam == team && s.Owner == controlled) return -1;

            int first = MatchSim.FirstId(team);
            int best = -1;
            float bestD2 = float.MaxValue;
            SimVec3 bp = s.Ball.Position;
            for (int id = first; id < first + MatchSetup.PlayersPerTeam; id++)
            {
                if (id == controlled || s.Players[id].SentOff) continue;
                var p = s.Players[id].Position;
                float dx = p.X - bp.X, dz = p.Z - bp.Z;
                float d2 = dx * dx + dz * dz;
                if (d2 < bestD2) { bestD2 = d2; best = id; }
            }
            return best;
        }

        private void UpdatePlayerGroundRings(MatchSimState state, int controlledId, int nextSwitchId)
        {
            if (!_legacyMarkerSearched)
            {
                _legacyMarkerSearched = true;
                var legacy = GameObject.Find("ControlledMarker");
                if (legacy != null) _legacyMarkerRenderer = legacy.GetComponent<Renderer>();
            }
            if (_legacyMarkerRenderer != null && _legacyMarkerRenderer.enabled)
                _legacyMarkerRenderer.enabled = false;

            Transform controlledT = (controlledId >= 0 && _playerLookup != null) ? _playerLookup(controlledId) : null;
            bool inGoalCelebration = state.Phase == SimMatchPhase.Stoppage
                && state.PendingRestart == RestartType.KickOff && state.Tick > 60;
            bool showControlled = controlledT != null && controlledT.gameObject.activeInHierarchy && !inGoalCelebration;
            SetRingActive(showControlled);

            if (showControlled && _playerRingRoot != null)
            {
                ref readonly var sp = ref state.Players[controlledId];
                Vector3 pos = controlledT.position;
                _playerRingRoot.transform.position = new Vector3(pos.x, 0.095f, pos.z);
                _playerRingRoot.transform.rotation = Quaternion.Euler(0f, sp.Facing * Mathf.Rad2Deg, 0f);

                float stamina = Mathf.Clamp01(sp.Stamina);
                if (Mathf.Abs(stamina - _lastStaminaFill) > 0.015f)
                {
                    _lastStaminaFill = stamina;
                    RebuildStaminaArc(_staminaArcMesh, stamina);
                }

                Color arcCol = sp.Sprinting
                    ? Color.Lerp(new Color(0.20f, 0.95f, 1f, 0.95f), new Color(1f, 0.85f, 0.2f, 0.95f), 0.5f + 0.5f * Mathf.Sin(Time.unscaledTime * 14f))
                    : (stamina < 0.25f ? new Color(1f, 0.28f, 0.24f, 0.92f) : Color.Lerp(new Color(1f, 0.78f, 0.16f, 0.90f), new Color(0.24f, 0.95f, 0.52f, 0.90f), stamina));
                _staminaArcMat.color = arcCol;
            }

            Transform switchT = (nextSwitchId >= 0 && _playerLookup != null) ? _playerLookup(nextSwitchId) : null;
            bool showSwitch = switchT != null && switchT.gameObject.activeInHierarchy && showControlled;
            if (_switchRingGo != null)
            {
                _switchRingGo.SetActive(showSwitch);
                if (showSwitch)
                {
                    Vector3 spPos = switchT.position;
                    _switchRingGo.transform.position = new Vector3(spPos.x, 0.092f, spPos.z);
                    float yawDeg = state.Players[nextSwitchId].Facing * Mathf.Rad2Deg;
                    _switchRingGo.transform.rotation = Quaternion.Euler(0f, yawDeg, 0f);
                }
            }
        }

        private void SetRingActive(bool active)
        {
            if (_playerRingRoot != null && _playerRingRoot.activeSelf != active)
                _playerRingRoot.SetActive(active);
            if (!active && _switchRingGo != null && _switchRingGo.activeSelf)
                _switchRingGo.SetActive(false);
        }

        private void HideMatchVisuals()
        {
            if (_ballTrail != null) _ballTrail.emitting = false;
            SetRingActive(false);
        }

        // ------------------------------------------------------------------ Setup / Build

        private void BuildVfxHierarchy()
        {
            _built = true;
            _softDotTex = BuildSoftDotTexture(32);
            _ringTex = BuildRingTexture(32);

            var spriteShader = Shader.Find("Sprites/Default") ?? Shader.Find("Universal Render Pipeline/Unlit");
            var particlesTemplate = Resources.Load<Material>("OpenFootball/ShaderKeep/KeepParticlesUnlit");
            _alphaParticleMat = particlesTemplate != null ? new Material(particlesTemplate) : new Material(spriteShader);
            _alphaParticleMat.name = "VfxAlphaParticle";
            if (_alphaParticleMat.HasProperty("_BaseMap")) _alphaParticleMat.SetTexture("_BaseMap", _softDotTex);
            if (_alphaParticleMat.HasProperty("_MainTex")) _alphaParticleMat.SetTexture("_MainTex", _softDotTex);

            var addTemplate = Resources.Load<Material>("OpenFootball/ShaderKeep/KeepUnlitAdditive");
            _additiveParticleMat = addTemplate != null ? new Material(addTemplate) : new Material(spriteShader);
            _additiveParticleMat.name = "VfxAdditiveParticle";
            if (_additiveParticleMat.HasProperty("_BaseMap")) _additiveParticleMat.SetTexture("_BaseMap", _softDotTex);
            if (_additiveParticleMat.HasProperty("_MainTex")) _additiveParticleMat.SetTexture("_MainTex", _softDotTex);

            _ringParticleMat = particlesTemplate != null ? new Material(particlesTemplate) : new Material(spriteShader);
            _ringParticleMat.name = "VfxRingParticle";
            if (_ringParticleMat.HasProperty("_BaseMap")) _ringParticleMat.SetTexture("_BaseMap", _ringTex);
            if (_ringParticleMat.HasProperty("_MainTex")) _ringParticleMat.SetTexture("_MainTex", _ringTex);

            BuildBallTrail();
            _turfDivotPs = CreateParticleSystem("Vfx_TurfDivots", _alphaParticleMat, 180, 0.7f, ParticleSystemRenderMode.Billboard);
            _waterSprayPs = CreateParticleSystem("Vfx_WaterSpray", _alphaParticleMat, 160, 0.85f, ParticleSystemRenderMode.Billboard);
            _splashRingPs = CreateParticleSystem("Vfx_SplashRings", _ringParticleMat, 40, 0f, ParticleSystemRenderMode.HorizontalBillboard);
            ConfigureSplashRingGrowth(_splashRingPs);

            BuildGroundRings(spriteShader);
        }

        private void BuildBallTrail()
        {
            var go = new GameObject("Vfx_BallTrail");
            go.transform.SetParent(transform, false);
            _trailProxy = go.transform;
            _ballTrail = go.AddComponent<TrailRenderer>();
            _ballTrail.emitting = false;
            _ballTrail.time = 0.22f;
            _ballTrail.minVertexDistance = 0.08f;
            _ballTrail.numCornerVertices = 2;
            _ballTrail.numCapVertices = 2;
            _ballTrail.shadowCastingMode = ShadowCastingMode.Off;
            _ballTrail.receiveShadows = false;
            _ballTrail.alignment = LineAlignment.View;

            var shader = Shader.Find("Sprites/Default") ?? Shader.Find("Universal Render Pipeline/Unlit");
            _trailMat = new Material(shader) { name = "BallTrailMat" };
            _trailMat.renderQueue = 3080;
            _ballTrail.sharedMaterial = _trailMat;

            _normalShotGrad = new Gradient();
            _normalShotGrad.SetKeys(
                new[] { new GradientColorKey(new Color(0.96f, 0.97f, 0.98f), 0f), new GradientColorKey(new Color(0.88f, 0.90f, 0.92f), 1f) },
                new[] { new GradientAlphaKey(0.24f, 0f), new GradientAlphaKey(0f, 1f) });

            _finesseGrad = new Gradient();
            _finesseGrad.SetKeys(
                new[] { new GradientColorKey(new Color(0.95f, 0.96f, 0.95f), 0f), new GradientColorKey(new Color(0.88f, 0.89f, 0.88f), 1f) },
                new[] { new GradientAlphaKey(0.28f, 0f), new GradientAlphaKey(0f, 1f) });

            _powerShotGrad = new Gradient();
            _powerShotGrad.SetKeys(
                new[] { new GradientColorKey(new Color(0.98f, 0.98f, 0.99f), 0f), new GradientColorKey(new Color(0.92f, 0.93f, 0.94f), 0.55f), new GradientColorKey(new Color(0.86f, 0.88f, 0.90f), 1f) },
                new[] { new GradientAlphaKey(0.36f, 0f), new GradientAlphaKey(0.18f, 0.5f), new GradientAlphaKey(0f, 1f) });

            _ballTrail.colorGradient = _normalShotGrad;
        }

        private ParticleSystem CreateParticleSystem(string goName, Material mat, int maxParticles, float gravity, ParticleSystemRenderMode renderMode)
        {
            var go = new GameObject(goName);
            go.transform.SetParent(transform, false);
            var ps = go.AddComponent<ParticleSystem>();
            var main = ps.main;
            main.playOnAwake = false;
            main.loop = false;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.maxParticles = maxParticles;
            main.gravityModifier = gravity;
            main.startSpeed = 0f;
            var emission = ps.emission;
            emission.enabled = false;
            var colLife = ps.colorOverLifetime;
            colLife.enabled = true;
            var g = new Gradient();
            g.SetKeys(
                new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(0f, 1f) });
            colLife.color = g;
            var psr = ps.GetComponent<ParticleSystemRenderer>();
            psr.sharedMaterial = mat;
            psr.renderMode = renderMode;
            if (renderMode == ParticleSystemRenderMode.Stretch)
            {
                psr.velocityScale = 0.06f;
                psr.lengthScale = 1.4f;
            }
            psr.shadowCastingMode = ShadowCastingMode.Off;
            psr.receiveShadows = false;
            _ownedPs.Add(ps);
            return ps;
        }

        private static void ConfigureSplashRingGrowth(ParticleSystem ps)
        {
            var sol = ps.sizeOverLifetime;
            sol.enabled = true;
            sol.size = new ParticleSystem.MinMaxCurve(1f, new AnimationCurve(
                new Keyframe(0f, 0.25f),
                new Keyframe(1f, 1.55f)));
        }

        private void BuildGroundRings(Shader spriteShader)
        {
            _playerRingRoot = new GameObject("Vfx_ControlledRing");
            _playerRingRoot.transform.SetParent(transform, false);

            // Inner segmented ring + forward directional arrow wedge
            _controlledRingMesh = BuildDirectionalRingMesh(0.39f, 0.50f, 48, includeChevron: true);
            _controlledRingMat = new Material(spriteShader) { name = "ControlledRingMat", color = new Color(1f, 0.86f, 0.14f, 0.94f) };
            _controlledRingMat.renderQueue = 3105;
            var innerGo = new GameObject("DirectionalRing");
            innerGo.transform.SetParent(_playerRingRoot.transform, false);
            innerGo.AddComponent<MeshFilter>().sharedMesh = _controlledRingMesh;
            var imr = innerGo.AddComponent<MeshRenderer>();
            imr.sharedMaterial = _controlledRingMat;
            imr.shadowCastingMode = ShadowCastingMode.Off;
            imr.receiveShadows = false;

            // Outer stamina/sprint arc
            _staminaArcMesh = new Mesh { name = "StaminaArc" };
            RebuildStaminaArc(_staminaArcMesh, 1f);
            _staminaArcMat = new Material(spriteShader) { name = "StaminaArcMat", color = new Color(0.24f, 0.95f, 0.52f, 0.90f) };
            _staminaArcMat.renderQueue = 3106;
            var arcGo = new GameObject("StaminaArc");
            arcGo.transform.SetParent(_playerRingRoot.transform, false);
            arcGo.AddComponent<MeshFilter>().sharedMesh = _staminaArcMesh;
            var amr = arcGo.AddComponent<MeshRenderer>();
            amr.sharedMaterial = _staminaArcMat;
            amr.shadowCastingMode = ShadowCastingMode.Off;
            amr.receiveShadows = false;

            // Next-player switch chevron indicator
            _switchRingMesh = BuildDirectionalRingMesh(0.38f, 0.46f, 24, includeChevron: true, dashArc: true);
            _switchRingMat = new Material(spriteShader) { name = "NextSwitchRingMat", color = new Color(0.86f, 0.94f, 1f, 0.45f) };
            _switchRingMat.renderQueue = 3102;
            _switchRingGo = new GameObject("Vfx_NextSwitchRing");
            _switchRingGo.transform.SetParent(transform, false);
            _switchRingGo.AddComponent<MeshFilter>().sharedMesh = _switchRingMesh;
            var smr = _switchRingGo.AddComponent<MeshRenderer>();
            smr.sharedMaterial = _switchRingMat;
            smr.shadowCastingMode = ShadowCastingMode.Off;
            smr.receiveShadows = false;

            SetRingActive(false);
        }

        private static Mesh BuildDirectionalRingMesh(float rIn, float rOut, int segments, bool includeChevron, bool dashArc = false)
        {
            var verts = new List<Vector3>(segments * 2 + 8);
            var tris = new List<int>(segments * 6 + 12);

            for (int i = 0; i < segments; i++)
            {
                if (dashArc && (i & 1) == 1) continue;
                float a0 = i * Mathf.PI * 2f / segments;
                float a1 = (i + 1) * Mathf.PI * 2f / segments;
                // Small clean break around the rear arc on controlled ring for EA FC style
                if (!dashArc && i >= segments * 3 / 8 && i <= segments * 5 / 8 && (i % 2 == 1)) continue;

                int idx = verts.Count;
                Vector3 d0 = new Vector3(Mathf.Sin(a0), 0f, Mathf.Cos(a0));
                Vector3 d1 = new Vector3(Mathf.Sin(a1), 0f, Mathf.Cos(a1));
                verts.Add(d0 * rOut); verts.Add(d0 * rIn);
                verts.Add(d1 * rOut); verts.Add(d1 * rIn);
                tris.Add(idx + 0); tris.Add(idx + 2); tris.Add(idx + 1);
                tris.Add(idx + 1); tris.Add(idx + 2); tris.Add(idx + 3);
            }

            if (includeChevron)
            {
                int idx = verts.Count;
                float tipZ = rOut + 0.24f;
                float baseZ = rOut + 0.03f;
                float halfW = 0.16f;
                verts.Add(new Vector3(0f, 0f, tipZ));
                verts.Add(new Vector3(-halfW, 0f, baseZ));
                verts.Add(new Vector3(halfW, 0f, baseZ));
                tris.Add(idx); tris.Add(idx + 2); tris.Add(idx + 1);
            }

            var mesh = new Mesh { name = dashArc ? "NextSwitchRing" : "ControlledRing" };
            mesh.SetVertices(verts);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }

        private static void RebuildStaminaArc(Mesh mesh, float fill01)
        {
            fill01 = Mathf.Clamp(fill01, 0.02f, 1f);
            const int maxSeg = 32;
            int seg = Mathf.Max(1, Mathf.RoundToInt(maxSeg * fill01));
            float spanRad = Mathf.PI * 1.4f * fill01; // 252 deg sweeping arc
            float startRad = -Mathf.PI * 0.7f;
            const float rIn = 0.54f, rOut = 0.60f;

            var verts = new Vector3[(seg + 1) * 2];
            var tris = new int[seg * 6];
            for (int i = 0; i <= seg; i++)
            {
                float a = startRad + spanRad * (i / (float)seg);
                var d = new Vector3(Mathf.Sin(a), 0f, Mathf.Cos(a));
                verts[i * 2] = d * rOut;
                verts[i * 2 + 1] = d * rIn;
            }
            for (int i = 0; i < seg; i++)
            {
                int k = i * 2;
                tris[i * 6 + 0] = k; tris[i * 6 + 1] = k + 2; tris[i * 6 + 2] = k + 1;
                tris[i * 6 + 3] = k + 1; tris[i * 6 + 4] = k + 2; tris[i * 6 + 5] = k + 3;
            }
            mesh.Clear();
            mesh.vertices = verts;
            mesh.triangles = tris;
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
        }

        private static Texture2D BuildSoftDotTexture(int size)
        {
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, true) { name = "VfxSoftDot", wrapMode = TextureWrapMode.Clamp };
            var px = new Color[size * size];
            float c = (size - 1) * 0.5f;
            for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                float r = Mathf.Sqrt((x - c) * (x - c) + (y - c) * (y - c)) / c;
                float a = Mathf.Clamp01(1f - r);
                a = a * a;
                px[y * size + x] = new Color(1f, 1f, 1f, a);
            }
            tex.SetPixels(px);
            tex.Apply(true, true);
            return tex;
        }

        private static Texture2D BuildRingTexture(int size)
        {
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, true) { name = "VfxRing", wrapMode = TextureWrapMode.Clamp };
            var px = new Color[size * size];
            float c = (size - 1) * 0.5f;
            for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                float r = Mathf.Sqrt((x - c) * (x - c) + (y - c) * (y - c)) / c;
                float a = Mathf.Exp(-Mathf.Pow((r - 0.72f) / 0.14f, 2f)) * Mathf.Clamp01(1f - r);
                px[y * size + x] = new Color(1f, 1f, 1f, a);
            }
            tex.SetPixels(px);
            tex.Apply(true, true);
            return tex;
        }

        private void OnDestroy()
        {
            if (_legacyMarkerRenderer != null) _legacyMarkerRenderer.enabled = true;
            foreach (var o in new UnityEngine.Object[]
            {
                _softDotTex, _ringTex, _alphaParticleMat, _additiveParticleMat, _ringParticleMat, _trailMat,
                _controlledRingMesh, _staminaArcMesh, _switchRingMesh, _controlledRingMat, _staminaArcMat, _switchRingMat
            })
                if (o != null) Destroy(o);
        }
    }
}
