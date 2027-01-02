Shader "Hidden/ZeroEngine/ConsoleBackdropBlur"
{
    Properties
    {
        _MainTex ("Texture", 2D) = "white" {}
        _BlurOffset ("Blur Offset", Float) = 1.0
        _HighlightCap ("Highlight Compression", Float) = 0.0
    }
    SubShader
    {
        Cull Off ZWrite Off ZTest Always
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            float4 _MainTex_TexelSize;
            float _BlurOffset;
            float _HighlightCap;

            struct appdata
            {
                float4 vertex : POSITION;
                float2 uv : TEXCOORD0;
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
            };

            v2f vert(appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = v.uv;
                return o;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                float2 o = _MainTex_TexelSize.xy * _BlurOffset;
                fixed4 c = tex2D(_MainTex, i.uv + float2(-o.x, -o.y));
                c += tex2D(_MainTex, i.uv + float2(o.x, -o.y));
                c += tex2D(_MainTex, i.uv + float2(-o.x, o.y));
                c += tex2D(_MainTex, i.uv + float2(o.x, o.y));
                fixed3 col = c.rgb * 0.25;
                if (_HighlightCap > 0.5)
                {
                    float luma = dot(col, float3(0.299, 0.587, 0.114));
                    float excess = max(0.0, luma - 0.34);
                    col *= 1.0 / (1.0 + excess * 2.2);
                }
                return fixed4(col, 1.0);
            }
            ENDCG
        }
    }
}
