using System;
using System.Collections.Generic;
using UnityEngine;

namespace OpenFifa.Gameplay
{
    /// <summary>
    /// Real-time GPU neural cloth driver for OpenFootball players powered by Tiny-NeDO
    /// (22.5 KB FP16 weights in groupshared SRAM, Apache-2.0, adapted from wrong-nebula/tinyNeDO).
    ///
    /// Automatically extracts the 3D jersey &amp; shorts garment vertices from Athlete_LOD0, binds live
    /// Humanoid skeleton capsule colliders (spine/chest/arms/thighs) and moving shoulder/waist pins,
    /// feeds player sprint velocity as aerodynamic wind drag, and writes zero-readback world positions
    /// and normals directly to OpenFifa/Kit (`_TINY_NEDO_CLOTH`).
    ///
    /// Automatically sleeps outside <see cref="MaxActiveDistance"/> or when compute shaders are
    /// unavailable, seamlessly falling back to the NeDO-draped skinned mesh + baked cloth normals.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class TinyNedoJerseyCloth : MonoBehaviour
    {
        public const string WeightsV2ResourcePath = "Cloth/tiny_nedo_v2_w32.f16";
        public const string NedoV2ShaderResourcePath = "Cloth/TinyNedoV2";
        public const string PhysicsShaderResourcePath = "Cloth/TinyNedoPhysics";
        public const string ClothShaderKeyword = "_TINY_NEDO_CLOTH";

        /// <summary>Global toggle so benchmarks or low-end devices can disable runtime GPU cloth cleanly.</summary>
        public static bool GlobalEnabled = true;

        /// <summary>Skip heavy GPU compute dispatches on CPU software renderers (llvmpipe) unless explicitly enabled.</summary>
        public static bool AllowSoftwareRenderer = false;

        [Header("Solver")]
        [Range(1, 4)] public int substeps = 2;
        [Range(4, 12)] public int iterations = 6;
        public float gravity = 9.81f;
        public float damping = 1.2f;
        public float stretchMu = 24f;
        public float areaBulkKa = 28f;
        public float windDrag = 0.22f;
        public float windLift = 0.08f;
        public Vector3 ambientWind = new Vector3(0.4f, 0f, -0.3f);

        [Header("LOD Activation")]
        public float MaxActiveDistance = 26f;

        private SkinnedMeshRenderer _lod0Renderer;
        private Material _material;
        private Animator _animator;
        private ComputeShader _nedoShader;
        private ComputeShader _physicsShader;

        private GraphicsBuffer _weightsBuf, _posCurrBuf, _velCurrBuf, _inertialBuf, _candidateBuf;
        private GraphicsBuffer _predDispBuf, _gradBuf, _rawGradBuf, _lastGradBuf, _lastUpdateBuf;
        private GraphicsBuffer _logScaleBuf, _updateOutBuf, _reduceStatsBuf, _h0Buf, _vBuf, _dirBuf;
        private GraphicsBuffer _poolAccBuf, _coarseAccBuf, _coarseHBuf, _coarseOutBuf;
        private GraphicsBuffer _facesBuf, _dmBuf, _areaBuf, _hingesBuf, _hingeWBuf;
        private GraphicsBuffer _csrRowBuf, _csrNbrBuf, _clusterIdBuf, _clusterInvBuf, _coarseRowBuf, _coarseNbrBuf;
        private GraphicsBuffer _capsulesBuf, _pinTargetsBuf;
        private GraphicsBuffer _clothToFullBuf, _fullPosBuf, _fullNrmBuf, _normalAccBuf;

        private int _fullVertCount, _numVerts, _numFaces, _numHinges, _numClusters, _reduceParts;
        private int _kPrepare, _kVertGrad, _kElastic, _kDatApplyPred, _kDatApply, _kFinish;
        private int _kClearFull, _kAccumNormals, _kScatterFull;
        private int _kReduce, _kEncode, _kRestrict, _kCoarse1, _kCoarse2, _kProlong, _kUpdate, _kNedoFinish;

        private readonly List<(int clothIdx, Transform bone, Vector3 localOffset)> _pinBindings =
            new List<(int, Transform, Vector3)>();
        private readonly List<BoneCapsuleSpec> _capsuleSpecs = new List<BoneCapsuleSpec>(8);
        private Vector4[] _pinTargetsUpload;
        private readonly Vector4[] _capsuleUpload = new Vector4[32 * 3];
        private readonly Vector3[] _prevCapsuleMid = new Vector3[32];
        private Vector3 _prevRootPos;
        private static int _activeCountThisFrame;
        private static int _activeCountFrame = -1;
        public static int MaxConcurrentPlayers = 6;

        private Material _sharedBaseMaterial;
        private bool _ownsLod0Material;
        private bool _initialized;
        private bool _activeOnMaterial;

        private struct BoneCapsuleSpec
        {
            public Transform BoneA;
            public Transform BoneB;
            public float Radius;
            public Vector3 OffsetA;
            public Vector3 OffsetB;
        }

        public bool IsInitialized => _initialized;
        public bool IsSimulating => _initialized && _activeOnMaterial;
        public int ClothVertexCount => _numVerts;

        /// <summary>
        /// Initializes Tiny-NeDO on the player's Athlete_LOD0 SkinnedMeshRenderer and kit material.
        /// Returns false cleanly (without errors) if compute shaders or resources are unavailable.
        /// </summary>
        public bool Initialize(Material kitMaterial)
        {
            if (_initialized) return true;
            if (!GlobalEnabled || !SystemInfo.supportsComputeShaders) return false;
            if (!AllowSoftwareRenderer && SystemInfo.graphicsDeviceName != null
                && SystemInfo.graphicsDeviceName.IndexOf("llvmpipe", StringComparison.OrdinalIgnoreCase) >= 0)
                return false;
            if (kitMaterial == null) return false;

            _lod0Renderer = FindLod0Renderer();
            if (_lod0Renderer == null || _lod0Renderer.sharedMesh == null || !_lod0Renderer.sharedMesh.isReadable)
                return false;

            var weightsAsset = Resources.Load<TextAsset>(WeightsV2ResourcePath);
            var nedoTemplate = Resources.Load<ComputeShader>(NedoV2ShaderResourcePath);
            var physTemplate = Resources.Load<ComputeShader>(PhysicsShaderResourcePath);
            if (weightsAsset == null || nedoTemplate == null || physTemplate == null) return false;

            var topo = TinyNedoMeshBuilder.BuildFromGarmentMesh(_lod0Renderer.sharedMesh, _lod0Renderer.transform);
            if (!topo.IsValid) return false;

            // Instantiate per-player compute shaders so buffer bindings never collide across 22 players.
            // Clone a dedicated LOD0-only material instance so enabling _TINY_NEDO_CLOTH (indexed by LOD0 SV_VertexID)
            // NEVER corrupts Athlete_LOD1 or Athlete_LOD2!
            _nedoShader = Instantiate(nedoTemplate);
            _physicsShader = Instantiate(physTemplate);
            _sharedBaseMaterial = kitMaterial;
            _material = new Material(kitMaterial) { name = kitMaterial.name + "_LOD0Cloth", hideFlags = HideFlags.DontSave };
            _ownsLod0Material = true;
            var lod0Mats = new Material[Mathf.Max(1, _lod0Renderer.sharedMaterials.Length)];
            for (int m = 0; m < lod0Mats.Length; m++) lod0Mats[m] = _material;
            _lod0Renderer.sharedMaterials = lod0Mats;
            _animator = GetComponentInChildren<Animator>();

            _fullVertCount = topo.FullVertexCount;
            _numVerts = topo.Positions.Length;
            _numFaces = topo.FaceArea.Length;
            _numHinges = topo.HingeWeights.Length;
            _numClusters = topo.ClusterInvSize.Length;
            _reduceParts = (_numVerts + 63) / 64;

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
            float initLs = Mathf.Log(1e-4f);
            _logScaleBuf = MakeBuf(new[] { new Vector4(initLs, initLs, initLs, 0f), new Vector4(initLs, initLs, initLs, 0f) }, 16);
            _updateOutBuf = MakeEmptyBuf(_numVerts, 16);

            _reduceStatsBuf = MakeEmptyBuf(_reduceParts, 16);
            _h0Buf = MakeEmptyBuf(_numVerts * 32, 4);
            _vBuf = MakeEmptyBuf(_numVerts * 32, 4);
            _dirBuf = MakeEmptyBuf(_numVerts, 16);
            _poolAccBuf = MakeEmptyBuf(32, 4);
            _coarseAccBuf = MakeEmptyBuf(_numClusters * 32, 4);
            _coarseHBuf = MakeEmptyBuf(_numClusters * 32, 4);
            _coarseOutBuf = MakeEmptyBuf(_numClusters * 32, 4);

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

            _clothToFullBuf = MakeBuf(topo.ClothToFullMap, 4);
            _fullPosBuf = MakeEmptyBuf(_fullVertCount, 16);
            _fullNrmBuf = MakeEmptyBuf(_fullVertCount, 16);
            _normalAccBuf = MakeEmptyBuf(_numVerts * 4, 4);

            BuildBonePinsAndCapsules(topo);
            CacheKernels();
            BindAllBuffers();

            _physicsShader.SetInt("_FullVertCount", _fullVertCount);
            _physicsShader.Dispatch(_kClearFull, (_fullVertCount + 63) / 64, 1, 1);

            _prevRootPos = transform.position;
            _initialized = true;
            return true;
        }

        private void LateUpdate()
        {
            if (!_initialized) return;
            if (Time.frameCount != _activeCountFrame)
            {
                _activeCountFrame = Time.frameCount;
                _activeCountThisFrame = 0;
            }
            if (!GlobalEnabled || _material == null || _lod0Renderer == null || !_lod0Renderer.isVisible)
            {
                SetMaterialActive(false);
                return;
            }

            var cam = Camera.main;
            float maxDist = Mathf.Min(MaxActiveDistance, 14f);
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
            _activeCountThisFrame++;

            StepSimulation(Time.deltaTime);
            SetMaterialActive(true);
        }

        public void StepSimulation(float frameDt)
        {
            if (!_initialized) return;
            frameDt = Mathf.Clamp(frameDt, 1f / 240f, 1f / 30f);
            float dt = frameDt / Mathf.Max(substeps, 1);

            Vector3 rootVel = (transform.position - _prevRootPos) / Mathf.Max(frameDt, 1e-4f);
            _prevRootPos = transform.position;
            // Clamp extreme teleport spikes (e.g., kickoff resets)
            if (rootVel.sqrMagnitude > 225f) rootVel = Vector3.zero;
            Vector3 effectiveWind = ambientWind - rootVel * 0.65f;

            // Update Humanoid bone capsule colliders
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

            // Update pinned vertices following live animated bones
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

            int wgV = (_numVerts + 63) / 64;
            int wgC = (_numClusters + 63) / 64;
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
                    _nedoShader.Dispatch(_kCoarse2, wgC, 1, 1);
                    _nedoShader.Dispatch(_kProlong, wgV, 1, 1);
                    _nedoShader.Dispatch(_kUpdate, wgV, 1, 1);
                    _nedoShader.Dispatch(_kNedoFinish, wgV, 1, 1);

                    _physicsShader.Dispatch(_kDatApply, wgV, 1, 1);
                }
                _physicsShader.Dispatch(_kFinish, wgV, 1, 1);
            }

