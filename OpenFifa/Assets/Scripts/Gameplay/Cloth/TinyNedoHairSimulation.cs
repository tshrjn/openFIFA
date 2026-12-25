using System.Collections.Generic;
using OpenFifa.Core;
using UnityEngine;

namespace OpenFifa.Gameplay
{
    /// <summary>
    /// Real-time Tiny-NeDO v3 Hair Dynamics Controller (SRP-Batcher safe, zero dead compute!).
    /// - Uses a per-player cloned material instance (never MaterialPropertyBlock!) so URP SRP Batcher
    ///   remains 100% active while updating _HairInertia in UnityPerMaterial CBUFFER.
    /// - All 3D hair styles (Short, Curly, Tied) receive smooth quadratic root-to-tip inertia sway
    ///   with per-lock phase variation across outer strand cards.
    /// - HairStyle.Tied additionally runs the GPU Cosserat Elastic Rod loop (TinyNedoHairRods.compute,
    ///   cached kernels &amp; buffers) and binds _RibbonPos / _RibbonNorm + _TINY_NEDO_HAIR_RODS directly
    ///   onto the OpenFifa/Hair material so the rendered 3D ponytail deforms live on the GPU!
    /// </summary>
    [DefaultExecutionOrder(205)] // after the animation driver (100), replay (150) and camera (200) have posed the frame
    public sealed class TinyNedoHairSimulation : MonoBehaviour
    {
        public const string HairRodsComputePath = "Cloth/TinyNedoHairRods";
        public const string TinyNedoV3WeightsPath = "Cloth/tiny_nedo_v3_w32.f16";
        public const string HairRodsKeyword = "_TINY_NEDO_HAIR_RODS";

        private static readonly int HairInertiaId = Shader.PropertyToID("_HairInertia");
        private static readonly int RibbonPosId = Shader.PropertyToID("_RibbonPos");
        private static readonly int RibbonNormId = Shader.PropertyToID("_RibbonNorm");
        private static readonly int RibbonOffsetId = Shader.PropertyToID("_RibbonVertOffset");
        private static readonly int RibbonCountId = Shader.PropertyToID("_RibbonVertCount");

        private const float SegmentLength = 0.017f;
        private const float RibbonWidth = 0.011f;

        [Header("Tiny-NeDO Hair Dynamics")]
        [SerializeField] private float _maxSimDistance = 14f;
        [SerializeField] private float _stretchStiffness = 220f;
        [SerializeField] private float _bendStiffness = 0.03f; // explicit step: stable up to ~0.05 at 30 fps
        [SerializeField] private float _windDrag = 10f;
        [SerializeField] private float _damping = 6.5f;

        private Transform _headBone;
        private Transform _hairRoot;
        private MeshRenderer _hairRenderer;
        private Material _instanceMat;
        private HairStyle _style;
        private int _ponytailVertOffset;
        private Vector3 _prevHeadPos;
        private Vector3 _smoothedHeadVel;
        private bool _initialized;

        private ComputeShader _rodShader;
        private int _kClear, _kGrad, _kInt, _kCon, _kCol, _kRib;
        private ComputeBuffer _posBuf, _velBuf, _gradBuf, _segBuf, _segMetaBuf, _bendBuf, _bendMetaBuf, _pinBuf;
        private ComputeBuffer _ribbonPosBuf, _ribbonNormBuf;
        private Vector3[] _rootLocalOffsets;
        private Vector4[] _pinUpload;
        private Vector4[] _posUpload;
        private Vector4[] _velUpload;
        private int _numStrands, _nodesPerStrand, _numNodes, _numSegs, _numBends;
        private bool _gpuActive;
        private bool _rodsBoundOnMat;

        public bool IsGpuActive => _gpuActive;
        public int StrandNodeCount => _numNodes;

        public static bool SupportsHardwareHairCompute()
        {
            if (!SystemInfo.supportsComputeShaders) return false;
            var gpu = (SystemInfo.graphicsDeviceName ?? string.Empty).ToLowerInvariant();
            if (gpu.Contains("llvmpipe") || gpu.Contains("swiftshader") || gpu.Contains("software")) return false;
            return true;
        }

