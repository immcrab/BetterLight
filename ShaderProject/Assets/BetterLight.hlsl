// BetterLight composite shader.
// Based on Dio's original GorillaLighting mod (https://tianjo.cc/openai/GorillaLighting).
// All credit for the original effect design, Stump Portrait grade and player shadows goes to Dio.
// This version reworks the same effects for lower GPU cost: jittered ray marching, distance-faded
// tracing, per-caster culling and dynamic branches that skip work on pixels that do not need it.

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
#include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"

#define MAX_CASTERS 16
// Beyond this eye depth, screen-space rays hit almost nothing, so tracing fades out and stops.
#define TRACE_FADE_START 30.0
#define TRACE_FADE_END 45.0

float _Bounce, _Reflection, _Blur, _Focus, _ExposureScale, _Saturation, _ReferenceFinish;
int _Steps;
int _CasterCount;
float _ShadowStrength, _ShadowWidth;
// xyz = body position, w = horizontal cull radius computed on the CPU.
float4 _BodyPositions[MAX_CASTERS], _LeftHands[MAX_CASTERS], _RightHands[MAX_CASTERS], _ShadowColors[MAX_CASTERS];

static const float3 LumaWeights = float3(0.2126, 0.7152, 0.0722);

// Stable per-pixel dither (Jimenez 2014). Spreads ray samples so fewer steps avoid banding.
float PixelNoise(float2 pixel)
{
    return frac(52.9829189 * frac(dot(pixel, float2(0.06711056, 0.00583715))));
}

// Project each part downward. A raised hand casts a wider, fainter mark.
float ShadowFootprint(float3 receiver, float3 caster, float radius)
{
    float height = caster.y - receiver.y;
    if (height < -0.015 || height >= 1.8) return 0;
    float2 offset = receiver.xz - caster.xz - max(0, height) * float2(0.16, -0.10);
    float spread = radius + max(0, height) * 0.18;
    float coverage = saturate(1 - dot(offset, offset) / (spread * spread));
    return coverage * coverage * (1 - smoothstep(0.15, 1.8, height));
}

float3 PlayerShadow(float3 receiver, float3 normalVS, float3 surface)
{
    float up = smoothstep(0.20, 0.78, mul((float3x3)UNITY_MATRIX_I_V, normalVS).y);
    if (up <= 0) return surface;

    float strongest = 0;
    float3 tint = 0;
    [loop] for (int i = 0; i < _CasterCount; i++)
    {
        float4 body = _BodyPositions[i];
        float2 toBody = receiver.xz - body.xz;
        if (dot(toBody, toBody) > body.w * body.w) continue;

        float handRadius = _ShadowWidth * 0.53;
        float weight = max(ShadowFootprint(receiver, body.xyz, _ShadowWidth),
            max(ShadowFootprint(receiver, _LeftHands[i].xyz, handRadius),
                ShadowFootprint(receiver, _RightHands[i].xyz, handRadius)));
        if (weight > strongest)
        {
            strongest = weight;
            tint = _ShadowColors[i].rgb;
        }
    }
    if (strongest <= 0) return surface;

    float luminance = dot(surface, LumaWeights);
    // Retain the receiver's grain and cap the shadow's luminance below the original.
    float3 shaded = 0.20 * surface + 0.45 * luminance * saturate(tint);
    return lerp(surface, shaded, strongest * up * _ShadowStrength);
}

half4 Source(float2 uv)
{
    return SAMPLE_TEXTURE2D_X_LOD(_BlitTexture, sampler_LinearClamp,
        saturate(uv) * _BlitScaleBias.xy + _BlitScaleBias.zw, 0);
}

float EyeDepth(float2 uv)
{
    uint2 pixel = min((uint2)(saturate(uv) * _ScaledScreenParams.xy), (uint2)_ScaledScreenParams.xy - 1);
    return LinearEyeDepth(LoadSceneDepth(pixel), _ZBufferParams);
}

// Trace in eye space, then project each sample into the current eye's depth buffer.
// The jitter offsets every sample by a fraction of a step; hit thickness follows the real step length.
float4 Trace(float3 origin, float3 direction, float jitter)
{
    float previousGap = -1;
    float previousTravel = 0.03;
    float invSteps = 1.0 / _Steps;
    [loop] for (int i = 1; i <= _Steps; i++)
    {
        float t = (i - jitter) * invSteps;
        float travel = 0.03 + 6.0 * t * t;
        float3 p = origin + direction * travel;
        float4 clip = mul(UNITY_MATRIX_P, float4(p, 1));
        if (clip.w <= 0.01) break;
        float2 uv = clip.xy / clip.w;
        #if UNITY_UV_STARTS_AT_TOP
            uv.y = -uv.y;
        #endif
        uv = uv * 0.5 + 0.5;
        if (any(uv <= 0) || any(uv >= 1)) break;
        float gap = -p.z - EyeDepth(uv);
        if (gap >= 0 && previousGap < 0 && gap < 0.06 + (travel - previousTravel))
        {
            float2 edge = min(uv, 1 - uv);
            return float4(Source(uv).rgb, saturate(min(edge.x, edge.y) * 16) * (1 - t));
        }
        previousGap = gap;
        previousTravel = travel;
    }
    return 0;
}

