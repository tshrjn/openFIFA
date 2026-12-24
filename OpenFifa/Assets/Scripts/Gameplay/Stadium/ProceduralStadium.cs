using System.Collections.Generic;
using OpenFifa.Core;
using UnityEngine;
using UnityEngine.Rendering;

namespace OpenFifa.Gameplay
{
    /// <summary>
    /// Procedural two-tier stadium built at runtime from <see cref="StadiumLayout"/>: four raked stands with crowd cards,
    /// lower-tier corner fills, cantilever roofs with lit undersides and edge lights, corner floodlight pylons with halos,
    /// a players' tunnel and dugouts on the near (camera) side, and an LED board ring beyond the run-off.
    /// No asset files: textures are generated, materials are shared URP Lit/Unlit (SRP-batcher friendly), and each
    /// stand is one mesh with a structure submesh plus one crowd submesh per bob phase group
    /// (<see cref="CrowdVariation.PhaseGroups"/>). Roughly 30 draw calls.
    /// Crowd de-tiling: rows are cut into 3-7 seat segments that each pick a texture variant, a start seat, a height
    /// scale, a lighting tilt and a bob phase group from a hash (<see cref="CrowdVariation"/>). LED boards are cut into
    /// segments starting on different ads, in two phase groups, and switch to a scrolling goal graphic on goals
    /// (<see cref="LedBoardSchedule"/>). No custom shader: all motion is material texture offsets, so it survives
    /// player builds and iOS Metal with the stock URP shaders.
    /// Call <see cref="SetExcitement"/> (0..1; reaching 1 counts as a goal) to make the crowd bounce,
    /// <see cref="SetTeamColours"/> when the clubs are known.
    /// </summary>
    public sealed class ProceduralStadium : MonoBehaviour
    {
        private static readonly int BaseMapId = Shader.PropertyToID("_BaseMap");
        private static readonly int MainTexId = Shader.PropertyToID("_MainTex");
        private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        private static readonly int ColorId = Shader.PropertyToID("_Color");

        public StadiumLayout Layout { get; private set; }
        public int TriangleCount { get; private set; }
        public int DrawCalls { get; private set; }

        /// <summary>
        /// Near-side furniture the broadcast camera looks past (dugouts, tunnel canopy): one renderer each, in the order
        /// of <see cref="NearSideOcclusion.Occluders"/>, so <see cref="NearSideOccluderCuller"/> can hide the piece that
        /// fills the bottom of the frame.
        /// </summary>
        public IReadOnlyList<Renderer> NearSideOccluders => _nearOccluders;
        private readonly List<Renderer> _nearOccluders = new List<Renderer>();
        public float Excitement => _target;

        private Material _structure, _roofMat, _lamp, _halo, _coneMat, _flagMat, _flashMat;
        private readonly Material[] _crowd = new Material[CrowdVariation.PhaseGroups];
        private readonly Material[] _led = new Material[LedBoardSchedule.PhaseGroups];
        private float _goalStart = -1000f;
        private Texture2D _palette, _crowdTex, _ledTex, _haloTex, _beamTex, _flashTex, _flagsTex;
        private readonly List<Mesh> _meshes = new List<Mesh>();
        private uint _seed;
        private float _target, _excitement;
        private Color _homeColor = new Color(0.75f, 0.1f, 0.15f), _awayColor = new Color(0.1f, 0.3f, 0.8f);
        private string _homeName, _awayName, _homeShort, _awayShort;
        private StadiumTimeOfDay _timeOfDay = StadiumTimeOfDay.Daylight;

        private Renderer _conesRenderer;
        private Mesh _flagsMesh;
        private Vector3[] _flagBaseVerts, _flagWorkVerts;
        private Vector3[] _flagOutDirs;
        private float[] _flagPhases;
        private ParticleSystem _flashPs;
        private float _flashAccum;
        private readonly List<Vector3> _flashSpots = new List<Vector3>(48);
        private readonly List<Light> _pylonFillLights = new List<Light>(4);

        /// <summary>Builds the stadium under <paramref name="parent"/> for the given pitch and club colours.</summary>
        public static ProceduralStadium Build(Transform parent, PitchSpec pitch, Color home, Color away)
            => Build(parent, pitch, home, away, null, 20261104u);

        public static ProceduralStadium Build(Transform parent, PitchSpec pitch, Color home, Color away, StadiumLayoutSpec spec, uint seed)
        {
            var go = new GameObject("Stadium (procedural)");
            if (parent != null) go.transform.SetParent(parent, false);
            var s = go.AddComponent<ProceduralStadium>();
            s.BuildInternal(StadiumLayout.Create(pitch, spec), home, away, seed);
            return s;
        }

        /// <summary>Crowd excitement 0 (calm, still) .. 1 (bouncing). Smoothed over ~0.4 s.</summary>
        public void SetExcitement(float excitement)
        {
            float e = Mathf.Clamp01(excitement);
            if (e >= 0.999f && _target < 0.999f) CelebrateGoal();
            _target = e;
        }

        /// <summary>Starts the LED goal graphic (also triggered when <see cref="SetExcitement"/> reaches 1).</summary>
        public void CelebrateGoal() => _goalStart = Time.unscaledTime;

        /// <summary>Repaints crowd shirts, seats, fascias and LED panels for new club colours.</summary>
        public void SetTeamColours(Color home, Color away)
        {
            _homeColor = home;
            _awayColor = away;
            StadiumTextures.FillPalette(_palette, home, away);
            StadiumTextures.FillCrowd(_crowdTex, home, away, _seed);
            StadiumTextures.FillLed(_ledTex, home, away, _homeName, _awayName, _homeShort, _awayShort);
            if (_flagsTex != null) StadiumTextures.FillCrowdFlagsAtlas(_flagsTex, home, away);
        }

        /// <summary>Sets Home and Away club names and canonical 3-letter short codes shown on perimeter LED ribbons.</summary>
        public void SetClubNames(string homeName, string awayName, string homeShort = null, string awayShort = null)
        {
            if (_homeName == homeName && _awayName == awayName && _homeShort == homeShort && _awayShort == awayShort) return;
            _homeName = homeName;
            _awayName = awayName;
            _homeShort = homeShort;
            _awayShort = awayShort;
            if (_ledTex != null) StadiumTextures.FillLed(_ledTex, _homeColor, _awayColor, _homeName, _awayName, _homeShort, _awayShort);
        }

        /// <summary>Adjusts stadium floodlights, halos, LED luminance, and volumetric light-cones for <paramref name="timeOfDay"/>.</summary>
        public void SetTimeOfDay(StadiumTimeOfDay timeOfDay)
        {
            _timeOfDay = timeOfDay;
            var preset = BroadcastLighting.GetPreset(timeOfDay);

            // Lamps & Halos
            float lampBoost = timeOfDay == StadiumTimeOfDay.Daylight ? 1.15f : (timeOfDay == StadiumTimeOfDay.Dusk ? 4.2f : 5.8f);
            Color lampCol = timeOfDay == StadiumTimeOfDay.Night
                ? new Color(0.92f, 0.96f, 1.0f) * lampBoost
                : new Color(1.0f, 0.97f, 0.88f) * lampBoost;
            if (_lamp != null) SetMap(_lamp, Texture2D.whiteTexture, lampCol);

            float haloAlpha = timeOfDay == StadiumTimeOfDay.Daylight ? 0.16f : (timeOfDay == StadiumTimeOfDay.Dusk ? 0.78f : 1.0f);
            if (_halo != null) SetMap(_halo, _haloTex, new Color(0.85f * haloAlpha, 0.86f * haloAlpha, 0.82f * haloAlpha, 1f));

            // Volumetric floodlight light-cones
            bool showCones = preset.VolumetricConeAlpha > 0.01f;
            if (_conesRenderer != null)
            {
                _conesRenderer.enabled = showCones;
                if (showCones && _coneMat != null)
                {
                    Color bc = preset.FloodlightBeamColor;
                    float a = preset.VolumetricConeAlpha;
                    SetMap(_coneMat, _beamTex, new Color(bc.r * a, bc.g * a, bc.b * a, a));
                }
            }

            // Corner stadium fill lights (non-shadow-casting so shadow atlas budget stays clean)
            for (int i = 0; i < _pylonFillLights.Count; i++)
            {
                var fl = _pylonFillLights[i];
                if (fl == null) continue;
                fl.enabled = preset.FloodlightStrength > 0.05f;
                fl.intensity = preset.FloodlightStrength * (timeOfDay == StadiumTimeOfDay.Night ? 180f : 90f);
                fl.color = timeOfDay == StadiumTimeOfDay.Night
                    ? new Color(0.90f, 0.95f, 1.0f)
                    : new Color(1.0f, 0.93f, 0.80f);
            }

            // LED brightness pops cleanly against Daylight, Dusk & Night stadium contrast
            float ledBoost = timeOfDay == StadiumTimeOfDay.Daylight ? 1.40f : (timeOfDay == StadiumTimeOfDay.Dusk ? 1.65f : 1.95f);
            for (int g = 0; g < _led.Length; g++)
                if (_led[g] != null) SetMap(_led[g], _ledTex, new Color(ledBoost, ledBoost, ledBoost));
        }

