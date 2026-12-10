using UnityEngine;
using OpenFifa.Core;

namespace OpenFifa.Gameplay
{
    /// <summary>
    /// Builds the pitch GameObject hierarchy at runtime.
    /// Creates: ground plane, boundary colliders (with goal openings),
    /// center circle marking, and goal area markings.
    /// </summary>
    public class PitchBuilder : MonoBehaviour
    {
        [SerializeField] private PitchConfig _pitchConfigAsset;

        private PitchConfigData _config;
        private Material _lineMaterial;
        private Material _spotMaterial;
        private Texture2D _lineTexture;
        private Texture2D _spotTexture;

        /// <summary>Grass beyond the touch and goal lines (m). 0 keeps the surface exactly the size of the pitch.</summary>
        public float RunOffMetres { get; set; }

        /// <summary>Runtime-generated broadcast turf (TurfTextures). Off = flat striped fallback material.</summary>
        public bool ProceduralTurf { get; set; } = true;

        /// <summary>Turf look (colours, stripe width / contrast, cross mow, wear). Set before BuildPitch.</summary>
        public TurfSettings Turf { get; set; } = new TurfSettings();

        /// <summary>Painted line width (m). Markings are flat strips lying on the grass (normal up), not camera-facing ribbons.</summary>
        public float LineWidth { get; set; } = 0.12f;

        /// <summary>The turf surface's renderer (set by <see cref="BuildPitch"/>); weather applies its wet look here.</summary>
        public MeshRenderer SurfaceRenderer { get; private set; }

        /// <summary>True when built for full 11v11 pitch dimensions (length &gt;= 90 m).</summary>
        public bool IsFullSizePitch => _config != null && _config.PitchLength >= 90f;

        private CornerFlagAnimator _cornerFlagAnimator;

        /// <summary>Height of the line strips above the pitch origin; the surface cube's top is at 0.05.</summary>
        private const float LineY = 0.056f;
        private const float SurfaceTopY = 0.05f;

        private void Awake()
        {
            if (_pitchConfigAsset != null)
            {
                _config = _pitchConfigAsset.ToData();
                BuildPitch(_config);
            }
        }

        /// <summary>
        /// Builds the entire pitch from a PitchConfigData. Can be called from tests.
        /// </summary>
        public void BuildPitch(PitchConfigData config)
        {
            _config = config;
            CreatePitchSurface();
            CreateBoundaryColliders();
            CreatePitchOutline();
            CreateCenterCircle();
            CreateGoalAreaMarkings();
            CreatePenaltyAreas();
            CreatePenaltyArcs();
            CreateCornerArcs();
            CreatePenaltySpots();
            CreateCornerFlags();
        }

        /// <summary>Updates the 4 animated corner flags with Home (+X / -Z end) and Away (-X / +Z end) club colours.</summary>
        public void SetCornerFlagColors(Color home, Color away)
        {
            if (_cornerFlagAnimator != null)
                _cornerFlagAnimator.SetTeamColors(home, away);
        }

        private void CreatePitchSurface()
        {
            var pitch = GameObject.CreatePrimitive(PrimitiveType.Cube);
            pitch.name = "Pitch";
            pitch.transform.SetParent(transform);
            pitch.transform.localPosition = Vector3.zero;
            // Cube is 1x1x1 by default; scale to pitch dimensions
            // Y is thin (0.1), X is length, Z is width
            float runOff = Mathf.Max(0f, RunOffMetres);
            pitch.transform.localScale = new Vector3(_config.PitchLength + 2f * runOff, 0.1f, _config.PitchWidth + 2f * runOff);

            // Broadcast turf: the visible surface is just the cube's top face (UV0 spans pitch + run-off once), with a
            // runtime-generated URP/Lit material. The cube's BoxCollider stays as the ground.
            float surfaceLength = _config.PitchLength + 2f * runOff, surfaceWidth = _config.PitchWidth + 2f * runOff;
            var renderer = pitch.GetComponent<MeshRenderer>();
            SurfaceRenderer = renderer;
            var turf = ProceduralTurf
                ? TurfTextures.GetMaterial(surfaceLength, surfaceWidth, _config.PitchLength, _config.PitchWidth, Turf)
                : null;
            if (turf != null)
            {
                pitch.GetComponent<MeshFilter>().sharedMesh = TopQuad;
                renderer.sharedMaterial = turf;
            }
            else
            {
                renderer.sharedMaterial = CreateGrassBandMaterial();
            }
            renderer.receiveShadows = true;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off; // flat ground: nothing to shadow

            // Set layer
            int pitchLayer = LayerMask.NameToLayer("Pitch");
            pitch.layer = pitchLayer != -1 ? pitchLayer : 0;
        }

        private static Mesh _topQuad;
        private static Mesh TopQuad => _topQuad != null ? _topQuad : (_topQuad = TurfTextures.BuildTopQuad());

