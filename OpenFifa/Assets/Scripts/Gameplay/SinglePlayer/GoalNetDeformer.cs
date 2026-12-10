using System.Collections.Generic;
using OpenFifa.Core;
using UnityEngine;

namespace OpenFifa.Gameplay.SinglePlayer
{
    /// <summary>
    /// Deformable spring-damper goal net physics attachable to both <c>Goal +Z</c> and <c>Goal -Z</c> net meshes.
    /// Automatically subdivides the coarse 4-quad goal net mesh into a stitched 2D wave grid while preserving exact
    /// UVs and pinning nodes along the rigid posts, crossbar, and ground support bars.
    /// Reacts to <see cref="SimBall.InNet"/> and ball impacts/side-netting brushes with authentic billowing &amp; ripples.
    /// </summary>
    [DisallowMultipleComponent]
    [DefaultExecutionOrder(160)]
    public sealed class GoalNetDeformer : MonoBehaviour
    {
        [Header("Spring-Damper Net Physics")]
        [SerializeField] private float _anchorStiffness = 58f;
        [SerializeField] private float _waveStiffness = 44f;
        [SerializeField] private float _damping = 4.8f;
        [SerializeField] private float _ballInfluenceRadius = 0.85f;
        [SerializeField] private float _impactImpulseScale = 1.15f;
        [SerializeField] private float _maxDisplacement = 1.05f;

        private struct NetNode
        {
            public Vector3 RestPos;
            public Vector3 Pos;
            public Vector3 Vel;
            public bool Pinned;
            public int[] Neighbors;
        }

        private MeshFilter _meshFilter;
        private Mesh _mesh;
        private NetNode[] _nodes;
        private int[] _vertToNode;
        private Vector3[] _renderVerts;
        private Vector3[] _baseVerts;
        private SinglePlayerMatchController _mc;
        private Transform _ball;
        private int _goalSign;
        private float _goalLineZ;
        private float _netMaxZ;
        private float _goalHalfWidth = 3.66f;
        private float _goalHeight = 2.44f;

        private Vector3 _prevBallPos;
        private bool _hasPrevBall;
        private float _lastImpulseTime = -10f;
        private float _ambientFlutterPhase;
        private bool _initialized;

        public int GoalSign => _goalSign;
        public int NodeCount => _nodes != null ? _nodes.Length : 0;

        /// <summary>Attaches or retrieves a <see cref="GoalNetDeformer"/> on a goal net object and initializes it.</summary>
        public static GoalNetDeformer Attach(GameObject netObject, Transform ball, int goalSign = 0)
        {
            if (netObject == null) return null;
            var def = netObject.GetComponent<GoalNetDeformer>() ?? netObject.AddComponent<GoalNetDeformer>();
            def.Initialize(ball, goalSign);
            return def;
        }

        public void Initialize(Transform ball, int goalSign = 0)
        {
            _ball = ball;
            if (goalSign != 0) _goalSign = goalSign > 0 ? 1 : -1;
            if (!_initialized) Setup();
        }

        private void Awake()
        {
            if (!_initialized) Setup();
        }

        private void Setup()
        {
            _initialized = true;
            _mc = FindFirstObjectByType<SinglePlayerMatchController>();
            if (_ball == null && _mc != null) _ball = _mc.BallTransform;
            if (_ball == null)
            {
                var bgo = GameObject.Find("Ball");
                if (bgo != null) _ball = bgo.transform;
            }

            _meshFilter = GetComponent<MeshFilter>();
            if (_meshFilter == null || _meshFilter.sharedMesh == null) return;

            var srcMesh = _meshFilter.sharedMesh;
            InferGoalBounds(srcMesh);
            SubdivideAndBuildNodes(srcMesh);
            _ambientFlutterPhase = _goalSign > 0 ? 0.3f : 2.1f;
        }