        public void Initialize(Transform headBone, Transform hairRoot, MeshRenderer hairRenderer, HairStyle style, int ponytailVertOffset = -1)
        {
            ReleaseResources();
            _headBone = headBone;
            _hairRoot = hairRoot;
            _hairRenderer = hairRenderer;
            _style = style;
            _ponytailVertOffset = ponytailVertOffset;
            if (_headBone == null || _hairRoot == null || _hairRenderer == null) return;

            // Dedicated per-player material instance keeps URP SRP Batcher 100% active (zero MPB break!).
            var srcMat = _hairRenderer.sharedMaterial;
            if (srcMat != null)
            {
                _instanceMat = new Material(srcMat) { name = srcMat.name + "_Dyn", hideFlags = HideFlags.DontSave };
                _hairRenderer.sharedMaterial = _instanceMat;
            }

            _prevHeadPos = _headBone.position;
            _smoothedHeadVel = Vector3.zero;
            _initialized = true;

            if (SupportsHardwareHairCompute() && style == HairStyle.Tied && _ponytailVertOffset >= 0)
            {
                TryInitGpuTiedRods();
            }
        }

        private void TryInitGpuTiedRods()
        {
            var template = Resources.Load<ComputeShader>(HairRodsComputePath);
            if (template == null || _instanceMat == null) return;
            _rodShader = Instantiate(template);

            // Exact match to HairCapBuilder.TiedPonytailStrandCount (24 strands x 6 nodes = 144 nodes -> 288 ribbon verts)
            _numStrands = HairCapBuilder.TiedPonytailStrandCount;
            _nodesPerStrand = HairCapBuilder.TiedPonytailNodesPerStrand;
            _numNodes = _numStrands * _nodesPerStrand;

            _posUpload = new Vector4[_numNodes];
            _velUpload = new Vector4[_numNodes];
            _pinUpload = new Vector4[_numNodes];
            _rootLocalOffsets = new Vector3[_numStrands];
            var segs = new List<uint>();
            var segMeta = new List<Vector4>();
            var bends = new List<uint>();
            var bendMeta = new List<Vector4>();

            for (int s = 0; s < _numStrands; s++)
            {
                float ang = (s / (float)_numStrands) * Mathf.PI * 2f;
                Vector3 rootKit = new Vector3(Mathf.Cos(ang) * 0.015f, 0.278f + Mathf.Sin(ang) * 0.012f, -0.130f);
                _rootLocalOffsets[s] = HairCapBuilder.KitToBone(rootKit);
                for (int k = 0; k < _nodesPerStrand; k++)
                {
                    int idx = s * _nodesPerStrand + k;
                    if (k > 0)
                    {
                        segs.Add((uint)(idx - 1));
                        segs.Add((uint)idx);
                        segMeta.Add(new Vector4(SegmentLength, _stretchStiffness, 0f, 0f));
                    }
                    if (k >= 2)
                    {
                        bends.Add((uint)(idx - 2));
                        bends.Add((uint)(idx - 1));
                        bends.Add((uint)idx);
                        bends.Add(0u);
                        bendMeta.Add(new Vector4(_bendStiffness, SegmentLength, SegmentLength, 0f));
                    }
                }
            }

            _numSegs = segMeta.Count;
            _numBends = bendMeta.Count;
            _posBuf = new ComputeBuffer(_numNodes, 16);
            _velBuf = new ComputeBuffer(_numNodes, 16);
            _gradBuf = new ComputeBuffer(_numNodes * 4, 4);
            _segBuf = new ComputeBuffer(_numSegs, 8);
            _segMetaBuf = new ComputeBuffer(_numSegs, 16);
            _bendBuf = new ComputeBuffer(Mathf.Max(1, _numBends), 16);
            _bendMetaBuf = new ComputeBuffer(Mathf.Max(1, _numBends), 16);
            _pinBuf = new ComputeBuffer(_numNodes, 16);
            _ribbonPosBuf = new ComputeBuffer(_numNodes * 2, 16);
            _ribbonNormBuf = new ComputeBuffer(_numNodes * 2, 16);

            _segBuf.SetData(segs);
            _segMetaBuf.SetData(segMeta);
            _bendBuf.SetData(bends);
            _bendMetaBuf.SetData(bendMeta);
            SeedRodsAtRest();

            // Cache kernels & static buffer bindings ONCE at init (zero per-frame lookup overhead!).
            _kClear = _rodShader.FindKernel("ClearRodGrad");
            _kGrad = _rodShader.FindKernel("RodStretchBendGrad");
            _kInt = _rodShader.FindKernel("IntegrateRods");
            _kCon = _rodShader.FindKernel("ConstrainRods");
            _kCol = _rodShader.FindKernel("RodHeadCollide");
            _kRib = _rodShader.FindKernel("BuildHairRibbons");

            _rodShader.SetBuffer(_kClear, "_GradU32", _gradBuf);
            _rodShader.SetBuffer(_kGrad, "_RodSegs", _segBuf);
            _rodShader.SetBuffer(_kGrad, "_RodSegMeta", _segMetaBuf);
            _rodShader.SetBuffer(_kGrad, "_RodBends", _bendBuf);
            _rodShader.SetBuffer(_kGrad, "_RodBendMeta", _bendMetaBuf);
            _rodShader.SetBuffer(_kGrad, "_PosCurr", _posBuf);
            _rodShader.SetBuffer(_kGrad, "_VelCurr", _velBuf);
            _rodShader.SetBuffer(_kGrad, "_GradU32", _gradBuf);
            _rodShader.SetBuffer(_kInt, "_PosCurr", _posBuf);
            _rodShader.SetBuffer(_kInt, "_VelCurr", _velBuf);
            _rodShader.SetBuffer(_kInt, "_GradU32", _gradBuf);
            _rodShader.SetBuffer(_kCon, "_RodPins", _pinBuf);
            _rodShader.SetBuffer(_kCon, "_RodSegMeta", _segMetaBuf);
            _rodShader.SetBuffer(_kCon, "_PosCurr", _posBuf);
            _rodShader.SetBuffer(_kCon, "_VelCurr", _velBuf);
            _rodShader.SetBuffer(_kCol, "_RodPins", _pinBuf);
            _rodShader.SetBuffer(_kCol, "_PosCurr", _posBuf);
            _rodShader.SetBuffer(_kCol, "_VelCurr", _velBuf);
            _rodShader.SetBuffer(_kRib, "_PosCurr", _posBuf);
            _rodShader.SetBuffer(_kRib, "_RibbonPos", _ribbonPosBuf);
            _rodShader.SetBuffer(_kRib, "_RibbonNorm", _ribbonNormBuf);

            _instanceMat.SetFloat(RibbonOffsetId, _ponytailVertOffset);
            _instanceMat.SetFloat(RibbonCountId, _numNodes * 2);
            _gpuActive = true;
        }

