Shader "ZeroEngine/HubDecoration/GhostHologram"
{
    Properties
    {
        _BaseColor ("Tint Color", Color) = (0.16, 0.92, 0.72, 0.62)
        _RimPower ("Fresnel Power", Range(0.8, 6.0)) = 2.2
        _ScanDensity ("Scanline Density", Float) = 18.0
        _ScanSpeed ("Scanline Speed", Float) = 2.2
        _Pulse ("Pulse Alpha", Range(0.2, 1.5)) = 1.0
    }

    // SubShader 1: URP 2-pass clean hologram (SRPDefaultUnlit depth prepass eliminates murky self-overdraw!)
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "Queue" = "Transparent+110" "RenderType" = "Transparent" "IgnoreProjector" = "True" }

        Pass
        {
            Name "GhostDepthPrepass"
            Tags { "LightMode" = "SRPDefaultUnlit" }
            Cull Back
            ZWrite On
            ZTest LEqual
            ColorMask 0

            CGPROGRAM
            #pragma vertex vertDepth
            #pragma fragment fragDepth
            #include "UnityCG.cginc"

            struct appdata
            {
                float4 vertex : POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            v2f vertDepth(appdata v)
            {
                v2f o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.pos = UnityObjectToClipPos(v.vertex);
                return o;
            }

            fixed4 fragDepth(v2f i) : SV_Target
            {
                return fixed4(0, 0, 0, 0);
            }
            ENDCG
        }

        Pass
        {
            Name "GhostHologramForward"
            Tags { "LightMode" = "UniversalForward" }
            Cull Back
            ZWrite Off
            ZTest LEqual
            Blend SrcAlpha OneMinusSrcAlpha

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            struct appdata
            {
                float4 vertex : POSITION;
                float3 normal : NORMAL;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float3 worldPos : TEXCOORD0;
                float3 worldNormal : TEXCOORD1;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            fixed4 _BaseColor;
            float _RimPower;
            float _ScanDensity;
            float _ScanSpeed;
            float _Pulse;

            v2f vert(appdata v)
            {
                v2f o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.pos = UnityObjectToClipPos(v.vertex);
                o.worldPos = mul(unity_ObjectToWorld, v.vertex).xyz;
                o.worldNormal = UnityObjectToWorldNormal(v.normal);
                return o;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                float3 viewDir = normalize(_WorldSpaceCameraPos - i.worldPos);
                float3 n = normalize(i.worldNormal);
                float ndotv = saturate(abs(dot(n, viewDir)));
                float fresnel = pow(1.0 - ndotv, _RimPower);

                float scan = 0.84 + 0.16 * sin(i.worldPos.y * _ScanDensity - _Time.y * _ScanSpeed * 3.14159);
                float coreMix = lerp(0.32, 1.0, fresnel);
                fixed3 rgb = lerp(_BaseColor.rgb * 0.85, _BaseColor.rgb * 1.45 + fixed3(0.18, 0.20, 0.22), fresnel) * scan;
                float alpha = saturate(_BaseColor.a * lerp(0.55, 1.40, fresnel) * _Pulse);
                return fixed4(rgb * coreMix + _BaseColor.rgb * 0.28, alpha);
            }
            ENDCG
        }
    }

    // SubShader 2: Built-in Render Pipeline fallback (identical 2-pass visual quality)
    SubShader
    {
        Tags { "Queue" = "Transparent+110" "RenderType" = "Transparent" "IgnoreProjector" = "True" }

        Pass
        {
            Cull Back
            ZWrite On
            ZTest LEqual
            ColorMask 0
        }

        Pass
        {
            Cull Back
            ZWrite Off
            ZTest LEqual
            Blend SrcAlpha OneMinusSrcAlpha

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            struct appdata
            {
                float4 vertex : POSITION;
                float3 normal : NORMAL;
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float3 worldPos : TEXCOORD0;
                float3 worldNormal : TEXCOORD1;
            };

            fixed4 _BaseColor;
            float _RimPower;
            float _ScanDensity;
            float _ScanSpeed;
            float _Pulse;

            v2f vert(appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.worldPos = mul(unity_ObjectToWorld, v.vertex).xyz;
                o.worldNormal = UnityObjectToWorldNormal(v.normal);
                return o;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                float3 viewDir = normalize(_WorldSpaceCameraPos - i.worldPos);
                float3 n = normalize(i.worldNormal);
                float ndotv = saturate(abs(dot(n, viewDir)));
                float fresnel = pow(1.0 - ndotv, _RimPower);
                float scan = 0.84 + 0.16 * sin(i.worldPos.y * _ScanDensity - _Time.y * _ScanSpeed * 3.14159);
                float coreMix = lerp(0.32, 1.0, fresnel);
                fixed3 rgb = lerp(_BaseColor.rgb * 0.85, _BaseColor.rgb * 1.45 + fixed3(0.18, 0.20, 0.22), fresnel) * scan;
                float alpha = saturate(_BaseColor.a * lerp(0.55, 1.40, fresnel) * _Pulse);
                return fixed4(rgb * coreMix + _BaseColor.rgb * 0.28, alpha);
            }
            ENDCG
        }
    }
    Fallback Off
}
