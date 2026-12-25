using System;
using System.Collections.Generic;
using UnityEngine;
using OpenFifa.Core;

namespace OpenFifa.Gameplay
{
    /// <summary>
    /// Renders a football kit on a player with OpenFifaKit.shader ("OpenFifa/Kit").
    ///
    /// - Creates one material instance per player (keeps the SRP Batcher path; per-renderer
    ///   MaterialPropertyBlocks would opt every player out of it).
    /// - Generates the name/number print atlas on the CPU from the built-in stroke font
    ///   (no TMP/font assets), caching it: it is regenerated only when name, number,
    ///   layout, font style or outline width change. Colour changes never re-rasterize.
    /// - Applies licensed textures from a <see cref="KitDefinition"/> when present.
    /// - On capsule/proxy bodies (object-space mapping) it turns the kit to face the movement
    ///   direction, so back numbers read correctly even though the capsule never rotates.
    /// - On skinned humanoids whose mesh carries the import-time kit body map (UV3, see
    ///   KitBodyMapPostprocessor) it switches to <see cref="KitMappingMode.SkinnedBody"/> automatically and
    ///   puts the kit material on every skinned renderer and sub-mesh (body and joints), with a per-player
    ///   skin tone (<see cref="SetSkinTone"/>), short or long sleeves and goalkeeper gloves from the kit.
    ///
    /// Works with the legacy <see cref="FullJerseyConfig"/> API used by JerseyCustomizationUI.
    /// </summary>
    public class JerseyRenderer : MonoBehaviour
    {
        [Header("Renderer References")]
        [SerializeField] private Renderer jerseyBackRenderer;
        [SerializeField] private Renderer jerseyFrontRenderer;

        [Header("Kit Material")]
        [Tooltip("Optional material using OpenFifa/Kit. If empty, the shader is found by name.")]
        [SerializeField] private Material kitMaterialTemplate;
        [SerializeField] private KitMappingMode mappingMode = KitMappingMode.ObjectSpace;
        [Tooltip("MeshUV mode only: back print panel as UV rect (min x, min y, width, height).")]
        [SerializeField] private Vector4 meshBackPrintRect = new Vector4(0.55f, 0.35f, 0.4f, 0.4f);
        [Tooltip("MeshUV mode only: front print panel as UV rect (min x, min y, width, height).")]
        [SerializeField] private Vector4 meshFrontPrintRect = new Vector4(0.05f, 0.35f, 0.4f, 0.4f);

        [Header("Skinned Body (mapping mode SkinnedBody)")]
        [Tooltip("Back print panel in body kit space: centre x, centre y (metres below the neck base are negative), width, height.")]
        [SerializeField] private Vector4 bodyBackPrintRect = new Vector4(0f, -0.25f, 0.34f, 0.34f);
        [Tooltip("Front print panel in body kit space (same convention).")]
        [SerializeField] private Vector4 bodyFrontPrintRect = new Vector4(0f, -0.25f, 0.34f, 0.34f);
        [Tooltip("x sleeve end (short sleeves, arm chain: 0 shoulder, 1 elbow, 2 wrist), z shorts hem and w sock top (leg chain: 0 hip, 1 knee, 2 ankle).")]
        [SerializeField] private Vector4 bodyLimbLimits = new Vector4(0.55f, 9f, 0.55f, 1.12f);
        [Tooltip("Arm chain parameter where long (goalkeeper) sleeves end and gloves start.")]
        [SerializeField] private float longSleeveEnd = 1.97f;
        [Tooltip("x waist line (metres relative to the neck base), y boot top (leg chain), z/w torso half width/depth (metres).")]
        [SerializeField] private Vector4 bodyTorsoLines = new Vector4(-0.5f, 1.93f, 0.172f, 0.13f);

        [Header("Texture Settings")]
        [SerializeField] private int nameNumberTextureWidth = 1024;
        [SerializeField] private int nameNumberTextureHeight = 512;
        [SerializeField] private int crestTextureSize = 128;

        [Header("Runtime State")]
        [SerializeField] private bool autoResolveClash = true;
        [Tooltip("Object-space mapping only: rotate the kit towards the Rigidbody's horizontal velocity.")]
        [SerializeField] private bool faceMovementDirection = true;
        [SerializeField] private float facingTurnSpeed = 540f;
        [SerializeField] private float facingMinSpeed = 0.4f;

        [Header("Match Wear")]
        [SerializeField, Range(0f, 1f)] private float sweat;
        [SerializeField, Range(0f, 1f)] private float dirt;

        private static bool _loggedMissingShader;
        private static bool _faceResourcesLoaded;
        private static Texture2D _faceAOData;
        private static Texture2D _faceNormalMap;
        private static Texture2D _skinSSSLut;
        private static Material _eyeMaterialTemplate;

