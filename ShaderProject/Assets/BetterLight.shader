// BetterLight. Based on Dio's original GorillaLighting mod; full credit to Dio for the original.
Shader "Hidden/BetterLight/Composite"
{
    SubShader
    {
        ZWrite Off ZTest Always Cull Off
        Pass
        {
            Name "Mono"
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Composite
            #include "BetterLight.hlsl"
            ENDHLSL
        }
        // Preserve the array-texture path when building bundles without an XR loader.
        Pass
        {
            Name "StereoInstanced"
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Composite
            #define STEREO_INSTANCING_ON 1
            #include "BetterLight.hlsl"
            ENDHLSL
        }
    }
}