        private void InferGoalBounds(Mesh src)
        {
            var b = src.bounds;
            if (_goalSign == 0)
            {
                if (transform.parent != null && transform.parent.name.Contains("-Z")) _goalSign = -1;
                else if (transform.parent != null && transform.parent.name.Contains("+Z")) _goalSign = 1;
                else _goalSign = b.center.z >= 0f ? 1 : -1;
            }

            _goalHalfWidth = Mathf.Max(1.5f, b.extents.x);
            _goalHeight = Mathf.Max(1.5f, b.size.y);
            _goalLineZ = _goalSign > 0 ? b.min.z : b.max.z;
            _netMaxZ = _goalSign > 0 ? b.max.z : b.min.z;
        }

        /// <summary>
        /// Bilinearly subdivides each 4-vertex quad panel of the source net mesh into a spring-damper grid,
        /// welding seam positions into shared physics nodes while keeping panel UVs completely intact.
        /// </summary>
        private void SubdivideAndBuildNodes(Mesh src)
        {
            var srcVerts = src.vertices;
            var srcUvs = src.uv;
            var srcColors = src.colors;
            var srcTris = src.triangles;

            // Detect consecutive 4-vertex quads (6 indices per quad: 0,1,2, 0,2,3) as produced by SinglePlayerMatchController.BuildNet
            int quadCount = (srcVerts.Length >= 4 && srcVerts.Length % 4 == 0 && srcTris.Length == (srcVerts.Length / 4) * 6)
                ? srcVerts.Length / 4
                : 0;
            if (quadCount == 0)
            {
                // Generic mesh fallback: weld existing vertices as nodes without subdivision
                BuildFromRawMesh(src);
                return;
            }

            var newVerts = new List<Vector3>(512);
            var newUvs = new List<Vector2>(512);
            var newCols = new List<Color>(512);
            var newTris = new List<int>(2048);

            var nodePositions = new List<Vector3>(320);
            var nodeNeighbors = new List<HashSet<int>>(320);
            var vertNodeMap = new List<int>(512);

            for (int q = 0; q < quadCount; q++)
            {
                int i0 = q * 4;
                Vector3 a = srcVerts[i0];
                Vector3 b = srcVerts[i0 + 1];
                Vector3 c = srcVerts[i0 + 2];
                Vector3 d = srcVerts[i0 + 3];

                Vector2 uva = i0 < srcUvs.Length ? srcUvs[i0] : Vector2.zero;
                Vector2 uvb = i0 + 1 < srcUvs.Length ? srcUvs[i0 + 1] : Vector2.right;
                Vector2 uvc = i0 + 2 < srcUvs.Length ? srcUvs[i0 + 2] : Vector2.one;
                Vector2 uvd = i0 + 3 < srcUvs.Length ? srcUvs[i0 + 3] : Vector2.up;

                Color col = (srcColors != null && i0 < srcColors.Length) ? srcColors[i0] : Color.white;

                float edgeU = Mathf.Max(Vector3.Distance(a, b), Vector3.Distance(d, c));
                float edgeV = Mathf.Max(Vector3.Distance(a, d), Vector3.Distance(b, c));
                int cols = Mathf.Clamp(Mathf.RoundToInt(edgeU / 0.42f), 4, 18);
                int rows = Mathf.Clamp(Mathf.RoundToInt(edgeV / 0.36f), 4, 10);

                var gridVertIndices = new int[rows + 1, cols + 1];
                var gridNodeIndices = new int[rows + 1, cols + 1];

                for (int r = 0; r <= rows; r++)
                {
                    float v = r / (float)rows;
                    Vector3 left = Vector3.Lerp(a, d, v);
                    Vector3 right = Vector3.Lerp(b, c, v);
                    Vector2 uvLeft = Vector2.Lerp(uva, uvd, v);
                    Vector2 uvRight = Vector2.Lerp(uvb, uvc, v);

                    for (int colIdx = 0; colIdx <= cols; colIdx++)
                    {
                        float u = colIdx / (float)cols;
                        Vector3 p = Vector3.Lerp(left, right, u);
                        Vector2 uv = Vector2.Lerp(uvLeft, uvRight, u);

                        int nodeId = FindOrAddNode(nodePositions, nodeNeighbors, p);
                        gridNodeIndices[r, colIdx] = nodeId;

                        int vId = newVerts.Count;
                        newVerts.Add(p);
                        newUvs.Add(uv);
                        newCols.Add(col);
                        vertNodeMap.Add(nodeId);
                        gridVertIndices[r, colIdx] = vId;
                    }
                }

                for (int r = 0; r < rows; r++)
                {
                    for (int colIdx = 0; colIdx < cols; colIdx++)
                    {
                        int v00 = gridVertIndices[r, colIdx];
                        int v10 = gridVertIndices[r, colIdx + 1];
                        int v11 = gridVertIndices[r + 1, colIdx + 1];
                        int v01 = gridVertIndices[r + 1, colIdx];
                        newTris.Add(v00); newTris.Add(v10); newTris.Add(v11);
                        newTris.Add(v00); newTris.Add(v11); newTris.Add(v01);

                        int n00 = gridNodeIndices[r, colIdx];
                        int n10 = gridNodeIndices[r, colIdx + 1];
                        int n11 = gridNodeIndices[r + 1, colIdx + 1];
                        int n01 = gridNodeIndices[r + 1, colIdx];
                        LinkNodes(nodeNeighbors, n00, n10);
                        LinkNodes(nodeNeighbors, n10, n11);
                        LinkNodes(nodeNeighbors, n11, n01);
                        LinkNodes(nodeNeighbors, n01, n00);
                    }
                }
            }

            _mesh = new Mesh { name = "DeformableGoalNet" };
            _mesh.SetVertices(newVerts);
            _mesh.SetUVs(0, newUvs);
            _mesh.SetColors(newCols);
            _mesh.SetTriangles(newTris, 0);
            _mesh.RecalculateNormals();
            _mesh.bounds = new Bounds(src.bounds.center, src.bounds.size + Vector3.one * 2.5f);
            _meshFilter.sharedMesh = _mesh;

            _renderVerts = newVerts.ToArray();
            _baseVerts = (Vector3[])_renderVerts.Clone();
            _vertToNode = vertNodeMap.ToArray();
            FinalizeNodes(nodePositions, nodeNeighbors);
        }