half3 Grade(half3 color)
{
    float luma = dot(color, LumaWeights);
    float3 graded = max(0, lerp(luma.xxx, color, _Saturation) * _ExposureScale);
    if (_ReferenceFinish > 0)
    {
        // Warm the wood and deepen midtones while keeping cool cyan fur distinct.
        float warm = smoothstep(-0.04, 0.16, color.r - color.b);
        float3 portrait = graded * lerp(1.0.xxx, float3(1.13, 0.96, 0.83), warm);
        portrait *= lerp(0.78, 1.06, smoothstep(0.02, 0.65, luma));
        graded = lerp(graded, portrait, _ReferenceFinish);
    }
    return graded;
}

half4 Composite(Varyings input) : SV_Target
{
    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
    float2 uv = GetNormalizedScreenSpaceUV(input.positionCS);
    half4 color = Source(uv);
    if (_Bounce <= 0 && _Reflection <= 0 && _Blur <= 0 && _ReferenceFinish <= 0 && _ShadowStrength <= 0)
        return half4(Grade(color.rgb), color.a);

    float raw = SampleSceneDepth(uv);
    float depth = LinearEyeDepth(raw, _ZBufferParams);
    float3 ws = ComputeWorldSpacePosition(uv, raw, UNITY_MATRIX_I_VP);
    float3 p = TransformWorldToView(ws);
    // Derivatives must run in uniform control flow, so the normal is built before any per-pixel branch.
    float3 normal = normalize(cross(ddy(p), ddx(p)));
    if (dot(normal, -p) < 0) normal = -normal;
    bool geometry = depth < _ProjectionParams.z * 0.999;

    float traceFade = 1 - smoothstep(TRACE_FADE_START, TRACE_FADE_END, depth);
    if (geometry && traceFade > 0 && (_Reflection > 0 || _Bounce > 0))
    {
        float3 start = p + normal * 0.035;
        float3 view = normalize(p);
        float jitter = PixelNoise(input.positionCS.xy);
        if (_Reflection > 0)
        {
            float4 hit = Trace(start, reflect(view, normal), jitter);
            float fresnel = pow(1 - saturate(dot(-view, normal)), 3);
            color.rgb = lerp(color.rgb, hit.rgb, _Reflection * traceFade * hit.a * (0.16 + 0.84 * fresnel));
        }
        if (_Bounce > 0)
        {
            float3 tangent = normalize(cross(normal, abs(normal.y) < 0.9 ? float3(0, 1, 0) : float3(1, 0, 0)));
            float4 a = Trace(start, normalize(normal + tangent), jitter);
            float4 b = Trace(start, normalize(normal - tangent), 1 - jitter);
            color.rgb += color.rgb * (a.rgb * a.a + b.rgb * b.a) * (0.5 * _Bounce * traceFade);
        }
    }

    if (_Blur > 0)
    {
        float offset = depth - _Focus;
        float defocus = lerp(abs(offset), max(0, offset), _ReferenceFinish);
        float radius = saturate(defocus / max(depth, 0.01)) * _Blur;
        // Sub-pixel radii would only average the pixel with itself; skip the 12 taps.
        if (radius > 0.5)
        {
            float3 sum = color.rgb;
            float weight = 1;
            float2 scale = radius / _ScaledScreenParams.xy;
            float tolerance = max(0.1, depth * 0.08);
            [unroll] for (int j = 0; j < 12; j++)
            {
                float angle = j * 2.399963;
                float2 tap = saturate(uv + float2(cos(angle), sin(angle)) * sqrt((j + 0.5) / 12.0) * scale);
                float w = saturate(1 - max(0, depth - EyeDepth(tap)) / tolerance);
                sum += Source(tap).rgb * w;
                weight += w;
            }
            color.rgb = lerp(color.rgb, sum / weight, saturate(radius));
        }
    }

    if (_ShadowStrength > 0 && _CasterCount > 0 && geometry)
        color.rgb = PlayerShadow(ws, normal, color.rgb);

    color.rgb = Grade(color.rgb);

    if (_ReferenceFinish > 0 && depth < _Focus + 1.5)
    {
        // Tint the near side of depth breaks on vivid cyan and yellow surfaces.
        float3 rgb = color.rgb;
        float accent = max(min(rgb.g, rgb.b) - rgb.r, min(rgb.r, rgb.g) - rgb.b);
        // Most pixels are not vivid enough to tint; skip their four depth reads.
        if (accent > 0.025)
        {
            float2 pixel = 1.25 / _ScaledScreenParams.xy;
            float farthest = max(max(EyeDepth(uv + float2(pixel.x, 0)), EyeDepth(uv - float2(pixel.x, 0))),
                                 max(EyeDepth(uv + float2(0, pixel.y)), EyeDepth(uv - float2(0, pixel.y))));
            float edge = smoothstep(0.08, 0.25, farthest - depth);
            color.rgb = lerp(rgb, float3(0.58, 0.006, 0.085),
                             edge * smoothstep(0.025, 0.16, accent) * _ReferenceFinish * 0.85);
        }
    }
    return color;
}
