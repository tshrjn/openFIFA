using System;
using System.Collections.Generic;
using UnityEngine;

namespace OpenFifa.Gameplay
{
    /// <summary>
    /// Real-time GPU neural cloth driver for OpenFootball players powered by Tiny-NeDO v3
    /// (off by default, see <see cref="GlobalEnabled"/>; 26.8 KB FP16 weights with Level-2 Super-Cluster V-Cycle in groupshared SRAM, Apache-2.0,
    /// adapted from wrong-nebula/tinyNeDO; falls back cleanly to v2 if v3 assets are absent).
    ///
    /// Features:
    /// - Lazy GPU buffer allocation (only allocates compute buffers when a player enters active range).
    /// - Dedicated LOD0-only cloned material instance so _TINY_NEDO_CLOTH never corrupts LOD1/LOD2.
    /// - Clean pose reset on sleep->wake transitions or >1.5m teleports (zero elastic stretch pop).
    /// - Anatomical Humanoid pin binding (chest/shoulders/upper-arms for jersey, hips for shorts).
    /// - Zero-readback StructuredBuffer output to OpenFifa/Kit Forward, Shadow, Depth &amp; MotionVectors.
    /// </summary>
    [DisallowMultipleComponent]
    [DefaultExecutionOrder(205)] // after the animation driver (100), replay (150) and camera (200) have posed the frame
    public sealed class TinyNedoJerseyCloth : MonoBehaviour
    {
        public const string WeightsV2ResourcePath = "Cloth/tiny_nedo_v2_w32.f16";
        public const string WeightsV3ResourcePath = "Cloth/tiny_nedo_v3_w32.f16";
        public const string NedoV2ShaderResourcePath = "Cloth/TinyNedoV2";
        public const string NedoV3SuperShaderResourcePath = "Cloth/TinyNedoV3Super";
        public const string PhysicsShaderResourcePath = "Cloth/TinyNedoPhysics";
        public const string ClothShaderKeyword = "_TINY_NEDO_CLOTH";

        /// <summary>
        /// Opt-in. The solver does not converge on the Athlete garment yet: at 4 iterations per frame the jersey sinks
        /// about 0.2 m within a second of standing still, and because particle travel is capped at 2 cm per step it
        /// trails metres behind a sprinting player. Until that is fixed players keep the skinned, NeDO-draped garment.
        /// </summary>
        public static bool GlobalEnabled = false;
        public static bool AllowSoftwareRenderer = false;
        public static int MaxConcurrentPlayers = 4;

        [Header("Solver (Tiny-NeDO v3)")]
        [Range(1, 3)] public int substeps = 1;
        [Range(2, 10)] public int iterations = 4;
        public float gravity = 9.81f;
        public float damping = 1.35f;
        public float stretchMu = 24f;
        public float areaBulkKa = 28f;
        public float windDrag = 0.22f;
        public float windLift = 0.08f;
        public Vector3 ambientWind = new Vector3(0.4f, 0f, -0.3f);

        [Header("LOD Activation")]
        public float MaxActiveDistance = 18f;

        private SkinnedMeshRenderer _lod0Renderer;
        private Material _material;
        private Material _sharedBaseMaterial;
        private Animator _animator;
        private ComputeShader _nedoShader;
        private ComputeShader _superShader;
        private ComputeShader _physicsShader;

        private GraphicsBuffer _weightsBuf, _posCurrBuf, _velCurrBuf, _inertialBuf, _candidateBuf;
        private GraphicsBuffer _predDispBuf, _gradBuf, _rawGradBuf, _lastGradBuf, _lastUpdateBuf;
        private GraphicsBuffer _logScaleBuf, _updateOutBuf, _reduceStatsBuf, _h0Buf, _vBuf, _dirBuf;
        private GraphicsBuffer _poolAccBuf, _coarseAccBuf, _coarseHBuf, _coarseOutBuf;
        private GraphicsBuffer _superIdBuf, _superInvBuf, _superRowBuf, _superNbrBuf;
        private GraphicsBuffer _superAccBuf, _superHBuf, _superOutBuf;
        private GraphicsBuffer _facesBuf, _dmBuf, _areaBuf, _hingesBuf, _hingeWBuf;
        private GraphicsBuffer _csrRowBuf, _csrNbrBuf, _clusterIdBuf, _clusterInvBuf, _coarseRowBuf, _coarseNbrBuf;
        private GraphicsBuffer _capsulesBuf, _pinTargetsBuf;
        private GraphicsBuffer _scatterBuf, _fullPosBuf, _fullNrmBuf, _normalAccBuf;

        private int _fullVertCount, _numVerts, _numFaces, _numHinges, _numClusters, _numSupers, _reduceParts, _numScatter;
        private int _kPrepare, _kVertGrad, _kElastic, _kDatApplyPred, _kDatApply, _kFinish;
        private int _kClearFull, _kAccumNormals, _kScatterFull;
        private int _kReduce, _kEncode, _kRestrict, _kCoarse1, _kCoarse2, _kProlong, _kUpdate, _kNedoFinish;
        private int _kSuperClear, _kSuperRestrict, _kSuperHop1, _kSuperHop2, _kSuperProlong;