        private void LateUpdate()
        {
            if (!_initialized || _headBone == null || _hairRoot == null || _instanceMat == null) return;
            float dt = Mathf.Clamp(Time.deltaTime, 1e-4f, 0.033f);

            Vector3 headPos = _headBone.position;
            if (Time.deltaTime <= 0f && _rodsBoundOnMat && (headPos - _prevHeadPos).sqrMagnitude < 1e-6f)
            {
                // Time is frozen (offside presentation, pause): hold the strands, but keep the ribbons facing the camera.
                var frozenCam = Camera.main;
                if (frozenCam != null)
                {
                    Vector3 eye = frozenCam.transform.position;
                    _rodShader.SetVector("_CamPosWidth", new Vector4(eye.x, eye.y, eye.z, RibbonWidth));
                    _rodShader.Dispatch(_kRib, (_numNodes + 63) / 64, 1, 1);
                }
                return;
            }
            Vector3 instVel = (headPos - _prevHeadPos) / dt;
            _prevHeadPos = headPos;
            bool teleported = instVel.sqrMagnitude > 225f;
            if (teleported) instVel = Vector3.zero;
            _smoothedHeadVel = Vector3.Lerp(_smoothedHeadVel, Vector3.ClampMagnitude(instVel, 10f), Mathf.Clamp01(dt * _damping));

            // Nothing below is visible while LOD0 is not drawn; the rods reseed from the head pose when it returns.
            if (_hairRenderer == null || !_hairRenderer.isVisible)
            {
                SetRodsBound(false);
                return;
            }

            float swayScale = _style == HairStyle.Tied ? 0.0028f : (_style == HairStyle.Curly ? 0.0018f : 0.0014f);
            Vector3 localLag = _hairRoot.InverseTransformDirection(-_smoothedHeadVel);
            localLag = Vector3.ClampMagnitude(localLag, 6f);
            _instanceMat.SetVector(HairInertiaId, new Vector4(localLag.x, localLag.y, localLag.z, swayScale));

            if (!_gpuActive || _rodShader == null) return;
            var cam = Camera.main;
            bool inRange = cam != null && (cam.transform.position - headPos).sqrMagnitude <= _maxSimDistance * _maxSimDistance;
            if (!inRange)
            {
                SetRodsBound(false);
                return;
            }

            // Rods live in world space and are not stepped while out of range, so they restart from the current
            // head pose on wake and on teleports instead of stretching back to where they were last simulated.
            if (!_rodsBoundOnMat || teleported) SeedRodsAtRest();
            DispatchRodStep(headPos, cam.transform.position, dt);
            SetRodsBound(true);
        }

