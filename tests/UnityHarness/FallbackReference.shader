Shader "RuntimeBundles/FallbackReference"
{
    SubShader
    {
        LOD 600
        Pass
        {
            Cull Off ZWrite Off ZTest Always
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            float4 Vert(float4 p:POSITION):SV_POSITION { return float4(p.xy * 2 - 1, 0, 1); }
            float4 Frag():SV_Target { return float4(0.2, 0.7, 0.4, 1); }
            ENDHLSL
        }
    }
    Fallback "RuntimeBundles/FallbackTarget"
}
