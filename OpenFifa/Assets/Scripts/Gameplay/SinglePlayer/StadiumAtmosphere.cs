using System;
using OpenFifa.Core;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace OpenFifa.Gameplay.SinglePlayer
{
    /// <summary>
    /// Coordinates stadium atmosphere for 11v11 single-player and local-multiplayer matches:
    /// - Procedural Sky Dome (<c>OpenFifa/SkyDome</c> with <c>KeepSkyDome</c> build template);
    /// - Selectable <see cref="StadiumTimeOfDay"/> (<c>Daylight</c>, <c>Dusk</c>, <c>Night</c>) synced across
    ///   <see cref="BroadcastLighting"/>, <see cref="ProceduralStadium"/> floodlights/cones, and active <see cref="WeatherSystem"/>;
    /// - Runtime Global Volume + dynamic Bokeh Depth of Field (enabled smoothly during goal camera, celebrations,
    ///   and replays; disabled during normal broadcast play and close-up portrait stills);
    /// - Club color / nameplate sync to corner flags and stadium LED boards, plus clean touchline official styling.
    /// </summary>
    [DefaultExecutionOrder(220)]
    public sealed class StadiumAtmosphere : MonoBehaviour
    {
        public const string TimeOfDayPrefKey = "stadium.timeOfDay";
        public const string AltTimeOfDayPrefKey = "match.timeOfDay";
        public const string SkyDomeKeepResource = "OpenFootball/ShaderKeep/KeepSkyDome";

        private SinglePlayerMatchController _mc;
        private SinglePlayerCamera _cam;
        private Camera _unityCam;
        private ProceduralStadium _stadium;
        private PitchBuilder _pitchBuilder;
        private WeatherSystem _weatherSystem;
        private MatchReplayDirector _replayDirector;
        private Light _sun;

        private GameObject _skyDomeGo;
        private Mesh _skyDomeMesh;
        private Material _skyDomeMat;

        private Volume _baseVolume;
        private Volume _runtimeVolume;
        private VolumeProfile _runtimeProfile;
        private DepthOfField _dof;
        private Bloom _bloom;
        private ColorAdjustments _colorAdj;
        private WhiteBalance _whiteBal;
        private float _dofBlend;
        private float _goalCelevUntil = -10f;

        private StadiumTimeOfDay _timeOfDay = StadiumTimeOfDay.Daylight;
        private int _lastClubHash;
        private AssistantRefereeFlag _assistantFlag;
        private bool _assistantPolished;
        private Material _assistantShirtMat;
        private Renderer[] _assistantRenderers;
        private float _nextFindCheck;

        public StadiumTimeOfDay TimeOfDay => _timeOfDay;
        public bool IsSkyDomeActive => _skyDomeGo != null && _skyDomeGo.activeInHierarchy;

        private static readonly int ZenithColorId = Shader.PropertyToID("_ZenithColor");
        private static readonly int MidSkyColorId = Shader.PropertyToID("_MidSkyColor");
        private static readonly int HorizonColorId = Shader.PropertyToID("_HorizonColor");
        private static readonly int GroundColorId = Shader.PropertyToID("_GroundColor");
        private static readonly int SunDirId = Shader.PropertyToID("_SunDir");
        private static readonly int SunColorId = Shader.PropertyToID("_SunColor");
        private static readonly int SunParamsId = Shader.PropertyToID("_SunParams");
        private static readonly int CloudColorId = Shader.PropertyToID("_CloudColor");
        private static readonly int CloudShadeColorId = Shader.PropertyToID("_CloudShadeColor");
        private static readonly int CloudParamsId = Shader.PropertyToID("_CloudParams");
        private static readonly int AtmosphereParamsId = Shader.PropertyToID("_AtmosphereParams");
        private static readonly int StadiumGlowColorId = Shader.PropertyToID("_StadiumGlowColor");

        private void Awake()
        {
            _mc = GetComponent<SinglePlayerMatchController>() ?? FindFirstObjectByType<SinglePlayerMatchController>();
            _timeOfDay = ResolveInitialTimeOfDay();
            BuildSkyDome();
            EnsureVolumes();
        }

        private void Start()
        {
            RefreshSceneReferences();
            ApplyTimeOfDay(_timeOfDay);
            SyncClubPresentation();
        }

        public static StadiumTimeOfDay ResolveInitialTimeOfDay()
        {
            try
            {
                var args = Environment.GetCommandLineArgs();
                for (int i = 0; i < args.Length - 1; i++)
                {
                    if (string.Equals(args[i], "-spTimeOfDay", StringComparison.OrdinalIgnoreCase)
                        && TryParseTimeOfDay(args[i + 1], out var parsed))
                        return parsed;
                }
            }
            catch (Exception) { /* ignore CLI error in restricted runtimes */ }

            if (PlayerPrefs.HasKey(TimeOfDayPrefKey))
                return (StadiumTimeOfDay)Mathf.Clamp(PlayerPrefs.GetInt(TimeOfDayPrefKey, 0), 0, 2);
            if (PlayerPrefs.HasKey(AltTimeOfDayPrefKey))
                return (StadiumTimeOfDay)Mathf.Clamp(PlayerPrefs.GetInt(AltTimeOfDayPrefKey, 0), 0, 2);
            return StadiumTimeOfDay.Daylight;
        }

        public static bool TryParseTimeOfDay(string raw, out StadiumTimeOfDay tod)
        {
            switch ((raw ?? string.Empty).Trim().ToLowerInvariant())
            {
                case "day":
                case "daylight":
                case "0":
                    tod = StadiumTimeOfDay.Daylight;
                    return true;
                case "dusk":
                case "sunset":
                case "evening":
                case "1":
                    tod = StadiumTimeOfDay.Dusk;
                    return true;
                case "night":
                case "2":
                    tod = StadiumTimeOfDay.Night;
                    return true;
                default:
                    tod = StadiumTimeOfDay.Daylight;
                    return false;
            }
        }

        public void SetTimeOfDay(StadiumTimeOfDay tod, bool persist = false)
        {
            if (persist)
            {
                PlayerPrefs.SetInt(TimeOfDayPrefKey, (int)tod);
                PlayerPrefs.Save();
            }
            ApplyTimeOfDay(tod);
        }

        public void CycleTimeOfDay()
        {
            var next = (StadiumTimeOfDay)(((int)_timeOfDay + 1) % 3);
            SetTimeOfDay(next, persist: true);
        }

        private void RefreshSceneReferences()
        {
            if (_mc == null) _mc = FindFirstObjectByType<SinglePlayerMatchController>();
            if (_cam == null) _cam = _mc != null && _mc.BroadcastCamera != null ? _mc.BroadcastCamera : FindFirstObjectByType<SinglePlayerCamera>();
            if (_unityCam == null) _unityCam = _cam != null ? _cam.GetComponent<Camera>() : Camera.main;
            if (_stadium == null) _stadium = FindFirstObjectByType<ProceduralStadium>();
            if (_pitchBuilder == null) _pitchBuilder = FindFirstObjectByType<PitchBuilder>();
            if (_weatherSystem == null) _weatherSystem = (_mc != null && _mc.WeatherVisuals != null) ? _mc.WeatherVisuals : FindFirstObjectByType<WeatherSystem>();
            if (_replayDirector == null) _replayDirector = GetComponent<MatchReplayDirector>() ?? FindFirstObjectByType<MatchReplayDirector>();
            if (_assistantFlag == null) _assistantFlag = FindFirstObjectByType<AssistantRefereeFlag>();

            if (_sun == null)
            {
                foreach (var l in FindObjectsByType<Light>(FindObjectsSortMode.None))
                {
                    if (l.type == LightType.Directional) { _sun = l; break; }
                }
            }
        }

        private void ApplyTimeOfDay(StadiumTimeOfDay tod)
        {
            _timeOfDay = tod;
            RefreshSceneReferences();

            var weather = _weatherSystem != null ? _weatherSystem.CurrentWeather : (_mc != null ? _mc.Weather : WeatherType.Clear);
            var weatherLook = MatchWeatherOption.LookFor(weather);
            var preset = BroadcastLighting.GetPreset(tod);

            if (_sun != null)
                BroadcastLighting.ConfigureSun(_sun, tod, weatherLook.SunScale, weatherLook.ShadowScale, rotateSun: true);
            BroadcastLighting.ApplyAmbient(tod, weatherLook.AmbientScale);

            if (_stadium != null)
                _stadium.SetTimeOfDay(tod);

            if (_unityCam != null)
            {
                Color clearCol = Color.Lerp(preset.SkyHorizonColor, new Color(0.42f, 0.45f, 0.50f), weatherLook.SkyGrey);
                _unityCam.backgroundColor = clearCol;
                var camData = _unityCam.GetComponent<UniversalAdditionalCameraData>();
                if (camData != null) camData.renderPostProcessing = true;
            }

            // Atmospheric stadium mist at night when weather fog isn't active
            if (weather == WeatherType.Clear)
            {
                if (tod == StadiumTimeOfDay.Night)
                {
                    RenderSettings.fog = true;
                    RenderSettings.fogMode = FogMode.ExponentialSquared;
                    RenderSettings.fogDensity = 0.0020f;
                    RenderSettings.fogColor = new Color(0.08f, 0.13f, 0.24f, 1f);
                }
                else if (tod == StadiumTimeOfDay.Dusk)
                {
                    RenderSettings.fog = true;
                    RenderSettings.fogMode = FogMode.ExponentialSquared;
                    RenderSettings.fogDensity = 0.0012f;
                    RenderSettings.fogColor = new Color(0.38f, 0.26f, 0.30f, 1f);
                }
                else
                {
                    RenderSettings.fog = true;
                    RenderSettings.fogMode = FogMode.ExponentialSquared;
                    RenderSettings.fogDensity = 0.00085f;
                    RenderSettings.fogColor = new Color(0.72f, 0.81f, 0.90f, 1f);
                }
            }

            UpdateSkyDomeMaterial(preset, weatherLook.SkyGrey);
            UpdateVolumeTimeOfDay(preset);
        }

        private void Update()
        {
            if (Time.unscaledTime >= _nextFindCheck)
            {
                _nextFindCheck = Time.unscaledTime + 0.5f;
                bool hadWeather = _weatherSystem != null;
                RefreshSceneReferences();
                if (!hadWeather && _weatherSystem != null) ApplyTimeOfDay(_timeOfDay);
            }

            // Optional keyboard shortcut (F7) to preview Daylight -> Dusk -> Night live
            var kb = UnityEngine.InputSystem.Keyboard.current;
            if (kb != null && kb.f7Key.wasPressedThisFrame)
                CycleTimeOfDay();

            SyncClubPresentation();
            TrackGoalCelebrationWindow();
            PolishAssistantReferee();
        }

        private void LateUpdate()
        {
            if (_unityCam == null) _unityCam = Camera.main;
            if (_skyDomeGo != null && _unityCam != null)
                _skyDomeGo.transform.position = _unityCam.transform.position;

            UpdateDepthOfField();
        }

        private void TrackGoalCelebrationWindow()
        {
            if (_mc == null || _mc.Session == null) return;
            var ev = _mc.Session.FrameEvents;
            for (int i = 0; i < ev.Count; i++)
            {
                if (ev[i].Type == MatchEventType.Goal)
                    _goalCelevUntil = Time.unscaledTime + 3.5f;
            }
        }

        private void SyncClubPresentation()
        {
            if (_mc == null) return;
            string homeName = _mc.HomeClub != null ? _mc.HomeClub.Name : "HOME";
            string awayName = _mc.AwayClub != null ? _mc.AwayClub.Name : "AWAY";
            string homeShort = _mc.HomeShort;
            string awayShort = _mc.AwayShort;
            Color hc = _mc.HomeColour;
            Color ac = _mc.AwayColour;

            int hash = (homeName?.GetHashCode() ?? 0) ^ ((awayName?.GetHashCode() ?? 0) * 397)
                       ^ ((homeShort?.GetHashCode() ?? 0) * 17) ^ ((awayShort?.GetHashCode() ?? 0) * 53)
                       ^ hc.GetHashCode() ^ (ac.GetHashCode() * 31) ^ (_mc.Started ? 1 : 0);
            if (hash == _lastClubHash) return;
            _lastClubHash = hash;

            if (_stadium != null)
            {
                _stadium.SetClubNames(homeName, awayName, homeShort, awayShort);
                _stadium.SetTeamColours(hc, ac);
            }
            if (_pitchBuilder != null)
            {
                _pitchBuilder.SetCornerFlagColors(hc, ac);
            }
        }

        /// <summary>
        /// Replaces the dark charcoal placeholder material on <see cref="AssistantRefereeFlag"/> with a high-vis official kit
        /// and keeps the idle placeholder out of close-up stills unless an offside flag is actively raised.
        /// </summary>
        private void PolishAssistantReferee()
        {
            if (_assistantFlag == null) return;

            if (!_assistantPolished)
            {
                _assistantPolished = true;
                _assistantRenderers = _assistantFlag.GetComponentsInChildren<Renderer>(true);
                var shader = Shader.Find("Universal Render Pipeline/Lit")
                             ?? Shader.Find("Sprites/Default")
                             ?? Shader.Find("Hidden/Internal-Colored");
                _assistantShirtMat = new Material(shader) { name = "AssistantOfficialHiVis" };
                Color refCol = new Color(0.84f, 0.88f, 0.20f, 1f);
                if (_assistantShirtMat.HasProperty("_BaseColor")) _assistantShirtMat.SetColor("_BaseColor", refCol);
                if (_assistantShirtMat.HasProperty("_Color")) _assistantShirtMat.SetColor("_Color", refCol);
                if (_assistantShirtMat.HasProperty("_Smoothness")) _assistantShirtMat.SetFloat("_Smoothness", 0.25f);

                for (int i = 0; i < _assistantRenderers.Length; i++)
                {
                    var r = _assistantRenderers[i];
                    if (r == null) continue;
                    if (r.name == "AssistantBody" || r.name == "Arm")
                        r.sharedMaterial = _assistantShirtMat;
                    r.shadowCastingMode = ShadowCastingMode.Off;
                }
            }

            if (_assistantRenderers == null) return;
            bool offsidePlaying = _mc != null && _mc.Offside != null && _mc.Offside.IsPlaying;
            bool activeFlag = _assistantFlag.IsRaised || offsidePlaying;
            bool hideForCloseup = !activeFlag && _cam != null &&
                                  (!_cam.enabled
                                   || _cam.CameraMode == SinglePlayerCamera.Mode.CloseUp
                                   || (_unityCam != null && Vector3.Distance(_unityCam.transform.position, _assistantFlag.transform.position) < 16f));

            bool shouldShow = !hideForCloseup;
            for (int i = 0; i < _assistantRenderers.Length; i++)
            {
                var r = _assistantRenderers[i];
                if (r != null && r.enabled != shouldShow)
                    r.enabled = shouldShow;
            }
        }

        // ------------------------------------------------------------------ Sky Dome

        private void BuildSkyDome()
        {
            var template = Resources.Load<Material>(SkyDomeKeepResource);
            if (template != null)
            {
                _skyDomeMat = new Material(template) { name = "StadiumSkyDomeMat" };
            }
            else
            {
                var shader = Shader.Find("OpenFifa/SkyDome") ?? Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Sprites/Default");
                _skyDomeMat = new Material(shader) { name = "StadiumSkyDomeMat" };
            }

            _skyDomeMesh = CreateSkySphereMesh(280f, 24, 16);
            _skyDomeGo = new GameObject("StadiumSkyDome");
            _skyDomeGo.transform.SetParent(transform, false);
            _skyDomeGo.AddComponent<MeshFilter>().sharedMesh = _skyDomeMesh;
            var mr = _skyDomeGo.AddComponent<MeshRenderer>();
            mr.sharedMaterial = _skyDomeMat;
            mr.shadowCastingMode = ShadowCastingMode.Off;
            mr.receiveShadows = false;
            mr.lightProbeUsage = LightProbeUsage.Off;
            mr.reflectionProbeUsage = ReflectionProbeUsage.Off;
        }

        private void UpdateSkyDomeMaterial(in StadiumLightingPreset preset, float skyGrey)
        {
            if (_skyDomeMat == null) return;
            Vector3 sunDir = -(Quaternion.Euler(preset.SunEuler) * Vector3.forward);
            if (sunDir.sqrMagnitude < 1e-4f) sunDir = new Vector3(0.5f, 0.5f, -0.3f);
            sunDir.Normalize();

            if (_skyDomeMat.HasProperty(ZenithColorId))
            {
                _skyDomeMat.SetColor(ZenithColorId, preset.SkyZenithColor);
                _skyDomeMat.SetColor(MidSkyColorId, preset.SkyMidColor);
                _skyDomeMat.SetColor(HorizonColorId, preset.SkyHorizonColor);
                _skyDomeMat.SetColor(GroundColorId, preset.SkyGroundColor);
                _skyDomeMat.SetVector(SunDirId, new Vector4(sunDir.x, sunDir.y, sunDir.z, 0f));
                _skyDomeMat.SetColor(SunColorId, preset.SkySunColor);
                _skyDomeMat.SetVector(SunParamsId, new Vector4(preset.SkySunDiscThreshold, preset.SkySunGlowPower, preset.SkySunGlowIntensity, preset.SkyMoonMode ? 1f : 0f));
                _skyDomeMat.SetColor(CloudColorId, preset.SkyCloudColor);
                _skyDomeMat.SetColor(CloudShadeColorId, preset.SkyCloudShadeColor);
                _skyDomeMat.SetVector(CloudParamsId, new Vector4(preset.SkyCloudCoverage, 0.80f, 0.010f, 1.35f));
                _skyDomeMat.SetVector(AtmosphereParamsId, new Vector4(preset.SkyHorizonPower, preset.SkyStarIntensity, preset.SkyStadiumGlow, Mathf.Clamp01(skyGrey)));
                _skyDomeMat.SetColor(StadiumGlowColorId, preset.SkyStadiumGlowColor);
            }
            else
            {
                Color fallback = Color.Lerp(preset.SkyHorizonColor, preset.SkyMidColor, 0.45f);
                if (_skyDomeMat.HasProperty("_BaseColor")) _skyDomeMat.SetColor("_BaseColor", fallback);
                if (_skyDomeMat.HasProperty("_Color")) _skyDomeMat.SetColor("_Color", fallback);
            }
        }

        private static Mesh CreateSkySphereMesh(float radius, int lonSegs, int latSegs)
        {
            int vertCount = (lonSegs + 1) * (latSegs + 1);
            var verts = new Vector3[vertCount];
            var uvs = new Vector2[vertCount];
            int idx = 0;
            for (int y = 0; y <= latSegs; y++)
            {
                float v = y / (float)latSegs;
                float phi = (v - 0.5f) * Mathf.PI;
                float cp = Mathf.Cos(phi);
                float sp = Mathf.Sin(phi);
                for (int x = 0; x <= lonSegs; x++)
                {
                    float u = x / (float)lonSegs;
                    float theta = u * Mathf.PI * 2f;
                    verts[idx] = new Vector3(Mathf.Cos(theta) * cp, sp, Mathf.Sin(theta) * cp) * radius;
                    uvs[idx] = new Vector2(u, v);
                    idx++;
                }
            }

            var tris = new int[lonSegs * latSegs * 6];
            int t = 0;
            for (int y = 0; y < latSegs; y++)
            {
                for (int x = 0; x < lonSegs; x++)
                {
                    int i0 = y * (lonSegs + 1) + x;
                    int i1 = i0 + 1;
                    int i2 = i0 + (lonSegs + 1);
                    int i3 = i2 + 1;
                    // Outward winding (shader uses Cull Front to render inside of dome)
                    tris[t++] = i0; tris[t++] = i2; tris[t++] = i1;
                    tris[t++] = i1; tris[t++] = i2; tris[t++] = i3;
                }
            }

            var mesh = new Mesh
            {
                name = "ProceduralSkyDome",
                vertices = verts,
                uv = uvs,
                triangles = tris,
            };
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }

        // ------------------------------------------------------------------ Volume & Depth of Field

        private void EnsureVolumes()
        {
            var existing = FindFirstObjectByType<Volume>();
            if (existing == null)
            {
                var baseGo = new GameObject("Global Volume (Runtime)");
                baseGo.transform.SetParent(transform, false);
                _baseVolume = baseGo.AddComponent<Volume>();
                _baseVolume.isGlobal = true;
                _baseVolume.priority = 0f;
                var profile = ScriptableObject.CreateInstance<VolumeProfile>();
                profile.name = "RuntimeSinglePlayerVolumeProfile";

                var tone = profile.Add<Tonemapping>(true);
                tone.mode.Override(TonemappingMode.ACES);

                var col = profile.Add<ColorAdjustments>(true);
                col.postExposure.Override(0.08f);
                col.contrast.Override(15f);
                col.saturation.Override(8f);

                var wb = profile.Add<WhiteBalance>(true);
                wb.temperature.Override(8f);

                var lgg = profile.Add<LiftGammaGain>(true);
                lgg.lift.Override(new Vector4(1f, 0.995f, 0.98f, 0.02f));
                lgg.gain.Override(new Vector4(1f, 0.995f, 0.985f, 0f));

                var vig = profile.Add<Vignette>(true);
                vig.intensity.Override(0.13f);
                vig.smoothness.Override(0.45f);

                var bloom = profile.Add<Bloom>(true);
                bloom.threshold.Override(1.05f);
                bloom.intensity.Override(0.40f);
                bloom.scatter.Override(0.62f);

                _baseVolume.sharedProfile = profile;
            }

            // Dedicated runtime override Volume (priority 10) so we never mutate the project .asset on disk
            var rtGo = new GameObject("AtmosphereVolumeOverride");
            rtGo.transform.SetParent(transform, false);
            _runtimeVolume = rtGo.AddComponent<Volume>();
            _runtimeVolume.isGlobal = true;
            _runtimeVolume.priority = 10f;
            _runtimeProfile = ScriptableObject.CreateInstance<VolumeProfile>();
            _runtimeProfile.name = "AtmosphereRuntimeOverrides";

            _colorAdj = _runtimeProfile.Add<ColorAdjustments>(false);
            _whiteBal = _runtimeProfile.Add<WhiteBalance>(false);
            _bloom = _runtimeProfile.Add<Bloom>(false);
            _dof = _runtimeProfile.Add<DepthOfField>(false);
            _dof.active = true;
            _dof.mode.Override(DepthOfFieldMode.Off);
            _dof.focusDistance.Override(12f);
            _dof.aperture.Override(4.5f);
            _dof.focalLength.Override(50f);
            _dof.bladeCount.Override(6);
            _dof.bladeCurvature.Override(1f);

            _runtimeVolume.sharedProfile = _runtimeProfile;
        }

        private void UpdateVolumeTimeOfDay(in StadiumLightingPreset preset)
        {
            if (_runtimeProfile == null) return;
            if (_colorAdj != null)
            {
                _colorAdj.active = true;
                _colorAdj.postExposure.Override(preset.ColorExposure);
                _colorAdj.contrast.Override(preset.ColorContrast);
                _colorAdj.saturation.Override(preset.ColorSaturation);
            }
            if (_whiteBal != null)
            {
                _whiteBal.active = true;
                _whiteBal.temperature.Override(preset.WhiteBalanceTemperature);
            }
            if (_bloom != null)
            {
                _bloom.active = true;
                _bloom.threshold.Override(1.05f);
                _bloom.intensity.Override(preset.BloomIntensity);
                _bloom.scatter.Override(0.62f);
            }
        }

        private void UpdateDepthOfField()
        {
            if (_dof == null) return;

            bool broadcastRunning = _cam != null && _cam.enabled && _cam.CameraMode == SinglePlayerCamera.Mode.Broadcast;
            bool isGoalCam = broadcastRunning && _cam.GoalCameraActive;
            bool isReplaying = _replayDirector != null && _replayDirector.IsReplaying;
            bool isCelebration = broadcastRunning && Time.unscaledTime < _goalCelevUntil;
            bool wantDof = isGoalCam || isReplaying || isCelebration;

            float dt = Time.unscaledDeltaTime;
            _dofBlend = Mathf.MoveTowards(_dofBlend, wantDof ? 1f : 0f, dt * 4.5f);

            if (!wantDof && _dofBlend <= 0.01f)
            {
                if (_dof.mode.value != DepthOfFieldMode.Off)
                    _dof.mode.Override(DepthOfFieldMode.Off);
                return;
            }

            Vector3 target = Vector3.zero;
            if (_mc != null && _mc.BallTransform != null)
                target = _mc.BallTransform.position;
            else if (_cam != null && _cam.Ball != null)
                target = _cam.Ball.position;

            float dist = _unityCam != null ? Vector3.Distance(_unityCam.transform.position, target) : 14f;
            float focalDist = Mathf.Clamp(dist, 4f, 65f);

            _dof.mode.Override(DepthOfFieldMode.Bokeh);
            _dof.focusDistance.Override(focalDist);
            // Smooth aperture opening from f/16 (sharp) -> f/4.4 (subtle cinematic bokeh)
            _dof.aperture.Override(Mathf.Lerp(16f, 4.4f, _dofBlend));
            _dof.focalLength.Override(52f);
        }

        private void OnDestroy()
        {
            if (_skyDomeMesh != null) Destroy(_skyDomeMesh);
            if (_skyDomeMat != null) Destroy(_skyDomeMat);
            if (_assistantShirtMat != null) Destroy(_assistantShirtMat);
            if (_runtimeProfile != null) Destroy(_runtimeProfile);
            if (_baseVolume != null && _baseVolume.sharedProfile != null)
                Destroy(_baseVolume.sharedProfile);
        }
    }
}
