#ifndef OPENFIFA_KIT_SURFACE_INCLUDED
#define OPENFIFA_KIT_SURFACE_INCLUDED

// Procedural football kit surface: mapping, patterns, prints, fabric micro-detail, wear.
// Engine-agnostic maths only; lighting is in OpenFifaKitForwardPass.hlsl.

#include "OpenFifaKitInput.hlsl"

// Regions for the object-space (capsule / proxy body) mapping.
#define KIT_REGION_SHIRT  0
#define KIT_REGION_SHORTS 1
#define KIT_REGION_SOCKS  2
#define KIT_REGION_BOOTS  3
#define KIT_REGION_SKIN   4

// Mirrors OpenFifa.Core.JerseyPattern.
#define KIT_PATTERN_SOLID      0
#define KIT_PATTERN_STRIPES    1
#define KIT_PATTERN_HOOPS      2
#define KIT_PATTERN_HALVES     3
#define KIT_PATTERN_GRADIENT   4
#define KIT_PATTERN_PINSTRIPES 5
#define KIT_PATTERN_CHEVRON    6
#define KIT_PATTERN_SASH       7

// Mirrors OpenFifa.Core.CollarStyle.
#define KIT_COLLAR_VNECK 0
#define KIT_COLLAR_ROUND 1
#define KIT_COLLAR_POLO  2

// Print atlas layout (matches OpenFifa.Core.KitPrintLayout): left half back, right half front.
#define KIT_ATLAS_PANEL_WIDTH 0.5

struct KitSpace
{
    float2 uv;           // x: around the body / across the panel (0.5 = front centre in object mode), y: 0 hem .. 1 neckline
    float3 kitPos;       // object mode: object position scaled to metres, rotated so the kit front is +Z
    float  region;       // KIT_REGION_*
    float2 knitCoord;    // metres along (around, up) the surface, drives micro detail
    float3 knitTangentOS;
    float3 knitBitangentOS;
    float2 backUV;       // back print panel coordinates 0..1 (outside = no print)
    float  backMask;
    float2 frontUV;      // front print panel coordinates 0..1 (viewer-facing)
    float  frontMask;
    float2 licensedUV;   // uv used to sample licensed textures
    float  isObjectMode;
    float  isSkinned;    // skinned body map (mode 2)
    float  bodySpace;    // 1 when kitPos / uv describe a whole body (object or skinned mode)
    float  neckY;        // body modes: kit-space Y of the neckline
    float  hemY;         // body modes: kit-space Y of the shirt hem
    half4  regionW;      // weights: shirt, shorts, socks, boots (skin = the rest minus gloves)
    half   gloveW;       // goalkeeper gloves
    half   armW;         // skinned: 1 on the arms (sleeve cuff)
    float2 limb;         // skinned: (armT, legT) joint-chain parameters
    float  height;       // skinned: metres above the soles
    half   torsoW;       // skinned: 1 on the torso
    half   isGarment;    // 3D cloth mesh (jersey or shorts) when _HasGarmentMesh > 0.5
    half   isGarmentJersey;
    half   isGarmentShorts;
    half   garmentAO;    // baked vertex crease/structural AO
    half   garmentExt;   // 1 = exterior cloth face (incl. collar), 0 = hem/cuff interior lip
    half   isCollarBand; // 1 = physical 3D rolled ribbed crew collar band (vertexColor.a ~ 0.58)
    float2 clothUV;      // standardized Kit UV0 atlas on 3D garment meshes
};

float3 KitObjectScale()
{
    float4x4 m = GetObjectToWorldMatrix();
    return float3(length(m._m00_m10_m20), length(m._m01_m11_m21), length(m._m02_m12_m22));
}

float KitInside01(float2 uv)
{
    float2 inside = step(0.0, uv) * step(uv, 1.0);
    return inside.x * inside.y;
}

// Anti-aliased periodic step: fraction of [x - w/2, x + w/2] covered by the "on" part
// (last `duty` of each period). Box-filtered analytically, so stripes never shimmer.
float KitFilteredStripe(float x, float duty)
{
    float w = max(fwidth(x), 1e-4);
    float2 x2 = float2(x - 0.5 * w, x + 0.5 * w);
    float2 integral = floor(x2) * duty + max(frac(x2) - (1.0 - duty), 0.0);
    return saturate((integral.y - integral.x) / w);
}

// Anti-aliased band |d| < halfWidth.
float KitBand(float d, float halfWidth)
{
    float aa = max(fwidth(d), 1e-4);
    return 1.0 - smoothstep(halfWidth - aa, halfWidth + aa, abs(d));
}

float KitHash31(float3 p)
{
    p = frac(p * 0.3183099 + 0.1);
    p *= 17.0;
    return frac(p.x * p.y * p.z * (p.x + p.y + p.z));
}

float KitValueNoise(float3 p)
{
    float3 i = floor(p);
    float3 f = frac(p);
    f = f * f * (3.0 - 2.0 * f);
    return lerp(
        lerp(lerp(KitHash31(i + float3(0, 0, 0)), KitHash31(i + float3(1, 0, 0)), f.x),
             lerp(KitHash31(i + float3(0, 1, 0)), KitHash31(i + float3(1, 1, 0)), f.x), f.y),
        lerp(lerp(KitHash31(i + float3(0, 0, 1)), KitHash31(i + float3(1, 0, 1)), f.x),
             lerp(KitHash31(i + float3(0, 1, 1)), KitHash31(i + float3(1, 1, 1)), f.x), f.y),
        f.z);
}

// Anti-aliased step at edge, widened by `soft` (parameter units).
float KitSoftStep(float edge, float x, float soft)
{
    float w = max(fwidth(x) * 0.75, 1e-4) + soft;
    return smoothstep(edge - w, edge + w, x);
}

half4 KitOneHotRegion(float region)
{
    return half4(region == KIT_REGION_SHIRT, region == KIT_REGION_SHORTS,
                 region == KIT_REGION_SOCKS, region == KIT_REGION_BOOTS);
}

// ----------------------------------------------------------------------------------------
// Mapping
// ----------------------------------------------------------------------------------------

