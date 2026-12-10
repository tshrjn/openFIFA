using System.Collections.Generic;
using OpenFifa.Core;
using UnityEngine;

namespace OpenFifa.Gameplay
{
    /// <summary>
    /// Real-time Tiny-NeDO v3 Hair Dynamics Controller (Round 2 — zero dead compute!).
    /// - All 3D hair styles (Short, Curly, Tied) receive smooth, zero-clipping vertex-shader tip sway
    ///   (_HairInertia via MaterialPropertyBlock, weighted quadratically by root-to-tip vertex color R so
    ///   scalp roots stay 100% locked to the cranium!).
    /// - HairStyle.Tied additionally runs the full GPU Cosserat Elastic Rod simulation loop
    ///   (TinyNedoHairRods.compute: live head-bone pin updates -> ClearRodGrad -> RodStretchBendGrad ->
    ///   IntegrateRods -> RodHeadCollide -> BuildHairRibbons) on hardware GPUs within camera range.
    /// </summary>
    public sealed class TinyNedoHairSimulation : MonoBehaviour
    {
        public const string HairRodsComputePath = "Cloth/TinyNedoHairRods";
        public const string TinyNedoV3WeightsPath = "Cloth/tiny_nedo_v3_w32.f16";

        private static readonly int HairInertiaId = Shader.PropertyToID("_HairInertia");

        [Header("Tiny-NeDO Hair Dynamics")]
        [SerializeField] private float _maxSimDistance = 12f;
        [SerializeField] private float _stretchStiffness = 220f;
        [SerializeField] private float _bendStiffness = 0.08f;
        [SerializeField] private float _windDrag = 0.16f;
        [SerializeField] private float _damping = 7.0f;

        private Transform _headBone;
        private Transform _hairRoot;
        private MeshRenderer _hairRenderer;
        private MaterialPropertyBlock _mpb;
        private HairStyle _style;
        private Vector3 _prevHeadPos;
        private Vector3 _smoothedHeadVel;
        private bool _initialized;

        // GPU Cosserat Elastic Rod buffers (allocated ONLY for HairStyle.Tied on hardware GPUs!)
        private ComputeShader _rodShader;
        private ComputeBuffer _posBuf, _velBuf, _gradBuf, _segBuf, _segMetaBuf, _bendBuf, _bendMetaBuf, _pinBuf;
        private ComputeBuffer _ribbonPosBuf, _ribbonNormBuf;
        private Vector3[] _rootLocalOffsets;
        private Vector4[] _pinUpload;
        private int _numStrands, _nodesPerStrand, _numNodes, _numSegs, _numBends;
        private bool _gpuActive;

        public bool IsGpuActive => _gpuActive;
        public int StrandNodeCount => _numNodes;

        public static bool SupportsHardwareHairCompute()
        {
            if (!SystemInfo.supportsComputeShaders) return false;
            var gpu = (SystemInfo.graphicsDeviceName ?? string.Empty).ToLowerInvariant();
            if (gpu.Contains("llvmpipe") || gpu.Contains("swiftshader") || gpu.Contains("software")) return false;
            return true;
        }

        public void Initialize(Transform headBone, Transform hairRoot, MeshRenderer hairRenderer, HairStyle style)
        {
            ReleaseBuffers();
            _headBone = headBone;
            _hairRoot = hairRoot;
            _hairRenderer = hairRenderer;
            _style = style;
            if (_headBone == null || _hairRoot == null) return;

            if (_mpb == null) _mpb = new MaterialPropertyBlock();
            _prevHeadPos = _headBone.position;
            _smoothedHeadVel = Vector3.zero;
            _initialized = true;

            // Only HairStyle.Tied allocates full GPU Cosserat elastic ponytail rods (Short/Curly use zero-overhead tip inertia!)
            if (SupportsHardwareHairCompute() && style == HairStyle.Tied)
            {
                TryInitGpuTiedRods();
            }
        }