        /// <summary>
        /// Plain fallback when the procedural turf is off or URP/Lit is unavailable: flat olive with soft-contrast
        /// stripes from the same maths (TurfMath), no detail maps.
        /// </summary>
        private Material CreateGrassBandMaterial()
        {
            const int texWidth = 256, texHeight = 4;
            var s = Turf ?? new TurfSettings();
            var tex = new Texture2D(texWidth, texHeight, TextureFormat.RGBA32, true);
            float runOff = Mathf.Max(0f, RunOffMetres);
            float surfaceLength = _config.PitchLength + 2f * runOff;
            var px = new Color32[texWidth * texHeight];
            float k = TurfMath.StripeHalfAmplitude(s.StripeContrast);
            for (int x = 0; x < texWidth; x++)
            {
                float wx = ((x + 0.5f) / texWidth - 0.5f) * surfaceLength;
                float m = TurfMath.StripeMask(wx, 0f, _config.PitchLength, _config.PitchWidth, s);
                var c = new Color(s.BaseR * (1f + k * m), s.BaseG * (1f + k * m), s.BaseB * (1f + k * m), 1f);
                for (int y = 0; y < texHeight; y++) px[y * texWidth + x] = c;
            }
            tex.SetPixels32(px);
            tex.Apply(true);
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Bilinear;

            // Use URP/Lit for proper lighting response
            var shader = Shader.Find("Universal Render Pipeline/Lit");
            if (shader == null)
                shader = Shader.Find("Sprites/Default"); // fallback for batch mode

            var mat = new Material(shader);
            mat.mainTexture = tex;
            mat.color = new Color(0.985f, 1f, 0.985f);
            if (mat.HasProperty("_Smoothness")) mat.SetFloat("_Smoothness", 0.2f);
            if (mat.HasProperty("_Metallic")) mat.SetFloat("_Metallic", 0f);

            return mat;
        }

        private void CreateBoundaryColliders()
        {
            float halfLength = _config.HalfLength;
            float halfWidth = _config.HalfWidth;
            float wallHeight = _config.BoundaryWallHeight;
            float wallThickness = _config.BoundaryWallThickness;
            float goalHalfWidth = _config.GoalOpeningHalfWidth;

            // North wall (positive Z)
            CreateWall("BoundaryNorth",
                new Vector3(0, wallHeight / 2f, halfWidth + wallThickness / 2f),
                new Vector3(_config.PitchLength + wallThickness * 2f, wallHeight, wallThickness));

            // South wall (negative Z)
            CreateWall("BoundarySouth",
                new Vector3(0, wallHeight / 2f, -(halfWidth + wallThickness / 2f)),
                new Vector3(_config.PitchLength + wallThickness * 2f, wallHeight, wallThickness));

            // East wall (positive X) - split into two parts with goal opening
            // Upper part (positive Z side of goal)
            float sideWallLength = (halfWidth - goalHalfWidth);
            CreateWall("BoundaryEastUpper",
                new Vector3(halfLength + wallThickness / 2f, wallHeight / 2f, goalHalfWidth + sideWallLength / 2f),
                new Vector3(wallThickness, wallHeight, sideWallLength));

            // Lower part (negative Z side of goal)
            CreateWall("BoundaryEastLower",
                new Vector3(halfLength + wallThickness / 2f, wallHeight / 2f, -(goalHalfWidth + sideWallLength / 2f)),
                new Vector3(wallThickness, wallHeight, sideWallLength));

            // East goal back wall (behind the goal opening)
            CreateWall("BoundaryEastBack",
                new Vector3(halfLength + _config.GoalAreaDepth + wallThickness / 2f, wallHeight / 2f, 0f),
                new Vector3(wallThickness, wallHeight, _config.GoalWidth + wallThickness));

            // East goal side walls (connect opening to back wall)
            CreateWall("BoundaryEastGoalSideUpper",
                new Vector3(halfLength + _config.GoalAreaDepth / 2f, wallHeight / 2f, goalHalfWidth + wallThickness / 2f),
                new Vector3(_config.GoalAreaDepth, wallHeight, wallThickness));

            CreateWall("BoundaryEastGoalSideLower",
                new Vector3(halfLength + _config.GoalAreaDepth / 2f, wallHeight / 2f, -(goalHalfWidth + wallThickness / 2f)),
                new Vector3(_config.GoalAreaDepth, wallHeight, wallThickness));

            // West wall (negative X) - split into two parts with goal opening
            CreateWall("BoundaryWestUpper",
                new Vector3(-(halfLength + wallThickness / 2f), wallHeight / 2f, goalHalfWidth + sideWallLength / 2f),
                new Vector3(wallThickness, wallHeight, sideWallLength));

            CreateWall("BoundaryWestLower",
                new Vector3(-(halfLength + wallThickness / 2f), wallHeight / 2f, -(goalHalfWidth + sideWallLength / 2f)),
                new Vector3(wallThickness, wallHeight, sideWallLength));

            // West goal back wall
            CreateWall("BoundaryWestBack",
                new Vector3(-(halfLength + _config.GoalAreaDepth + wallThickness / 2f), wallHeight / 2f, 0f),
                new Vector3(wallThickness, wallHeight, _config.GoalWidth + wallThickness));

            // West goal side walls
            CreateWall("BoundaryWestGoalSideUpper",
                new Vector3(-(halfLength + _config.GoalAreaDepth / 2f), wallHeight / 2f, goalHalfWidth + wallThickness / 2f),
                new Vector3(_config.GoalAreaDepth, wallHeight, wallThickness));

            CreateWall("BoundaryWestGoalSideLower",
                new Vector3(-(halfLength + _config.GoalAreaDepth / 2f), wallHeight / 2f, -(goalHalfWidth + wallThickness / 2f)),
                new Vector3(_config.GoalAreaDepth, wallHeight, wallThickness));
        }