        private readonly List<(int clothIdx, Transform bone, Vector3 localOffset)> _pinBindings =
            new List<(int, Transform, Vector3)>();
        private readonly List<BoneCapsuleSpec> _capsuleSpecs = new List<BoneCapsuleSpec>(8);
        private int[] _clothToFull;
        private Mesh _bakedPose;
        private float[] _restMass;
        private float[] _restPinned;
        private Vector4[] _resetPosUpload;
        private Vector4[] _resetVelUpload;
        private Vector4[] _pinTargetsUpload;
        private readonly Vector4[] _capsuleUpload = new Vector4[32 * 3];
        private readonly Vector3[] _prevCapsuleMid = new Vector3[32];
        private Vector3 _prevRootPos;
        private static readonly Vector4 InitialLogScaleRow = new Vector4(Mathf.Log(1e-4f), Mathf.Log(1e-4f), Mathf.Log(1e-4f), 0f);
        private static readonly Vector4[] InitialLogScale = { InitialLogScaleRow, InitialLogScaleRow };
        private static readonly List<Material> SlotScratch = new List<Material>(4);

        private static int _activeCountThisFrame;
        private static int _activeCountFrame = -1;

        private bool _configured;
        private bool _gpuAllocated;
        private bool _usingV3Super;
        private bool _ownsLod0Material;
        private bool _activeOnMaterial;

        private struct BoneCapsuleSpec
        {
            public Transform BoneA;
            public Transform BoneB;
            public float Radius;
            public Vector3 OffsetA;
            public Vector3 OffsetB;
        }

        public bool IsInitialized => _configured;
        public bool IsGpuAllocated => _gpuAllocated;
        public bool IsUsingV3Super => _usingV3Super;
        public bool IsSimulating => _gpuAllocated && _activeOnMaterial;
        public int ClothVertexCount => _numVerts;

        public bool Initialize(Material kitMaterial)
        {
            if (_configured)
            {
                if (kitMaterial != null && kitMaterial != _sharedBaseMaterial)
                {
                    SetMaterialActive(false);
                    _sharedBaseMaterial = kitMaterial;
                }
                return true;
            }
            if (!GlobalEnabled || !SystemInfo.supportsComputeShaders) return false;
            if (!AllowSoftwareRenderer && SystemInfo.graphicsDeviceName != null
                && (SystemInfo.graphicsDeviceName.IndexOf("llvmpipe", StringComparison.OrdinalIgnoreCase) >= 0
                    || SystemInfo.graphicsDeviceName.IndexOf("swiftshader", StringComparison.OrdinalIgnoreCase) >= 0))
                return false;
            if (kitMaterial == null) return false;

            _lod0Renderer = FindLod0Renderer();
            if (_lod0Renderer == null || _lod0Renderer.sharedMesh == null || !_lod0Renderer.sharedMesh.isReadable)
                return false;

            _sharedBaseMaterial = kitMaterial;
            _animator = GetComponentInChildren<Animator>();
            _prevRootPos = transform.position;
            _configured = true;
            return true;
        }