        private struct ExprTarget
        {
            public SkinnedMeshRenderer Renderer;
            public int BlinkIndex;
            public int EffortIndex;
            public int ShoutIndex;
            public int SmileIndex;
        }

        private Material _material;
        private Material _eyeMaterial;
        private Texture2D _printTexture;
        private string _printKey;
        private FullJerseyConfig _currentConfig;
        private KitDefinition _currentKit;
        private Rigidbody _rigidbody;
        private float _facingDegrees;
        private bool _isApplied;
        private Renderer[] _bodyRenderers;
        private List<ExprTarget> _exprTargets;
        private Color? _skinTone;
        private Color? _bootBase;
        private Color? _bootAccent;
        private Color? _hairColour;
        private Vector4? _headStyle;
        private FacialHair? _facialHair;
        private Color? _irisColor;
        private float _skinSweat;
        private Vector4? _faceMorph;

        /// <summary>Mesh UV channel holding the baked body-space position (w = 1 when baked).</summary>
        public const int BodyMapChannel = 3;

        /// <summary>Whether a jersey has been applied.</summary>
        public bool IsApplied => _isApplied;

        /// <summary>The applied legacy configuration (also filled when a kit is applied).</summary>
        public FullJerseyConfig CurrentConfig => _currentConfig;

        /// <summary>The applied kit definition, or null when applied from a FullJerseyConfig.</summary>
        public KitDefinition CurrentKit => _currentKit;

        /// <summary>Whether this renderer auto-resolves kit clashes (read by match setup code).</summary>
        public bool AutoResolveClash => autoResolveClash;

        /// <summary>Per-player kit material instance (null until a jersey is applied).</summary>
        public Material KitMaterial => _material;

        /// <summary>Per-player athlete eye material instance on slot 1 (null on non-athlete mannequins).</summary>
        public Material EyeMaterial => _eyeMaterial;

        /// <summary>Mapping mode in use (resolved on the first apply when auto-detected).</summary>
        public KitMappingMode MappingMode => mappingMode;

        /// <summary>
        /// Sets the mapping before the first apply (afterwards it only updates the material's mode).
        /// </summary>
        public void SetMappingMode(KitMappingMode mode)
        {
            mappingMode = mode;
            if (_material != null) _material.SetFloat(KitShaderIds.MappingMode, (float)mode);
        }

        /// <summary>Skin tone of the body (skinned mapping; also the neck opening on proxy bodies).</summary>
        public void SetSkinTone(Color tone)
        {
            _skinTone = tone;
            if (_material != null) _material.SetColor(KitShaderIds.SkinColor, tone);
        }

        /// <summary>Boot base and accent (stripe + sole) colours (skinned mapping).</summary>
        public void SetBootColours(Color baseColour, Color accent)
        {
            _bootBase = baseColour;
            _bootAccent = accent;
            if (_material == null) return;
            _material.SetColor(KitShaderIds.BootColor, baseColour);
            _material.SetColor(KitShaderIds.BootAccentColor, accent);
        }

        /// <summary>
        /// Head look for the skinned mapping: painted hair (buzz/short; longer styles also get a hair cap mesh from
        /// <see cref="HairCapBuilder"/>), facial hair and eye tone.
        /// </summary>
        public void SetHead(HairStyle hair, FacialHair facial, Color hairColour, float eyeTone)
        {
            // Volume styles paint a short base under their cap.
            float painted = hair == HairStyle.Curly || hair == HairStyle.Tied ? (float)HairStyle.Short : (float)hair;
            _headStyle = new Vector4(painted, (float)facial, 0f, Mathf.Clamp01(eyeTone));
            _facialHair = facial;
            _hairColour = hairColour;
            if (_material == null) return;
            _material.SetVector(KitShaderIds.HeadStyle, _headStyle.Value);
            _material.SetColor(KitShaderIds.HairColor, hairColour);
            if (_material.HasProperty(KitShaderIds.FacialHairStyle))
                _material.SetFloat(KitShaderIds.FacialHairStyle, (float)facial);
        }

        /// <summary>Sets the per-player iris colour on the athlete eye material (slot 1) and kit material.</summary>
        public void SetIrisColor(Color iris)
        {
            _irisColor = iris;
            ApplyIrisColorToMaterials();
        }