        private void Update()
        {
            // Real time: the crowd and the LED boards keep moving through presentation slow motion / freezes
            // (e.g. the offside sequence sets Time.timeScale), like a real stadium during a replay.
            _excitement = Mathf.MoveTowards(_excitement, _target, Time.unscaledDeltaTime * 2.5f);
            float t = Time.unscaledTime;
            int texH = _crowdTex != null ? _crowdTex.height : 1024;
            for (int g = 0; g < _crowd.Length; g++)
            {
                CrowdVariation.CardOffset(_excitement, t, g, texH, out float du, out float dv);
                SetOffset(_crowd[g], du, dv);
            }
            for (int g = 0; g < _led.Length; g++)
            {
                LedBoardSchedule.Offset(t, t - _goalStart, g, out float lu, out float lv);
                SetOffset(_led[g], lu, lv);
            }
            UpdateCrowdFlags(t);
            UpdateFlashbulbs(t, Time.unscaledDeltaTime);
        }

        private void UpdateCrowdFlags(float t)
        {
            if (_flagsMesh == null || _flagBaseVerts == null || _flagWorkVerts == null) return;
            float amp = Mathf.Lerp(0.14f, 0.42f, _excitement);
            float speed = Mathf.Lerp(3.2f, 6.8f, _excitement);
            int flagCount = _flagPhases.Length;
            // Each flag has 4 base vertices (0: bottom-left, 1: bottom-right, 2: top-right, 3: top-left) x 2 faces = 8 verts
            for (int f = 0; f < flagCount; f++)
            {
                int b = f * 8;
                float ph = _flagPhases[f];
                Vector3 outDir = _flagOutDirs[f];
                float swayTop = Mathf.Sin(t * speed + ph) * amp;
                float swayCorner = Mathf.Cos(t * (speed * 0.83f) + ph * 1.3f) * (amp * 0.7f);
                float bob = Mathf.Abs(Mathf.Sin(t * (speed * 0.55f) + ph)) * (0.28f * _excitement);

                for (int k = 0; k < 4; k++)
                {
                    Vector3 v = _flagBaseVerts[b + k];
                    bool top = k == 2 || k == 3;
                    bool right = k == 1 || k == 2;
                    if (top) v += outDir * swayTop + Vector3.up * bob;
                    if (right) v += outDir * swayCorner;
                    if (!top && k == 1) v += Vector3.up * (bob * 0.5f);
                    _flagWorkVerts[b + k] = v;
                    _flagWorkVerts[b + 4 + k] = v;
                }
            }
            _flagsMesh.vertices = _flagWorkVerts;
        }

        private void UpdateFlashbulbs(float t, float dt)
        {
            if (_flashPs == null || _flashSpots.Count == 0 || dt <= 0f) return;
            bool goalActive = LedBoardSchedule.GoalActive(t - _goalStart);
            float rate = goalActive ? 52f : (_excitement > 0.7f ? Mathf.Lerp(16f, 44f, (_excitement - 0.7f) / 0.3f) : 0f);
            if (rate <= 0f) return;

            _flashAccum += rate * dt;
            int emitCount = Mathf.Min(12, Mathf.FloorToInt(_flashAccum));
            if (emitCount <= 0) return;
            _flashAccum -= emitCount;

            for (int i = 0; i < emitCount; i++)
            {
                Vector3 baseSpot = _flashSpots[Random.Range(0, _flashSpots.Count)];
                Vector3 pos = transform.TransformPoint(baseSpot + new Vector3(Random.Range(-1.8f, 1.8f), Random.Range(-0.8f, 1.4f), Random.Range(-1.8f, 1.8f)));
                var ep = new ParticleSystem.EmitParams
                {
                    position = pos,
                    velocity = Vector3.zero,
                    startSize = Random.Range(0.55f, 1.15f),
                    startLifetime = Random.Range(0.08f, 0.16f),
                    startColor = new Color(0.95f, 0.98f, 1.0f, 1f),
                };
                _flashPs.Emit(ep, 1);
            }
        }

        private static void SetOffset(Material m, float du, float dv)
        {
            if (m == null) return;
            var o = new Vector2(du, dv);
            if (m.HasProperty(BaseMapId)) m.SetTextureOffset(BaseMapId, o);
            else if (m.HasProperty(MainTexId)) m.SetTextureOffset(MainTexId, o);
        }

        private void OnDestroy()
        {
            foreach (var m in _meshes) if (m != null) Destroy(m);
            foreach (var o in new Object[] { _structure, _roofMat, _lamp, _halo, _coneMat, _flagMat, _flashMat, _palette, _crowdTex, _ledTex, _haloTex, _beamTex, _flashTex, _flagsTex })
                if (o != null) Destroy(o);
            foreach (var m in _crowd) if (m != null) Destroy(m);
            foreach (var m in _led) if (m != null) Destroy(m);
        }

        // ------------------------------------------------------------------ materials

        private static Shader LitShader() =>
            Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard") ?? Shader.Find("Sprites/Default");

        /// <summary>URP Unlit; a player build only has it if some asset references it (else Sprites/Default, always included).</summary>
        private static Shader UnlitShader() =>
            Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Sprites/Default");

        private static void SetMap(Material m, Texture t, Color c)
        {
            if (m.HasProperty(BaseMapId)) m.SetTexture(BaseMapId, t);
            if (m.HasProperty(MainTexId)) m.SetTexture(MainTexId, t);
            if (m.HasProperty(BaseColorId)) m.SetColor(BaseColorId, c);
            if (m.HasProperty(ColorId)) m.SetColor(ColorId, c);
        }

        private static Material Lit(string name, Texture t, float smoothness, float metallic = 0f, bool matte = true)
        {
            var m = new Material(LitShader()) { name = name };
            SetMap(m, t, Color.white);
            if (m.HasProperty("_Smoothness")) m.SetFloat("_Smoothness", smoothness);
            if (m.HasProperty("_Metallic")) m.SetFloat("_Metallic", metallic);
            if (matte)
            {
                if (m.HasProperty("_SpecularHighlights")) m.SetFloat("_SpecularHighlights", 0f);
                if (m.HasProperty("_EnvironmentReflections")) m.SetFloat("_EnvironmentReflections", 0f);
                m.EnableKeyword("_SPECULARHIGHLIGHTS_OFF");
                m.EnableKeyword("_ENVIRONMENTREFLECTIONS_OFF");
            }
            else
            {
                if (m.HasProperty("_SpecularHighlights")) m.SetFloat("_SpecularHighlights", 1f);
                if (m.HasProperty("_EnvironmentReflections")) m.SetFloat("_EnvironmentReflections", 1f);
                m.DisableKeyword("_SPECULARHIGHLIGHTS_OFF");
                m.DisableKeyword("_ENVIRONMENTREFLECTIONS_OFF");
            }
            return m;
        }

        private static Material Unlit(string name, Texture t, Color c)
        {
            var m = new Material(UnlitShader()) { name = name };
            SetMap(m, t, c);
            return m;
        }