        private bool EnsureGpuAllocated()
        {
            if (_gpuAllocated) return true;
            if (!_configured || _lod0Renderer == null || _lod0Renderer.sharedMesh == null) return false;

            var weightsV3 = Resources.Load<TextAsset>(WeightsV3ResourcePath);
            var superTemplate = Resources.Load<ComputeShader>(NedoV3SuperShaderResourcePath);
            var weightsAsset = weightsV3 ?? Resources.Load<TextAsset>(WeightsV2ResourcePath);
            var nedoTemplate = Resources.Load<ComputeShader>(NedoV2ShaderResourcePath);
            var physTemplate = Resources.Load<ComputeShader>(PhysicsShaderResourcePath);
            if (weightsAsset == null || nedoTemplate == null || physTemplate == null) return false;

            var topo = TinyNedoMeshBuilder.BuildFromGarmentMesh(_lod0Renderer.sharedMesh, _lod0Renderer.transform);
            if (!topo.IsValid) return false;

            _nedoShader = Instantiate(nedoTemplate);
            _physicsShader = Instantiate(physTemplate);
            _usingV3Super = weightsV3 != null && superTemplate != null && topo.SuperInvSize != null && topo.SuperInvSize.Length > 0;
            if (_usingV3Super) _superShader = Instantiate(superTemplate);

            _material = new Material(_sharedBaseMaterial) { name = _sharedBaseMaterial.name + "_LOD0Cloth", hideFlags = HideFlags.DontSave };
            _ownsLod0Material = true;

            _fullVertCount = topo.FullVertexCount;
            _numVerts = topo.Positions.Length;
            _numFaces = topo.FaceArea.Length;
            _numHinges = topo.HingeWeights.Length;
            _numClusters = topo.ClusterInvSize.Length;
            _numSupers = _usingV3Super ? topo.SuperInvSize.Length : 0;
            _reduceParts = (_numVerts + 63) / 64;

            // GPU allocation is lazy, so it usually happens mid-match with the skeleton animated. Seed the
            // simulation and the bone-local pin offsets from the CURRENT skinned pose (BakeMesh), not the
            // bind-pose vertices, or every pin would be bound at its T-pose spot relative to an animated bone.
            // The rest shape (rest lengths, Dm^-1, areas) stays the bind pose computed by the mesh builder.
            _clothToFull = new int[_numVerts];
            _restMass = new float[_numVerts];
            _restPinned = topo.Pinned;
            _resetPosUpload = new Vector4[_numVerts];
            _resetVelUpload = new Vector4[_numVerts];
            for (int i = 0; i < _numVerts; i++)
            {
                _clothToFull[i] = (int)topo.ClothToFullMap[i];
                _restMass[i] = topo.Positions[i].w;
            }
            FillCurrentPose(topo.Positions);

            byte[] rawW = weightsAsset.bytes;
            uint[] packedW = new uint[rawW.Length / 4];
            Buffer.BlockCopy(rawW, 0, packedW, 0, rawW.Length);

            _weightsBuf = MakeBuf(packedW, 4);
            _posCurrBuf = MakeBuf(topo.Positions, 16);
            var velInit = new Vector4[_numVerts];
            for (int i = 0; i < _numVerts; i++) velInit[i] = new Vector4(0f, 0f, 0f, topo.Pinned[i]);
            _velCurrBuf = MakeBuf(velInit, 16);
            _inertialBuf = MakeBuf(topo.Positions, 16);
            _candidateBuf = MakeBuf(topo.Positions, 16);
            _predDispBuf = MakeEmptyBuf(_numVerts, 16);
            _gradBuf = MakeEmptyBuf(_numVerts * 4, 4);
            _rawGradBuf = MakeEmptyBuf(_numVerts, 16);
            _lastGradBuf = MakeEmptyBuf(_numVerts, 16);
            _lastUpdateBuf = MakeEmptyBuf(_numVerts, 16);
            _logScaleBuf = MakeBuf(InitialLogScale, 16);
            _updateOutBuf = MakeEmptyBuf(_numVerts, 16);

            _reduceStatsBuf = MakeEmptyBuf(_reduceParts, 16);
            _h0Buf = MakeEmptyBuf(_numVerts * 32, 4);
            _vBuf = MakeEmptyBuf(_numVerts * 32, 4);
            _dirBuf = MakeEmptyBuf(_numVerts, 16);
            _poolAccBuf = MakeEmptyBuf(32, 4);
            _coarseAccBuf = MakeEmptyBuf(_numClusters * 32, 4);
            _coarseHBuf = MakeEmptyBuf(_numClusters * 32, 4);
            _coarseOutBuf = MakeEmptyBuf(_numClusters * 32, 4);

            if (_usingV3Super)
            {
                _superIdBuf = MakeBuf(topo.SuperId, 4);
                _superInvBuf = MakeBuf(topo.SuperInvSize, 4);
                _superRowBuf = MakeBuf(topo.SuperRowPtr, 4);
                _superNbrBuf = MakeBuf(topo.SuperNeighbors, 4);
                _superAccBuf = MakeEmptyBuf(_numSupers * 32, 4);
                _superHBuf = MakeEmptyBuf(_numSupers * 32, 4);
                _superOutBuf = MakeEmptyBuf(_numSupers * 32, 4);
            }

            _facesBuf = MakeBuf(topo.Faces, 16);
            _dmBuf = MakeBuf(topo.FaceDmInv, 16);
            _areaBuf = MakeBuf(topo.FaceArea, 4);
            _hingesBuf = MakeBuf(topo.Hinges.Length > 0 ? topo.Hinges : new uint[4], 16);
            _hingeWBuf = MakeBuf(topo.HingeWeights.Length > 0 ? topo.HingeWeights : new float[1], 4);
            _csrRowBuf = MakeBuf(topo.CsrRowPtr, 4);
            _csrNbrBuf = MakeBuf(topo.CsrNeighbors, 4);
            _clusterIdBuf = MakeBuf(topo.ClusterId, 4);
            _clusterInvBuf = MakeBuf(topo.ClusterInvSize, 4);
            _coarseRowBuf = MakeBuf(topo.CoarseRowPtr, 4);
            _coarseNbrBuf = MakeBuf(topo.CoarseNeighbors, 4);
            _capsulesBuf = MakeEmptyBuf(32 * 3, 16);
            _pinTargetsBuf = MakeEmptyBuf(_numVerts, 16);
            _pinTargetsUpload = new Vector4[_numVerts];

            _numScatter = topo.ScatterMap.Length / 2;
            _scatterBuf = MakeBuf(topo.ScatterMap, 8);
            _fullPosBuf = MakeEmptyBuf(_fullVertCount, 16);
            _fullNrmBuf = MakeEmptyBuf(_fullVertCount, 16);
            _normalAccBuf = MakeEmptyBuf(_numVerts * 4, 4);

            BuildBonePinsAndCapsules(topo);
            CacheKernels();
            BindAllBuffers();

            _physicsShader.SetInt("_FullVertCount", _fullVertCount);
            _physicsShader.Dispatch(_kClearFull, (_fullVertCount + 63) / 64, 1, 1);

            _gpuAllocated = true;
            return true;
        }