        /// <summary>
        /// Lightweight runtime update driving skin sweat gloss (_SkinSweat) and facial expression blendshapes
        /// (Expr_Blink, Expr_Effort, Expr_Shout, Expr_Smile) across Athlete LODs.
        /// </summary>
        public void UpdateDynamicAppearance(float sweat01, bool blink, float effort, float shout, float smile)
        {
            _skinSweat = Mathf.Clamp01(sweat01);
            if (_material != null && _material.HasProperty(KitShaderIds.SkinSweat))
                _material.SetFloat(KitShaderIds.SkinSweat, _skinSweat);

            EnsureExprTargets();
            if (_exprTargets == null || _exprTargets.Count == 0) return;
            float wBlink = blink ? 100f : 0f;
            float wEffort = Mathf.Clamp01(effort) * 100f;
            float wShout = Mathf.Clamp01(shout) * 100f;
            float wSmile = Mathf.Clamp01(smile) * 100f;
            for (int i = 0; i < _exprTargets.Count; i++)
            {
                var t = _exprTargets[i];
                if (t.Renderer == null) continue;
                if (t.BlinkIndex >= 0) t.Renderer.SetBlendShapeWeight(t.BlinkIndex, wBlink);
                if (t.EffortIndex >= 0) t.Renderer.SetBlendShapeWeight(t.EffortIndex, wEffort);
                if (t.ShoutIndex >= 0) t.Renderer.SetBlendShapeWeight(t.ShoutIndex, wShout);
                if (t.SmileIndex >= 0) t.Renderer.SetBlendShapeWeight(t.SmileIndex, wSmile);
            }
        }

        /// <summary>
        /// Sets per-player 3D craniofacial bone-structure morphs and drives the 6 real Blender BlendShapes
        /// (with precomputed delta normals) across all SkinnedMeshRenderer LODs for genuine facial diversity.
        /// </summary>
        public void SetFaceMorph(Vector4 morph)
        {
            _faceMorph = morph;
            bool hasBlendShapes = ApplyCraniofacialBlendShapes(morph);
            // When real FBX BlendShapes (with precomputed delta normals) exist, zero shader _FaceMorph to avoid double-puffing!
            if (_material != null && _material.HasProperty(KitShaderIds.FaceMorph))
                _material.SetVector(KitShaderIds.FaceMorph, hasBlendShapes ? Vector4.zero : morph);
        }

        private bool ApplyCraniofacialBlendShapes(Vector4 morph)
        {
            var renderers = _bodyRenderers ?? GetComponentsInChildren<SkinnedMeshRenderer>(true);
            if (renderers == null) return false;
            // Calibrated athletic masculine bone-structure weights (subtle natural diversity, zero puffy cheeks!)
            float jaw = Mathf.Clamp01(0.5f + 0.5f * morph.x) * 34f;
            float cheeks = Mathf.Clamp01(0.5f + 0.5f * morph.y) * 42f;
            float brow = Mathf.Clamp01(0.5f + 0.5f * morph.z) * 52f;
            float nose = Mathf.Clamp01(0.5f + 0.5f * morph.w) * 36f;
            float lips = Mathf.Clamp01(0.5f + 0.5f * (morph.x * 0.6f - morph.y * 0.6f)) * 42f;
            float chin = Mathf.Clamp01(0.5f + 0.5f * (morph.z * 0.5f - morph.w * 0.6f)) * 46f;

            bool any = false;
            foreach (var r in renderers)
            {
                var smr = r as SkinnedMeshRenderer;
                if (smr == null || !HasCraniofacialShapes(smr.sharedMesh)) continue;
                any = true;
                SetBlendIfFound(smr, "Face_JawWide", jaw);
                SetBlendIfFound(smr, "Face_Cheekbones", cheeks);
                SetBlendIfFound(smr, "Face_BrowStrong", brow);
                SetBlendIfFound(smr, "Face_NoseBroad", nose);
                SetBlendIfFound(smr, "Face_LipFull", lips);
                SetBlendIfFound(smr, "Face_ChinStrong", chin);
            }
            return any;
        }

        /// <summary>Whether the mesh carries the garment athlete's calibrated craniofacial shape set.</summary>
        public static bool HasCraniofacialShapes(Mesh mesh) =>
            mesh != null && mesh.blendShapeCount > 0 && mesh.GetBlendShapeIndex("Face_Cheekbones") >= 0;

        private static void SetBlendIfFound(SkinnedMeshRenderer smr, string shapeName, float weight)
        {
            int idx = smr.sharedMesh.GetBlendShapeIndex(shapeName);
            if (idx >= 0) smr.SetBlendShapeWeight(idx, weight);
        }

        /// <summary>Deterministic subtle masculine bone-structure morph vector derived from a player identifier.</summary>
        public static Vector4 ComputeFaceMorph(string seedKey)
        {
            uint h = 2166136261u;
            if (!string.IsNullOrEmpty(seedKey))
            {
                for (int i = 0; i < seedKey.Length; i++)
                    h = (h ^ seedKey[i]) * 16777619u;
            }
            float Next(ref uint s)
            {
                s = s * 1664525u + 1013904223u;
                return ((s >> 8) & 0xFFFFu) / 32767.5f - 1.0f;
            }
            return new Vector4(Next(ref h), Next(ref h), Next(ref h), Next(ref h));
        }