// Skinned body map (mode 2). body0 = (armT, legT, armWeight, legWeight), body1 = rest-pose kit-space
// position (metres; origin on the torso axis at the neck base, +X right, +Y up, +Z front), w = 1 when baked.
// When _HasGarmentMesh > 0.5, vertexColor carries (R=pin, G=garmentID 0 body / 0.38 shorts / 1 jersey, B=AO,
// A=0 interior / 0.58 collar / 1 exterior). Shorts are painted 0.65 sRGB and read as 0.38 linear.
void KitComputeSkinnedSpace(inout KitSpace k, float2 meshUV, float4 body0, float4 body1, half4 vertexColor)
{
    k.isSkinned = 1.0;
    k.bodySpace = 1.0;
    k.clothUV = meshUV;
    k.garmentAO = _HasGarmentMesh > 0.5 ? vertexColor.b : 1.0;
    // vertexColor.a encodes: 0.0 = interior lip, 0.58 = 3D ribbed collar exterior, 1.0 = main cloth exterior.
    k.garmentExt = _HasGarmentMesh > 0.5 ? smoothstep(0.14, 0.24, vertexColor.a) : 1.0;
    float3 kp = body1.xyz;
    k.kitPos = kp;
    float2 rad = max(_BodyTorsoLines.zw, 0.02);
    float hem = min(_BodyTorsoLines.x, -0.05);
    k.neckY = 0.0;
    k.hemY = hem;

    // Around-the-body angle on the torso ellipse (0.5 = front centre), height 0 hem .. 1 neckline.
    float theta = atan2(kp.x / rad.x, kp.z / rad.y);
    k.uv = float2(theta * INV_TWO_PI + 0.5, (kp.y - hem) / -hem);
    k.knitCoord = float2(theta * 0.5 * (rad.x + rad.y), kp.y);
    k.knitTangentOS = 0;
    k.knitBitangentOS = 0;

    float soft = _BodyEdgeSoftness;
    float armT = body0.x;
    float legT = body0.y;
    k.limb = float2(armT, legT);
    k.height = body1.w - 1.0;
    half arm = KitSoftStep(0.5, body0.z, 0.05);
    half leg = KitSoftStep(0.5, body0.w, 0.05) * (1.0 - arm);
    half torso = (1.0 - arm) * (1.0 - leg);
    k.armW = arm;
    k.torsoW = torso;

    // Arms: sleeve to _BodyLimbLimits.x, bare forearm, gloves from _BodyLimbLimits.y.
    half sleeve = 1.0 - KitSoftStep(_BodyLimbLimits.x, armT, soft);
    half glove = KitSoftStep(_BodyLimbLimits.y, armT, soft) * (1.0 - sleeve);

    // Legs: shorts to mid thigh, bare knee, socks from just below the knee, boots from the ankle.
    half legShorts = 1.0 - KitSoftStep(_BodyLimbLimits.z, legT, soft);
    half boots = KitSoftStep(_BodyTorsoLines.y, legT, soft);
    half socks = KitSoftStep(_BodyLimbLimits.w, legT, soft) * (1.0 - boots);

    // Torso: crew neckline at the base of the neck (dipping slightly at the front), shirt, shorts below the waist.
    float collarY = 0.022 - 0.012 * saturate(kp.z / rad.y) + 2.0 * max(abs(kp.x) - 0.06, 0.0);
    half neckSkin = KitSoftStep(collarY, kp.y, soft * 0.5);
    half torsoShorts = (1.0 - KitSoftStep(hem, kp.y, soft)) * (1.0 - neckSkin);
    half torsoShirt = (1.0 - neckSkin) * (1.0 - torsoShorts);
    k.neckY = collarY;
    // Razor-smooth analytical 6.5mm anti-aliased crew-neck collar rim (ZERO diagonal triangle zig-zag!)
    float collarRimBand = KitBand(kp.y - (collarY - 0.005), 0.0065) * smoothstep(0.118, 0.085, abs(kp.x));
    k.isCollarBand = _HasGarmentMesh > 0.5 ? saturate(collarRimBand * k.garmentExt) : 0.0;

    if (_HasGarmentMesh > 0.5)
    {
        // Crisp geometric region assignment from the 3D NeDO garment meshes!
        // Note: Unity converts vertex COLOR from sRGB to Linear in the input assembler (sRGB 0.65 -> Linear ~0.38).
        // Thresholds 0.12 and 0.72 cleanly separate Body (0.0), Shorts (0.38 linear / 0.65 sRGB), and Jersey (1.0).
        half isJerseyMesh = step(0.72, vertexColor.g);
        half isShortsMesh = step(0.12, vertexColor.g) * (1.0 - isJerseyMesh);
        half isBodyMesh = 1.0 - isJerseyMesh - isShortsMesh;
        k.isGarmentJersey = isJerseyMesh;
        k.isGarmentShorts = isShortsMesh;
        k.isGarment = saturate(isJerseyMesh + isShortsMesh);

        // Long-sleeve goalkeeper undersleeve on forearms (when _BodyLimbLimits.x > 1.0), else bare skin on body arms.
        half longSleeveMode = step(1.0, _BodyLimbLimits.x);
        half bodySleeve = longSleeveMode * arm * sleeve * KitSoftStep(0.45, armT, soft);

        k.regionW = half4(isJerseyMesh + isBodyMesh * bodySleeve,
                          isShortsMesh,
                          isBodyMesh * leg * socks,
                          isBodyMesh * leg * boots);
        k.gloveW = isBodyMesh * arm * glove;
    }
    else
    {
        k.regionW = half4(torso * torsoShirt + arm * sleeve,
                          torso * torsoShorts + leg * legShorts,
                          leg * socks,
                          leg * boots);
        k.gloveW = arm * glove;
    }

    half4 w = k.regionW;
    half skinW = saturate(1.0 - dot(w, 1.0) - k.gloveW);
    k.region = KIT_REGION_SKIN;
    half best = skinW;
    if (w.x > best) { best = w.x; k.region = KIT_REGION_SHIRT; }
    if (w.y > best) { best = w.y; k.region = KIT_REGION_SHORTS; }
    if (w.z > best) { best = w.z; k.region = KIT_REGION_SOCKS; }
    if (w.w > best) { best = w.w; k.region = KIT_REGION_BOOTS; }

    // Planar prints on the torso only (not the sleeves or interior hem lips).
    half printable = (_HasGarmentMesh > 0.5)
        ? (k.isGarmentJersey * torso * k.garmentExt)
        : (torso * torsoShirt);
    k.backUV = float2((kp.x - _BackPrintRect.x) / _BackPrintRect.z + 0.5,
                      (kp.y - _BackPrintRect.y) / _BackPrintRect.w + 0.5);
    k.frontUV = float2((-kp.x - _FrontPrintRect.x) / _FrontPrintRect.z + 0.5,
                       (kp.y - _FrontPrintRect.y) / _FrontPrintRect.w + 0.5);
    float depth = kp.z / rad.y;
    k.backMask = KitInside01(k.backUV) * saturate((-depth - 0.1) * 5.0) * printable;
    k.frontMask = KitInside01(k.frontUV) * saturate((depth - 0.1) * 5.0) * printable;

    // On 3D garment meshes, licensed kit textures drop straight onto the standardized Kit UV0 atlas!
    k.licensedUV = (_HasGarmentMesh > 0.5 && k.isGarment > 0.5) ? meshUV : k.uv;
}

KitSpace KitComputeSpace(float3 positionOS, float3 normalOS, float2 meshUV, float4 body0, float4 body1, half4 vertexColor)
{
    KitSpace k = (KitSpace)0;

    if (_MappingMode > 1.5)
    {
        KitComputeSkinnedSpace(k, meshUV, body0, body1, vertexColor);
    }
    else if (_MappingMode < 0.5)
    {
        // Object-space mapping for the capsule proxy (and any upright body proxy):
        // cylindrical around object Y, front = +Z rotated by _FacingAngle.
        k.isObjectMode = 1.0;
        float3 s = KitObjectScale();
        float3 p = positionOS * s;

        float sa, ca;
        sincos(_FacingAngle, sa, ca);
        // Rotate so the kit front direction (sin a, 0, cos a) maps to +Z.
        float3 kp = float3(p.x * ca - p.z * sa, p.y, p.x * sa + p.z * ca);
        float3 kn = float3(normalOS.x * ca - normalOS.z * sa, normalOS.y, normalOS.x * sa + normalOS.z * ca);
        k.kitPos = kp;

        float theta = atan2(kp.x, kp.z);                 // 0 = front centre, +-PI = back centre
        float radius = max(length(kp.xz), 1e-3);

        float neck = _BodyLines.x * s.y;
        float hem = _BodyLines.y * s.y;
        k.uv = float2(theta * INV_TWO_PI + 0.5, (kp.y - hem) / max(neck - hem, 1e-3));

        k.region = KIT_REGION_SHIRT;
        if (kp.y > neck)                       k.region = KIT_REGION_SKIN;
        else if (kp.y < _BodyLines.w * s.y)    k.region = KIT_REGION_BOOTS;
        else if (kp.y < _BodyLines.z * s.y)    k.region = KIT_REGION_SOCKS;
        else if (kp.y < hem)                   k.region = KIT_REGION_SHORTS;

        // Knit runs around the body; the direction is independent of facing.
        float thetaObj = atan2(positionOS.x, positionOS.z);
        float sObj, cObj;
        sincos(thetaObj, sObj, cObj);
        k.knitTangentOS = float3(cObj, 0.0, -sObj);
        k.knitBitangentOS = float3(0.0, 1.0, 0.0);
        k.knitCoord = float2(theta * radius, kp.y);

        // Planar prints. Back panel is seen from behind: viewer's right = +X (kit space).
        k.backUV = float2((kp.x - _BackPrintRect.x) / _BackPrintRect.z + 0.5,
                          (kp.y - _BackPrintRect.y) / _BackPrintRect.w + 0.5);
        k.frontUV = float2((-kp.x - _FrontPrintRect.x) / _FrontPrintRect.z + 0.5,
                           (kp.y - _FrontPrintRect.y) / _FrontPrintRect.w + 0.5);
        float shirt = (k.region == KIT_REGION_SHIRT) ? 1.0 : 0.0;
        k.backMask = KitInside01(k.backUV) * saturate((-kn.z - 0.1) * 4.0) * shirt;
        k.frontMask = KitInside01(k.frontUV) * saturate((kn.z - 0.1) * 4.0) * shirt;

        k.licensedUV = k.uv;
        k.bodySpace = 1.0;
        k.neckY = neck;
        k.hemY = hem;
        k.regionW = KitOneHotRegion(k.region);
    }
    else
    {
        // Mesh UV mapping for a skinned jersey mesh. uv.x across the garment, uv.y up.
        // Print panels are UV rects (min xy, size zw) for the specific mesh layout.
        k.isObjectMode = 0.0;
        k.uv = meshUV;
        k.kitPos = float3((meshUV.x - 0.5), meshUV.y - 0.5, 0.0);
        k.region = KIT_REGION_SHIRT;
        k.knitTangentOS = 0;    // signals: use the mesh tangent frame
        k.knitBitangentOS = 0;
        k.knitCoord = meshUV * 1.6;   // roughly metres for an adult jersey UV layout

        k.backUV = (meshUV - _BackPrintRect.xy) / max(_BackPrintRect.zw, 1e-4);
        k.frontUV = (meshUV - _FrontPrintRect.xy) / max(_FrontPrintRect.zw, 1e-4);
        k.backMask = KitInside01(k.backUV);
        k.frontMask = KitInside01(k.frontUV);

        k.licensedUV = meshUV;
        k.regionW = KitOneHotRegion(k.region);
    }

    return k;
}