        /// <summary>Additive glow (URP Unlit, transparent, One One, no z-write, double sided); alpha-blended on the Sprites fallback.</summary>
        private static Material Additive(string name, Texture t, Color c)
        {
            var template = Resources.Load<Material>("OpenFootball/ShaderKeep/KeepUnlitAdditive");
            Material m;
            if (template != null)
            {
                m = new Material(template) { name = name };
                SetMap(m, t, c);
                return m;
            }
            m = Unlit(name, t, c);
            if (m.HasProperty("_Surface"))
            {
                m.SetFloat("_Surface", 1f);
                m.SetFloat("_Blend", 2f);
                m.SetFloat("_SrcBlend", (float)BlendMode.One);
                m.SetFloat("_DstBlend", (float)BlendMode.One);
                if (m.HasProperty("_SrcBlendAlpha")) m.SetFloat("_SrcBlendAlpha", (float)BlendMode.One);
                if (m.HasProperty("_DstBlendAlpha")) m.SetFloat("_DstBlendAlpha", (float)BlendMode.One);
                m.SetFloat("_ZWrite", 0f);
                if (m.HasProperty("_Cull")) m.SetFloat("_Cull", (float)CullMode.Off);
                m.SetOverrideTag("RenderType", "Transparent");
                m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
                m.renderQueue = (int)RenderQueue.Transparent;
            }
            return m;
        }

        // ------------------------------------------------------------------ build

        private StadiumMeshBuffer _misc, _roof, _lamps, _halos, _cones;
        private readonly List<StadiumMeshBuffer> _nearParts = new List<StadiumMeshBuffer>();
        private readonly List<string> _nearNames = new List<string>();
        private StadiumMeshBuffer[] _ledBufs;

        private void BuildInternal(StadiumLayout layout, Color home, Color away, uint seed)
        {
            Layout = layout;
            _seed = seed;
            _palette = StadiumTextures.NewPalette();
            _crowdTex = StadiumTextures.NewCrowd();
            _ledTex = StadiumTextures.NewLed();
            _haloTex = StadiumTextures.NewHalo();
            _beamTex = StadiumTextures.NewLightBeam();
            _flashTex = StadiumTextures.NewFlash();
            _flagsTex = StadiumTextures.NewCrowdFlagsAtlas();
            SetTeamColours(home, away);

            _structure = Lit("Stadium Structure", _palette, 0.24f, metallic: 0.08f, matte: false);
            _roofMat = Lit("Stadium Roof", _palette, 0.38f, metallic: 0.22f, matte: false);
            for (int g = 0; g < _crowd.Length; g++) _crowd[g] = Lit("Stadium Crowd " + g, _crowdTex, 0f, matte: true);
            for (int g = 0; g < _led.Length; g++) _led[g] = Unlit("Stadium LED " + g, _ledTex, new Color(1.40f, 1.40f, 1.40f));
            _lamp = Unlit("Stadium Lamps", Texture2D.whiteTexture, new Color(5f, 4.85f, 4.4f));
            _halo = Additive("Stadium Halo", _haloTex, new Color(0.85f, 0.82f, 0.75f, 1f));
            _coneMat = Additive("Stadium Volumetric Cones", _beamTex, new Color(0.85f, 0.92f, 1f, 0.75f));
            _flagMat = Lit("Stadium Crowd Flags", _flagsTex, 0.05f);
            _flashMat = Additive("Stadium Crowd Flashes", _flashTex, Color.white);

            _misc = new StadiumMeshBuffer();
            _roof = new StadiumMeshBuffer();
            _ledBufs = new StadiumMeshBuffer[_led.Length];
            for (int g = 0; g < _ledBufs.Length; g++) _ledBufs[g] = new StadiumMeshBuffer();
            _lamps = new StadiumMeshBuffer();
            _halos = new StadiumMeshBuffer();
            _cones = new StadiumMeshBuffer();

            for (int s = 0; s < 4; s++) BuildStand((StandSide)s);
            BuildCorners();
            BuildBoards();
            BuildNearSideFurniture();
            BuildPylons();
            BuildApron();
            BuildCrowdFlags();
            BuildFlashbulbs();

            Emit("Roofs", ShadowCastingMode.Off, true, (_roof, _roofMat));
            Emit("Stadium Misc", ShadowCastingMode.Off, true, (_misc, _structure));
            for (int i = 0; i < _nearParts.Count; i++)
            {
                if (_nearParts[i] == null) continue; // replaced by hyperreal dugout prefab already added to _nearOccluders
                var go = Emit(_nearNames[i], ShadowCastingMode.Off, true, (_nearParts[i], _structure));
                _nearOccluders.Add(go != null ? go.GetComponent<Renderer>() : null);
            }
            BuildPitchsideBroadcastCameras();
            var ledParts = new (StadiumMeshBuffer, Material)[_led.Length];
            for (int g = 0; g < _led.Length; g++) ledParts[g] = (_ledBufs[g], _led[g]);
            Emit("LED Boards", ShadowCastingMode.Off, false, ledParts);
            Emit("Lamps", ShadowCastingMode.Off, false, (_lamps, _lamp));
            Emit("Light Halos", ShadowCastingMode.Off, false, (_halos, _halo));

            var conesGo = Emit("FloodlightCones", ShadowCastingMode.Off, false, (_cones, _coneMat));
            if (conesGo != null)
            {
                _conesRenderer = conesGo.GetComponent<Renderer>();
                _conesRenderer.enabled = false;
            }
            SetTimeOfDay(StadiumTimeOfDay.Daylight);
        }