        /// <summary>Writes the garment's current skinned world positions (w = mass) into <paramref name="dst"/>.</summary>
        private void FillCurrentPose(Vector4[] dst)
        {
            if (_bakedPose == null) _bakedPose = new Mesh { name = "TinyNedoBakedPose", hideFlags = HideFlags.DontSave };
            // useScale: false leaves the renderer's scale (per-player height) in the vertices, so only position and
            // rotation remain to be applied.
            _lod0Renderer.BakeMesh(_bakedPose, false);
            var baked = _bakedPose.vertices;
            var xform = _lod0Renderer.transform;
            var toWorld = Matrix4x4.TRS(xform.position, xform.rotation, Vector3.one);
            for (int i = 0; i < _numVerts; i++)
            {
                Vector3 wp = toWorld.MultiplyPoint3x4(baked[_clothToFull[i]]);
                dst[i] = new Vector4(wp.x, wp.y, wp.z, _restMass[i]);
            }
        }

        private void ResetToCurrentPose()
        {
            if (!_gpuAllocated || _lod0Renderer == null) return;
            FillCurrentPose(_resetPosUpload);
            for (int i = 0; i < _numVerts; i++)
                _resetVelUpload[i] = new Vector4(0f, 0f, 0f, _restPinned[i]);
            _posCurrBuf.SetData(_resetPosUpload);
            _inertialBuf.SetData(_resetPosUpload);
            _candidateBuf.SetData(_resetPosUpload);
            _velCurrBuf.SetData(_resetVelUpload);
            // The optimizer's gradient/update history belongs to the previous pose.
            Array.Clear(_resetVelUpload, 0, _numVerts);
            _lastGradBuf.SetData(_resetVelUpload);
            _lastUpdateBuf.SetData(_resetVelUpload);
            _logScaleBuf.SetData(InitialLogScale);
            ResetCapsuleHistory();
            _prevRootPos = transform.position;
        }

        private void LateUpdate()
        {
            if (!_configured) return;
            if (Time.frameCount != _activeCountFrame)
            {
                _activeCountFrame = Time.frameCount;
                _activeCountThisFrame = 0;
            }
            if (!GlobalEnabled || _lod0Renderer == null || !_lod0Renderer.isVisible)
            {
                SetMaterialActive(false);
                return;
            }

            var cam = Camera.main;
            float maxDist = Mathf.Max(MaxActiveDistance, 1f);
            if (cam != null && Vector3.SqrMagnitude(cam.transform.position - transform.position) > maxDist * maxDist)
            {
                SetMaterialActive(false);
                return;
            }
            if (_activeCountThisFrame >= MaxConcurrentPlayers)
            {
                SetMaterialActive(false);
                return;
            }
            if (!EnsureGpuAllocated())
            {
                // Missing assets or an unusable mesh will not fix themselves; don't rebuild the graph every frame.
                _configured = false;
                return;
            }

            bool waking = !_activeOnMaterial;
            if (waking || Vector3.SqrMagnitude(transform.position - _prevRootPos) > 2.25f)
            {
                ResetToCurrentPose();
            }

            _activeCountThisFrame++;
            StepSimulation(Time.deltaTime);
            SetMaterialActive(true);
        }

