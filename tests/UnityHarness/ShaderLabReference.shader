Shader "RuntimeBundles/ShaderLabReference"
{
    Properties
    {
        _Tint ("Tint", Vector) = (0.2, 0.7, 0.4, 1)
        _Gain ("Gain", Range(0, 2)) = 1
        [NoScaleOffset] _MainTex ("Texture", 2D) = "white" {}
        [HDR] _EditorColor ("Editor color", Color) = (1, 1, 1, 1)
        _Index ("Index", Integer) = -7
    }
    SubShader
    {
        Tags { "Queue" = "Transparent+10" "RenderType" = "Transparent" }
        LOD 120
        Cull Off
        ZWrite Off
        ZTest Always
        HLSLINCLUDE
        #if !defined(SHADER_API_D3D11)
        #error D3D shader macros were not supplied
        #endif
        #include "Includes/ShaderLabColors.hlsl"
        float4 _Tint;
        float _Gain;
        Texture2D _MainTex;
        SamplerState sampler_MainTex;
        float4 Vert(float4 position : POSITION) : SV_POSITION { return float4(position.xy * 2 - 1, 0, 1); }
        float4 Frag() : SV_Target { return _MainTex.Sample(sampler_MainTex, float2(0.5, 0.5)) * LabColor(_Tint) * _Gain; }
        ENDHLSL
        Pass
        {
            Name "base"
            Tags { "LightMode" = "Always" }
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile _ RED BLUE
            #pragma shader_feature EXTRA
            #pragma target 4.0
            #pragma only_renderers d3d11
            ENDHLSL
        }
        Pass
        {
            Name "write-stencil"
            ColorMask 0
            Stencil { Ref 3 Comp Always Pass Replace }
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            ENDHLSL
        }
        Pass
        {
            Name "read-stencil"
            Stencil { Ref 3 Comp Equal Pass Keep }
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            ENDHLSL
        }
    }
    Fallback Off
}