// ----------------------------------------------------------------------------------------
// Patterns
// ----------------------------------------------------------------------------------------

// 0 = primary colour, 1 = secondary colour.
half KitPatternMask(KitSpace k)
{
    int type = (int)round(_PatternType);
    float scale = max(_PatternScale, 0.1);
    float2 uv = k.uv;

    if (type == KIT_PATTERN_STRIPES)
    {
        float n = max(2.0, 2.0 * round(4.0 * scale));       // even count -> seamless around the body
        return KitFilteredStripe(uv.x * n, 0.5);
    }
    if (type == KIT_PATTERN_HOOPS)
    {
        float n = max(2.0, round(4.5 * scale));
        return KitFilteredStripe(uv.y * n + 0.25, 0.5);
    }
    if (type == KIT_PATTERN_HALVES)
    {
        return KitFilteredStripe(uv.x, 0.5);
    }
    if (type == KIT_PATTERN_GRADIENT)
    {
        // Sublimated halftone fade: dots grow towards the hem, resolve to a smooth fade at distance.
        float g = saturate(1.15 - uv.y * 1.25);
        g = g * g;
        float freq = 55.0 * scale;
        float2 cell = frac(k.knitCoord * freq) - 0.5;
        float r = sqrt(g) * 0.62;
        float d = length(cell);
        float aa = max(fwidth(d), 1e-4);
        float dots = 1.0 - smoothstep(r - aa, r + aa, d);
        float resolve = saturate(fwidth(k.knitCoord.x * freq) * 1.5);
        return lerp(dots, g, resolve);
    }
    if (type == KIT_PATTERN_PINSTRIPES)
    {
        float n = max(4.0, 2.0 * round(12.0 * scale));
        return KitFilteredStripe(uv.x * n, 0.08);
    }
    if (type == KIT_PATTERN_CHEVRON)
    {
        float across = (uv.x - 0.5) * 2.0;                  // -1..1 across the front in object mode
        float d = uv.y - (0.70 - abs(across) * 0.9);
        return KitBand(d, 0.065 * scale);
    }
    if (type == KIT_PATTERN_SASH)
    {
        float d;
        if (k.bodySpace > 0.5)
        {
            // A tilted plane through the torso: wraps round the body like a real sash.
            float mid = lerp(k.hemY, k.neckY, 0.55);
            d = dot(float2(k.kitPos.x, k.kitPos.y - mid), normalize(float2(1.0, 1.15)));
            return KitBand(d, 0.055 * scale);
        }
        d = (uv.x - 0.5) + (uv.y - 0.5) * 0.85;
        return KitBand(d, 0.07 * scale);
    }
    return 0.0;
}

// Collar trim and neck opening for the object mapping. Returns x: trim weight, y: skin (neck opening) weight.
half2 KitCollar(KitSpace k)
{
    if (k.bodySpace < 0.5) return half2(0, 0);

    float below = k.neckY - k.kitPos.y;                 // metres below the neckline
    float frontFacing = step(0.0, k.kitPos.z);
    float across = abs(k.kitPos.x);
    int style = (int)round(_CollarStyle);

    float trim = 0.0;
    float skin = 0.0;

    // Skinned bodies: the neckline already sits at the base of the neck, so the V is shallow (a real V-neck opens
    // a few centimetres, never down the sternum).
    float vScale = k.isSkinned > 0.5 ? 0.35 : 1.0;
    if (style == KIT_COLLAR_VNECK)
    {
        float vDepth = (0.12 - across * 1.6) * vScale;  // V edge, metres below neck
        float inV = frontFacing * step(below, vDepth);
        skin = inV;
        trim = max(frontFacing * KitBand(below - vDepth, 0.012) * step(across, 0.075 * vScale), KitBand(below, 0.016));
    }
    else if (style == KIT_COLLAR_POLO)
    {
        trim = KitBand(below - 0.022, 0.024);
        trim = max(trim, frontFacing * step(across, 0.014) * step(below, 0.13 * vScale));
    }
    else
    {
        trim = KitBand(below - 0.012, 0.014);
    }
    return half2(trim, skin);
}

// ----------------------------------------------------------------------------------------
// Fabric micro detail (tangent space, x along knitTangent, y along knitBitangent)
// ----------------------------------------------------------------------------------------

half3 KitKnitNormalTS(float2 kc, half strength, half fabric, half isGarment)
{
    // On 3D NeDO garments, fine athletic pinhole polyester mesh (380 cycles/m) aligned 1:1 with UV0 tangent space
    // and smooth derivative attenuation gives crisp woven jersey texture up close with zero corduroy moire.
    float f = isGarment > 0.5 ? 380.0 : max(_KnitScale, 1.0);
    float2 a = kc * f * TWO_PI;

    float2 sa, ca;
    sincos(a, sa, ca);
    float2 slope = float2(ca.x * sa.y, sa.x * ca.y);
    slope.x += 0.25 * cos(a.x * 2.0 + a.y);
    slope.y += 0.25 * cos(a.x * 2.0 + a.y);

    // Anti-alias smoothly before Nyquist pixel size (eliminates moire while keeping closeup weave crisp!)
    float footprint = max(fwidth(kc.x), fwidth(kc.y)) * f;
    float fade = saturate(1.0 - footprint * 1.8);

    float2 w = kc * float2(5.3, 8.1);
    float2 wrinkle = float2(cos(w.x + 1.7 * sin(w.y)), cos(w.y * 1.3 + w.x * 0.6)) * _WrinkleStrength;

    half effectiveStrength = strength * lerp(1.0, 0.88, isGarment);
    half2 xy = -(slope * effectiveStrength * fade) + wrinkle * fabric;
    return SafeNormalize(half3(xy, 1.0));
}

// Bump from a scalar height via screen-space derivatives (Mikkelsen surface gradient).
float3 KitPerturbNormalByHeight(float3 normalWS, float3 positionWS, float height)
{
    if (abs(height) < 1e-7) return normalWS;
    float3 dpdx = ddx(positionWS);
    float3 dpdy = ddy(positionWS);
    float dhdx = ddx(height);
    float dhdy = ddy(height);
    float3 r1 = cross(dpdy, normalWS);
    float3 r2 = cross(normalWS, dpdx);
    float det = dot(dpdx, r1);
    if (abs(det) < 1e-7) return normalWS;
    float3 surfGrad = sign(det) * (dhdx * r1 + dhdy * r2);
    return SafeNormalize(abs(det) * normalWS - surfGrad);
}

// ----------------------------------------------------------------------------------------
// Head: painted face, hair and facial hair for the skinned body (kit space, metres)
// ----------------------------------------------------------------------------------------

// Soft ellipse: 1 inside, anti-aliased edge.
float KitEllipse(float2 p, float2 c, float2 r)
{
    float d = length((p - c) / r) - 1.0;
    float aa = max(fwidth(d), 1e-4);
    return 1.0 - smoothstep(-aa, aa, d);
}