        public void StepSimulation(float frameDt)
        {
            if (!_gpuAllocated) return;
            frameDt = Mathf.Clamp(frameDt, 1f / 240f, 1f / 30f);
            float dt = frameDt / Mathf.Max(substeps, 1);

            Vector3 rootVel = (transform.position - _prevRootPos) / Mathf.Max(frameDt, 1e-4f);
            _prevRootPos = transform.position;
            if (rootVel.sqrMagnitude > 225f) rootVel = Vector3.zero;
            Vector3 effectiveWind = ambientWind - rootVel * 0.65f;

            int nCaps = Mathf.Min(_capsuleSpecs.Count, 32);
            for (int c = 0; c < nCaps; c++)
            {
                var sp = _capsuleSpecs[c];
                Vector3 a = sp.BoneA.TransformPoint(sp.OffsetA);
                Vector3 b = sp.BoneB.TransformPoint(sp.OffsetB);
                Vector3 mid = 0.5f * (a + b);
                Vector3 vel = (mid - _prevCapsuleMid[c]) / Mathf.Max(frameDt, 1e-4f);
                if (vel.sqrMagnitude > 225f) vel = Vector3.zero;
                _prevCapsuleMid[c] = mid;
                _capsuleUpload[c * 3 + 0] = new Vector4(a.x, a.y, a.z, sp.Radius);
                _capsuleUpload[c * 3 + 1] = new Vector4(b.x, b.y, b.z, 0f);
                _capsuleUpload[c * 3 + 2] = new Vector4(vel.x, vel.y, vel.z, 0f);
            }
            if (nCaps > 0) _capsulesBuf.SetData(_capsuleUpload, 0, 0, nCaps * 3);

            bool usePins = _pinBindings.Count > 0;
            if (usePins)
            {
                Array.Clear(_pinTargetsUpload, 0, _numVerts);
                for (int i = 0; i < _pinBindings.Count; i++)
                {
                    var (ci, bone, localOff) = _pinBindings[i];
                    if (bone == null) continue;
                    Vector3 wp = bone.TransformPoint(localOff);
                    _pinTargetsUpload[ci] = new Vector4(wp.x, wp.y, wp.z, 1f);
                }
                _pinTargetsBuf.SetData(_pinTargetsUpload);
            }

            float bulk = stretchMu + areaBulkKa;
            float slope = (bulk * (1e-10f - 1f) - stretchMu) / 2e-10f;
            _physicsShader.SetInt("_NumVerts", _numVerts);
            _physicsShader.SetInt("_NumFaces", _numFaces);
            _physicsShader.SetInt("_NumHinges", _numHinges);
            _physicsShader.SetInt("_NumCapsules", nCaps);
            _physicsShader.SetInt("_UsePinTargets", usePins ? 1 : 0);
            _physicsShader.SetInt("_FullVertCount", _fullVertCount);
            _physicsShader.SetInt("_NumScatter", _numScatter);
            _physicsShader.SetFloat("_Dt", dt);
            _physicsShader.SetFloat("_Gravity", gravity);
            _physicsShader.SetFloat("_Damping", damping);
            _physicsShader.SetFloat("_Mu", stretchMu);
            _physicsShader.SetFloat("_Bulk", bulk);
            _physicsShader.SetFloat("_StretchSlope", slope);
            _physicsShader.SetFloat("_FloorY", transform.position.y);
            _physicsShader.SetVector("_WindVec", new Vector4(effectiveWind.x, effectiveWind.y, effectiveWind.z, windDrag));
            _physicsShader.SetVector("_AnisoParams", new Vector4(1f, 1f, windLift, transform.position.y));

            _nedoShader.SetInt("_NumVerts", _numVerts);
            _nedoShader.SetInt("_NumReduceParts", _reduceParts);
            _nedoShader.SetInt("_NumClusters", _numClusters);
            if (_usingV3Super)
            {
                _superShader.SetInt("num_clusters", _numClusters);
                _superShader.SetInt("num_supers", _numSupers);
            }

            int wgV = (_numVerts + 63) / 64;
            int wgC = (_numClusters + 63) / 64;
            int wgS = (_numSupers + 63) / 64;
            int wgSW = (_numSupers * 32 + 63) / 64;
            int wgEl = (Mathf.Max(_numFaces, _numHinges) + 63) / 64;
            int wgF = (_numFaces + 63) / 64;

            for (int s = 0; s < substeps; s++)
            {
                _physicsShader.Dispatch(_kPrepare, wgV, 1, 1);
                _physicsShader.Dispatch(_kDatApplyPred, wgV, 1, 1);
                for (int it = 0; it < iterations; it++)
                {
                    _physicsShader.Dispatch(_kVertGrad, wgV, 1, 1);
                    _physicsShader.Dispatch(_kElastic, wgEl, 1, 1);

                    _nedoShader.Dispatch(_kReduce, wgV, 1, 1);
                    _nedoShader.Dispatch(_kEncode, wgV, 1, 1);
                    _nedoShader.Dispatch(_kRestrict, wgV, 1, 1);
                    _nedoShader.Dispatch(_kCoarse1, wgC, 1, 1);
                    if (_usingV3Super)
                    {
                        _superShader.Dispatch(_kSuperClear, wgSW, 1, 1);
                        _superShader.Dispatch(_kSuperRestrict, wgC, 1, 1);
                        _superShader.Dispatch(_kSuperHop1, wgS, 1, 1);
                        _superShader.Dispatch(_kSuperHop2, wgS, 1, 1);
                        _superShader.Dispatch(_kSuperProlong, wgC, 1, 1);
                    }
                    _nedoShader.Dispatch(_kCoarse2, wgC, 1, 1);
                    _nedoShader.Dispatch(_kProlong, wgV, 1, 1);
                    _nedoShader.Dispatch(_kUpdate, wgV, 1, 1);
                    _nedoShader.Dispatch(_kNedoFinish, wgV, 1, 1);

                    _physicsShader.Dispatch(_kDatApply, wgV, 1, 1);
                }
                _physicsShader.Dispatch(_kFinish, wgV, 1, 1);
            }

            _physicsShader.Dispatch(_kAccumNormals, wgF, 1, 1);
            _physicsShader.Dispatch(_kScatterFull, (_numScatter + 63) / 64, 1, 1);
        }

        private void SetMaterialActive(bool active)
        {
            if (_material == null || (!active && !_activeOnMaterial)) return;
            _activeOnMaterial = active;
            // Only the kit slots are swapped: slot 1 keeps the player's eye material. LOD0 goes back to the shared kit
            // material whenever the cloth sleeps.
            if (_sharedBaseMaterial != null)
                ReplaceSlots(_lod0Renderer, active ? _sharedBaseMaterial : _material, active ? _material : _sharedBaseMaterial);
            if (active)
            {
                // Follow the shared kit material (sweat, face morph, kit changes); this resets keywords and buffers.
                if (_sharedBaseMaterial != null) _material.CopyPropertiesFromMaterial(_sharedBaseMaterial);
                _material.SetBuffer(KitShaderIds.TinyNedoPositions, _fullPosBuf);
                _material.SetBuffer(KitShaderIds.TinyNedoNormals, _fullNrmBuf);
                _material.EnableKeyword(ClothShaderKeyword);
            }
            else
            {
                _material.DisableKeyword(ClothShaderKeyword);
            }
        }