        /// <summary>
        /// True when the renderer is a skinned mesh carrying the import-time kit body map.
        /// </summary>
        public static bool HasBodyMap(Renderer renderer)
        {
            var smr = renderer as SkinnedMeshRenderer;
            var mesh = smr != null ? smr.sharedMesh : null;
            return mesh != null && mesh.HasVertexAttribute(UnityEngine.Rendering.VertexAttribute.TexCoord3);
        }

        /// <summary>Fired when jersey rendering completes.</summary>
        public event Action<JerseyRenderer> OnJerseyApplied;

        private void Awake()
        {
            AutoDiscoverRenderers();
            _rigidbody = GetComponent<Rigidbody>();
        }

        private void OnDestroy()
        {
            ReleaseResources();
        }

        private void LateUpdate()
        {
            if (!_isApplied || _material == null || !faceMovementDirection
                || mappingMode != KitMappingMode.ObjectSpace || _rigidbody == null)
                return;

            Vector3 velocity = _rigidbody.linearVelocity;
            velocity.y = 0f;
            if (velocity.sqrMagnitude < facingMinSpeed * facingMinSpeed) return;

            Vector3 local = transform.InverseTransformDirection(velocity);
            float target = Mathf.Atan2(local.x, local.z) * Mathf.Rad2Deg;
            float next = Mathf.MoveTowardsAngle(_facingDegrees, target, facingTurnSpeed * Time.deltaTime);
            if (!Mathf.Approximately(next, _facingDegrees))
            {
                _facingDegrees = next;
                _material.SetFloat(KitShaderIds.FacingAngle, _facingDegrees * Mathf.Deg2Rad);
            }
        }

        /// <summary>
        /// Applies a kit with a player's name and number. <paramref name="teamInitials"/> is used
        /// for the placeholder crest when the kit has no crest texture.
        /// </summary>
        public void ApplyKit(KitDefinition kit, string playerName, int number, string teamInitials)
        {
            if (kit == null || !EnsureMaterial()) return;

            var data = kit.Data;
            var design = kit.ToJerseyDesign();
            _currentKit = kit;
            _currentConfig = new JerseyBuilder()
                .WithDesign(design)
                .WithName(playerName ?? "")
                .WithNumber(number)
                .WithCrest(teamInitials ?? "")
                .Build();

            ApplyDesignProperties(design);
            _material.SetColor(KitShaderIds.ShortsColor, ToColor(KitColorUtility.ParseOrDefault(data.ShortsColor, SimpleColor.White)));
            _material.SetColor(KitShaderIds.SocksColor, ToColor(KitColorUtility.ParseOrDefault(data.SocksColor, SimpleColor.White)));
            _material.SetFloat(KitShaderIds.SheenStrength, data.FabricSheen);

            var numberColor = KitColorUtility.ParseOrDefault(data.NumberColor, JerseyComparer.SuggestTextColor(design.PrimaryColor));
            var outlineColor = KitColorUtility.ParseOrDefault(data.NumberOutlineColor, SimpleColor.Black);
            ApplyLimbs(data);
            ApplyPrint(playerName, number, KitDefinitionConverter.GetNameLayout(data),
                KitDefinitionConverter.GetFontStyle(data), data.NumberOutlineWidth, data.ShowFrontNumber,
                numberColor, outlineColor);

            var textures = kit.ResolveTextures();
            ApplyLicensedTextures(textures);
            ApplyCrest(textures.Crest, teamInitials, design, KitDefinitionConverter.GetFontStyle(data));
            ApplySponsor(textures.Sponsor);
            ApplyWear();

            FinishApply();
        }

        /// <summary>
        /// Applies a legacy customization config (used by JerseyCustomizationUI).
        /// </summary>
        public void ApplyJersey(FullJerseyConfig config)
        {
            if (config == null || !EnsureMaterial()) return;

            _currentConfig = config;
            _currentKit = null;
            ApplyDesignProperties(config.Design);

            var design = config.Design ?? new JerseyDesign();
            var numberConfig = config.NumberConfig ?? new PlayerNumberConfig();
            var numberColor = JerseyComparer.SuggestTextColor(design.PrimaryColor);
            ApplyPrint(config.NameConfig != null ? config.NameConfig.Name : "", numberConfig.Number,
                KitNameLayout.Straight, KitFontStyle.Block, numberConfig.OutlineEnabled ? 0.3f : 0f,
                numberConfig.ShowOnFront, numberColor, numberConfig.OutlineColor);
            if (!numberConfig.ShowOnBack && !numberConfig.ShowOnFront)
                _material.SetFloat(KitShaderIds.UseNameNumber, 0f);

            ApplyLicensedTextures(default(KitTextureSet));
            ApplyCrest(null, config.Crest != null ? Initials(config.Crest.TeamName) : "", design, KitFontStyle.Block);
            ApplySponsor(null);
            ApplyWear();

            FinishApply();
        }