// Paints the head onto `albedo` (only where `skin` > 0).
// Outputs high-res facial micro-detail parameters:
//   hairCover  : painted scalp/facial hair coverage
//   eyeWetMask : 1 on wet eyeball/cornea (drives crisp dual-catchlight clearcoat in ForwardPass)
//   lipWetMask : 1 on moist lower/upper lip vermilion
//   sssWeight  : anatomical subsurface scattering thickness (ears, nose tip, cheeks, lips)
//   faceSmooth : anatomical zone smoothness (oily T-zone, sweat pearls, matte cheeks)
//   faceAO     : micro-pore & anatomical crease AO (eyelid fold, alar crease, lip parting)
//   faceNormal : 2K/4K tangent-space micro-pore/wrinkle/lip-line normal
void KitPaintHead(
    KitSpace k,
    half skin,
    inout half3 albedo,
    out half hairCover,
    out half eyeWetMask,
    out half lipWetMask,
    out half sssWeight,
    out half faceSmooth,
    out half faceAO,
    out half3 faceNormal,
    out half3 eyeDomeTS)
{
    hairCover = 0.0;
    eyeWetMask = 0.0;
    lipWetMask = 0.0;
    sssWeight = 0.5;
    faceSmooth = 0.30;
    faceAO = 1.0;
    faceNormal = half3(0.0, 0.0, 1.0);
    eyeDomeTS = half3(0.0, 0.0, 1.0);

    float3 kp = k.kitPos;
    kp.z -= _HeadParams.y - (-0.012);
    float2 p = kp.xy;
    float nz = (kp.z - (-0.012)) / max(_HeadParams.w, 0.01);
    half onHead = k.torsoW * KitSoftStep(0.085, kp.y, 0.004) * skin;
    // Derivatives must be taken before the branch; the face maps then sample with explicit gradients, so they keep
    // their mip chain. Reading mip 0 here makes a 10 px broadcast head skip ~100 texels per pixel and shimmer.
    float2 faceDx = ddx(k.clothUV), faceDy = ddy(k.clothUV);
    float2 headDx = ddx(k.kitPos.xy), headDy = ddy(k.kitPos.xy);
    // Early-out for iPad TBDR performance: 85% of screen pixels (jerseys, shorts, limbs, boots) skip ALL face math!
    UNITY_BRANCH if (onHead <= 0.001) return;

    half front = smoothstep(0.32, 0.65, nz);
    float ax = abs(kp.x);
    half3 skinCol = _SkinColor.rgb;
    half3 hairCol = _HairColor.rgb;
    int hairStyle = (int)round(_HeadStyle.x);
    int facial = (int)round(_HeadStyle.y);

    float2 faceUV = k.clothUV;
    half4 detailMask = (_HasFaceDetailMask > 0.5)
        ? SAMPLE_TEXTURE2D_GRAD(_FaceDetailMask, sampler_LinearClamp, faceUV, faceDx, faceDy)
        : half4(1.0, 0.30, 0.5, 0.5);
    half3 sampledFaceN = (_HasFaceDetailNormal > 0.5)
        ? UnpackNormalScale(SAMPLE_TEXTURE2D_GRAD(_FaceDetailNormal, sampler_LinearClamp, faceUV, faceDx, faceDy), _FaceDetailNormalScale * _FaceDetailStrength)
        : half3(0.0, 0.0, 1.0);

    // Seamless 512px micro-pore & directional stubble tile (gives crisp 0.30mm dermal pores + real stubble shafts at portrait range!)
    half4 microPore = (_HasFaceMicroTile > 0.5)
        ? SAMPLE_TEXTURE2D_GRAD(_FaceMicroTile, sampler_LinearRepeat, faceUV * 16.0, faceDx * 16.0, faceDy * 16.0)
        : half4(0.5, 0.5, 0.5, 1.0);
    half4 microStub = (_HasFaceMicroTile > 0.5)
        ? SAMPLE_TEXTURE2D_GRAD(_FaceMicroTile, sampler_LinearRepeat, faceUV * 13.5, faceDx * 13.5, faceDy * 13.5)
        : half4(0.5, 0.5, 0.5, 1.0);
    // The shaft channel is thresholded below, so its mip average is darker than the average of the close-up result.
    // Past ~1 texel per pixel fade to the value that gives the same mean coverage as the close-up shafts.
    float stubTexelsPerPixel = sqrt(max(dot(faceDx, faceDx), dot(faceDy, faceDy))) * (13.5 * 512.0);
    microStub.b = lerp(0.015, microStub.b, saturate(1.5 - 0.5 * stubTexelsPerPixel));

    // Optional custom 2K/4K scanned face albedo override
    if (_HasFaceAlbedoOverride > 0.5)
    {
        half3 customCol = SAMPLE_TEXTURE2D_GRAD(_FaceAlbedoOverride, sampler_LinearClamp, faceUV, faceDx, faceDy).rgb;
        albedo = lerp(albedo, customCol, onHead);
    }

    // Ultra-subtle physiological skin variation ONLY (ZERO blotchy brown cheek/neck bruises!)
    half lightness = saturate(dot(skinCol, half3(0.3, 0.5, 0.2)) * 1.6);
    half mottle = (detailMask.a - 0.5) * 0.030 * _FaceDetailStrength;
    half poreMicro = (1.0 - microPore.a) * 0.045 * _FaceDetailStrength * front;
    albedo *= lerp(1.0, saturate(1.0 + mottle - poreMicro), onHead);

    // Physiological regional hemoglobin/melanin warmth (ruddy cheeks/nose/ears, warm forehead, slightly cooler jaw)
    half earWarm = onHead * smoothstep(0.45, 0.12, abs(nz)) * (1.0 - smoothstep(0.0, 1.0, abs(kp.y - 0.212) / 0.036));
    half foreheadGold = onHead * front * (1.0 - smoothstep(0.0, 1.0, length((float2(ax, kp.y) - float2(0.0, 0.264)) / float2(0.052, 0.026))));
    half jawCool = onHead * smoothstep(0.185, 0.125, kp.y) * smoothstep(0.0, 0.45, nz);
    albedo = lerp(albedo, albedo * half3(1.09, 0.91, 0.86), earWarm * 0.28 * lerp(0.45, 1.0, lightness));
    albedo = lerp(albedo, albedo * half3(1.03, 1.01, 0.97), foreheadGold * 0.14);
    albedo = lerp(albedo, albedo * half3(0.96, 0.98, 1.01), jawCool * 0.12);

    float strands = KitValueNoise(kp * float3(720.0, 90.0, 720.0));
    // Crisp mip-safe scalp/buzz follicle stipple from tiled micro-stubble texture (never collapses to flat mud!)
    // The tile's shaft channel is zero for ~90% of texels, so shafts sit on a base density; without it a full beard
    // covers only ~6% of the skin and reads as clean-shaven.
    half scalpFollicles = saturate(0.45 + microStub.b * 1.35 + (strands - 0.5) * 0.22);

    // --- Scalp base & barbershop skin-fade with WIDE clean ear clearance (ZERO dark hair bleed onto ears!) ---
    float hairline = lerp(0.150, 0.286, smoothstep(-0.55, 0.72, nz)) + _HeadStyle.z;
    float templeDip = smoothstep(0.052, 0.082, ax) * smoothstep(0.75, 0.18, nz);
    hairline = min(hairline, lerp(0.286, 0.250, templeDip));
    // Generous anatomical ear arch cutout covering entire helix/concha/tragus + 5mm barbershop margin!
    float earDist = length(float2((kp.z - (-0.020)) / 0.038, (kp.y - 0.214) / 0.044));
    half earClear = smoothstep(0.056, 0.068, ax) * (1.0 - smoothstep(0.76, 1.18, earDist));

    float strandEdge = KitValueNoise(kp * float3(950.0, 120.0, 950.0));
    float hairEdge = hairline + (strandEdge - 0.5) * 0.007;
    half hairDots = smoothstep(0.22, 0.72, scalpFollicles);
    half fadeGrad = smoothstep(0.001, 0.026, kp.y - hairEdge);
    half hairFill = smoothstep(0.004, 0.018, kp.y - hairEdge);
    half hair = smoothstep(hairEdge - 0.002, hairEdge + 0.004, kp.y) * lerp(hairDots * 0.85, 1.0, hairFill);
    // Clean barbershop sideburn strictly ANTERIOR to tragus (nz > 0.28 -> NEVER touches ear cavity!)
    half sideburn = smoothstep(0.066, 0.078, ax) * smoothstep(0.206, 0.232, kp.y) * smoothstep(0.256, 0.238, kp.y)
                  * smoothstep(0.26, 0.36, nz) * smoothstep(0.62, 0.42, nz) * lerp(0.45, 1.0, hairDots);
    hair = saturate(hair + sideburn * 0.75) * onHead * (1.0 - earClear);
    half templeFade = lerp(1.0, smoothstep(0.168, 0.262, kp.y) * 0.65 + 0.35, smoothstep(0.060, 0.082, ax) * smoothstep(0.55, -0.30, nz));
    hair *= lerp(1.0, templeFade, step(0.5, (float)hairStyle) * step((float)hairStyle, 2.5));

    // Buzz cut (style 1): smooth velvety 2mm barbershop buzzcut (subtle natural grain, zero harsh speckled dots!)
    half hairAmount = hairStyle >= 2 ? 0.94 : (hairStyle == 1 ? 0.84 : 0.0);
    half3 hairShade = hairCol * lerp(0.72, 1.16, strands) * lerp(0.84, 1.0, fadeGrad);
    half3 buzz = lerp(skinCol * 0.84, hairCol * 0.86, (0.48 + 0.44 * hairDots) * lerp(0.56, 1.0, fadeGrad));
    half3 hairPaint = hairStyle >= 2 ? hairShade : buzz;
    albedo = lerp(albedo, hairPaint, hair * hairAmount);

    // --- Crisp Tiled Directional Follicle Facial Hair (ZERO fwidth mud-smudge collapse!) ---
    float edgeNoise = (KitValueNoise(kp * float3(260.0, 260.0, 260.0)) - 0.5) * 0.007;
    half stubbleShafts = saturate(0.38 + microStub.b * 1.45);
    half stubbleFine = smoothstep(0.18, 0.68, stubbleShafts);
    float jawLine = kp.y + edgeNoise * 1.6 - 0.78 * max(ax - 0.027, 0.0);
    half cheekTaper = smoothstep(0.184, 0.136, jawLine);
    // Natural patchy-to-dense cheek transition showing individual tapered stubble shafts over real skin!
    half lowerFace = saturate(smoothstep(0.10, 0.88, cheekTaper * lerp(0.22, 1.45, stubbleFine))) * smoothstep(0.105, 0.124, kp.y);
    half sideOk = smoothstep(0.02, 0.32, nz);
    half lipZone = smoothstep(0.84, 1.14, length((p - float2(0.0, 0.1605)) / float2(0.0225, 0.0084)));
    half beardZone = onHead * sideOk * lowerFace * lipZone;
    half moustache = onHead * front * smoothstep(0.026, 0.017, ax + edgeNoise) * smoothstep(0.1645, 0.1678, kp.y)
                   * smoothstep(0.1755, 0.1700, kp.y + edgeNoise * 0.4) * smoothstep(0.18, 0.72, stubbleShafts);
    half chinBoost = 1.0 + 0.25 * (1.0 - smoothstep(0.0, 1.0, length((p - float2(0.0, 0.135)) / float2(0.019, 0.017))));
    // Soft feathered goatee (zero charcoal ink-blot on showcase p2!)
    half goatee = onHead * front * smoothstep(1.0, 0.32, length((p - float2(0.0, 0.140)) / float2(0.017, 0.021)) + edgeNoise * 28.0) * lipZone; // shaft density comes from facialAmount
    half facialMask = 0.0;
    half facialAmount = 1.0;
    if (facial == 1) { facialMask = saturate(beardZone + 0.65 * moustache); facialAmount = 0.50 * stubbleFine * chinBoost; }
    else if (facial == 2) { facialMask = saturate(beardZone + 0.85 * moustache); facialAmount = lerp(0.24, 0.88, stubbleFine) * min(chinBoost, 1.12); }
    else if (facial == 3) { facialMask = saturate(goatee + 0.78 * moustache); facialAmount = lerp(0.26, 0.78, stubbleFine); }
    half facialCover = saturate(facialMask * facialAmount) * (1.0 - hair);
    half3 beardCol = lerp(hairCol * lerp(0.68, 1.08, stubbleShafts), skinCol * 0.52, 0.14);
    albedo = lerp(albedo, beardCol, facialCover);

    // --- Photoreal Eyes (smooth analytical corneal dome + refracted iris parallax + crisp sclera + slim lashes!) ---
    half f = onHead * front * (1.0 - hair * 0.92);
    float eyeY = 0.2245;
    half eyes = 0.0, iris = 0.0, pupil = 0.0, lidLine = 0.0, lowerLid = 0.0, waterline = 0.0;
    half socket = 0.0, bag = 0.0, caruncle = 0.0, lidShadow = 0.0;
    float2 bestIrisUV = float2(0.25, 0.50);
    float2 bestEyeDome = float2(0.0, 0.0);
    [unroll] for (int side = -1; side <= 1; side += 2)
    {
        float2 c = float2(side * 0.0315, eyeY);
        float2 dEye = p - c;
        float2 q = dEye / float2(0.0124, 0.0053);
        q.y -= 0.24 * q.x * q.x * sign(q.y) - 0.07 * (side * q.x);
        half e = 1.0 - smoothstep(0.84, 1.0, length(q));
        if (e > eyes)
        {
            eyes = e;
            // Smooth spherical corneal dome tilt (makes specular catchlights round & glossy like real 3D eyeballs!)
            bestEyeDome = clamp(dEye / 0.0115, -0.85, 0.85);
        }

        float2 carC = c + float2(-side * 0.0108, -0.0005);
        caruncle = max(caruncle, (1.0 - smoothstep(0.0014, 0.0034, length(p - carC))) * e);

        half topOcc = smoothstep(c.y - 0.0010, c.y + 0.0040, p.y);
        lidShadow = max(lidShadow, topOcc * e);

        float2 iOff = (p - c - float2(0.0, -0.0002)) / 0.0049;
        float iR = length(iOff);
        half ir = 1.0 - smoothstep(0.86, 1.02, iR);
        half pu = 1.0 - smoothstep(0.32, 0.44, iR);
        if (ir > iris)
        {
            iris = ir;
            bestIrisUV = float2(0.25 + clamp(iOff.x, -1.0, 1.0) * 0.23, 0.50 + clamp(iOff.y, -1.0, 1.0) * 0.46);
        }
        pupil = max(pupil, pu);

        // Refined natural upper eyelash fringe (35% slimmer than Round 3 -> zero heavy eyeliner look!)
        float2 lq = (dEye - float2(0.0, 0.0043)) / float2(0.0136, 0.0016);
        lidLine = max(lidLine, (1.0 - smoothstep(0.55, 1.0, length(lq))) * step(c.y + 0.0008, p.y));
        waterline = max(waterline, (1.0 - smoothstep(0.50, 1.0, length((dEye - float2(0.0, -0.0050)) / float2(0.0114, 0.0013)))) * (1.0 - e));
        lowerLid = max(lowerLid, (1.0 - smoothstep(0.45, 1.0, length((dEye - float2(0.0, -0.0072)) / float2(0.0124, 0.0024)))));

        socket = max(socket, 1.0 - smoothstep(0.44, 1.0, length((dEye - float2(side * -0.002, 0.0055)) / float2(0.020, 0.013))));
        bag = max(bag, 1.0 - smoothstep(0.35, 1.0, length((dEye - float2(0.0, -0.0112)) / float2(0.014, 0.0052))));
    }

    half4 irisSample = (_HasFaceIrisBrow > 0.5)
        ? SAMPLE_TEXTURE2D_LOD(_FaceIrisBrowTex, sampler_LinearClamp, bestIrisUV, 0)
        : half4(0.65, 0.25, 0.85, 1.0);

    half3 deepBrown = half3(0.095, 0.054, 0.028);
    half3 warmHazel = half3(0.22, 0.15, 0.072);
    half3 coolBlue  = half3(0.18, 0.31, 0.40);
    half3 baseIris = (_HeadStyle.w < 0.5)
        ? lerp(deepBrown, warmHazel, _HeadStyle.w * 2.0)
        : lerp(warmHazel, coolBlue, (_HeadStyle.w - 0.5) * 2.0);
    half3 irisCol = baseIris * lerp(0.45, 2.05, irisSample.r) * irisSample.b;
    irisCol += half3(0.16, 0.11, 0.045) * irisSample.g * lerp(0.55, 1.0, _HeadStyle.w);

    albedo *= 1.0 - f * (0.20 * socket * lerp(0.42, 1.0, lightness) + 0.08 * bag);
    half3 scleraBase = lerp(half3(0.90, 0.87, 0.84), half3(0.86, 0.72, 0.70), saturate(length(bestEyeDome) * 0.65));
    half3 sclera = lerp(scleraBase, half3(0.68, 0.36, 0.32), caruncle * 0.75);
    sclera *= (1.0 - 0.46 * lidShadow);
    albedo = lerp(albedo, sclera, f * eyes);
    albedo = lerp(albedo, irisCol * (1.0 - 0.30 * lidShadow), f * eyes * iris);
    albedo = lerp(albedo, half3(0.008, 0.008, 0.010), f * eyes * pupil);
    albedo = lerp(albedo, hairCol * 0.24, f * lidLine * 0.86 * lerp(0.65, 1.0, lightness));
    albedo = lerp(albedo, lerp(skinCol, half3(0.66, 0.38, 0.36), 0.40), f * waterline * 0.44);
    albedo = lerp(albedo, skinCol * 0.78, f * lowerLid * 0.26 * (1.0 - eyes));

    // --- Feathered Natural Athletic Eyebrows (skin peeks through fine individual hairs — ZERO Sharpie bar!) ---
    float browU = saturate((ax - 0.008) / 0.048);
    float browArchY = 0.2405 + 0.0066 * sin(browU * 2.55) - 0.0020 * browU * browU;
    float browV = saturate((kp.y - (browArchY - 0.0056)) / 0.0112);
    float2 browAtlasUV = float2(0.50 + browU * 0.495, browV);
    const float2 browScale = float2(0.495 / 0.048, 1.0 / 0.0112);
    half4 browSample = (_HasFaceIrisBrow > 0.5)
        ? SAMPLE_TEXTURE2D_GRAD(_FaceIrisBrowTex, sampler_LinearClamp, browAtlasUV, headDx * browScale, headDy * browScale)
        : half4(1.0 - smoothstep(0.25, 0.5, abs(browV - 0.5)), 0.8, 1.0, 1.0);
    half browBounds = smoothstep(0.007, 0.012, ax) * smoothstep(0.056, 0.047, ax)
                    * smoothstep(0.0, 0.10, browV) * smoothstep(1.0, 0.90, browV);
    // Lush feathered individual athletic brow hairs (neither Sharpie bar nor sparse speckled line!)
    half brows = f * browBounds * saturate(pow(max(browSample.a, 1e-4), 0.68) * 0.96);
    half3 browHairCol = hairCol * lerp(0.55, 0.98, browSample.g);
    albedo = lerp(albedo, browHairCol, brows);

    // --- Nose, Nostrils, Philtrum & Cheek Contour ---
    half noseZone = f * smoothstep(0.234, 0.218, kp.y) * smoothstep(0.180, 0.188, kp.y);
    half noseSide = noseZone * smoothstep(0.004, 0.010, ax) * smoothstep(0.020, 0.013, ax);
    albedo *= 1.0 - 0.12 * noseSide;
    albedo = lerp(albedo, albedo * 1.04, noseZone * smoothstep(0.0045, 0.0, ax) * 0.60);
    half nostrils = f * max(KitEllipse(p, float2(0.0082, 0.1862), float2(0.0042, 0.0022)),
                            KitEllipse(p, float2(-0.0082, 0.1862), float2(0.0042, 0.0022)));
    albedo = lerp(albedo, skinCol * 0.34, nostrils * 0.58);
    half philtrum = f * smoothstep(0.0055, 0.002, ax) * smoothstep(0.165, 0.170, kp.y) * smoothstep(0.184, 0.178, kp.y);
    albedo *= 1.0 - 0.05 * philtrum;

    half cheeks = f * (1.0 - smoothstep(0.0, 1.0, length((float2(ax, kp.y) - float2(0.039, 0.197)) / float2(0.030, 0.023))));
    albedo = lerp(albedo, albedo * half3(1.07, 0.90, 0.87), (cheeks + 0.60 * noseZone) * 0.26 * lerp(0.45, 1.0, lightness));
    half contour = f * (1.0 - smoothstep(0.38, 1.0, length((float2(ax, kp.y) - float2(0.052, 0.177)) / float2(0.015, 0.022))));
    albedo *= 1.0 - 0.06 * contour;

    // --- Soft Full Sculpted Lips (natural rose-mauve vermilion + bright Cupid's bow white-roll + soft occlusion crease!) ---
    float cupidsBow = 0.0015 * cos(clamp(ax / 0.011, 0.0, 1.0) * PI);
    float2 lipP = p - float2(0.0, 0.1602 + cupidsBow * step(0.1605, kp.y));
    half lipDist = length(lipP / float2(0.0220, 0.0072));
    half lipSoft = 1.0 - smoothstep(0.46, 1.04, lipDist);
    half upperLip = smoothstep(0.1598, 0.1614, kp.y);
    half3 upperLipCol = skinCol * lerp(half3(0.76, 0.56, 0.54), half3(0.84, 0.60, 0.58), lightness);
    half3 lowerLipCol = skinCol * lerp(half3(0.88, 0.64, 0.62), half3(0.96, 0.68, 0.65), lightness);
    half3 lipCol = lerp(lowerLipCol, upperLipCol, upperLip);
    albedo = lerp(albedo, lipCol, f * lipSoft * (1.0 - facialCover * 0.60));
    // Subtle bright Cupid's bow white-roll edge highlight
    half whiteRoll = f * smoothstep(0.018, 0.005, ax) * (1.0 - smoothstep(0.0004, 0.0018, abs(kp.y - (0.1665 + cupidsBow))));
    albedo = lerp(albedo, skinCol * 1.06, whiteRoll * 0.35);
    // Soft feathered mouth seal crease (NO harsh dark horizontal slot!)
    half mouthSeal = f * smoothstep(0.020, 0.011, ax) * (1.0 - smoothstep(0.0003, 0.0014, abs(kp.y - 0.1605)));
    albedo = lerp(albedo, skinCol * 0.60, mouthSeal * 0.45);
    albedo *= 1.0 - f * 0.08 * (1.0 - smoothstep(0.35, 1.0, length((p - float2(0.0, 0.1485)) / float2(0.017, 0.0052))));

    // Output high-res facial shading channels
    half buzzCover = hair * hairAmount * step(0.5, (float)hairStyle);
    hairCover = saturate(hair * hairAmount * step(1.5, (float)hairStyle) + facialCover * 0.85 + brows * 0.85);
    eyeWetMask = saturate(f * (eyes + waterline * 0.35));
    // Gate lip wetness strictly to the central lower lip pillow (eliminates bright white pixel at mouth corners!)
    lipWetMask = f * lipSoft * smoothstep(0.015, 0.005, ax) * smoothstep(0.1602, 0.1560, kp.y) * (1.0 - mouthSeal);
    sssWeight = lerp(0.5, detailMask.b, onHead) * (1.0 - eyeWetMask) * (1.0 - facialCover * 0.60);
    faceAO = lerp(1.0, detailMask.r, onHead * _FaceDetailStrength * (1.0 - eyeWetMask));

    // Calibrated non-plastic dermal smoothness (preserved cleanly — NO 0.42 glossy override on beards/brows/scalp!)
    faceSmooth = lerp(0.28, detailMask.g, onHead);
    faceSmooth = lerp(faceSmooth, 0.56, lipWetMask * 0.78);
    faceSmooth = lerp(faceSmooth, 0.17, saturate(facialCover + buzzCover * 0.90 + brows * 0.85));
    faceSmooth = lerp(faceSmooth, 0.98, eyeWetMask);

    // Combine 2K anatomical creases + crisp 0.30mm tiled dermal micro-pores + directional stubble bump!
    half poreStrength = onHead * front * (1.0 - eyeWetMask) * (1.0 - lipSoft * 0.9) * (1.0 - hair * 0.85) * smoothstep(0.295, 0.255, kp.y);
    half2 microPoreXY = (microPore.rg * 2.0 - 1.0) * (0.42 * poreStrength * _FaceDetailStrength);
    half3 combinedPoreN = SafeNormalize(half3(sampledFaceN.xy + microPoreXY, max(sampledFaceN.z, 0.25)));
    half3 hairBumpN = SafeNormalize(half3((microStub.r - 0.5) * 0.45, (microStub.b - 0.034) * 0.55, 1.0)); // 0.034 = mean of the shaft channel
    half normalMask = onHead * (1.0 - eyeWetMask) * (1.0 - hair * 0.75);
    half3 blendedFaceN = SafeNormalize(lerp(combinedPoreN, hairBumpN, saturate(facialCover * 0.85 + buzzCover * 0.50)));
    faceNormal = SafeNormalize(lerp(half3(0.0, 0.0, 1.0), blendedFaceN, normalMask));

    // Smooth gentle corneal dome normal in tangent space -> crisp centered round specular catchlights!
    half domeZ = sqrt(max(0.35, 1.0 - dot(bestEyeDome * 0.48, bestEyeDome * 0.48)));
    eyeDomeTS = SafeNormalize(half3(bestEyeDome.x * 0.26, bestEyeDome.y * 0.26, domeZ));
}