        /// <summary>Replaces every material slot holding <paramref name="from"/>; returns how many were replaced.</summary>
        public static int ReplaceSlots(Renderer renderer, Material from, Material to)
        {
            if (renderer == null) return 0;
            renderer.GetSharedMaterials(SlotScratch);
            int replaced = 0;
            for (int i = 0; i < SlotScratch.Count; i++)
            {
                if (SlotScratch[i] != from) continue;
                SlotScratch[i] = to;
                replaced++;
            }
            if (replaced > 0) renderer.SetSharedMaterials(SlotScratch);
            SlotScratch.Clear();
            return replaced;
        }

        private SkinnedMeshRenderer FindLod0Renderer()
        {
            SkinnedMeshRenderer best = null;
            int bestVerts = 0;
            foreach (var smr in GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                if (smr.sharedMesh == null) continue;
                if (smr.sharedMesh.name.EndsWith("_LOD0", StringComparison.Ordinal)) return smr;
                if (smr.sharedMesh.vertexCount > bestVerts)
                {
                    bestVerts = smr.sharedMesh.vertexCount;
                    best = smr;
                }
            }
            return best;
        }

        private void BuildBonePinsAndCapsules(TinyNedoTopology topo)
        {
            Transform chest = null, hips = null, spine = null, uArmL = null, lArmL = null, uArmR = null, lArmR = null;
            Transform thighL = null, kneeL = null, thighR = null, kneeR = null;
            if (_animator != null && _animator.isHuman)
            {
                hips = _animator.GetBoneTransform(HumanBodyBones.Hips);
                spine = _animator.GetBoneTransform(HumanBodyBones.Spine);
                chest = _animator.GetBoneTransform(HumanBodyBones.UpperChest) ?? _animator.GetBoneTransform(HumanBodyBones.Chest);
                uArmL = _animator.GetBoneTransform(HumanBodyBones.LeftUpperArm);
                lArmL = _animator.GetBoneTransform(HumanBodyBones.LeftLowerArm);
                uArmR = _animator.GetBoneTransform(HumanBodyBones.RightUpperArm);
                lArmR = _animator.GetBoneTransform(HumanBodyBones.RightLowerArm);
                thighL = _animator.GetBoneTransform(HumanBodyBones.LeftUpperLeg);
                kneeL = _animator.GetBoneTransform(HumanBodyBones.LeftLowerLeg);
                thighR = _animator.GetBoneTransform(HumanBodyBones.RightUpperLeg);
                kneeR = _animator.GetBoneTransform(HumanBodyBones.RightLowerLeg);
            }
            if (chest == null) chest = transform;
            if (hips == null) hips = transform;

            // The sleeve/yoke split is a bind-pose measurement; in the current pose it would depend on how the arms
            // happen to be raised on the frame the buffers are allocated.
            var mesh = _lod0Renderer.sharedMesh;
            int chestIndex = Array.IndexOf(_lod0Renderer.bones, chest);
            var bindposes = mesh.bindposes;
            bool hasChestBind = chestIndex >= 0 && chestIndex < bindposes.Length;
            var bindVerts = hasChestBind ? mesh.vertices : null;

            // Which chest-local X direction is the player's left depends on the rig import (negative X in Unity's
            // left-handed space for a model facing +Z), so read it from the shoulder itself.
            float leftSign = uArmL != null && chest.InverseTransformPoint(uArmL.position).x < 0f ? -1f : 1f;

            _pinBindings.Clear();
            for (int i = 0; i < _numVerts; i++)
            {
                if (topo.Pinned[i] <= 0.5f) continue;
                Vector3 wp = new Vector3(topo.Positions[i].x, topo.Positions[i].y, topo.Positions[i].z);
                Transform pinBone;
                if (topo.GarmentKind[i] == 1)
                {
                    Vector3 chestLocal = hasChestBind
                        ? bindposes[chestIndex].MultiplyPoint3x4(bindVerts[_clothToFull[i]])
                        : chest.InverseTransformPoint(wp);
                    float towardsLeft = chestLocal.x * leftSign;
                    if (towardsLeft > 0.19f && uArmL != null) pinBone = uArmL;
                    else if (towardsLeft < -0.19f && uArmR != null) pinBone = uArmR;
                    else pinBone = chest;
                }
                else
                {
                    pinBone = hips;
                }
                _pinBindings.Add((i, pinBone, pinBone.InverseTransformPoint(wp)));
            }

            _capsuleSpecs.Clear();
            // Keep runtime Tiny-NeDO jersey hem cleanly outside the shorts waistband (waist half-width ~0.158m)
            if (hips != null && spine != null) _capsuleSpecs.Add(new BoneCapsuleSpec { BoneA = hips, BoneB = spine, Radius = 0.165f });
            if (hips != null && chest != null) _capsuleSpecs.Add(new BoneCapsuleSpec { BoneA = hips, BoneB = chest, Radius = 0.160f });
            if (spine != null && chest != null) _capsuleSpecs.Add(new BoneCapsuleSpec { BoneA = spine, BoneB = chest, Radius = 0.156f });
            if (uArmL != null && lArmL != null) _capsuleSpecs.Add(new BoneCapsuleSpec { BoneA = uArmL, BoneB = lArmL, Radius = 0.056f });
            if (uArmR != null && lArmR != null) _capsuleSpecs.Add(new BoneCapsuleSpec { BoneA = uArmR, BoneB = lArmR, Radius = 0.056f });
            if (thighL != null && kneeL != null) _capsuleSpecs.Add(new BoneCapsuleSpec { BoneA = thighL, BoneB = kneeL, Radius = 0.082f });
            if (thighR != null && kneeR != null) _capsuleSpecs.Add(new BoneCapsuleSpec { BoneA = thighR, BoneB = kneeR, Radius = 0.082f });

            ResetCapsuleHistory();
        }