        /// <summary>
        /// Applies only colours/pattern/collar without touching prints (used for clash resolution).
        /// </summary>
        public void ApplyDesignOnly(JerseyDesign design)
        {
            if (design == null || !EnsureMaterial()) return;
            ApplyDesignProperties(design);
            if (_currentConfig != null)
                _currentConfig.Design = design;
        }

        /// <summary>
        /// Resolves a kit clash by switching to the first non-clashing variant (Home, Away, Third).
        /// Returns the variant selected, or null if no manager was provided.
        /// </summary>
        public KitVariant? ResolveClash(KitVariantManager kitManager, SimpleColor opponentPrimary)
        {
            if (kitManager == null) return null;

            var variant = kitManager.SelectNonClashingVariant(opponentPrimary);
            var design = kitManager.GetKit(variant);
            if (design != null)
            {
                ApplyDesignOnly(design);
                return variant;
            }
            return null;
        }

        /// <summary>Sets match wear (0-1). Cheap: two material floats.</summary>
        public void SetMatchWear(float sweatAmount, float dirtAmount)
        {
            sweat = Mathf.Clamp01(sweatAmount);
            dirt = Mathf.Clamp01(dirtAmount);
            ApplyWear();
        }

        /// <summary>Clears the jersey and releases generated resources.</summary>
        public void ClearJersey()
        {
            _currentConfig = null;
            _currentKit = null;
            _isApplied = false;
            ReleaseResources();
        }

        private void FinishApply()
        {
            _isApplied = true;
            OnJerseyApplied?.Invoke(this);
        }

        private void AutoDiscoverRenderers()
        {
            if (jerseyBackRenderer != null && jerseyFrontRenderer != null) return;

            Renderer[] renderers = GetComponentsInChildren<SkinnedMeshRenderer>();
            if (renderers.Length == 0) renderers = GetComponentsInChildren<Renderer>();
            if (renderers.Length == 0) return;
            if (jerseyBackRenderer == null) jerseyBackRenderer = renderers[0];
            if (jerseyFrontRenderer == null) jerseyFrontRenderer = renderers[0];
        }

