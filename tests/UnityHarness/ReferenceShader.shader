Shader "RuntimeBundles/Reference"
{
    SubShader
    {
        Pass
        {
            Cull Off
            ZWrite Off
            ZTest Always
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma only_renderers d3d11

            float4 Vert(float4 position : POSITION) : SV_POSITION
            {
                return float4(position.xy * 2.0 - 1.0, 0.0, 1.0);
            }

            float4 Frag() : SV_Target
            {
                return float4(0.2, 0.7, 0.4, 1.0);
            }
            ENDHLSL
        }
    }
}