            _physicsShader.Dispatch(_kAccumNormals, wgF, 1, 1);
            _physicsShader.Dispatch(_kScatterFull, wgV, 1, 1);
        }

        private void SetMaterialActive(bool active)
        {
            if (_material == null || _activeOnMaterial == active) return;
            _activeOnMaterial = active;
            if (active)
            {
                _material.SetBuffer(KitShaderIds.TinyNedoPositions, _fullPosBuf);
                _material.SetBuffer(KitShaderIds.TinyNedoNormals, _fullNrmBuf);
                _material.EnableKeyword(ClothShaderKeyword);
            }
            else
            {
                _material.DisableKeyword(ClothShaderKeyword);
            }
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

            _pinBindings.Clear();
            for (int i = 0; i < _numVerts; i++)
            {
                if (topo.Pinned[i] <= 0.5f) continue;
                Transform pinBone = topo.GarmentKind[i] == 1 ? chest : hips;
                Vector3 wp = new Vector3(topo.Positions[i].x, topo.Positions[i].y, topo.Positions[i].z);
                _pinBindings.Add((i, pinBone, pinBone.InverseTransformPoint(wp)));
            }

            _capsuleSpecs.Clear();
            if (hips != null && chest != null)
                _capsuleSpecs.Add(new BoneCapsuleSpec { BoneA = hips, BoneB = chest, Radius = 0.135f });
            if (spine != null && chest != null)
                _capsuleSpecs.Add(new BoneCapsuleSpec { BoneA = spine, BoneB = chest, Radius = 0.145f });
            if (uArmL != null && lArmL != null)
                _capsuleSpecs.Add(new BoneCapsuleSpec { BoneA = uArmL, BoneB = lArmL, Radius = 0.056f });
            if (uArmR != null && lArmR != null)
                _capsuleSpecs.Add(new BoneCapsuleSpec { BoneA = uArmR, BoneB = lArmR, Radius = 0.056f });
            if (thighL != null && kneeL != null)
                _capsuleSpecs.Add(new BoneCapsuleSpec { BoneA = thighL, BoneB = kneeL, Radius = 0.078f });
            if (thighR != null && kneeR != null)
                _capsuleSpecs.Add(new BoneCapsuleSpec { BoneA = thighR, BoneB = kneeR, Radius = 0.078f });

            for (int c = 0; c < _capsuleSpecs.Count && c < 32; c++)
            {
                var sp = _capsuleSpecs[c];
                _prevCapsuleMid[c] = 0.5f * (sp.BoneA.position + sp.BoneB.position);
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
                _physicsShader.SetBuffer(k, "_ClothToFullMap", _clothToFullBuf);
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
                _facesBuf, _dmBuf, _areaBuf, _hingesBuf, _hingeWBuf,
                _csrRowBuf, _csrNbrBuf, _clusterIdBuf, _clusterInvBuf, _coarseRowBuf, _coarseNbrBuf,
                _capsulesBuf, _pinTargetsBuf, _clothToFullBuf, _fullPosBuf, _fullNrmBuf, _normalAccBuf
            };
            foreach (var b in all) b?.Release();
            if (_nedoShader != null) Destroy(_nedoShader);
            if (_physicsShader != null) Destroy(_physicsShader);
        }
    }
}