        private void CreateWall(string name, Vector3 position, Vector3 size)
        {
            var wall = new GameObject(name);
            wall.transform.SetParent(transform);
            wall.transform.localPosition = position;

            var collider = wall.AddComponent<BoxCollider>();
            collider.size = size;
            collider.center = Vector3.zero;

            // Add kinematic Rigidbody so physics engine reliably registers the collider
            var rb = wall.AddComponent<Rigidbody>();
            rb.isKinematic = true;

            // Set layer
            int boundaryLayer = LayerMask.NameToLayer("Boundary");
            wall.layer = boundaryLayer != -1 ? boundaryLayer : 0;
        }

        private void CreateCenterCircle()
        {
            var centerCircle = new GameObject("CenterCircle");
            centerCircle.transform.SetParent(transform);
            centerCircle.transform.localPosition = new Vector3(0f, LineY, 0f);

            int segments = 96;
            float radius = _config.CenterCircleRadius;
            var pts = new Vector3[segments];
            for (int i = 0; i < segments; i++)
            {
                float angle = (float)i / segments * 2f * Mathf.PI;
                pts[i] = new Vector3(Mathf.Cos(angle) * radius, 0f, Mathf.Sin(angle) * radius);
            }
            AddFlatLine(centerCircle, pts, true);
            var mat = SpotMaterial;

            // Center spot
            var centerSpot = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            centerSpot.name = "CenterSpot";
            centerSpot.transform.SetParent(centerCircle.transform);
            centerSpot.transform.localPosition = Vector3.zero;
            centerSpot.transform.localPosition = new Vector3(0f, -0.005f, 0f);
            centerSpot.transform.localScale = new Vector3(0.3f, 0.01f, 0.3f);
            var spotRenderer = centerSpot.GetComponent<MeshRenderer>();
            spotRenderer.sharedMaterial = mat;
            spotRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            spotRenderer.receiveShadows = true;

            // Remove unnecessary collider from spot
            var spotCollider = centerSpot.GetComponent<Collider>();
            if (spotCollider != null) Object.Destroy(spotCollider);
        }

        private void CreateGoalAreaMarkings()
        {
            float halfLength = _config.HalfLength;
            float goalAreaDepth = _config.GoalAreaDepth;
            // FIFA 6-yard goal area: 5.5 m deep x 18.32 m wide (5.5 m outside each post) for 11v11;
            // preserve 4v4 fallback width when PitchLength < 90 m so existing 4v4 pitch tests stay untouched.
            float goalAreaWidth = IsFullSizePitch ? _config.GoalWidth + 11f : _config.GoalWidth + 4f;

            // GoalAreaA at positive X (east)
            CreateGoalAreaMarking("GoalAreaA",
                new Vector3(halfLength - goalAreaDepth / 2f, LineY, 0f),
                goalAreaDepth,
                goalAreaWidth);

            // GoalAreaB at negative X (west)
            CreateGoalAreaMarking("GoalAreaB",
                new Vector3(-(halfLength - goalAreaDepth / 2f), LineY, 0f),
                goalAreaDepth,
                goalAreaWidth);

            // Halfway line
            CreateLineMarking("HalfwayLine",
                new Vector3(0f, LineY, 0f),
                new Vector3(LineWidth, 0.01f, _config.PitchWidth));
        }

        private void CreateGoalAreaMarking(string name, Vector3 position, float depth, float width)
        {
            var goalArea = new GameObject(name);
            goalArea.transform.SetParent(transform);
            goalArea.transform.localPosition = position;

            float halfDepth = depth / 2f;
            float halfWidth = width / 2f;

            // Closed rectangle. This used to be an open 4-point polyline (loop = false), which never drew the
            // (-halfDepth) side: for the +X box that is the front edge facing the centre spot, so one end of the pitch
            // had a box with no front line (the other end lost its goal-line side, hidden under the goal line).
            AddFlatLine(goalArea, new[]
            {
                new Vector3(-halfDepth, 0, halfWidth),
                new Vector3(halfDepth, 0, halfWidth),
                new Vector3(halfDepth, 0, -halfWidth),
                new Vector3(-halfDepth, 0, -halfWidth),
            }, true);
        }

        /// <summary>
        /// White outline around the entire pitch (touchlines + goal lines).
        /// </summary>
        private void CreatePitchOutline()
        {
            float hl = _config.HalfLength;
            float hw = _config.HalfWidth;
            float y = LineY;
            float w = LineWidth;

            // Touchline North (positive Z)
            CreateLineMarking("TouchlineNorth",
                new Vector3(0f, y, hw), new Vector3(_config.PitchLength, 0.01f, w));
            // Touchline South (negative Z)
            CreateLineMarking("TouchlineSouth",
                new Vector3(0f, y, -hw), new Vector3(_config.PitchLength, 0.01f, w));
            // Goal line East (positive X)
            CreateLineMarking("GoalLineEast",
                new Vector3(hl, y, 0f), new Vector3(w, 0.01f, _config.PitchWidth));
            // Goal line West (negative X)
            CreateLineMarking("GoalLineWest",
                new Vector3(-hl, y, 0f), new Vector3(w, 0.01f, _config.PitchWidth));
        }

        /// <summary>
        /// Penalty area boxes at each end: exact FIFA 16.5 m deep x 40.32 m wide on 11v11 pitches (PitchLength >= 90 m),
        /// preserving the compact 4v4 fallback on smaller pitches.
        /// </summary>
        private void CreatePenaltyAreas()
        {
            float hl = _config.HalfLength;
            float penaltyDepth = IsFullSizePitch ? 16.5f : _config.GoalAreaDepth * 2.5f;
            float penaltyWidth = IsFullSizePitch ? 40.32f : _config.GoalWidth + 10f;

            CreateGoalAreaMarking("PenaltyAreaEast",
                new Vector3(hl - penaltyDepth / 2f, LineY, 0f),
                penaltyDepth, penaltyWidth);

            CreateGoalAreaMarking("PenaltyAreaWest",
                new Vector3(-(hl - penaltyDepth / 2f), LineY, 0f),
                penaltyDepth, penaltyWidth);
        }