        private void BuildFromRawMesh(Mesh src)
        {
            _mesh = Instantiate(src);
            _mesh.name = "DeformableGoalNet";
            _meshFilter.sharedMesh = _mesh;
            _renderVerts = _mesh.vertices;
            _baseVerts = (Vector3[])_renderVerts.Clone();
            var tris = _mesh.triangles;

            var nodePositions = new List<Vector3>(_renderVerts.Length);
            var nodeNeighbors = new List<HashSet<int>>(_renderVerts.Length);
            _vertToNode = new int[_renderVerts.Length];
            for (int i = 0; i < _renderVerts.Length; i++)
                _vertToNode[i] = FindOrAddNode(nodePositions, nodeNeighbors, _renderVerts[i]);

            for (int i = 0; i + 2 < tris.Length; i += 3)
            {
                int a = _vertToNode[tris[i]];
                int b = _vertToNode[tris[i + 1]];
                int c = _vertToNode[tris[i + 2]];
                LinkNodes(nodeNeighbors, a, b);
                LinkNodes(nodeNeighbors, b, c);
                LinkNodes(nodeNeighbors, c, a);
            }
            FinalizeNodes(nodePositions, nodeNeighbors);
        }

        private void FinalizeNodes(List<Vector3> nodePositions, List<HashSet<int>> nodeNeighbors)
        {
            _nodes = new NetNode[nodePositions.Count];
            float topBarZ = _goalLineZ + _goalSign * SinglePlayerMatchController.NetTopDepth;
            for (int i = 0; i < _nodes.Length; i++)
            {
                Vector3 p = nodePositions[i];
                bool onGoalMouth = Mathf.Abs(p.z - _goalLineZ) < 0.06f && (Mathf.Abs(Mathf.Abs(p.x) - _goalHalfWidth) < 0.06f || p.y > _goalHeight - 0.06f);
                bool onGroundBar = p.y < 0.06f;
                bool onBackTopBar = Mathf.Abs(p.z - topBarZ) < 0.06f && p.y > _goalHeight - 0.06f;
                bool pinned = onGoalMouth || onGroundBar || onBackTopBar;

                var nbrs = new int[nodeNeighbors[i].Count];
                nodeNeighbors[i].CopyTo(nbrs);
                _nodes[i] = new NetNode
                {
                    RestPos = p,
                    Pos = p,
                    Vel = Vector3.zero,
                    Pinned = pinned,
                    Neighbors = nbrs,
                };
            }
        }

