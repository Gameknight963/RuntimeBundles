Shader "RuntimeBundles/ShaderLabCg"
{
    Properties
    {
        _Tint ("Tint", Vector) = (0.2, 0.7, 0.4, 1)
        _MainTex ("Texture", 2D) = "white" {}
    }
    SubShader
    {
        Pass
        {
            Cull Off
            ZWrite Off
            ZTest Always
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"
            float4 _Tint;
            sampler2D _MainTex;
            float4 vert(float4 position : POSITION) : SV_POSITION { return UnityObjectToClipPos(position); }
            fixed4 frag() : SV_Target { return tex2D(_MainTex, float2(0.5, 0.5)) * _Tint; }
            ENDCG
        }
    }
    Fallback Off
}