        /// <summary>
        /// FIFA Penalty Arcs ("D"): 9.15 m radius outside the 16.5 m box centered on the 11 m penalty spot.
        /// </summary>
        private void CreatePenaltyArcs()
        {
            float hl = _config.HalfLength;
            float penaltyDepth = IsFullSizePitch ? 16.5f : _config.GoalAreaDepth * 2.5f;
            float penaltyDist = IsFullSizePitch ? 11f : _config.GoalAreaDepth * 2f;
            float arcRadius = IsFullSizePitch ? 9.15f : _config.CenterCircleRadius;
            float dx = penaltyDepth - penaltyDist;
            if (arcRadius <= dx + 0.05f) return;

            float halfAngleDeg = Mathf.Acos(Mathf.Clamp(dx / arcRadius, -1f, 1f)) * Mathf.Rad2Deg;
            CreateArc("PenaltyArcEast", new Vector3(hl - penaltyDist, LineY, 0f), 180f - halfAngleDeg, 180f + halfAngleDeg, arcRadius, 28);
            CreateArc("PenaltyArcWest", new Vector3(-(hl - penaltyDist), LineY, 0f), -halfAngleDeg, halfAngleDeg, arcRadius, 28);
        }

        /// <summary>
        /// Corner arcs — 1 m quarter circles at each corner of the pitch.
        /// </summary>
        private void CreateCornerArcs()
        {
            float hl = _config.HalfLength;
            float hw = _config.HalfWidth;
            float radius = 1f; // Standard FIFA corner arc radius

            CreateArc("CornerArcNE", new Vector3(hl, LineY, hw), 180f, 270f, radius, 24);
            CreateArc("CornerArcNW", new Vector3(-hl, LineY, hw), 270f, 360f, radius, 24);
            CreateArc("CornerArcSE", new Vector3(hl, LineY, -hw), 90f, 180f, radius, 24);
            CreateArc("CornerArcSW", new Vector3(-hl, LineY, -hw), 0f, 90f, radius, 24);
        }

        private void CreateArc(string name, Vector3 position,
            float startAngleDeg, float endAngleDeg, float radius, int segments = 24)
        {
            var arc = new GameObject(name);
            arc.transform.SetParent(transform);
            arc.transform.localPosition = position;

            var pts = new Vector3[segments + 1];
            for (int i = 0; i <= segments; i++)
            {
                float t = (float)i / segments;
                float angle = Mathf.Lerp(startAngleDeg, endAngleDeg, t) * Mathf.Deg2Rad;
                pts[i] = new Vector3(Mathf.Cos(angle) * radius, 0f, Mathf.Sin(angle) * radius);
            }
            AddFlatLine(arc, pts, false);
        }

        /// <summary>
        /// Penalty spots — white marks at 11 m (11v11) or 8 m (4v4) from each goal line.
        /// </summary>
        private void CreatePenaltySpots()
        {
            float hl = _config.HalfLength;
            float penaltyDist = IsFullSizePitch ? 11f : _config.GoalAreaDepth * 2f;

            CreateSpot("PenaltySpotEast", new Vector3(hl - penaltyDist, LineY - 0.005f, 0f));
            CreateSpot("PenaltySpotWest", new Vector3(-(hl - penaltyDist), LineY - 0.005f, 0f));
        }

        private void CreateSpot(string name, Vector3 position)
        {
            var spot = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            spot.name = name;
            spot.transform.SetParent(transform);
            spot.transform.localPosition = position;
            spot.transform.localScale = new Vector3(0.25f, 0.01f, 0.25f);
            var mr = spot.GetComponent<MeshRenderer>();
            mr.sharedMaterial = SpotMaterial;
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            mr.receiveShadows = true;

            var col = spot.GetComponent<Collider>();
            if (col != null) Object.Destroy(col);
        }

        /// <summary>
        /// Builds 4 slender corner poles with animated team-accented triangular pennants at the 4 pitch corners.
        /// </summary>
        private void CreateCornerFlags()
        {
            float hl = _config.HalfLength;
            float hw = _config.HalfWidth;
            var root = new GameObject("CornerFlags");
            root.transform.SetParent(transform, false);
            _cornerFlagAnimator = root.AddComponent<CornerFlagAnimator>();

            var poleMat = CreateColorMaterial(new Color(0.95f, 0.95f, 0.96f));
            if (poleMat.HasProperty("_Smoothness")) poleMat.SetFloat("_Smoothness", 0.45f);
            poleMat.name = "CornerFlagPole";

            var (names, positions, inwardDirs, homeEndFlags) = (
                new[] { "CornerFlagNE", "CornerFlagNW", "CornerFlagSE", "CornerFlagSW" },
                new[]
                {
                    new Vector3(hl, SurfaceTopY, hw),
                    new Vector3(-hl, SurfaceTopY, hw),
                    new Vector3(hl, SurfaceTopY, -hw),
                    new Vector3(-hl, SurfaceTopY, -hw),
                },
                new[]
                {
                    new Vector3(-1f, 0f, -0.4f).normalized,
                    new Vector3(1f, 0f, -0.4f).normalized,
                    new Vector3(-1f, 0f, 0.4f).normalized,
                    new Vector3(1f, 0f, 0.4f).normalized,
                },
                new[] { true, false, true, false }
            );

            _cornerFlagAnimator.Initialize(names, positions, inwardDirs, homeEndFlags, poleMat);
        }