        /// <summary>Puts every strand at rest hanging from its current scalp root, trailing slightly behind the head.</summary>
        private void SeedRodsAtRest()
        {
            Vector3 headPos = _headBone.position;
            for (int s = 0; s < _numStrands; s++)
            {
                Vector3 rootW = _hairRoot.TransformPoint(_rootLocalOffsets[s]);
                Vector3 back = Vector3.ProjectOnPlane(rootW - headPos, Vector3.up).normalized;
                Vector3 step = (Vector3.down + back * 0.22f).normalized * SegmentLength;
                for (int k = 0; k < _nodesPerStrand; k++)
                {
                    int idx = s * _nodesPerStrand + k;
                    Vector3 p = rootW + step * k;
                    _posUpload[idx] = new Vector4(p.x, p.y, p.z, k == 0 ? 0f : 1f);
                    _pinUpload[idx] = new Vector4(p.x, p.y, p.z, k == 0 ? 1f : 0f);
                }
            }
            _posBuf.SetData(_posUpload);
            _velBuf.SetData(_velUpload);
            _pinBuf.SetData(_pinUpload);
        }

        private void SetRodsBound(bool active)
        {
            if (_instanceMat == null || _rodsBoundOnMat == active) return;
            _rodsBoundOnMat = active;
            if (active)
            {
                _instanceMat.SetBuffer(RibbonPosId, _ribbonPosBuf);
                _instanceMat.SetBuffer(RibbonNormId, _ribbonNormBuf);
                _instanceMat.EnableKeyword(HairRodsKeyword);
            }
            else
            {
                _instanceMat.DisableKeyword(HairRodsKeyword);
            }
        }

        private void DispatchRodStep(Vector3 headPos, Vector3 camPos, float dt)
        {
            for (int s = 0; s < _numStrands; s++)
            {
                Vector3 rw = _hairRoot.TransformPoint(_rootLocalOffsets[s]);
                _pinUpload[s * _nodesPerStrand] = new Vector4(rw.x, rw.y, rw.z, 1f);
            }
            _pinBuf.SetData(_pinUpload);

            _rodShader.SetInt("_NumNodes", _numNodes);
            _rodShader.SetInt("_NumSegs", _numSegs);
            _rodShader.SetInt("_NumBends", _numBends);
            _rodShader.SetInt("_NumStrands", _numStrands);
            _rodShader.SetInt("_NodesPerStrand", _nodesPerStrand);
            _rodShader.SetFloat("_RodDt", dt);
            _rodShader.SetFloat("_RodDamping", _damping);
            // Still air: the strands' own world velocity already produces the headwind while running.
            _rodShader.SetVector("_WindDrag", new Vector4(0f, 0f, 0f, _windDrag));
            _rodShader.SetVector("_HeadVel", _smoothedHeadVel);
            _rodShader.SetVector("_HeadCenterRadius", new Vector4(headPos.x, headPos.y + 0.06f, headPos.z, 0.095f));
            _rodShader.SetVector("_HeadAxesScale", new Vector4(0.95f, 1.12f, 1.18f, 0.35f));
            _rodShader.SetVector("_CamPosWidth", new Vector4(camPos.x, camPos.y, camPos.z, RibbonWidth));

            _rodShader.Dispatch(_kClear, (_numNodes * 4 + 63) / 64, 1, 1);
            _rodShader.Dispatch(_kGrad, (Mathf.Max(_numSegs, _numBends) + 63) / 64, 1, 1);
            _rodShader.Dispatch(_kInt, (_numNodes + 63) / 64, 1, 1);
            _rodShader.Dispatch(_kCon, (_numStrands + 7) / 8, 1, 1);
            _rodShader.Dispatch(_kCol, (_numNodes + 63) / 64, 1, 1);
            _rodShader.Dispatch(_kRib, (_numNodes + 63) / 64, 1, 1);
        }

        private void OnDestroy() => ReleaseResources();

        private void ReleaseResources()
        {
            SetRodsBound(false);
            _gpuActive = false;
            if (_instanceMat != null) { Destroy(_instanceMat); _instanceMat = null; }
            if (_rodShader != null) { Destroy(_rodShader); _rodShader = null; }
            _posBuf?.Release(); _posBuf = null;
            _velBuf?.Release(); _velBuf = null;
            _gradBuf?.Release(); _gradBuf = null;
            _segBuf?.Release(); _segBuf = null;
            _segMetaBuf?.Release(); _segMetaBuf = null;
            _bendBuf?.Release(); _bendBuf = null;
            _bendMetaBuf?.Release(); _bendMetaBuf = null;
            _pinBuf?.Release(); _pinBuf = null;
            _ribbonPosBuf?.Release(); _ribbonPosBuf = null;
            _ribbonNormBuf?.Release(); _ribbonNormBuf = null;
        }
    }
}