        private static int FindOrAddNode(List<Vector3> positions, List<HashSet<int>> neighbors, Vector3 p)
        {
            for (int i = 0; i < positions.Count; i++)
            {
                if ((positions[i] - p).sqrMagnitude < 0.0004f) return i;
            }
            positions.Add(p);
            neighbors.Add(new HashSet<int>());
            return positions.Count - 1;
        }

        private static void LinkNodes(List<HashSet<int>> neighbors, int a, int b)
        {
            if (a == b) return;
            neighbors[a].Add(b);
            neighbors[b].Add(a);
        }

        /// <summary>Applies an explicit localized impulse wave to the net (world coordinates).</summary>
        public void ApplyImpulse(Vector3 worldPos, Vector3 worldVelocity)
        {
            if (_nodes == null) return;
            Vector3 localPos = transform.InverseTransformPoint(worldPos);
            Vector3 localVel = transform.InverseTransformVector(worldVelocity);
            float radSq = (_ballInfluenceRadius * 1.4f) * (_ballInfluenceRadius * 1.4f);

            for (int i = 0; i < _nodes.Length; i++)
            {
                if (_nodes[i].Pinned) continue;
                Vector3 diff = _nodes[i].Pos - localPos;
                float d2 = diff.sqrMagnitude;
                if (d2 > radSq) continue;
                float falloff = Mathf.Exp(-d2 / (0.35f * _ballInfluenceRadius * _ballInfluenceRadius));
                Vector3 push = localVel * 0.55f + (d2 > 1e-4f ? diff.normalized * 4.5f : new Vector3(0f, 0f, _goalSign * 4.5f));
                _nodes[i].Vel += push * (_impactImpulseScale * falloff);
            }
        }

        private void LateUpdate()
        {
            if (_mesh == null || _nodes == null) return;
            if (_mc == null) _mc = FindFirstObjectByType<SinglePlayerMatchController>();
            if (_ball == null && _mc != null) _ball = _mc.BallTransform;

            float dt = Time.deltaTime;
            if (dt <= 1e-5f) return;
            dt = Mathf.Min(dt, 0.033f);

            ApplyBallInteraction(dt);
            StepSprings(dt);
            WriteVertices();
        }

        private void ApplyBallInteraction(float dt)
        {
            if (_ball == null) return;

            Vector3 ballWorldPos = _ball.position;
            Vector3 ballWorldVel = Vector3.zero;
            bool inThisNet = false;

            if (_mc != null && _mc.Session != null)
            {
                var sb = _mc.Session.Sim.State.Ball;
                inThisNet = sb.InNet == _goalSign;
                ballWorldVel = new Vector3(sb.Velocity.X, sb.Velocity.Y, sb.Velocity.Z);
            }
            if (_hasPrevBall && ballWorldVel.sqrMagnitude < 0.1f)
                ballWorldVel = (ballWorldPos - _prevBallPos) / Mathf.Max(0.001f, dt);
            _prevBallPos = ballWorldPos;
            _hasPrevBall = true;

            Vector3 localBall = transform.InverseTransformPoint(ballWorldPos);
            Vector3 localVel = transform.InverseTransformVector(ballWorldVel);

            // Quick AABB reject when ball is far from this goal box
            float zMin = Mathf.Min(_goalLineZ, _netMaxZ) - 1.2f;
            float zMax = Mathf.Max(_goalLineZ, _netMaxZ) + 1.2f;
            if (localBall.z < zMin || localBall.z > zMax || Mathf.Abs(localBall.x) > _goalHalfWidth + 1.5f || localBall.y > _goalHeight + 1.4f)
                return;

            float speed = localVel.magnitude;
            // Side-netting or goal-net impact check
            float rInfl = _ballInfluenceRadius;
            float rInflSq = rInfl * rInfl;
            bool hitTriggered = false;

            for (int i = 0; i < _nodes.Length; i++)
            {
                if (_nodes[i].Pinned) continue;
                Vector3 toNode = _nodes[i].Pos - localBall;
                float d2 = toNode.sqrMagnitude;
                if (d2 > rInflSq) continue;

                float d = Mathf.Sqrt(d2);
                float weight = 1f - (d / rInfl);
                weight = weight * weight;

                Vector3 pushDir = speed > 1.5f
                    ? (localVel.normalized * 0.65f + (d > 1e-3f ? toNode / d * 0.35f : new Vector3(0f, 0f, _goalSign)))
                    : (d > 1e-3f ? toNode / d : new Vector3(0f, 0f, _goalSign));

                float pushMag = Mathf.Max(inThisNet ? 5.5f : 2.2f, speed * 0.62f);
                _nodes[i].Vel += pushDir.normalized * (pushMag * weight * _impactImpulseScale * dt * 12f);

                // Keep net outside ball radius
                float minDist = 0.28f;
                if (d < minDist && d > 1e-4f)
                    _nodes[i].Pos = Vector3.Lerp(_nodes[i].Pos, localBall + (toNode / d) * minDist, 0.55f);
                hitTriggered = true;
            }

            if (inThisNet && hitTriggered && Time.unscaledTime - _lastImpulseTime > 0.35f && speed > 4f)
            {
                _lastImpulseTime = Time.unscaledTime;
                ApplyImpulse(ballWorldPos, ballWorldVel * 0.45f);
            }
        }