        private static Material CreateColorMaterial(Color color)
        {
            // Use URP/Lit so materials respond to stadium lighting.
            // Fall back to Sprites/Default for batch mode when URP context
            // isn't fully initialized.
            var shader = Shader.Find("Universal Render Pipeline/Lit");
            if (shader == null)
                shader = Shader.Find("Sprites/Default");
            if (shader == null)
                shader = Shader.Find("Hidden/Internal-Colored");

            var mat = new Material(shader);
            mat.color = color;
            return mat;
        }

        /// <summary>Straight marking centred on <paramref name="position"/>; <paramref name="scale"/> x/z give its length and width.</summary>
        private void CreateLineMarking(string name, Vector3 position, Vector3 scale)
        {
            var line = new GameObject(name);
            line.transform.SetParent(transform);
            line.transform.localPosition = position;
            bool alongX = scale.x >= scale.z;
            float half = (alongX ? scale.x : scale.z) * 0.5f;
            float width = alongX ? scale.z : scale.x;
            var a = alongX ? new Vector3(-half, 0f, 0f) : new Vector3(0f, 0f, -half);
            AddFlatLine(line, new[] { a, -a }, false, width);
        }

        /// <summary>Shared lit chalk-painted line material with organic width feathering and chalk grain.</summary>
        private Material LineMaterial
        {
            get
            {
                if (_lineMaterial == null)
                {
                    var chalk = new Color(245f / 255f, 247f / 255f, 242f / 255f, 1f);
                    _lineMaterial = CreateColorMaterial(chalk);
                    _lineMaterial.name = "PitchLines";
                    // Keep opaque URP/Lit so standalone player builds never strip a transparent variant and drop pitch lines.
                    ConfigureChalkMaterial(_lineMaterial, ref _lineTexture, featherEdges: false);
                }
                return _lineMaterial;
            }
        }

        /// <summary>Shared lit chalk-painted material for circular pitch spots (opaque, no strip-edge fade).</summary>
        private Material SpotMaterial
        {
            get
            {
                if (_spotMaterial == null)
                {
                    var chalk = new Color(241f / 255f, 243f / 255f, 236f / 255f, 1f);
                    _spotMaterial = CreateColorMaterial(chalk);
                    _spotMaterial.name = "PitchSpots";
                    ConfigureChalkMaterial(_spotMaterial, ref _spotTexture, featherEdges: false);
                }
                return _spotMaterial;
            }
        }