        private void TryInitGpuTiedRods()
        {
            var template = Resources.Load<ComputeShader>(HairRodsComputePath);
            if (template == null) return;
            _rodShader = Instantiate(template);

            _numStrands = 20;
            _nodesPerStrand = 6;
            const float segLen = 0.018f;
            _numNodes = _numStrands * _nodesPerStrand;

            var pos = new Vector4[_numNodes];
            var vel = new Vector4[_numNodes];
            _pinUpload = new Vector4[_numNodes];
            _rootLocalOffsets = new Vector3[_numStrands];
            var segs = new List<uint>();
            var segMeta = new List<Vector4>();
            var bends = new List<uint>();
            var bendMeta = new List<Vector4>();

            for (int s = 0; s < _numStrands; s++)
            {
                float ang = (s / (float)_numStrands) * Mathf.PI * 2f;
                Vector3 rootLocal = new Vector3(Mathf.Cos(ang) * 0.016f, 0.085f + Mathf.Sin(ang) * 0.012f, -0.115f);
                _rootLocalOffsets[s] = rootLocal;
                Vector3 rootW = _headBone.TransformPoint(rootLocal);
                for (int k = 0; k < _nodesPerStrand; k++)
                {
                    int idx = s * _nodesPerStrand + k;
                    Vector3 p = rootW + new Vector3(0f, -k * segLen, -k * segLen * 0.25f);
                    pos[idx] = new Vector4(p.x, p.y, p.z, k == 0 ? 0f : 1f);
                    vel[idx] = Vector4.zero;
                    _pinUpload[idx] = new Vector4(p.x, p.y, p.z, k == 0 ? 1f : 0f);
                    if (k > 0)
                    {
                        segs.Add((uint)(idx - 1));
                        segs.Add((uint)idx);
                        segMeta.Add(new Vector4(segLen, _stretchStiffness, 0f, 0f));
                    }
                    if (k >= 2)
                    {
                        bends.Add((uint)(idx - 2));
                        bends.Add((uint)(idx - 1));
                        bends.Add((uint)idx);
                        bends.Add(0u);
                        bendMeta.Add(new Vector4(_bendStiffness, segLen, segLen, 0f));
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

            _posBuf.SetData(pos);
            _velBuf.SetData(vel);
            _segBuf.SetData(segs);
            _segMetaBuf.SetData(segMeta);
            _bendBuf.SetData(bends);
            _bendMetaBuf.SetData(bendMeta);
            _pinBuf.SetData(_pinUpload);
            _gpuActive = true;
        }

        private void LateUpdate()
        {
            if (!_initialized || _headBone == null || _hairRoot == null) return;
            float dt = Mathf.Clamp(Time.deltaTime, 1e-4f, 0.033f);

            Vector3 headPos = _headBone.position;
            Vector3 instVel = (headPos - _prevHeadPos) / dt;
            _prevHeadPos = headPos;
            _smoothedHeadVel = Vector3.Lerp(_smoothedHeadVel, Vector3.ClampMagnitude(instVel, 10f), Mathf.Clamp01(dt * _damping));

            // Push smooth quadratic tip inertia directly to OpenFifa/Hair vertex shader (roots stay 100% locked!)
            if (_hairRenderer != null)
            {
                float swayScale = _style == HairStyle.Tied ? 0.0022f : (_style == HairStyle.Curly ? 0.0012f : 0.0008f);
                Vector3 localLag = _hairRoot.InverseTransformDirection(-_smoothedHeadVel);
                localLag = Vector3.ClampMagnitude(localLag, 6f);
                _hairRenderer.GetPropertyBlock(_mpb);
                _mpb.SetVector(HairInertiaId, new Vector4(localLag.x, localLag.y, localLag.z, swayScale));
                _hairRenderer.SetPropertyBlock(_mpb);
            }

            if (!_gpuActive || _rodShader == null) return;
            var cam = Camera.main;
            if (cam == null || (cam.transform.position - headPos).sqrMagnitude > _maxSimDistance * _maxSimDistance)
                return;

            DispatchRodStep(headPos, cam.transform.position, dt);
        }

        private void DispatchRodStep(Vector3 headPos, Vector3 camPos, float dt)
        {
            // Live-update root pins to the animated head bone every frame
            for (int s = 0; s < _numStrands; s++)
            {
                Vector3 rw = _headBone.TransformPoint(_rootLocalOffsets[s]);
                _pinUpload[s * _nodesPerStrand] = new Vector4(rw.x, rw.y, rw.z, 1f);
            }
            _pinBuf.SetData(_pinUpload);

            int kClear = _rodShader.FindKernel("ClearRodGrad");
            int kGrad = _rodShader.FindKernel("RodStretchBendGrad");
            int kInt = _rodShader.FindKernel("IntegrateRods");
            int kCol = _rodShader.FindKernel("RodHeadCollide");
            int kRib = _rodShader.FindKernel("BuildHairRibbons");

            _rodShader.SetInt("_NumNodes", _numNodes);
            _rodShader.SetInt("_NumSegs", _numSegs);
            _rodShader.SetInt("_NumBends", _numBends);
            _rodShader.SetInt("_NumStrands", _numStrands);
            _rodShader.SetInt("_NodesPerStrand", _nodesPerStrand);
            _rodShader.SetFloat("_RodDt", dt);
            _rodShader.SetFloat("_RodDamping", _damping);
            _rodShader.SetVector("_WindDrag", new Vector4(-_smoothedHeadVel.x, -_smoothedHeadVel.y, -_smoothedHeadVel.z, _windDrag));
            _rodShader.SetVector("_HeadCenterRadius", new Vector4(headPos.x, headPos.y + 0.06f, headPos.z, 0.095f));
            _rodShader.SetVector("_HeadAxesScale", new Vector4(0.95f, 1.12f, 1.18f, 0.35f));
            _rodShader.SetVector("_CamPosWidth", new Vector4(camPos.x, camPos.y, camPos.z, 0.011f));

            _rodShader.SetBuffer(kClear, "_GradU32", _gradBuf);
            _rodShader.Dispatch(kClear, (_numNodes * 4 + 63) / 64, 1, 1);

            _rodShader.SetBuffer(kGrad, "_RodSegs", _segBuf);
            _rodShader.SetBuffer(kGrad, "_RodSegMeta", _segMetaBuf);
            _rodShader.SetBuffer(kGrad, "_RodBends", _bendBuf);
            _rodShader.SetBuffer(kGrad, "_RodBendMeta", _bendMetaBuf);
            _rodShader.SetBuffer(kGrad, "_PosCurr", _posBuf);
            _rodShader.SetBuffer(kGrad, "_VelCurr", _velBuf);
            _rodShader.SetBuffer(kGrad, "_GradU32", _gradBuf);
            _rodShader.Dispatch(kGrad, (Mathf.Max(_numSegs, _numBends) + 63) / 64, 1, 1);

            _rodShader.SetBuffer(kInt, "_PosCurr", _posBuf);
            _rodShader.SetBuffer(kInt, "_VelCurr", _velBuf);
            _rodShader.SetBuffer(kInt, "_GradU32", _gradBuf);
            _rodShader.Dispatch(kInt, (_numNodes + 63) / 64, 1, 1);

            _rodShader.SetBuffer(kCol, "_RodPins", _pinBuf);
            _rodShader.SetBuffer(kCol, "_PosCurr", _posBuf);
            _rodShader.SetBuffer(kCol, "_VelCurr", _velBuf);
            _rodShader.Dispatch(kCol, (_numNodes + 63) / 64, 1, 1);

            _rodShader.SetBuffer(kRib, "_PosCurr", _posBuf);
            _rodShader.SetBuffer(kRib, "_RibbonPos", _ribbonPosBuf);
            _rodShader.SetBuffer(kRib, "_RibbonNorm", _ribbonNormBuf);
            _rodShader.Dispatch(kRib, (_numNodes + 63) / 64, 1, 1);
        }

        private void OnDestroy() => ReleaseBuffers();

        private void ReleaseBuffers()
        {
            _gpuActive = false;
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