        private bool EnsureMaterial()
        {
            if (_material != null) return true;

            AutoDiscoverRenderers();
            if (jerseyBackRenderer == null && jerseyFrontRenderer == null) return false;

            if (mappingMode == KitMappingMode.ObjectSpace && HasBodyMap(jerseyBackRenderer))
                mappingMode = KitMappingMode.SkinnedBody;

            // Resources/Kits/OpenFifaKit.mat references the shader so it is included in player builds.
            var template = kitMaterialTemplate != null ? kitMaterialTemplate : Resources.Load<Material>(KitShaderIds.MaterialResourcePath);
            if (template != null && IsUsable(template.shader))
            {
                _material = new Material(template);
            }
            else
            {
                var shader = Shader.Find(KitShaderIds.ShaderName);
                if (!IsUsable(shader))
                {
                    if (!_loggedMissingShader)
                    {
                        Debug.LogWarning($"[JerseyRenderer] Shader '{KitShaderIds.ShaderName}' not found or unsupported; keeping the existing material.");
                        _loggedMissingShader = true;
                    }
                    return false;
                }
                _material = new Material(shader);
            }

            if (_material.FindPass("ForwardLit") < 0)
            {
                if (!_loggedMissingShader)
                {
                    Debug.LogWarning($"[JerseyRenderer] Shader '{KitShaderIds.ShaderName}' has no ForwardLit pass (failed to compile?); keeping the existing material.");
                    _loggedMissingShader = true;
                }
                DestroySafely(_material);
                _material = null;
                return false;
            }

            _material.name = $"Kit_{gameObject.name}";
            _material.hideFlags = HideFlags.DontSave;
            _material.SetFloat(KitShaderIds.MappingMode, (float)mappingMode);
            _material.SetFloat(KitShaderIds.FacingAngle, _facingDegrees * Mathf.Deg2Rad);
            if (mappingMode == KitMappingMode.MeshUV)
            {
                _material.SetVector(KitShaderIds.BackPrintRect, meshBackPrintRect);
                _material.SetVector(KitShaderIds.FrontPrintRect, meshFrontPrintRect);
            }
            else if (mappingMode == KitMappingMode.SkinnedBody)
            {
                _material.SetVector(KitShaderIds.BackPrintRect, bodyBackPrintRect);
                _material.SetVector(KitShaderIds.FrontPrintRect, bodyFrontPrintRect);
                _material.SetVector(KitShaderIds.BodyLimbLimits, bodyLimbLimits);
                _material.SetVector(KitShaderIds.BodyTorsoLines, bodyTorsoLines);
            }
            if (_skinTone.HasValue) _material.SetColor(KitShaderIds.SkinColor, _skinTone.Value);
            if (_bootBase.HasValue) _material.SetColor(KitShaderIds.BootColor, _bootBase.Value);
            if (_headStyle.HasValue) _material.SetVector(KitShaderIds.HeadStyle, _headStyle.Value);
            if (_hairColour.HasValue) _material.SetColor(KitShaderIds.HairColor, _hairColour.Value);
            if (_bootAccent.HasValue) _material.SetColor(KitShaderIds.BootAccentColor, _bootAccent.Value);
            if (_material.HasProperty(KitShaderIds.FaceMorph))
                _material.SetVector(KitShaderIds.FaceMorph, _faceMorph ?? ComputeFaceMorph(gameObject.name));

            if (mappingMode == KitMappingMode.SkinnedBody)
            {
                // Keep 1024x512 (512x512 per panel) so back player names and numbers stay broadcast-crisp at closeups.
                nameNumberTextureWidth = Mathf.Min(nameNumberTextureWidth, 1024);
                nameNumberTextureHeight = Mathf.Min(nameNumberTextureHeight, 512);
                bool isAthlete = AthleteBody.IsAthlete(gameObject);
                _bodyRenderers = GetComponentsInChildren<SkinnedMeshRenderer>(true);
                _exprTargets = null;
                if (isAthlete)
                {
                    EnsureAthleteResources();
                    AthleteBody.ApplyHeadParams(_material);
                    AthleteBody.ApplyGarmentMaps(_material, AthleteBody.HasGarmentMesh(gameObject));
                    if (_material.HasProperty(KitShaderIds.UseFaceMaps))
                        _material.SetFloat(KitShaderIds.UseFaceMaps, 1f);
                    if (_faceAOData != null && _material.HasProperty(KitShaderIds.FaceAOData))
                        _material.SetTexture(KitShaderIds.FaceAOData, _faceAOData);
                    if (_faceNormalMap != null && _material.HasProperty(KitShaderIds.FaceNormalMap))
                        _material.SetTexture(KitShaderIds.FaceNormalMap, _faceNormalMap);
                    if (_skinSSSLut != null && _material.HasProperty(KitShaderIds.SkinSSSLut))
                        _material.SetTexture(KitShaderIds.SkinSSSLut, _skinSSSLut);
                    if (_material.HasProperty(KitShaderIds.FacialHairStyle))
                        _material.SetFloat(KitShaderIds.FacialHairStyle, (float)(_facialHair ?? FacialHair.None));
                    if (_material.HasProperty(KitShaderIds.SkinSweat))
                        _material.SetFloat(KitShaderIds.SkinSweat, _skinSweat);
                    EnsureEyeMaterial();
                    ApplyIrisColorToMaterials();
                    if (ApplyCraniofacialBlendShapes(_faceMorph ?? ComputeFaceMorph(gameObject.name))
                        && _material.HasProperty(KitShaderIds.FaceMorph))
                        _material.SetVector(KitShaderIds.FaceMorph, Vector4.zero);
                }
                foreach (var r in _bodyRenderers)
                {
                    if (isAthlete) AssignAthleteSlots(r);
                    else AssignToAllSlots(r);
                }
                return true;
            }

            if (jerseyBackRenderer != null) jerseyBackRenderer.sharedMaterial = _material;
            if (jerseyFrontRenderer != null && jerseyFrontRenderer != jerseyBackRenderer)
                jerseyFrontRenderer.sharedMaterial = _material;
            return true;
        }

        private void ApplyLimbs(KitDefinitionData data)
        {
            var limits = bodyLimbLimits;
            bool longSleeves = string.Equals(data.Sleeves, "Long", StringComparison.OrdinalIgnoreCase);
            if (longSleeves) limits.x = longSleeveEnd;
            bool gloves = KitColorUtility.TryParseHex(data.GloveColor, out var glove);
            limits.y = gloves ? longSleeveEnd + 0.03f : 9f;
            _material.SetVector(KitShaderIds.BodyLimbLimits, limits);
            if (gloves) _material.SetColor(KitShaderIds.GloveColor, ToColor(glove));
        }

        /// <summary>
        /// A shader is usable when it is supported here and compiled (a shader that failed to compile is replaced by
        /// Unity's error shader). EnsureMaterial also requires the kit's ForwardLit pass.
        /// </summary>
        public static bool IsUsable(Shader shader) =>
            shader != null && shader.isSupported && shader.name != "Hidden/InternalErrorShader";

        private void AssignToAllSlots(Renderer r)
        {
            if (r == null) return;
            int slots = Mathf.Max(1, r.sharedMaterials.Length);
            var mats = new Material[slots];
            for (int i = 0; i < slots; i++) mats[i] = _material;
            r.sharedMaterials = mats;
        }