        private static void ConfigureChalkMaterial(Material mat, ref Texture2D tex, bool featherEdges)
        {
            if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", new Color(241f / 255f, 243f / 255f, 236f / 255f, 1f));
            if (mat.HasProperty("_Smoothness")) mat.SetFloat("_Smoothness", 0.05f);
            if (mat.HasProperty("_Metallic")) mat.SetFloat("_Metallic", 0f);
            if (mat.HasProperty("_SpecularHighlights")) mat.SetFloat("_SpecularHighlights", 0f);
            mat.EnableKeyword("_SPECULARHIGHLIGHTS_OFF");

            if (tex == null)
                tex = BuildChalkTexture(featherEdges);

            if (mat.HasProperty("_BaseMap")) mat.SetTexture("_BaseMap", tex);
            if (mat.HasProperty("_MainTex")) mat.SetTexture("_MainTex", tex);

            if (featherEdges && mat.HasProperty("_Surface"))
            {
                mat.SetFloat("_Surface", 1f);
                mat.SetFloat("_Blend", 0f);
                mat.SetFloat("_SrcBlend", (float)UnityEngine.Rendering.BlendMode.SrcAlpha);
                mat.SetFloat("_DstBlend", (float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
                mat.SetFloat("_ZWrite", 0f);
                mat.SetOverrideTag("RenderType", "Transparent");
                mat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
                mat.renderQueue = (int)UnityEngine.Rendering.RenderQueue.Transparent - 50;
            }
        }

        private static Texture2D BuildChalkTexture(bool featherEdges)
        {
            const int w = 128, h = 32;
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, true)
            {
                name = featherEdges ? "PitchLineChalk" : "PitchSpotChalk",
                wrapModeU = TextureWrapMode.Repeat,
                wrapModeV = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                anisoLevel = 4,
            };
            var px = new Color32[w * h];
            for (int y = 0; y < h; y++)
            {
                float v = (y + 0.5f) / h;
                float edgeDist = Mathf.Min(v, 1f - v);
                for (int x = 0; x < w; x++)
                {
                    float u = (x + 0.5f) / w;
                    // Seamless periodic grain along u (period 1) + fine grass-blade speckle
                    float wave = Mathf.Sin(u * Mathf.PI * 6f + v * 4.2f) * 0.5f
                               + Mathf.Cos(u * Mathf.PI * 14f - v * 9.5f) * 0.5f;
                    uint hsh = (uint)(x * 73856093 ^ y * 19349663 ^ 0x51A7u);
                    hsh ^= hsh >> 13;
                    hsh *= 0x5bd1e995u;
                    hsh ^= hsh >> 15;
                    float grain = (hsh & 0xFFFF) / 65535f;
                    float bladeBreak = (((hsh >> 16) & 0xFF) / 255f);

                    float chalkVal = Mathf.Clamp01(0.92f + 0.06f * (grain - 0.5f) + 0.03f * wave);
                    float alpha = 1f;
                    float grassTint = 0f;
                    if (featherEdges)
                    {
                        float featherSpan = 0.13f + 0.04f * grain;
                        float edge = Mathf.SmoothStep(0.01f, featherSpan, edgeDist);
                        // Slight grass-blade porosity inside paint and feathered outer edges
                        float pore = bladeBreak > 0.90f ? 0.84f : 1f;
                        alpha = Mathf.Clamp01(edge * (0.93f + 0.07f * grain) * pore);
                        grassTint = (1f - edge) * 0.35f;
                    }
                    float r = Mathf.Lerp(chalkVal, 0.36f, grassTint);
                    float g = Mathf.Lerp(chalkVal, 0.56f, grassTint);
                    float b = Mathf.Lerp(chalkVal * 0.99f, 0.28f, grassTint);
                    px[y * w + x] = new Color(r, g, b, alpha);
                }
            }
            tex.SetPixels32(px);
            tex.Apply(true, true);
            return tex;
        }

        private void OnDestroy()
        {
            if (_lineMaterial != null) DestroySafe(_lineMaterial);
            if (_spotMaterial != null) DestroySafe(_spotMaterial);
            if (_lineTexture != null) DestroySafe(_lineTexture);
            if (_spotTexture != null) DestroySafe(_spotTexture);
        }

        private static void DestroySafe(Object o)
        {
            if (o == null) return;
            if (Application.isPlaying) Destroy(o);
            else DestroyImmediate(o);
        }

        /// <summary>
        /// Adds a flat (y = 0, normal up) mitred strip along <paramref name="points"/> to <paramref name="go"/>.
        /// Replaces the LineRenderers, whose camera-facing ribbons went grey (normals towards the camera, not the sun)
        /// and collapsed to slivers at the broadcast camera's grazing angle.
        /// </summary>
        internal void AddFlatLine(GameObject go, Vector3[] points, bool loop, float width = -1f)
        {
            var mesh = BuildFlatLineMesh(points, loop, width > 0f ? width : LineWidth);
            mesh.name = go.name + "_Line";
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = LineMaterial;
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            mr.receiveShadows = true;
        }

        /// <summary>Flat strip mesh of the given width along a polyline (mitred joins, closed when <paramref name="loop"/>).</summary>
        public static Mesh BuildFlatLineMesh(Vector3[] points, bool loop, float width)
        {
            int n = points.Length;
            int count = loop ? n + 1 : n;
            var verts = new Vector3[count * 2];
            var normals = new Vector3[count * 2];
            var uvs = new Vector2[count * 2];
            float hw = width * 0.5f;
            for (int k = 0; k < count; k++)
            {
                int i = k % n;
                Vector3 p = points[i];
                bool hasPrev = loop || i > 0;
                bool hasNext = loop || i < n - 1;
                Vector3 prev = points[(i - 1 + n) % n], next = points[(i + 1) % n];
                Vector3 dIn = hasPrev ? (p - prev) : (next - p);
                Vector3 dOut = hasNext ? (next - p) : (p - prev);
                dIn.y = 0f; dOut.y = 0f;
                dIn.Normalize(); dOut.Normalize();
                Vector3 nIn = new Vector3(-dIn.z, 0f, dIn.x), nOut = new Vector3(-dOut.z, 0f, dOut.x);
                Vector3 m = (nIn + nOut);
                if (m.sqrMagnitude < 1e-6f) m = nOut;
                m.Normalize();
                float len = hw / Mathf.Max(0.25f, Vector3.Dot(m, nOut));
                verts[k * 2] = p + m * len;
                verts[k * 2 + 1] = p - m * len;
                normals[k * 2] = normals[k * 2 + 1] = Vector3.up;
                uvs[k * 2] = new Vector2(k, 0f);
                uvs[k * 2 + 1] = new Vector2(k, 1f);
            }
            var tris = new int[(count - 1) * 6];
            for (int k = 0; k < count - 1; k++)
            {
                int a = k * 2, b = k * 2 + 1, c = k * 2 + 2, d = k * 2 + 3;
                AddUpTri(verts, tris, k * 6, a, c, b);
                AddUpTri(verts, tris, k * 6 + 3, b, c, d);
            }
            var mesh = new Mesh { vertices = verts, normals = normals, uv = uvs, triangles = tris };
            mesh.RecalculateBounds();
            return mesh;
        }

        /// <summary>Writes a triangle wound so its front face points up (+Y) in Unity's clockwise convention.</summary>
        private static void AddUpTri(Vector3[] v, int[] tris, int at, int i0, int i1, int i2)
        {
            if (Vector3.Cross(v[i1] - v[i0], v[i2] - v[i0]).y < 0f) { int t = i1; i1 = i2; i2 = t; }
            tris[at] = i0; tris[at + 1] = i1; tris[at + 2] = i2;
        }
    }

    /// <summary>
    /// Animates the 4 pitch corner flags (slender poles + billowing double-sided triangular pennants)
    /// driven by stadium breeze or active <see cref="WeatherSystem"/> wind. Zero per-frame allocation.
    /// </summary>
    internal sealed class CornerFlagAnimator : MonoBehaviour
    {
        private const int Cols = 6;
        private const int Rows = 3;
        private const float PoleHeight = 1.50f;
        private const float PoleRadius = 0.018f;
        private const float FlagLength = 0.46f;
        private const float FlagHeight = 0.30f;

