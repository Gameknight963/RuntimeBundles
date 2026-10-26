Shader "RuntimeBundles/BindingsReference"
{
    Properties
    {
        _Index ("Index", Integer) = 1
        _Tint ("Tint", Color) = (1,1,1,1)
        _Scale ("Scale", Float) = 1
        _MainTex ("Texture", 2D) = "white" {}
    }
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
            #pragma multi_compile _ RED
            #pragma multi_compile _ BLUE
            #pragma only_renderers d3d11
            float4 _Tint;
            float _Scale;
            Texture2D _MainTex;
            SamplerState sampler_MainTex;
            struct Input { float4 position : POSITION; float2 uv : TEXCOORD0; float4 color : COLOR; };
            struct Output { float4 position : SV_POSITION; float2 uv : TEXCOORD0; float4 color : COLOR; };
            Output Vert(Input input)
            {
                Output output;
                output.position = float4((input.position.xy * 2 - 1) * _Scale, 0, 1);
                output.uv = input.uv;
                output.color = input.color * _Tint;
                return output;
            }
            float4 Frag(Output input) : SV_Target { return _MainTex.Sample(sampler_MainTex, input.uv) * input.color; }
            ENDHLSL
        }
    }
}