        private void AssignAthleteSlots(Renderer r)
        {
            if (r == null) return;
            int slots = Mathf.Max(1, r.sharedMaterials.Length);
            var mats = new Material[slots];
            for (int i = 0; i < slots; i++)
                mats[i] = (i == 1 && _eyeMaterial != null) ? _eyeMaterial : _material;
            r.sharedMaterials = mats;
        }

        private static void EnsureAthleteResources()
        {
            if (_faceResourcesLoaded) return;
            _faceResourcesLoaded = true;
            _faceAOData = Resources.Load<Texture2D>(KitShaderIds.FaceAODataResourcePath);
            _faceNormalMap = Resources.Load<Texture2D>(KitShaderIds.FaceNormalResourcePath);
            _skinSSSLut = Resources.Load<Texture2D>(KitShaderIds.SkinSSSLutResourcePath);
            _eyeMaterialTemplate = Resources.Load<Material>(KitShaderIds.EyeMaterialResourcePath);
        }

        private void EnsureEyeMaterial()
        {
            if (_eyeMaterial != null) return;
            if (_eyeMaterialTemplate != null && IsUsable(_eyeMaterialTemplate.shader))
            {
                _eyeMaterial = new Material(_eyeMaterialTemplate);
            }
            else
            {
                var shader = Shader.Find("OpenFifa/Eye");
                if (IsUsable(shader)) _eyeMaterial = new Material(shader);
            }
            if (_eyeMaterial != null)
            {
                _eyeMaterial.name = $"Eye_{gameObject.name}";
                _eyeMaterial.hideFlags = HideFlags.DontSave;
            }
        }

        private void ApplyIrisColorToMaterials()
        {
            if (!_irisColor.HasValue) return;
            Color iris = _irisColor.Value;
            if (_material != null && _material.HasProperty(KitShaderIds.IrisColor))
                _material.SetColor(KitShaderIds.IrisColor, iris);
            if (_eyeMaterial != null && _eyeMaterial.HasProperty(KitShaderIds.IrisColor))
            {
                _eyeMaterial.SetColor(KitShaderIds.IrisColor, iris);
                if (_eyeMaterial.HasProperty(KitShaderIds.IrisRingColor))
                {
                    var ring = new Color(
                        Mathf.Clamp01(iris.r * 1.4f + 0.05f),
                        Mathf.Clamp01(iris.g * 1.4f + 0.05f),
                        Mathf.Clamp01(iris.b * 1.4f + 0.05f),
                        1f);
                    _eyeMaterial.SetColor(KitShaderIds.IrisRingColor, ring);
                }
            }
        }

        private void EnsureExprTargets()
        {
            if (_exprTargets != null) return;
            _exprTargets = new List<ExprTarget>(2);
            var renderers = _bodyRenderers ?? GetComponentsInChildren<SkinnedMeshRenderer>(true);
            for (int i = 0; i < renderers.Length; i++)
            {
                var smr = renderers[i] as SkinnedMeshRenderer;
                if (smr == null || smr.sharedMesh == null || smr.sharedMesh.blendShapeCount == 0) continue;
                var m = smr.sharedMesh;
                int blink = m.GetBlendShapeIndex("Expr_Blink");
                int effort = m.GetBlendShapeIndex("Expr_Effort");
                int shout = m.GetBlendShapeIndex("Expr_Shout");
                int smile = m.GetBlendShapeIndex("Expr_Smile");
                if (blink < 0 && effort < 0 && shout < 0 && smile < 0) continue;
                _exprTargets.Add(new ExprTarget
                {
                    Renderer = smr,
                    BlinkIndex = blink,
                    EffortIndex = effort,
                    ShoutIndex = shout,
                    SmileIndex = smile,
                });
            }
        }

        private void ApplyDesignProperties(JerseyDesign design)
        {
            if (design == null || _material == null) return;

            _material.SetColor(KitShaderIds.PrimaryColor, ToColor(design.PrimaryColor));
            _material.SetColor(KitShaderIds.SecondaryColor, ToColor(design.SecondaryColor));
            _material.SetColor(KitShaderIds.TertiaryColor, ToColor(design.TertiaryColor));
            _material.SetFloat(KitShaderIds.PatternType, (float)design.Pattern);
            _material.SetFloat(KitShaderIds.PatternScale, design.PatternScale);
            _material.SetFloat(KitShaderIds.CollarStyle, (float)design.Collar);
        }