// ----------------------------------------------------------------------------------------
// Surface assembly
// ----------------------------------------------------------------------------------------

struct KitSurface
{
    half3 albedo;
    half  smoothness;
    half  occlusion;
    half  sheenMask;       // 1 = knit fabric, 0 = prints / skin / boots
    half3 normalTS;        // micro detail in the tangent frame
    half  printHeight;     // metres, applied with KitPerturbNormalByHeight
    half  skinMask;        // 1 on bare skin (SSS + dual-lobe sebum lighting)
    half  eyeWetMask;      // 1 on eyeball/cornea (wet clearcoat + dual floodlight catchlights)
    half  lipWetMask;      // 1 on moist lip vermilion
    half  sssWeight;       // anatomical subsurface scattering thickness
    half  useMeshTangent;  // 1 when normalTS is authored in mesh UV0 tangent space (garments & 2K/4K head)
    half3 eyeDomeTS;       // smooth analytical spherical corneal dome normal in tangent space
};

KitSurface KitBuildSurface(KitSpace k)
{
    KitSurface o = (KitSurface)0;
    o.occlusion = 1.0;
    o.sheenMask = 1.0;
    o.smoothness = _FabricSmoothness;
    half knitStrength = _KnitStrength;

    // --- Base garment colour -------------------------------------------------------------
    half3 shirt;
    half collarSkinW = 0.0;
    half fabricSmoothness = _FabricSmoothness;
    half3 licensedNormal = half3(0, 0, 1);

    if (_UseLicensedTextures > 0.5)
    {
        shirt = SAMPLE_TEXTURE2D(_KitAlbedo, sampler_LinearRepeat, k.licensedUV).rgb;
        if (_LicensedHasMask > 0.5)
        {
            half4 mask = SAMPLE_TEXTURE2D(_KitMask, sampler_LinearRepeat, k.licensedUV);
            o.occlusion = mask.r;
            fabricSmoothness = mask.g;
            o.sheenMask = mask.b;
            knitStrength *= mask.b;
        }
        if (_LicensedHasNormal > 0.5)
        {
            licensedNormal = UnpackNormalScale(SAMPLE_TEXTURE2D(_KitNormal, sampler_LinearRepeat, k.licensedUV), _LicensedNormalScale);
        }
    }
    else
    {
        half t = KitPatternMask(k);
        shirt = lerp(_PrimaryColor.rgb, _SecondaryColor.rgb, t);
        half2 collar = KitCollar(k);
        // 3D jersey: the trim is an analytic band at the collar height (KitComputeSkinnedSpace), masked by the exterior alpha.
        half is3DJersey = (_HasGarmentMesh > 0.5 && k.isGarmentJersey > 0.5) ? 1.0 : 0.0;
        half collarTrim = is3DJersey > 0.5 ? k.isCollarBand : collar.x;
        half collarSkin = collar.y * (1.0 - is3DJersey);
        shirt = lerp(shirt, _TertiaryColor.rgb, collarTrim);
        shirt = lerp(shirt, _SkinColor.rgb, collarSkin);
        collarSkinW = collarSkin;
    }

    // Derivative-based terms are evaluated before any per-pixel branching.
    half shortsStripe = KitBand(abs(abs(atan2(k.kitPos.x, k.kitPos.z)) - HALF_PI), 0.07);
    half socksBand = KitBand(k.kitPos.y - (_BodyLines.z * KitObjectScale().y - 0.05), 0.018);
    half sleeveCuff = 0.0;
    if (k.isSkinned > 0.5)
    {
        // Skinned body: trim on the shorts hem, a band near the sock top and a cuff on the sleeve.
        float shortsHemRef = (_HasGarmentMesh > 0.5) ? 0.65 : _BodyLimbLimits.z;
        float sleeveRef = (_HasGarmentMesh > 0.5) ? 0.49 : _BodyLimbLimits.x;
        shortsStripe = KitBand(k.limb.y - (shortsHemRef - 0.032), 0.016);
        socksBand = KitBand(k.limb.y - (_BodyLimbLimits.w + 0.065), 0.022);
        sleeveCuff = KitBand(k.limb.x - (sleeveRef - 0.032), 0.024) * k.armW;
    }
    shirt = lerp(shirt, _TertiaryColor.rgb, sleeveCuff);

    half3 socksBase = _SocksColor.rgb;
    half3 bootCol = _BootColor.rgb;
    if (k.isSkinned > 0.5)
    {
        // Side panels down the flanks of the shirt (from the armpit to the hem).
        float2 rad = max(_BodyTorsoLines.zw, 0.02);
        float side = abs(abs(atan2(k.kitPos.x / rad.x, k.kitPos.z / rad.y)) - HALF_PI);
        half panel = KitBand(side, 0.16) * k.torsoW * step(k.kitPos.y, -0.12);
        shirt = lerp(shirt, lerp(shirt, _TertiaryColor.rgb, 0.85), panel);

        // Socks: turned-down cuff at the top (slightly darker knit) with the trim band, shin pad below.
        float cuffT = k.limb.y - _BodyLimbLimits.w;
        half cuff = 1.0 - KitSoftStep(0.13, cuffT, 0.0);
        socksBase *= lerp(1.0, 0.82, cuff);

        // Boots: contrasting sole and a swept side stripe in the accent colour.
        half sole = 1.0 - KitSoftStep(0.022, k.height, 0.002);
        float d = (k.limb.y - 2.45) + (k.height - 0.045) * 6.0;
        half stripe = KitBand(d, 0.07) * step(0.03, k.height) * step(2.15, k.limb.y);
        bootCol = lerp(bootCol, _BootAccentColor.rgb, saturate(sole + stripe));
    }

    // On 3D garment meshes, never paint faux skin onto the physical collar geometry.
    if (_HasGarmentMesh > 0.5 && k.isGarmentJersey > 0.5)
    {
        collarSkinW = 0.0;
    }

    // Region blend (weights are one-hot in object/UV modes, soft-edged in skinned mode).
    half4 w = k.regionW;
    half glove = k.gloveW;
    half collarSkin = collarSkinW * w.x;
    half bareSkin = saturate(1.0 - dot(w, 1.0) - glove);
    half skin = bareSkin + collarSkin;            // the V opening is already skin-coloured inside `shirt`
    half fabric = w.x + w.y + w.z - collarSkin;
    half3 shortsCol = lerp(_ShortsColor.rgb, _TertiaryColor.rgb, shortsStripe);
    half3 socksCol = lerp(socksBase, _TertiaryColor.rgb, socksBand);
    half3 albedo = shirt * w.x + shortsCol * w.y + socksCol * w.z + bootCol * w.w
                 + _GloveColor.rgb * glove + _SkinColor.rgb * bareSkin;
    int region = (int)k.region;

    fabricSmoothness = fabricSmoothness * fabric + 0.62 * w.w + 0.35 * glove + 0.38 * skin;
    o.sheenMask *= fabric;
    knitStrength *= fabric;

    o.smoothness = fabricSmoothness;

    // --- Name / number (heat-pressed vinyl) ------------------------------------------------
    // Sample both panels unconditionally (no divergent-branch derivatives).
    float2 backAtlas = float2(saturate(k.backUV.x) * KIT_ATLAS_PANEL_WIDTH, saturate(k.backUV.y));
    float2 frontAtlas = float2(KIT_ATLAS_PANEL_WIDTH + saturate(k.frontUV.x) * KIT_ATLAS_PANEL_WIDTH, saturate(k.frontUV.y));
    half4 backPrint = SAMPLE_TEXTURE2D(_NameNumberTex, sampler_LinearClamp, backAtlas) * k.backMask;
    half4 frontPrint = SAMPLE_TEXTURE2D(_NameNumberTex, sampler_LinearClamp, frontAtlas) * k.frontMask;
    half4 printSample = max(backPrint, frontPrint) * step(0.5, _UseNameNumber);

    half fill = printSample.r;
    half cover = printSample.g;
    half height = printSample.b;

    albedo = lerp(albedo, _NumberOutlineColor.rgb, cover);
    albedo = lerp(albedo, _NumberColor.rgb, fill);
    // Pressed edge: film thins and darkens slightly where coverage is high but height is still ramping.
    half edge = saturate(cover - height);
    albedo *= 1.0 - 0.12 * edge;

    o.smoothness = lerp(o.smoothness, _PrintSmoothness, cover);
    o.sheenMask *= 1.0 - cover;
    knitStrength *= 1.0 - 0.85 * cover;          // heat-pressed vinyl suppresses knit underneath
    o.printHeight = height * _PrintBevel;

    // --- Crest and sponsor decals (front panel space) -------------------------------------
    float2 crestUV = (k.frontUV - (_CrestRect.xy - 0.5 * _CrestRect.zw)) / max(_CrestRect.zw, 1e-4);
    half4 crest = SAMPLE_TEXTURE2D(_CrestTex, sampler_LinearClamp, saturate(crestUV));
    half crestA = crest.a * KitInside01(crestUV) * k.frontMask * step(0.5, _UseCrest);
    albedo = lerp(albedo, crest.rgb, crestA);
    o.smoothness = lerp(o.smoothness, 0.34, crestA);  // woven / embroidered badge
    o.sheenMask *= 1.0 - 0.5 * crestA;

    float2 sponsorUV = (k.frontUV - (_SponsorRect.xy - 0.5 * _SponsorRect.zw)) / max(_SponsorRect.zw, 1e-4);
    half4 sponsor = SAMPLE_TEXTURE2D(_SponsorTex, sampler_LinearClamp, saturate(sponsorUV));
    half sponsorA = sponsor.a * KitInside01(sponsorUV) * k.frontMask * step(0.5, _UseSponsor);
    albedo = lerp(albedo, sponsor.rgb, sponsorA);
    o.smoothness = lerp(o.smoothness, _PrintSmoothness, sponsorA);
    o.sheenMask *= 1.0 - sponsorA;

    // --- Match wear: sweat and dirt ----------------------------------------------------------
    half garment = fabric;
    float3 noiseP = k.bodySpace > 0.5 ? k.kitPos * 9.0 : float3(k.uv * 14.0, 0.0);
    half n1 = KitValueNoise(noiseP);
    half n2 = KitValueNoise(noiseP * 2.7 + 11.0);

    half sweatZone;
    if (k.bodySpace > 0.5)
    {
        float radius = max(length(k.kitPos.xz), 1e-3);
        half sides = saturate(1.0 - abs(k.kitPos.z) / radius * 1.6);       // under the arms
        half spine = saturate(1.0 - abs(k.kitPos.x) / 0.07);               // down chest and back
        half upper = saturate((k.uv.y - 0.35) * 2.0);
        sweatZone = saturate(sides * upper + spine * 0.8 * upper);
    }
    else
    {
        sweatZone = saturate((k.uv.y - 0.3) * 1.5);
    }
    if (_UseLicensedTextures > 0.5 && _LicensedHasMask > 0.5)
    {
        sweatZone = SAMPLE_TEXTURE2D(_KitMask, sampler_LinearRepeat, k.licensedUV).a;
    }
    half sweat = saturate(_Sweat * sweatZone * (0.55 + 0.9 * n1)) * garment * (1.0 - cover * 0.8);
    albedo *= 1.0 - 0.3 * sweat;                     // wet polyester darkens
    o.smoothness = lerp(o.smoothness, 0.55, sweat * 0.6);
    o.sheenMask *= 1.0 - 0.6 * sweat;

    half dirtZone = k.bodySpace > 0.5
        ? saturate(1.0 - k.uv.y) * 0.7 + (region == KIT_REGION_SHORTS ? 0.6 : 0.0) + (region == KIT_REGION_SOCKS ? 0.9 : 0.0)
        : saturate(1.0 - k.uv.y);
    half dirt = saturate((n2 * 0.6 + n1 * 0.4 - (1.0 - _Dirt * dirtZone)) * 3.0) * garment;
    albedo = lerp(albedo, _DirtColor.rgb, dirt * 0.85);
    o.smoothness = lerp(o.smoothness, 0.12, dirt);
    o.sheenMask *= 1.0 - dirt;

    half hairCover = 0.0;
    half eyeWetMask = 0.0;
    half lipWetMask = 0.0;
    half sssWeight = 0.5;
    half faceSmooth = o.smoothness;
    half faceAO = 1.0;
    half3 faceNormal = half3(0.0, 0.0, 1.0);
    half3 eyeDomeTS = half3(0.0, 0.0, 1.0);
    half onHeadMesh = 0.0;
    if (k.isSkinned > 0.5)
    {
        KitPaintHead(k, skin, albedo, hairCover, eyeWetMask, lipWetMask, sssWeight, faceSmooth, faceAO, faceNormal, eyeDomeTS);
        onHeadMesh = k.torsoW * KitSoftStep(0.085, k.kitPos.y, 0.004) * skin;
        // Preserve calibrated faceSmooth intact (matte 0.17 beards/brows/scalp, 0.28..0.44 skin, 0.58 lips, 0.98 eyes)!
        o.smoothness = lerp(o.smoothness, faceSmooth, onHeadMesh);
        o.occlusion *= faceAO;
    }

    // --- NeDO 3D garment AO, engineered athletic jacquard knit tile, and clean baked cloth creases ---
    half3 clothNormal = half3(0, 0, 1);
    half3 knitTileNormal = half3(0, 0, 1);
    if (_HasGarmentMesh > 0.5)
    {
        half texAO = (_HasClothAOMap > 0.5 && k.isGarment > 0.5)
            ? SAMPLE_TEXTURE2D(_ClothAOMap, sampler_LinearClamp, k.clothUV).r
            : 1.0;
        half combinedAO = lerp(k.garmentAO, min(k.garmentAO, texAO), 0.50 * k.isGarment);
        o.occlusion *= lerp(1.0, saturate(combinedAO), _ClothAOStrength);

        // Soft interior return-lip shade (0.68 avoids any harsh black rim ring!)
        half interiorShade = lerp(0.68, 1.0, k.garmentExt);
        albedo *= lerp(1.0, interiorShade, k.isGarment);
        o.sheenMask *= lerp(1.0, k.garmentExt, k.isGarment);

        // Subtle athletic raglan shoulder seam stitch
        half shoulderSeam = k.isGarmentJersey * KitBand(abs(k.kitPos.x) - 0.195, 0.0020) * step(-0.18, k.kitPos.y);
        albedo *= 1.0 - 0.07 * shoulderSeam;

        if (_HasClothNormalMap > 0.5 && k.isGarment > 0.5)
        {
            clothNormal = UnpackNormalScale(
                SAMPLE_TEXTURE2D(_ClothNormalMap, sampler_LinearClamp, k.clothUV),
                _ClothNormalScale * k.garmentExt
            );
        }

        // Seamless 512px engineered athletic jacquard + pinhole polyester mesh (matches EA FC 26 Cole Palmer knit!)
        if (_HasClothKnitTile > 0.5 && k.isGarment > 0.5)
        {
            half4 kt = SAMPLE_TEXTURE2D(_ClothKnitTile, sampler_LinearRepeat, k.clothUV * 16.0);
            half weaveMask = fabric * (1.0 - cover * 0.85) * k.garmentExt;
            half2 ktXY = (kt.rg * 2.0 - 1.0) * (0.48 * weaveMask);
            knitTileNormal = SafeNormalize(half3(ktXY, 1.0));
            albedo *= lerp(1.0, lerp(0.88, 1.03, kt.b), weaveMask);
            o.smoothness = lerp(o.smoothness, kt.a, 0.45 * weaveMask);
        }
    }

    o.albedo = albedo;
    o.skinMask = skin * (1.0 - hairCover) * (1.0 - eyeWetMask);
    o.eyeWetMask = eyeWetMask;
    o.lipWetMask = lipWetMask;
    o.sssWeight = sssWeight;
    o.eyeDomeTS = eyeDomeTS;
    o.useMeshTangent = saturate(k.isGarment + onHeadMesh * step(0.5, _HasFaceDetailNormal));

    // --- Micro normal (jacquard knit tile on 3D garments + fallback procedural knit on proxy/socks) ---
    half procWrinkleFabric = fabric * lerp(1.0, 0.10, k.isGarment);
    half procKnitStrength = (_HasClothKnitTile > 0.5 && k.isGarment > 0.5) ? (knitStrength * 0.15) : knitStrength;
    float2 knitCoordAligned = (k.isGarment > 0.5) ? (k.clothUV * 1.45) : k.knitCoord;
    half3 knit = KitKnitNormalTS(knitCoordAligned, procKnitStrength, procWrinkleFabric, k.isGarment);

    half detZ = max(licensedNormal.z * clothNormal.z * faceNormal.z * knitTileNormal.z, 0.08);
    half3 detailNormal = SafeNormalize(half3(licensedNormal.xy + clothNormal.xy + faceNormal.xy + knitTileNormal.xy, detZ));
    o.normalTS = SafeNormalize(half3(detailNormal.xy + knit.xy, max(detailNormal.z * knit.z, 0.08)));

    return o;
}

#endif // OPENFIFA_KIT_SURFACE_INCLUDED