        private GameObject Emit(string name, ShadowCastingMode shadows, bool receive, params (StadiumMeshBuffer buf, Material mat)[] parts)
        {
            var bufs = new List<StadiumMeshBuffer>();
            var mats = new List<Material>();
            foreach (var p in parts)
            {
                if (p.buf.TriangleCount == 0) continue;
                bufs.Add(p.buf);
                mats.Add(p.mat);
                TriangleCount += p.buf.TriangleCount;
            }
            if (bufs.Count == 0) return null;
            var mesh = StadiumMeshBuffer.Combine(name, bufs.ToArray());
            _meshes.Add(mesh);
            var go = new GameObject(name);
            go.transform.SetParent(transform, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var r = go.AddComponent<MeshRenderer>();
            r.sharedMaterials = mats.ToArray();
            r.shadowCastingMode = shadows;
            r.receiveShadows = receive;
            r.lightProbeUsage = LightProbeUsage.Off;
            r.reflectionProbeUsage = ReflectionProbeUsage.Off;
            DrawCalls += bufs.Count;
            return go;
        }

        private Vector3 W(StandSide s, float d, float a, float h)
        {
            var p = Layout.ToWorld(s, d, a, h);
            return new Vector3(p.X, p.Y, p.Z);
        }

        private static Vector3 Out(StandSide s)
        {
            StadiumLayout.Outward(s, out float x, out float z);
            return new Vector3(x, 0f, z);
        }

        private static Vector3 Alg(StandSide s)
        {
            StadiumLayout.Along(s, out float x, out float z);
            return new Vector3(x, 0f, z);
        }

        private static Vector2 C(StadiumCell c) => StadiumTextures.CellUv(c);

        // Face helpers in stand-local coordinates.
        private void FaceD(StadiumMeshBuffer b, StandSide s, float d, float a0, float a1, float h0, float h1, bool facePitch, Vector2 uv)
            => b.Quad(W(s, d, a0, h0), W(s, d, a1, h0), W(s, d, a1, h1), W(s, d, a0, h1), facePitch ? -Out(s) : Out(s), uv);

        private void FaceH(StadiumMeshBuffer b, StandSide s, float h, float d0, float d1, float a0, float a1, bool up, Vector2 uv)
            => b.Quad(W(s, d0, a0, h), W(s, d1, a0, h), W(s, d1, a1, h), W(s, d0, a1, h), up ? Vector3.up : Vector3.down, uv);

        /// <summary>Cap face in the (d, h) plane at along-position a, facing +along or -along. Bottom edge may slope.</summary>
        private void FaceA(StadiumMeshBuffer b, StandSide s, float a, float d0, float d1, float hb0, float hb1, float ht0, float ht1, bool positive, Vector2 uv)
            => b.Quad(W(s, d0, a, hb0), W(s, d1, a, hb1), W(s, d1, a, ht1), W(s, d0, a, ht0), positive ? Alg(s) : -Alg(s), uv);

        private void Box(StadiumMeshBuffer b, StandSide s, float d0, float d1, float a0, float a1, float h0, float h1, Vector2 uv,
            bool front = true, bool back = true, bool top = true, bool bottom = false, bool ends = true)
        {
            if (front) FaceD(b, s, d0, a0, a1, h0, h1, true, uv);
            if (back) FaceD(b, s, d1, a0, a1, h0, h1, false, uv);
            if (top) FaceH(b, s, h1, d0, d1, a0, a1, true, uv);
            if (bottom) FaceH(b, s, h0, d0, d1, a0, a1, false, uv);
            if (ends)
            {
                FaceA(b, s, a0, d0, d1, h0, h0, h1, h1, false, uv);
                FaceA(b, s, a1, d0, d1, h0, h0, h1, h1, true, uv);
            }
        }

        private static StadiumMeshBuffer[] NewCrowdBuffers()
        {
            var b = new StadiumMeshBuffer[CrowdVariation.PhaseGroups];
            for (int i = 0; i < b.Length; i++) b[i] = new StadiumMeshBuffer();
            return b;
        }

        /// <summary>
        /// A row of crowd cards along the tread from <paramref name="left"/> to <paramref name="right"/> (as seen from the
        /// pitch), cut into hashed segments (<see cref="CrowdVariation.SegmentAt"/>). Each card stands on the tread and
        /// leans back 0.12 m along <paramref name="outward"/>.
        /// </summary>
        private static void CardLine(StadiumMeshBuffer[] groups, Vector3 left, Vector3 right, Vector3 outward, int band, uint rowKey)
        {
            Vector3 span = right - left;
            float len = span.magnitude;
            if (len < 0.2f) return;
            Vector3 dir = span / len;
            float sw = StadiumTextures.SeatWidth;
            float pos = 0f;
            for (int i = 0; pos < len - 0.05f && i < 4096; i++)
            {
                var seg = CrowdVariation.SegmentAt(rowKey, i);
                float l = Mathf.Min(seg.Seats * sw, len - pos);
                Vector3 b0 = left + dir * pos, b1 = left + dir * (pos + l);
                Vector3 up = outward * 0.12f + Vector3.up * (StadiumTextures.CrowdCardHeight * seg.HeightScale);
                CrowdVariation.RowV(band, seg.Variant, out float v0, out float v1);
                float u0 = seg.StartSeat / (float)CrowdVariation.SeatsPerStrip;
                float u1 = u0 + l / (sw * CrowdVariation.SeatsPerStrip);
                // Normal tilted sideways a little per segment: the sun and ambient light vary block to block.
                var n = (-outward * 0.55f + Vector3.up * 0.85f + dir * (0.22f * seg.Shade)).normalized;
                groups[seg.Group].Quad(b0, b1, b1 + up, b0 + up, n,
                    new Vector2(u0, v0), new Vector2(u1, v0), new Vector2(u1, v1), new Vector2(u0, v1));
                pos += l;
            }
        }

        /// <summary>
        /// LED strip along a board or fascia from along-position <paramref name="aLeft"/> to <paramref name="aRight"/>
        /// (left as seen from the pitch), cut into segments of 2-4 ads that each start on a hashed ad and belong to a
        /// hashed scroll phase group. Maps the ad row of the texture (v 0.5..1).
        /// </summary>
        private void LedLine(System.Func<float, Vector3> bottom, System.Func<float, Vector3> top, float aLeft, float aRight,
            Vector3 normal, int board)
        {
            float len = Mathf.Abs(aRight - aLeft), sign = Mathf.Sign(aRight - aLeft);
            float pos = 0f;
            for (int i = 0; pos < len - 0.05f && i < 1024; i++)
            {
                var seg = LedBoardSchedule.SegmentAt(_seed, board, i);
                float l = Mathf.Min(seg.Ads * LedBoardSchedule.AdMetres, len - pos);
                float a0 = aLeft + sign * pos, a1 = aLeft + sign * (pos + l);
                float u0 = seg.StartAd / (float)LedBoardSchedule.AdCount;
                float u1 = u0 + l / (LedBoardSchedule.AdMetres * LedBoardSchedule.AdCount);
                _ledBufs[seg.Group].Quad(bottom(a0), bottom(a1), top(a1), top(a0), normal,
                    new Vector2(u0, 0.5f), new Vector2(u1, 0.5f), new Vector2(u1, 1f), new Vector2(u0, 1f));
                pos += l;
            }
        }

        /// <summary>Splits [a0, a1] around aisle centres (and returns the solid pieces).</summary>
        private List<(float, float)> Pieces(float a0, float a1, List<float> aisles)
        {
            var list = new List<(float, float)>();
            float half = Layout.Spec.AisleWidth * 0.5f;
            float start = a0;
            foreach (var c in aisles)
            {
                if (c - half <= start || c + half >= a1) continue;
                list.Add((start, c - half));
                start = c + half;
            }
            if (a1 - start > 0.4f) list.Add((start, a1));
            return list;
        }

        private void Rows(StadiumMeshBuffer st, StadiumMeshBuffer[] crowd, StandSide s, StadiumTier t, int tier,
            float a0, float a1, List<float> aisles, bool firstRiser)
        {
            var conc = C(StadiumCell.Concrete);
            var tread = C(StadiumCell.Tread);
            for (int i = 0; i < t.Rows; i++)
            {
                float h = t.TreadHeight(i);
                FaceH(st, s, h, t.RowFront(i), t.RowBack(i), a0, a1, true, tread);
                if (i > 0 || firstRiser)
                {
                    float hPrev = i > 0 ? t.TreadHeight(i - 1) : 0f;
                    FaceD(st, s, t.RowFront(i), a0, a1, hPrev, h, true, conc);
                }
                int band = StadiumCrowd.BandFor(s, i + tier * 31);
                float d = t.RowFront(i) + 0.28f;
                int piece = 0;
                // Viewed from the pitch, +along runs right-to-left in the (outward, up, along) frame: start at p1.
                foreach (var (p0, p1) in Pieces(a0, a1, aisles))
                    CardLine(crowd, W(s, d, p1, h), W(s, d, p0, h), Out(s), band,
                        CrowdVariation.RowKey(_seed, (int)s, tier, i * 64 + piece++));
            }
        }

        /// <summary>Stepped cap of a tier at along-position a (columns under each tread down to bottom(d)).</summary>
        private void TierCap(StadiumMeshBuffer st, StandSide s, StadiumTier t, float a, bool positive, System.Func<float, float> bottom)
        {
            var uv = C(StadiumCell.Wall);
            for (int i = 0; i < t.Rows; i++)
            {
                float d0 = t.RowFront(i), d1 = t.RowBack(i);
                FaceA(st, s, a, d0, d1, bottom(d0), bottom(d1), t.TreadHeight(i), t.TreadHeight(i), positive, uv);
            }
        }

        private void BuildStand(StandSide s)
        {
            var p = Layout.Profile(s);
            float E = Layout.HalfExtent(s);
            var st = new StadiumMeshBuffer();
            var crowd = NewCrowdBuffers();
            var aisles = Layout.AisleCentres(s);
            var wall = C(StadiumCell.Wall);
            var dark = C(StadiumCell.ConcreteDark);
            var fascia = C(s == StandSide.AwayEnd ? StadiumCell.FasciaAway : StadiumCell.Fascia);

            // Lower tier, split by the tunnel on the near side.
            var segs = new List<(float, float)>();
            if (s == StandSide.Near)
            {
                Layout.TunnelSpan(out float t0, out float t1);
                segs.Add((-E, t0));
                segs.Add((t1, E));
            }
            else segs.Add((-E, E));
            foreach (var (a0, a1) in segs)
            {
                Box(st, s, p.MinDepth, p.Lower.FrontDepth, a0, a1, 0f, p.Lower.FirstTreadHeight, fascia, back: false, ends: false);
                Rows(st, crowd, s, p.Lower, 0, a0, a1, aisles, false);
                // Concourse front wall behind the lower tier, under the upper-tier overhang.
                FaceD(st, s, p.Lower.BackDepth, a0, a1, p.Lower.TopHeight, p.SoffitHeight(p.Lower.BackDepth), true, dark);
                TierCap(st, s, p.Lower, a0, false, d => 0f);
                TierCap(st, s, p.Lower, a1, true, d => 0f);
                FaceA(st, s, a0, p.MinDepth, p.Lower.FrontDepth, 0f, 0f, p.Lower.FirstTreadHeight, p.Lower.FirstTreadHeight, false, wall);
                FaceA(st, s, a1, p.MinDepth, p.Lower.FrontDepth, 0f, 0f, p.Lower.FirstTreadHeight, p.Lower.FirstTreadHeight, true, wall);
            }
            if (s == StandSide.Near)
            {
                // Tunnel slot: floor, dark mouth at the back.
                Layout.TunnelSpan(out float t0, out float t1);
                FaceH(st, s, 0.02f, p.MinDepth, p.Lower.BackDepth, t0, t1, true, dark);
                FaceD(st, s, p.Lower.BackDepth, t0, t1, 0f, Layout.Spec.TunnelHeight, true, C(StadiumCell.Tunnel));
                FaceD(st, s, p.Lower.BackDepth, t0, t1, Layout.Spec.TunnelHeight, p.SoffitHeight(p.Lower.BackDepth), true, dark);
            }

            // Upper tier.
            var u = p.Upper;
            float uf = u.FrontDepth, pf = uf - p.FrontWallThickness;
            float soffitF = p.SoffitHeight(uf), parTop = p.UpperParapetTop;
            float ledBottom = parTop - 0.9f;
            FaceD(st, s, pf, -E, E, soffitF, ledBottom, true, fascia);
            // LED ribbon along the upper-tier fascia (left as seen from the pitch is +along).
            LedLine(a => W(s, pf - 0.01f, a, ledBottom), a => W(s, pf - 0.01f, a, parTop), E, -E, -Out(s), 4 + (int)s);
            FaceH(st, s, parTop, pf, uf, -E, E, true, wall);
            FaceD(st, s, uf, -E, E, u.FirstTreadHeight, parTop, false, wall);
            Rows(st, crowd, s, u, 1, -E, E, aisles, false);
            // Soffit (underside), slightly lit from the pitch side so it is not a black slab.
            var soffitN = (Vector3.down * 0.7f - Out(s) * 0.7f).normalized;
            st.Quad(W(s, pf, -E, soffitF), W(s, u.BackDepth, -E, p.SoffitHeight(u.BackDepth)),
                W(s, u.BackDepth, E, p.SoffitHeight(u.BackDepth)), W(s, pf, E, soffitF), soffitN, dark);
            if (p.PlatformDepth > 0f)
            {
                FaceH(st, s, u.TopHeight, u.BackDepth, p.BackDepth, -E, E, true, C(StadiumCell.Concrete));
                FaceH(st, s, p.SoffitHeight(p.BackDepth), u.BackDepth, p.BackDepth, -E, E, false, dark);
            }
            // Back wall: inner face under the roof, outer face to the street.
            FaceD(st, s, p.BackDepth, -E, E, u.TopHeight, p.RoofBackHeight, true, wall);
            FaceD(st, s, p.OuterDepth, -E, E, 0f, p.RoofBackHeight, false, C(StadiumCell.Concrete));
            // Gable ends.
            for (int k = 0; k < 2; k++)
            {
                float a = k == 0 ? -E : E;
                bool pos = k == 1;
                TierCap(st, s, u, a, pos, d => p.SoffitHeight(d));
                FaceA(st, s, a, pf, uf, soffitF, soffitF, parTop, parTop, pos, wall);
                FaceA(st, s, a, p.Lower.BackDepth, p.BackDepth, 0f, 0f, p.SoffitHeight(p.Lower.BackDepth), p.SoffitHeight(p.BackDepth), pos, wall);
                if (p.PlatformDepth > 0f)
                    FaceA(st, s, a, u.BackDepth, p.BackDepth, p.SoffitHeight(u.BackDepth), p.SoffitHeight(p.BackDepth), u.TopHeight, u.TopHeight, pos, wall);
                FaceA(st, s, a, p.BackDepth, p.OuterDepth, 0f, 0f, p.RoofBackHeight, p.RoofBackHeight, pos, C(StadiumCell.Concrete));
                // Concourse gable under the overhang between lower back and upper front.
                FaceA(st, s, a, Mathf.Min(pf, p.Lower.BackDepth), p.Lower.BackDepth, 0f, 0f, p.SoffitHeight(pf), p.SoffitHeight(p.Lower.BackDepth), pos, wall);
            }

            BuildRoof(s, p, E);

            EmitCrowded("Stand " + s, st, crowd);
        }

        /// <summary>One shadow-casting mesh: the structure submesh plus one crowd submesh per bob phase group.</summary>
        private void EmitCrowded(string name, StadiumMeshBuffer st, StadiumMeshBuffer[] crowd)
        {
            var parts = new StadiumMeshBuffer[1 + crowd.Length];
            var mats = new Material[1 + crowd.Length];
            parts[0] = st;
            mats[0] = _structure;
            for (int g = 0; g < crowd.Length; g++)
            {
                parts[1 + g] = crowd[g];
                mats[1 + g] = _crowd[g];
            }
            var mesh = StadiumMeshBuffer.Combine(name, parts);
            _meshes.Add(mesh);
            var go = new GameObject(name);
            go.transform.SetParent(transform, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var r = go.AddComponent<MeshRenderer>();
            r.sharedMaterials = mats;
            r.shadowCastingMode = ShadowCastingMode.On;
            r.lightProbeUsage = LightProbeUsage.Off;
            r.reflectionProbeUsage = ReflectionProbeUsage.Off;
            foreach (var b in parts) TriangleCount += b.TriangleCount;
            DrawCalls += parts.Length;
        }

        private void BuildRoof(StandSide s, StandProfile p, float E)
        {
            var b = _roof;
            float e = E + 0.5f;
            float df = p.RoofFrontDepth, db = p.OuterDepth + 0.3f;
            float hf = p.RoofFrontHeight, hb = p.RoofBackHeight;
            float th = p.RoofThickness;
            var top = Vector3.Cross(W(s, db, 0f, hb) - W(s, df, 0f, hf), Alg(s)).normalized;
            if (top.y < 0f) top = -top;
            b.Quad(W(s, df, -e, hf), W(s, db, -e, hb), W(s, db, e, hb), W(s, df, e, hf), top, C(StadiumCell.Roof));
            // Underside: normal tilted towards the pitch and up so the sun and ambient light it (reads as a lit soffit).
            var under = (-Out(s) * 0.8f + Vector3.up * 0.6f).normalized;
            b.Quad(W(s, df + 0.3f, -e, hf - th), W(s, db, -e, hb - th), W(s, db, e, hb - th), W(s, df + 0.3f, e, hf - th),
                Vector3.down, C(StadiumCell.RoofUnder), C(StadiumCell.RoofUnder), C(StadiumCell.RoofUnder), C(StadiumCell.RoofUnder));
            // Re-point the underside normals (the quad was wound to face down).
            for (int i = b.Normals.Count - 4; i < b.Normals.Count; i++) b.Normals[i] = under;
            // Fascia at the front edge.
            float fb = hf - p.RoofFasciaDepth;
            FaceD(b, s, df, -e, e, fb, hf, true, C(StadiumCell.White));
            FaceH(b, s, fb, df, df + 0.3f, -e, e, false, C(StadiumCell.ConcreteDark));
            FaceD(b, s, df + 0.3f, -e, e, fb, hf - th, false, C(StadiumCell.RoofUnder));
            for (int k = 0; k < 2; k++)
            {
                float a = k == 0 ? -e : e;
                FaceA(b, s, a, df, db, hf - th, hb - th, hf, hb, k == 1, C(StadiumCell.Roof));
                FaceA(b, s, a, df, df + 0.3f, fb, fb, hf, hf, k == 1, C(StadiumCell.White));
            }
            // Edge lights under the fascia, with halos.
            float spacing = Layout.Spec.RoofLampSpacing;
            int n = Mathf.Max(1, Mathf.FloorToInt(2f * E / spacing));
            for (int i = 0; i <= n; i++)
            {
                float a = -E + 2f * E * i / n;
                if (i == 0) a += 1.5f;
                if (i == n) a -= 1.5f;
                float d0 = df + 0.05f, d1 = df + 0.6f, h1 = fb, h0 = fb - 0.35f;
                FaceD(_lamps, s, d0, a - 0.8f, a + 0.8f, h0, h1, true, Vector2.zero);
                FaceH(_lamps, s, h0, d0, d1, a - 0.8f, a + 0.8f, false, Vector2.zero);
                Halo(W(s, d0 - 0.2f, a, h0 + 0.1f), -Out(s), Alg(s), 5.5f);
            }
        }

        /// <summary>Two crossed glow quads: one facing <paramref name="facing"/>, one tilted down 50 degrees.</summary>
        private void Halo(Vector3 c, Vector3 facing, Vector3 side, float size)
        {
            float r = size * 0.5f;
            var f = facing.normalized;
            var sd = side.normalized;
            var up = Vector3.Cross(f, sd).normalized;
            if (up.y < 0f) up = -up;
            Quad2(c, sd * r, up * r, f);
            var f2 = (f * Mathf.Cos(50f * Mathf.Deg2Rad) + Vector3.down * Mathf.Sin(50f * Mathf.Deg2Rad)).normalized;
            var up2 = Vector3.Cross(f2, sd).normalized;
            Quad2(c, sd * r, up2 * r, f2);
        }

        private void Quad2(Vector3 c, Vector3 rx, Vector3 ry, Vector3 n)
        {
            _halos.Quad(c - rx - ry, c + rx - ry, c + rx + ry, c - rx + ry, n,
                new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(1f, 1f), new Vector2(0f, 1f));
        }

        // ------------------------------------------------------------------ corners

        private void BuildCorners()
        {
            var st = new StadiumMeshBuffer();
            var crowd = NewCrowdBuffers();
            var t = Layout.SideStand.Lower;
            float setback = Layout.Spec.SideSetback;
            int segs = Mathf.Max(2, Layout.Spec.CornerSegments);
            for (int sx = -1; sx <= 1; sx += 2)
            for (int sz = -1; sz <= 1; sz += 2)
            {
                var cc = Layout.CornerCentre(sx, sz);
                var c = new Vector3(cc.X, 0f, cc.Z);
                Vector3 P(float r, float th, float h) => c + new Vector3(sx * Mathf.Cos(th) * r, h, sz * Mathf.Sin(th) * r);
                Vector3 Dir(float th) => new Vector3(sx * Mathf.Cos(th), 0f, sz * Mathf.Sin(th));
                int corner = (sx + 1) + (sz + 1) / 2;
                // Home end is -Z: bias the corner crowd to that end's colours.
                StandSide nearestEnd = sz < 0 ? StandSide.HomeEnd : StandSide.AwayEnd;
                for (int k = 0; k < segs; k++)
                {
                    float th0 = 0.5f * Mathf.PI * k / segs, th1 = 0.5f * Mathf.PI * (k + 1) / segs, tm = (th0 + th1) * 0.5f;
                    for (int i = 0; i < t.Rows; i++)
                    {
                        float r0 = t.RowFront(i) - setback, r1 = t.RowBack(i) - setback, h = t.TreadHeight(i);
                        st.Quad(P(r0, th0, h), P(r1, th0, h), P(r1, th1, h), P(r0, th1, h), Vector3.up, C(StadiumCell.Tread));
                        if (i > 0)
                            st.Quad(P(r0, th0, t.TreadHeight(i - 1)), P(r0, th1, t.TreadHeight(i - 1)), P(r0, th1, h), P(r0, th0, h), -Dir(tm), C(StadiumCell.Concrete));
                        float rc = r0 + 0.28f;
                        if (rc < 0.6f) continue;
                        int band = StadiumCrowd.BandFor(k < segs / 2 ? StandSide.Near : nearestEnd, i);
                        CardLine(crowd, P(rc, th0, h), P(rc, th1, h), Dir(tm), band,
                            CrowdVariation.RowKey(_seed, 8 + corner, k, i));
                    }
                    // Back wall of the corner fill: outer face and a parapet above the top row.
                    float rb = t.BackDepth - setback, top = t.TopHeight + 1.1f;
                    st.Quad(P(rb, th0, 0f), P(rb, th1, 0f), P(rb, th1, top), P(rb, th0, top), Dir(tm), C(StadiumCell.Concrete));
                    st.Quad(P(rb, th0, t.TopHeight), P(rb, th1, t.TopHeight), P(rb, th1, top), P(rb, th0, top), -Dir(tm), C(StadiumCell.Wall));
                    st.Quad(P(rb, th0, top), P(rb + 0.3f, th0, top), P(rb + 0.3f, th1, top), P(rb, th1, top), Vector3.up, C(StadiumCell.Wall));
                }
            }
            EmitCrowded("Corner Fills", st, crowd);
        }

        // ------------------------------------------------------------------ boards, dugouts, tunnel, pylons, apron

        private void BuildBoards()
        {
            var sp = Layout.Spec;
            float d = sp.BoardSetback, h = sp.BoardHeight, lean = h * Mathf.Tan(8f * Mathf.Deg2Rad), th = sp.BoardThickness;
            for (int si = 0; si < 4; si++)
            {
                var s = (StandSide)si;
                float e = (StadiumLayout.IsEnd(s) ? Layout.Pitch.HalfWidth : Layout.Pitch.HalfLength) + sp.BoardSetback;
                LedLine(a => W(s, d, a, 0f), a => W(s, d + lean, a, h), e, -e, -Out(s) + Vector3.up * 0.14f, si);
                var bk = C(StadiumCell.BoardBack);
                _misc.Quad(W(s, d + th, -e, 0f), W(s, d + th, e, 0f), W(s, d + th, e, h), W(s, d + th, -e, h), Out(s), bk);
                _misc.Quad(W(s, d + lean, -e, h), W(s, d + th, -e, h), W(s, d + th, e, h), W(s, d + lean, e, h), Vector3.up, bk);
            }
        }

        private void BuildNearSideFurniture()
        {
            var sp = Layout.Spec;
            var s = StandSide.Near;
            var glass = C(StadiumCell.Glass);
            var white = C(StadiumCell.White);
            float d0 = sp.DugoutFront, d1 = sp.DugoutFront + sp.DugoutDepth, hh = sp.DugoutHeight;
            // Each piece gets its own mesh (same material) so the broadcast camera can hide just the one in the way.
            int n = 0;
            foreach (var ac in Layout.DugoutCentres)
            {
                string dName = "Dugout " + n++;
                // Dugout_Pro opens along its local +Z: face it at the pitch (-Out) with its back wall on the procedural
                // dugout's back plane d1, at native scale (6 m mesh centred in the DugoutWidth slot).
                var proDugout = HyperrealAssetBinder.TryInstantiateDugout(
                    transform, dName, W(s, d1, ac, 0f), Quaternion.LookRotation(-Out(s), Vector3.up));
                if (proDugout != null)
                {
                    CountProp(proDugout);
                    _nearParts.Add(null);
                    _nearNames.Add(dName);
                    _nearOccluders.Add(proDugout.GetComponentInChildren<Renderer>());
                    continue;
                }
                var b = NearPart(dName);
                float a0 = ac - sp.DugoutWidth * 0.5f, a1 = ac + sp.DugoutWidth * 0.5f;
                Box(b, s, d1 - 0.12f, d1, a0, a1, 0f, hh, glass, front: true, back: true, top: false, ends: false);
                Box(b, s, d0 - 0.2f, d1, a0, a1, hh, hh + 0.15f, white, bottom: true);
                Box(b, s, d0, d1 - 0.12f, a0, a0 + 0.08f, 0f, hh, glass, top: false);
                Box(b, s, d0, d1 - 0.12f, a1 - 0.08f, a1, 0f, hh, glass, top: false);
                Box(b, s, d1 - 0.75f, d1 - 0.12f, a0 + 0.2f, a1 - 0.2f, 0f, 0.48f, C(StadiumCell.Bench), back: false);
                Box(b, s, d1 - 0.3f, d1 - 0.12f, a0 + 0.2f, a1 - 0.2f, 0.48f, 1.05f, C(StadiumCell.Bench), back: false, ends: false);
            }
            // Players' tunnel canopy from the stand front towards the pitch.
            Layout.TunnelSpan(out float t0, out float t1);
            var p = Layout.MainStand;
            float c0 = sp.DugoutFront + 0.3f, c1 = p.MinDepth, th = sp.TunnelHeight;
            var canopy = NearPart("Tunnel Canopy");
            Box(canopy, s, c0, c1, t0 - 0.15f, t1 + 0.15f, th, th + 0.15f, white, back: false, bottom: true);
            Box(canopy, s, c0, c1, t0 - 0.15f, t0, 0f, th, glass, back: false);
            Box(canopy, s, c0, c1, t1, t1 + 0.15f, 0f, th, glass, back: false);
            // The tunnel floor stays: it is flat and never in the way.
            FaceH(_misc, s, 0.015f, c0, c1, t0, t1, true, C(StadiumCell.ConcreteDark));
        }

        private void BuildPitchsideBroadcastCameras()
        {
            // One pitchside broadcast box-lens camera per end, behind the goal line to one side of the goal, panned
            // (yaw only) towards a point on the centre line in front of that goal.
            var sp = Layout.Spec;
            var ends = new[] { StandSide.HomeEnd, StandSide.AwayEnd };
            for (int i = 0; i < ends.Length; i++)
            {
                var end = ends[i];
                var camPos = W(end, sp.PitchsideCameraSetback, Layout.HalfExtent(end) * sp.PitchsideCameraLateralFraction, 0f);
                var dir = W(end, -sp.PitchsideCameraAimDistance, 0f, 0f) - camPos;
                dir.y = 0f;
                var rot = dir.sqrMagnitude > 1e-4f ? Quaternion.LookRotation(dir.normalized, Vector3.up) : Quaternion.identity;
                CountProp(HyperrealAssetBinder.TryInstantiateBroadcastCamera(transform, "BroadcastCamera_" + end, camPos, rot));
            }
        }

        /// <summary>Adds an instantiated hero prop's triangles and submeshes to the stadium budget diagnostics.</summary>
        private void CountProp(GameObject prop)
        {
            if (prop == null) return;
            foreach (var mf in prop.GetComponentsInChildren<MeshFilter>(true))
            {
                var m = mf.sharedMesh;
                if (m == null) continue;
                for (int sub = 0; sub < m.subMeshCount; sub++) TriangleCount += (int)(m.GetIndexCount(sub) / 3);
                DrawCalls += m.subMeshCount;
            }
        }

        private StadiumMeshBuffer NearPart(string name)
        {
            var b = new StadiumMeshBuffer();
            _nearParts.Add(b);
            _nearNames.Add(name);
            return b;
        }

        private void BuildPylons()
        {
            var sp = Layout.Spec;
            var steel = C(StadiumCell.Steel);
            var frame = C(StadiumCell.LampFrame);
            for (int sx = -1; sx <= 1; sx += 2)
            for (int sz = -1; sz <= 1; sz += 2)
            {
                var pb = Layout.PylonBase(sx, sz);
                var b = new Vector3(pb.X, 0f, pb.Z);
                float H = sp.PylonHeight;
                // Tapered square mast.
                float r0 = 1.1f, r1 = 0.55f;
                var corners = new[] { new Vector3(-1, 0, -1), new Vector3(1, 0, -1), new Vector3(1, 0, 1), new Vector3(-1, 0, 1) };
                for (int k = 0; k < 4; k++)
                {
                    var a = corners[k];
                    var c = corners[(k + 1) % 4];
                    var n = (a + c).normalized;
                    _misc.Quad(b + a * r0, b + c * r0, b + c * r1 + Vector3.up * H, b + a * r1 + Vector3.up * H, n, steel);
                }
                // Head frame facing the centre spot, tilted down.
                var head = b + Vector3.up * (H + 2.5f);
                var toCentre = new Vector3(-b.x, 0f, -b.z).normalized;
                var face = (toCentre * Mathf.Cos(22f * Mathf.Deg2Rad) + Vector3.down * Mathf.Sin(22f * Mathf.Deg2Rad)).normalized;
                var side = Vector3.Cross(Vector3.up, toCentre).normalized;
                var up = Vector3.Cross(face, side).normalized;
                if (up.y < 0f) up = -up;
                float hw = 5f, hhh = 3f, depth = 0.6f;
                Vector3 F(float x, float y, float z) => head + side * x + up * y - face * z;
                _misc.Quad(F(-hw, -hhh, depth), F(hw, -hhh, depth), F(hw, hhh, depth), F(-hw, hhh, depth), -face, frame);
                _misc.Quad(F(-hw, -hhh, 0f), F(hw, -hhh, 0f), F(hw, hhh, 0f), F(-hw, hhh, 0f), face, frame);
                _misc.Quad(F(-hw, hhh, 0f), F(hw, hhh, 0f), F(hw, hhh, depth), F(-hw, hhh, depth), up, frame);
                _misc.Quad(F(-hw, -hhh, 0f), F(hw, -hhh, 0f), F(hw, -hhh, depth), F(-hw, -hhh, depth), -up, frame);
                _misc.Quad(F(-hw, -hhh, 0f), F(-hw, hhh, 0f), F(-hw, hhh, depth), F(-hw, -hhh, depth), -side, frame);
                _misc.Quad(F(hw, -hhh, 0f), F(hw, hhh, 0f), F(hw, hhh, depth), F(hw, -hhh, depth), side, frame);
                // 5 x 3 lamp grid on the front.
                for (int ix = 0; ix < 5; ix++)
                for (int iy = 0; iy < 3; iy++)
                {
                    float x0 = -hw + 0.4f + ix * (2f * hw - 0.8f) / 5f, x1 = x0 + (2f * hw - 0.8f) / 5f - 0.35f;
                    float y0 = -hhh + 0.4f + iy * (2f * hhh - 0.8f) / 3f, y1 = y0 + (2f * hhh - 0.8f) / 3f - 0.35f;
                    _lamps.Quad(F(x0, y0, -0.02f), F(x1, y0, -0.02f), F(x1, y1, -0.02f), F(x0, y1, -0.02f), face, Vector2.zero);
                }
                Halo(head + face * 0.6f, face, side, 22f);
                BuildVolumetricCone(head + face * 0.6f, face, side, up);

                // Non-shadow-casting floodlight SpotLight for real specular sheen on wet turf & dusk/night players
                var flGo = new GameObject($"FloodlightSpot_{sx}_{sz}");
                flGo.transform.SetParent(transform, false);
                flGo.transform.position = head + face * 1.2f;
                flGo.transform.rotation = Quaternion.LookRotation(face, up);
                var fl = flGo.AddComponent<Light>();
                fl.type = LightType.Spot;
                fl.range = 160f;
                fl.spotAngle = 82f;
                fl.innerSpotAngle = 38f;
                fl.shadows = LightShadows.None;
                fl.enabled = false;
                _pylonFillLights.Add(fl);
            }
        }

        private void BuildVolumetricCone(Vector3 origin, Vector3 dir, Vector3 side, Vector3 up)
        {
            const float length = 62f;
            const float nearHalf = 4.2f;
            const float farHalf = 22.0f;
            Vector3 end = origin + dir * length;

            // 3 intersecting soft-faded light fan sheets around the cone axis -> reads softly from any angle
            float[] angles = { 0f, 60f, 120f };
            for (int i = 0; i < angles.Length; i++)
            {
                float rad = angles[i] * Mathf.Deg2Rad;
                Vector3 axis = (side * Mathf.Cos(rad) + up * Mathf.Sin(rad)).normalized;
                Vector3 n = Vector3.Cross(dir, axis).normalized;
                Vector3 a0 = origin - axis * nearHalf;
                Vector3 a1 = origin + axis * nearHalf;
                Vector3 b1 = end + axis * farHalf;
                Vector3 b0 = end - axis * farHalf;
                _cones.Quad(a0, a1, b1, b0, n,
                    new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(1f, 1f), new Vector2(0f, 1f));
            }
        }

        private void BuildCrowdFlags()
        {
            var flagEntries = new List<(Vector3 pos, Vector3 right, Vector3 outward, bool home, float phase)>();
            // Place waving supporter flags along HomeEnd, AwayEnd, and Far stands (never Near stand so camera sightline stays clear)
            AddStandFlags(flagEntries, StandSide.HomeEnd, true, 6);
            AddStandFlags(flagEntries, StandSide.AwayEnd, false, 6);
            AddStandFlags(flagEntries, StandSide.Far, true, 6);

            int n = flagEntries.Count;
            _flagBaseVerts = new Vector3[n * 8];
            _flagWorkVerts = new Vector3[n * 8];
            _flagOutDirs = new Vector3[n];
            _flagPhases = new float[n];

            var normals = new Vector3[n * 8];
            var uvs = new Vector2[n * 8];
            var tris = new int[n * 12];

            for (int i = 0; i < n; i++)
            {
                var e = flagEntries[i];
                _flagOutDirs[i] = -e.outward;
                _flagPhases[i] = e.phase;

                float w = 1.65f, h = 1.15f;
                Vector3 bl = e.pos - e.right * (w * 0.5f);
                Vector3 br = e.pos + e.right * (w * 0.5f);
                Vector3 tr = br + Vector3.up * h - e.outward * 0.12f;
                Vector3 tl = bl + Vector3.up * h - e.outward * 0.12f;

                int cell = (e.home ? 0 : 1) + ((i & 1) == 0 ? 0 : 2);
                float u0 = (cell % 2) * 0.5f + 0.02f, u1 = (cell % 2) * 0.5f + 0.48f;
                float v0 = (cell / 2) * 0.5f + 0.02f, v1 = (cell / 2) * 0.5f + 0.48f;

                int b = i * 8;
                _flagBaseVerts[b + 0] = _flagBaseVerts[b + 4] = bl;
                _flagBaseVerts[b + 1] = _flagBaseVerts[b + 5] = br;
                _flagBaseVerts[b + 2] = _flagBaseVerts[b + 6] = tr;
                _flagBaseVerts[b + 3] = _flagBaseVerts[b + 7] = tl;

                Vector3 nf = -e.outward;
                for (int k = 0; k < 4; k++) normals[b + k] = nf;
                for (int k = 0; k < 4; k++) normals[b + 4 + k] = -nf;

                uvs[b + 0] = uvs[b + 4] = new Vector2(u0, v0);
                uvs[b + 1] = uvs[b + 5] = new Vector2(u1, v0);
                uvs[b + 2] = uvs[b + 6] = new Vector2(u1, v1);
                uvs[b + 3] = uvs[b + 7] = new Vector2(u0, v1);

                int t = i * 12;
                tris[t + 0] = b + 0; tris[t + 1] = b + 1; tris[t + 2] = b + 2;
                tris[t + 3] = b + 0; tris[t + 4] = b + 2; tris[t + 5] = b + 3;
                tris[t + 6] = b + 4; tris[t + 7] = b + 6; tris[t + 8] = b + 5;
                tris[t + 9] = b + 4; tris[t + 10] = b + 7; tris[t + 11] = b + 6;
            }

            System.Array.Copy(_flagBaseVerts, _flagWorkVerts, _flagBaseVerts.Length);
            _flagsMesh = new Mesh
            {
                name = "CrowdFlags",
                vertices = _flagWorkVerts,
                normals = normals,
                uv = uvs,
                triangles = tris,
            };
            _flagsMesh.bounds = new Bounds(new Vector3(0f, 12f, 0f), new Vector3(160f, 40f, 200f));
            _meshes.Add(_flagsMesh);

            var go = new GameObject("Crowd Flags");
            go.transform.SetParent(transform, false);
            go.AddComponent<MeshFilter>().sharedMesh = _flagsMesh;
            var r = go.AddComponent<MeshRenderer>();
            r.sharedMaterial = _flagMat;
            r.shadowCastingMode = ShadowCastingMode.Off;
            r.receiveShadows = true;
            TriangleCount += tris.Length / 3;
            DrawCalls += 1;
        }

        private void AddStandFlags(List<(Vector3 pos, Vector3 right, Vector3 outward, bool home, float phase)> list,
            StandSide side, bool defaultHome, int count)
        {
            var prof = Layout.Profile(side);
            float halfE = Layout.HalfExtent(side) * 0.8f;
            Vector3 outward = Out(side);
            Vector3 along = Alg(side);
            for (int i = 0; i < count; i++)
            {
                float frac = count > 1 ? (i / (float)(count - 1)) * 2f - 1f : 0f;
                float a = frac * halfE;
                bool upper = (i & 1) == 1;
                var tier = upper ? prof.Upper : prof.Lower;
                int row = upper ? Mathf.Clamp(3, 0, tier.Rows - 1) : Mathf.Clamp(5, 0, tier.Rows - 1);
                float d = tier.RowFront(row) + 0.35f;
                float h = tier.TreadHeight(row) + 0.9f;
                bool isHome = side == StandSide.Far ? (i < count / 2) : defaultHome;
                list.Add((W(side, d, a, h), along, outward, isHome, (int)side * 1.9f + i * 1.13f));
            }
        }

        private void BuildFlashbulbs()
        {
            _flashSpots.Clear();
            foreach (var side in new[] { StandSide.Far, StandSide.HomeEnd, StandSide.AwayEnd })
            {
                var prof = Layout.Profile(side);
                float halfE = Layout.HalfExtent(side) * 0.85f;
                for (int tierIdx = 0; tierIdx < 2; tierIdx++)
                {
                    var tier = tierIdx == 0 ? prof.Lower : prof.Upper;
                    int row = Mathf.Clamp(tier.Rows / 2, 0, tier.Rows - 1);
                    for (int k = 0; k < 7; k++)
                    {
                        float a = Mathf.Lerp(-halfE, halfE, k / 6f);
                        _flashSpots.Add(W(side, tier.RowFront(row) + 0.2f, a, tier.TreadHeight(row) + 1.15f));
                    }
                }
            }

            var go = new GameObject("CrowdFlashes");
            go.transform.SetParent(transform, false);
            _flashPs = go.AddComponent<ParticleSystem>();
            var main = _flashPs.main;
            main.playOnAwake = false;
            main.loop = false;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.maxParticles = 120;
            main.startSpeed = 0f;
            var emission = _flashPs.emission;
            emission.enabled = false;
            var colLife = _flashPs.colorOverLifetime;
            colLife.enabled = true;
            var grad = new Gradient();
            grad.SetKeys(
                new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(new Color(0.8f, 0.92f, 1f), 1f) },
                new[] { new GradientAlphaKey(0f, 0f), new GradientAlphaKey(1f, 0.2f), new GradientAlphaKey(0f, 1f) }
            );
            colLife.color = grad;
            var psr = _flashPs.GetComponent<ParticleSystemRenderer>();
            psr.sharedMaterial = _flashMat;
            psr.renderMode = ParticleSystemRenderMode.Billboard;
            psr.shadowCastingMode = ShadowCastingMode.Off;
            psr.receiveShadows = false;
        }

        private void BuildApron()
        {
            float ix = Layout.Pitch.HalfWidth + Layout.Spec.RunOff - 0.05f, iz = Layout.Pitch.HalfLength + Layout.Spec.RunOff - 0.05f;
            float ox = ix + 60f, oz = iz + 60f, y = -0.01f;
            var uv = C(StadiumCell.Apron);
            _misc.Quad(new Vector3(-ox, y, iz), new Vector3(ox, y, iz), new Vector3(ox, y, oz), new Vector3(-ox, y, oz), Vector3.up, uv);
            _misc.Quad(new Vector3(-ox, y, -oz), new Vector3(ox, y, -oz), new Vector3(ox, y, -iz), new Vector3(-ox, y, -iz), Vector3.up, uv);
            _misc.Quad(new Vector3(ix, y, -iz), new Vector3(ox, y, -iz), new Vector3(ox, y, iz), new Vector3(ix, y, iz), Vector3.up, uv);
            _misc.Quad(new Vector3(-ox, y, -iz), new Vector3(-ix, y, -iz), new Vector3(-ix, y, iz), new Vector3(-ox, y, iz), Vector3.up, uv);
        }
    }
}