        private void ApplyPrint(string playerName, int number, KitNameLayout layout, KitFontStyle style,
            float outlineWidth, bool showFrontNumber, SimpleColor numberColor, SimpleColor outlineColor)
        {
            _material.SetColor(KitShaderIds.NumberColor, ToColor(numberColor));
            _material.SetColor(KitShaderIds.NumberOutlineColor, ToColor(outlineColor));

            string key = string.Concat(playerName ?? "", "|", number.ToString(), "|", ((int)layout).ToString(), "|",
                ((int)style).ToString(), "|", outlineWidth.ToString("F3"), "|", showFrontNumber ? "1" : "0", "|",
                nameNumberTextureWidth.ToString(), "x", nameNumberTextureHeight.ToString());

            // Print textures are uploaded non-readable (no CPU copy kept), so new text needs a fresh texture.
            if (_printTexture == null || _printTexture.width != nameNumberTextureWidth
                || _printTexture.height != nameNumberTextureHeight || (key != _printKey && !_printTexture.isReadable))
            {
                DestroyTexture(ref _printTexture);
                _printTexture = KitPrintTextureBuilder.CreatePrintTexture(nameNumberTextureWidth, nameNumberTextureHeight);
                _printKey = null;
            }

            if (key != _printKey)
            {
                var printLayout = KitPrintLayoutLogic.Build(playerName, number, layout, style, outlineWidth,
                    showFrontNumber, nameNumberTextureWidth, nameNumberTextureHeight);
                KitPrintTextureBuilder.WriteAndRelease(_printTexture, printLayout);
                _printKey = key;
            }

            _material.SetTexture(KitShaderIds.NameNumberTex, _printTexture);
            _material.SetFloat(KitShaderIds.UseNameNumber, 1f);
        }

        private void ApplyLicensedTextures(KitTextureSet textures)
        {
            bool useLicensed = textures.HasAlbedo;
            _material.SetFloat(KitShaderIds.UseLicensedTextures, useLicensed ? 1f : 0f);
            _material.SetTexture(KitShaderIds.KitAlbedo, useLicensed ? textures.Albedo : Texture2D.whiteTexture);
            _material.SetTexture(KitShaderIds.KitNormal, useLicensed && textures.Normal != null ? textures.Normal : Texture2D.normalTexture);
            _material.SetTexture(KitShaderIds.KitMask, useLicensed && textures.Mask != null ? textures.Mask : Texture2D.whiteTexture);
            _material.SetFloat(KitShaderIds.LicensedHasNormal, useLicensed && textures.Normal != null ? 1f : 0f);
            _material.SetFloat(KitShaderIds.LicensedHasMask, useLicensed && textures.Mask != null ? 1f : 0f);
        }

        private void ApplyCrest(Texture2D crest, string initials, JerseyDesign design, KitFontStyle style)
        {
            if (crest == null && !string.IsNullOrEmpty(initials))
            {
                // Original placeholder crest until licensed crest art is supplied.
                crest = KitPrintTextureBuilder.GetPlaceholderCrest(initials, design.SecondaryColor,
                    design.PrimaryColor, design.TertiaryColor, style, crestTextureSize);
            }

            _material.SetTexture(KitShaderIds.CrestTex, crest != null ? crest : Texture2D.blackTexture);
            _material.SetFloat(KitShaderIds.UseCrest, crest != null ? 1f : 0f);
        }

        private void ApplySponsor(Texture2D sponsor)
        {
            _material.SetTexture(KitShaderIds.SponsorTex, sponsor != null ? sponsor : Texture2D.blackTexture);
            _material.SetFloat(KitShaderIds.UseSponsor, sponsor != null ? 1f : 0f);
        }

        private void ApplyWear()
        {
            if (_material == null) return;
            _material.SetFloat(KitShaderIds.Sweat, sweat);
            _material.SetFloat(KitShaderIds.Dirt, dirt);
        }

        private void ReleaseResources()
        {
            DestroyTexture(ref _printTexture);
            _printKey = null;
            _exprTargets = null;
            if (_eyeMaterial != null)
            {
                DestroySafely(_eyeMaterial);
                _eyeMaterial = null;
            }
            if (_material != null)
            {
                DestroySafely(_material);
                _material = null;
            }
        }

        private static void DestroyTexture(ref Texture2D texture)
        {
            if (texture == null) return;
            DestroySafely(texture);
            texture = null;
        }

        private static void DestroySafely(UnityEngine.Object obj)
        {
            if (Application.isPlaying) Destroy(obj);
            else DestroyImmediate(obj);
        }

        private static string Initials(string teamName)
        {
            if (string.IsNullOrWhiteSpace(teamName)) return "";
            var parts = teamName.Split(new[] { ' ', '-' }, StringSplitOptions.RemoveEmptyEntries);
            var result = "";
            foreach (var part in parts)
            {
                if (result.Length >= 3) break;
                result += char.ToUpperInvariant(part[0]);
            }
            return result;
        }

        private static Color ToColor(SimpleColor c)
        {
            return new Color(c.R, c.G, c.B, c.A);
        }
    }
}