        private void ResetCapsuleHistory()
        {
            for (int c = 0; c < _capsuleSpecs.Count && c < 32; c++)
            {
                var sp = _capsuleSpecs[c];
                _prevCapsuleMid[c] = 0.5f * (sp.BoneA.TransformPoint(sp.OffsetA) + sp.BoneB.TransformPoint(sp.OffsetB));
            }
        }

        private void CacheKernels()
        {
            _kPrepare = _physicsShader.FindKernel("PrepareStep");
            _kVertGrad = _physicsShader.FindKernel("VertexGradSDF");
            _kElastic = _physicsShader.FindKernel("ClothElasticGrad");
            _kDatApplyPred = _physicsShader.FindKernel("DatApplyPred");
            _kDatApply = _physicsShader.FindKernel("DatApplyAndAccept");
            _kFinish = _physicsShader.FindKernel("FinishStep");
            _kClearFull = _physicsShader.FindKernel("ClearFullMesh");
            _kAccumNormals = _physicsShader.FindKernel("AccumClothNormals");
            _kScatterFull = _physicsShader.FindKernel("ScatterClothToMesh");

            _kReduce = _nedoShader.FindKernel("NedoReduce");
            _kEncode = _nedoShader.FindKernel("NedoEncode");
            _kRestrict = _nedoShader.FindKernel("NedoRestrict");
            _kCoarse1 = _nedoShader.FindKernel("NedoCoarse1");
            _kCoarse2 = _nedoShader.FindKernel("NedoCoarse2");
            _kProlong = _nedoShader.FindKernel("NedoProlong");
            _kUpdate = _nedoShader.FindKernel("NedoUpdate");
            _kNedoFinish = _nedoShader.FindKernel("NedoFinish");

            if (_usingV3Super)
            {
                _kSuperClear = _superShader.FindKernel("SuperClear");
                _kSuperRestrict = _superShader.FindKernel("SuperRestrict");
                _kSuperHop1 = _superShader.FindKernel("SuperHop1");
                _kSuperHop2 = _superShader.FindKernel("SuperHop2");
                _kSuperProlong = _superShader.FindKernel("SuperProlong");
            }
        }