        private struct FlagInstance
        {
            public Transform Root;
            public Transform Pole;
            public Transform Cap;
            public Mesh Mesh;
            public Vector3[] BaseVerts;
            public Vector3[] WorkVerts;
            public float Phase;
        }

        private readonly FlagInstance[] _flags = new FlagInstance[4];
        private Texture2D _atlas;
        private Material _flagMat;
        private Material _poleMat;
        private Color _home = new Color(0.82f, 0.14f, 0.18f);
        private Color _away = new Color(0.14f, 0.36f, 0.85f);
        private WeatherSystem _weather;
        private float _nextWeatherCheck;

        public void Initialize(string[] names, Vector3[] positions, Vector3[] inwardDirs, bool[] isHomeEnd, Material poleMat)
        {
            _poleMat = poleMat;
            _atlas = new Texture2D(64, 32, TextureFormat.RGBA32, true)
            {
                name = "CornerFlagAtlas",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
            };
            RepaintAtlas();

            var shader = Shader.Find("Universal Render Pipeline/Lit")
                         ?? Shader.Find("Sprites/Default")
                         ?? Shader.Find("Hidden/Internal-Colored");
            _flagMat = new Material(shader) { name = "CornerFlagPennant" };
            if (_flagMat.HasProperty("_BaseMap")) _flagMat.SetTexture("_BaseMap", _atlas);
            if (_flagMat.HasProperty("_MainTex")) _flagMat.SetTexture("_MainTex", _atlas);
            if (_flagMat.HasProperty("_BaseColor")) _flagMat.SetColor("_BaseColor", Color.white);
            if (_flagMat.HasProperty("_Color")) _flagMat.SetColor("_Color", Color.white);
            if (_flagMat.HasProperty("_Smoothness")) _flagMat.SetFloat("_Smoothness", 0.15f);

            int count = Mathf.Min(4, names.Length);
            for (int i = 0; i < count; i++)
            {
                var root = new GameObject(names[i]).transform;
                root.SetParent(transform, false);
                root.localPosition = positions[i];
                root.localRotation = Quaternion.LookRotation(inwardDirs[i], Vector3.up);

                var poleGo = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
                poleGo.name = "Pole";
                DestroyImmediateOrSafe(poleGo.GetComponent<Collider>());
                poleGo.transform.SetParent(root, false);
                poleGo.transform.localPosition = new Vector3(0f, PoleHeight * 0.5f, 0f);
                poleGo.transform.localScale = new Vector3(PoleRadius * 2f, PoleHeight * 0.5f, PoleRadius * 2f);
                var pmr = poleGo.GetComponent<MeshRenderer>();
                pmr.sharedMaterial = poleMat;
                pmr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                pmr.receiveShadows = true;

                var capGo = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                capGo.name = "TopCap";
                DestroyImmediateOrSafe(capGo.GetComponent<Collider>());
                capGo.transform.SetParent(root, false);
                capGo.transform.localPosition = new Vector3(0f, PoleHeight + 0.01f, 0f);
                capGo.transform.localScale = Vector3.one * 0.048f;
                var cmr = capGo.GetComponent<MeshRenderer>();
                cmr.sharedMaterial = poleMat;
                cmr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;

                var clothGo = new GameObject("Pennant");
                clothGo.transform.SetParent(root, false);
                clothGo.transform.localPosition = new Vector3(0f, PoleHeight - 0.02f, 0f);
                var mesh = BuildPennantMesh(isHomeEnd[i], out var baseVerts);
                clothGo.AddComponent<MeshFilter>().sharedMesh = mesh;
                var fmr = clothGo.AddComponent<MeshRenderer>();
                fmr.sharedMaterial = _flagMat;
                fmr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                fmr.receiveShadows = true;

                _flags[i] = new FlagInstance
                {
                    Root = root,
                    Pole = poleGo.transform,
                    Cap = capGo.transform,
                    Mesh = mesh,
                    BaseVerts = baseVerts,
                    WorkVerts = (Vector3[])baseVerts.Clone(),
                    Phase = i * 1.45f,
                };
            }
        }

        public void SetTeamColors(Color home, Color away)
        {
            _home = home;
            _away = away;
            if (_atlas != null) RepaintAtlas();
        }

        private void RepaintAtlas()
        {
            const int w = 64, h = 32;
            var px = new Color32[w * h];
            Color homeAccent = _home.grayscale > 0.65f ? new Color(0.12f, 0.14f, 0.18f) : new Color(0.97f, 0.96f, 0.94f);
            Color awayAccent = _away.grayscale > 0.65f ? new Color(0.12f, 0.14f, 0.18f) : new Color(0.97f, 0.96f, 0.94f);
            for (int y = 0; y < h; y++)
            {
                float v = (y + 0.5f) / h;
                for (int x = 0; x < w; x++)
                {
                    bool homeHalf = x < w / 2;
                    float u = (homeHalf ? x : x - w / 2) / (float)(w / 2);
                    Color prim = homeHalf ? _home : _away;
                    Color acc = homeHalf ? homeAccent : awayAccent;
                    float diag = Mathf.Abs((u * 0.7f + v * 0.6f) - 0.65f);
                    bool stripe = diag < 0.12f || u < 0.09f;
                    Color c = stripe ? acc : prim;
                    c *= 0.92f + 0.08f * Mathf.Sin(v * Mathf.PI);
                    c.a = 1f;
                    px[y * w + x] = c;
                }
            }
            _atlas.SetPixels32(px);
            _atlas.Apply(true, false);
        }