        private void StepSprings(float dt)
        {
            float t = Time.time;
            // Two small explicit spring substeps for crisp wave propagation without instability
            int subSteps = 2;
            float sdt = dt / subSteps;
            float damp = Mathf.Exp(-_damping * sdt);

            for (int s = 0; s < subSteps; s++)
            {
                for (int i = 0; i < _nodes.Length; i++)
                {
                    if (_nodes[i].Pinned) continue;

                    Vector3 disp = _nodes[i].Pos - _nodes[i].RestPos;
                    Vector3 force = -_anchorStiffness * disp;

                    int[] nbrs = _nodes[i].Neighbors;
                    if (nbrs != null && nbrs.Length > 0)
                    {
                        Vector3 nbrDispSum = Vector3.zero;
                        for (int k = 0; k < nbrs.Length; k++)
                            nbrDispSum += (_nodes[nbrs[k]].Pos - _nodes[nbrs[k]].RestPos);
                        Vector3 avgNbrDisp = nbrDispSum / nbrs.Length;
                        force += _waveStiffness * (avgNbrDisp - disp);
                    }

                    // Gentle stadium breeze flutter on loose mesh
                    float breeze = Mathf.Sin(t * 2.1f + _nodes[i].RestPos.x * 0.9f + _ambientFlutterPhase) * 0.14f;
                    force.z += breeze;

                    _nodes[i].Vel = (_nodes[i].Vel + force * sdt) * damp;
                }

                for (int i = 0; i < _nodes.Length; i++)
                {
                    if (_nodes[i].Pinned) continue;
                    _nodes[i].Pos += _nodes[i].Vel * sdt;
                    Vector3 disp = _nodes[i].Pos - _nodes[i].RestPos;
                    if (disp.sqrMagnitude > _maxDisplacement * _maxDisplacement)
                    {
                        _nodes[i].Pos = _nodes[i].RestPos + disp.normalized * _maxDisplacement;
                        _nodes[i].Vel *= 0.6f;
                    }
                    if (_nodes[i].Pos.y < 0.01f)
                    {
                        _nodes[i].Pos.y = 0.01f;
                        if (_nodes[i].Vel.y < 0f) _nodes[i].Vel.y = 0f;
                    }
                }
            }
        }

        private void WriteVertices()
        {
            bool anyMoved = false;
            for (int i = 0; i < _renderVerts.Length; i++)
            {
                Vector3 np = _nodes[_vertToNode[i]].Pos;
                if ((np - _renderVerts[i]).sqrMagnitude > 1e-7f) anyMoved = true;
                _renderVerts[i] = np;
            }
            if (!anyMoved) return;

            _mesh.vertices = _renderVerts;
            _mesh.RecalculateNormals();
        }

        private void OnDestroy()
        {
            if (_mesh != null) Destroy(_mesh);
        }
    }
}