        private void BindAllBuffers()
        {
            int[] pKernels = { _kPrepare, _kVertGrad, _kElastic, _kDatApplyPred, _kDatApply, _kFinish, _kAccumNormals, _kScatterFull };
            foreach (int k in pKernels)
            {
                _physicsShader.SetBuffer(k, "_PosCurr", _posCurrBuf);
                _physicsShader.SetBuffer(k, "_VelCurr", _velCurrBuf);
                _physicsShader.SetBuffer(k, "_Inertial", _inertialBuf);
                _physicsShader.SetBuffer(k, "_Candidate", _candidateBuf);
                _physicsShader.SetBuffer(k, "_PredDisp", _predDispBuf);
                _physicsShader.SetBuffer(k, "_GradU32", _gradBuf);
                _physicsShader.SetBuffer(k, "_RawGrad", _rawGradBuf);
                _physicsShader.SetBuffer(k, "_LastGrad", _lastGradBuf);
                _physicsShader.SetBuffer(k, "_LastUpdate", _lastUpdateBuf);
                _physicsShader.SetBuffer(k, "_LogScale", _logScaleBuf);
                _physicsShader.SetBuffer(k, "_UpdateOut", _updateOutBuf);
                _physicsShader.SetBuffer(k, "_Faces", _facesBuf);
                _physicsShader.SetBuffer(k, "_FaceDmInv", _dmBuf);
                _physicsShader.SetBuffer(k, "_FaceArea", _areaBuf);
                _physicsShader.SetBuffer(k, "_Hinges", _hingesBuf);
                _physicsShader.SetBuffer(k, "_HingeWeight", _hingeWBuf);
                _physicsShader.SetBuffer(k, "_Capsules", _capsulesBuf);
                _physicsShader.SetBuffer(k, "_PinTargets", _pinTargetsBuf);
                _physicsShader.SetBuffer(k, "_ScatterMap", _scatterBuf);
                _physicsShader.SetBuffer(k, "_FullPositions", _fullPosBuf);
                _physicsShader.SetBuffer(k, "_FullNormals", _fullNrmBuf);
                _physicsShader.SetBuffer(k, "_NormalAccU32", _normalAccBuf);
            }
            _physicsShader.SetBuffer(_kClearFull, "_FullPositions", _fullPosBuf);
            _physicsShader.SetBuffer(_kClearFull, "_FullNormals", _fullNrmBuf);

            int[] nKernels = { _kReduce, _kEncode, _kRestrict, _kCoarse1, _kCoarse2, _kProlong, _kUpdate, _kNedoFinish };
            foreach (int k in nKernels)
            {
                _nedoShader.SetBuffer(k, "_WeightsPacked", _weightsBuf);
                _nedoShader.SetBuffer(k, "_GradIn", _gradBuf);
                _nedoShader.SetBuffer(k, "_RawGrad", _rawGradBuf);
                _nedoShader.SetBuffer(k, "_LastGrad", _lastGradBuf);
                _nedoShader.SetBuffer(k, "_LastUpdate", _lastUpdateBuf);
                _nedoShader.SetBuffer(k, "_LogScale", _logScaleBuf);
                _nedoShader.SetBuffer(k, "_UpdateOut", _updateOutBuf);
                _nedoShader.SetBuffer(k, "_ReduceStats", _reduceStatsBuf);
                _nedoShader.SetBuffer(k, "_H0Buf", _h0Buf);
                _nedoShader.SetBuffer(k, "_VBuf", _vBuf);
                _nedoShader.SetBuffer(k, "_DirBuf", _dirBuf);
                _nedoShader.SetBuffer(k, "_PoolAcc", _poolAccBuf);
                _nedoShader.SetBuffer(k, "_CoarseAcc", _coarseAccBuf);
                _nedoShader.SetBuffer(k, "_CoarseH", _coarseHBuf);
                _nedoShader.SetBuffer(k, "_CoarseOut", _coarseOutBuf);
                _nedoShader.SetBuffer(k, "_CsrRowPtr", _csrRowBuf);
                _nedoShader.SetBuffer(k, "_CsrNeighbors", _csrNbrBuf);
                _nedoShader.SetBuffer(k, "_ClusterId", _clusterIdBuf);
                _nedoShader.SetBuffer(k, "_ClusterInvSize", _clusterInvBuf);
                _nedoShader.SetBuffer(k, "_CoarseRowPtr", _coarseRowBuf);
                _nedoShader.SetBuffer(k, "_CoarseNeighbors", _coarseNbrBuf);
            }

            if (_usingV3Super)
            {
                int[] sKernels = { _kSuperClear, _kSuperRestrict, _kSuperHop1, _kSuperHop2, _kSuperProlong };
                foreach (int k in sKernels)
                {
                    _superShader.SetBuffer(k, "weights_u32", _weightsBuf);
                    _superShader.SetBuffer(k, "super_id", _superIdBuf);
                    _superShader.SetBuffer(k, "super_inv_size", _superInvBuf);
                    _superShader.SetBuffer(k, "super_row_ptr", _superRowBuf);
                    _superShader.SetBuffer(k, "super_neighbors", _superNbrBuf);
                    _superShader.SetBuffer(k, "coarse_h", _coarseHBuf);
                    _superShader.SetBuffer(k, "super_acc", _superAccBuf);
                    _superShader.SetBuffer(k, "super_h", _superHBuf);
                    _superShader.SetBuffer(k, "super_out", _superOutBuf);
                }
            }
        }

        private static GraphicsBuffer MakeBuf<T>(T[] data, int stride) where T : struct
        {
            var buf = new GraphicsBuffer(GraphicsBuffer.Target.Structured, Mathf.Max(data.Length, 1), stride);
            if (data.Length > 0) buf.SetData(data);
            return buf;
        }

        private static GraphicsBuffer MakeEmptyBuf(int count, int stride) =>
            new GraphicsBuffer(GraphicsBuffer.Target.Structured, Mathf.Max(count, 1), stride);

        private void OnDestroy()
        {
            SetMaterialActive(false);
            if (_ownsLod0Material && _material != null)
            {
                Destroy(_material);
                _material = null;
                _ownsLod0Material = false;
            }
            GraphicsBuffer[] all =
            {
                _weightsBuf, _posCurrBuf, _velCurrBuf, _inertialBuf, _candidateBuf,
                _predDispBuf, _gradBuf, _rawGradBuf, _lastGradBuf, _lastUpdateBuf,
                _logScaleBuf, _updateOutBuf, _reduceStatsBuf, _h0Buf, _vBuf, _dirBuf,
                _poolAccBuf, _coarseAccBuf, _coarseHBuf, _coarseOutBuf,
                _superIdBuf, _superInvBuf, _superRowBuf, _superNbrBuf, _superAccBuf, _superHBuf, _superOutBuf,
                _facesBuf, _dmBuf, _areaBuf, _hingesBuf, _hingeWBuf,
                _csrRowBuf, _csrNbrBuf, _clusterIdBuf, _clusterInvBuf, _coarseRowBuf, _coarseNbrBuf,
                _capsulesBuf, _pinTargetsBuf, _scatterBuf, _fullPosBuf, _fullNrmBuf, _normalAccBuf
            };
            foreach (var b in all) b?.Release();
            if (_bakedPose != null) Destroy(_bakedPose);
            if (_nedoShader != null) Destroy(_nedoShader);
            if (_superShader != null) Destroy(_superShader);
            if (_physicsShader != null) Destroy(_physicsShader);
        }
    }
}