        private static Mesh BuildPennantMesh(bool homeHalf, out Vector3[] baseVerts)
        {
            int vc = (Cols + 1) * (Rows + 1);
            baseVerts = new Vector3[vc * 2];
            var uvs = new Vector2[vc * 2];
            var normals = new Vector3[vc * 2];
            float uMin = homeHalf ? 0.02f : 0.52f;
            float uMax = homeHalf ? 0.48f : 0.98f;

            for (int r = 0; r <= Rows; r++)
            {
                float tv = r / (float)Rows;
                for (int c = 0; c <= Cols; c++)
                {
                    float tu = c / (float)Cols;
                    // Triangular pennant tapering from full FlagHeight at pole (tu=0) to a point at tu=1
                    float yTop = -0.02f * tu;
                    float yBot = -FlagHeight * (1f - 0.88f * tu);
                    float y = Mathf.Lerp(yBot, yTop, tv);
                    var p = new Vector3(0f, y, tu * FlagLength);
                    int idx = r * (Cols + 1) + c;
                    baseVerts[idx] = p;
                    baseVerts[vc + idx] = p;
                    uvs[idx] = uvs[vc + idx] = new Vector2(Mathf.Lerp(uMin, uMax, tu), tv);
                    normals[idx] = Vector3.right;
                    normals[vc + idx] = Vector3.left;
                }
            }

            var tris = new int[Cols * Rows * 12];
            int t = 0;
            for (int r = 0; r < Rows; r++)
            {
                for (int c = 0; c < Cols; c++)
                {
                    int i0 = r * (Cols + 1) + c;
                    int i1 = i0 + 1;
                    int i2 = i0 + (Cols + 1);
                    int i3 = i2 + 1;
                    // Front (+X normal)
                    tris[t++] = i0; tris[t++] = i2; tris[t++] = i1;
                    tris[t++] = i1; tris[t++] = i2; tris[t++] = i3;
                    // Back (-X normal)
                    tris[t++] = vc + i0; tris[t++] = vc + i1; tris[t++] = vc + i2;
                    tris[t++] = vc + i1; tris[t++] = vc + i3; tris[t++] = vc + i2;
                }
            }

            var mesh = new Mesh { name = "CornerPennant", vertices = (Vector3[])baseVerts.Clone(), normals = normals, uv = uvs, triangles = tris };
            mesh.bounds = new Bounds(new Vector3(0f, -FlagHeight * 0.5f, FlagLength * 0.5f), new Vector3(0.4f, FlagHeight + 0.2f, FlagLength + 0.2f));
            return mesh;
        }

        private void Update()
        {
            if (Time.unscaledTime >= _nextWeatherCheck)
            {
                _nextWeatherCheck = Time.unscaledTime + 1.0f;
                if (_weather == null) _weather = FindFirstObjectByType<WeatherSystem>();
            }

            float wind = 2.4f;
            if (_weather != null && _weather.Logic != null)
                wind = Mathf.Max(2.0f, _weather.WindStrength);

            float ampScale = Mathf.Clamp(0.035f + wind * 0.008f, 0.03f, 0.11f);
            float speed = Mathf.Clamp(5.5f + wind * 1.15f, 5f, 16f);
            float t = Time.time;

            for (int f = 0; f < _flags.Length; f++)
            {
                var inst = _flags[f];
                if (inst.Mesh == null || inst.BaseVerts == null) continue;
                int vc = (Cols + 1) * (Rows + 1);
                float ph = inst.Phase;

                // Subtle pole sway in wind
                if (inst.Pole != null)
                {
                    float sway = Mathf.Sin(t * 1.9f + ph) * Mathf.Min(2.5f, wind * 0.3f);
                    inst.Pole.localRotation = Quaternion.Euler(sway * 0.5f, 0f, sway);
                }

                for (int r = 0; r <= Rows; r++)
                {
                    float tv = r / (float)Rows;
                    for (int c = 0; c <= Cols; c++)
                    {
                        float tu = c / (float)Cols;
                        int idx = r * (Cols + 1) + c;
                        Vector3 b = inst.BaseVerts[idx];
                        float pin = tu * tu;
                        float waveX = Mathf.Sin(tu * 6.5f - t * speed + ph + tv * 0.8f) * ampScale * pin;
                        float waveY = Mathf.Cos(tu * 5.0f - t * (speed * 0.78f) + ph) * ampScale * 0.35f * pin;
                        // Gravity droop reduces as wind increases
                        float droop = -0.05f * Mathf.Clamp01(1f - wind * 0.08f) * tu;
                        var p = new Vector3(b.x + waveX, b.y + waveY + droop, b.z);
                        inst.WorkVerts[idx] = p;
                        inst.WorkVerts[vc + idx] = p;
                    }
                }
                inst.Mesh.vertices = inst.WorkVerts;
            }
        }

        private void OnDestroy()
        {
            for (int i = 0; i < _flags.Length; i++)
                if (_flags[i].Mesh != null) Destroy(_flags[i].Mesh);
            if (_atlas != null) Destroy(_atlas);
            if (_flagMat != null) Destroy(_flagMat);
            if (_poleMat != null) Destroy(_poleMat);
        }

        private static void DestroyImmediateOrSafe(Object o)
        {
            if (o == null) return;
            if (Application.isPlaying) Destroy(o);
            else DestroyImmediate(o);
        }
    }
}
