Shader "Hidden/ZeroEngine/Blood/Surface"
{
    Properties
    {
        [PerRendererData] _MainTex("Body",2D)="white"{}
        [PerRendererData] _BloodMask("Source colour dye lookup",2D)="black"{}
        _Color("Tint",Color)=(1,1,1,1)
        _StainOpacity("Blood fade",Range(0,1))=1
        _StainLoad("Accumulated blood",Range(0,1))=0
        [HideInInspector] _StainSourceFade("Source visibility",Range(0,1))=1
        [HideInInspector] _StainDissolveScale("Object-space Simple Noise scale",Float)=0
        [HideInInspector] _StainArtParams("HeadProtect LowerWeight DirBias Style",Vector)=(0,0,0,0)
        [HideInInspector] _StainSpriteBounds("MinY MaxY MinX MaxX",Vector)=(0,1,-1,1)
    }
    SubShader
    {
        Tags {"RenderPipeline"="UniversalPipeline" "Queue"="Transparent+5" "RenderType"="Transparent" "DisableBatching"="True" "CanUseSpriteAtlas"="True"}
        Pass
        {
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            ZTest LEqual
            Offset -1,-1
            Cull Off
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Color.hlsl"
            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Hashes.hlsl"

            float _ZeroBloodPalette;

            TEXTURE2D(_MainTex);SAMPLER(sampler_MainTex);
            TEXTURE2D(_BloodMask);SAMPLER(sampler_BloodMask);
            float4 _BloodColor,_Color,_StainFlip,_BloodSourceTexel,_StainArtParams,_StainSpriteBounds;
            float _StainOpacity,_StainLoad,_StainSourceFade,_StainDissolveScale;

            struct A{float4 positionOS:POSITION;float2 uv:TEXCOORD0;half4 color:COLOR;};
            struct V{float4 positionCS:SV_POSITION;float2 uv:TEXCOORD0;half4 color:COLOR;float2 sourcePosition:TEXCOORD1;};

            // Match Shader Graph's legacy Simple Noise, including its octave scale and weights.
            float ValueNoise(float2 uv)
            {
                float2 cell=floor(uv), f=frac(uv);
                f=f*f*(3.0-2.0*f);
                float a,b,c,d;
                Hash_LegacySine_2_1_float(cell,a);
                Hash_LegacySine_2_1_float(cell+float2(1,0),b);
                Hash_LegacySine_2_1_float(cell+float2(0,1),c);
                Hash_LegacySine_2_1_float(cell+1,d);
                return lerp(lerp(a,b,f.x),lerp(c,d,f.x),f.y);
            }

            uint3 Feature(half4 center,half4 neighbour)
            {
                int3 a=(int3)floor(saturate(center.rgb)*31+.5);
                int3 b=(int3)floor(saturate(neighbour.rgb)*31+.5);
                return neighbour.a>.8?(uint3)abs(a-b):uint3(0,0,0);
            }

            V Vert(A v)
            {
                V o;
                float3 position=v.positionOS.xyz;
                position.xy*=_StainFlip.xy;
                o.positionCS=TransformObjectToHClip(position);
                o.sourcePosition=position.xy;
                o.uv=v.uv;
                o.color=v.color*_Color;
                return o;
            }

            half4 Frag(V v):SV_Target
            {
                half4 body=SAMPLE_TEXTURE2D(_MainTex,sampler_MainTex,v.uv);
                clip(body.a-.2);
                half sourceAlpha=saturate(body.a*v.color.a);
                if (_StainDissolveScale>0 && _StainSourceFade<1)
                {
                    if (_StainSourceFade<=0) discard;
                    float2 uv=v.sourcePosition*_StainDissolveScale;
                    float noise=.125*ValueNoise(uv)+.25*ValueNoise(uv*.5)+.5*ValueNoise(uv*.25);
                    clip(_StainSourceFade-noise);
                }

                float3 key=saturate(body.rgb);
                #if !defined(UNITY_COLORSPACE_GAMMA)
                    key=LinearToSRGB(key);
                #endif
                uint3 bucket=(uint3)floor(saturate(key)*15+.5);
                uint index=bucket.x+bucket.y*16+bucket.z*256;
                float2 lookup=(float2(index%64,index/64)+.5)/64;
                half4 mask=SAMPLE_TEXTURE2D(_BloodMask,sampler_BloodMask,lookup);

                // Direction-independent symmetric features stay invariant when a pose is mirrored.
                half4 left=SAMPLE_TEXTURE2D(_MainTex,sampler_MainTex,v.uv-float2(_BloodSourceTexel.x,0));
                half4 right=SAMPLE_TEXTURE2D(_MainTex,sampler_MainTex,v.uv+float2(_BloodSourceTexel.x,0));
                half4 up=SAMPLE_TEXTURE2D(_MainTex,sampler_MainTex,v.uv+float2(0,_BloodSourceTexel.y));
                half4 down=SAMPLE_TEXTURE2D(_MainTex,sampler_MainTex,v.uv-float2(0,_BloodSourceTexel.y));

                uint3 a=Feature(body,left),b=Feature(body,right),c=Feature(body,up),d=Feature(body,down);
                uint3 feature=a+b+c+d,detail=a*a+b*b+c*c+d*d;
                uint pattern=bucket.x*374761393u^bucket.y*668265263u^bucket.z*2246822519u;
                pattern^=feature.x*3266489917u^feature.y*1274126177u^feature.z*42595009u;
                pattern^=detail.x*1597334677u^detail.y*3812015801u^detail.z*958282129u;
                pattern^=(uint)floor(mask.r*255+.5)*747796405u;
                pattern=(pattern^(pattern>>13))*1274126177u;pattern^=pattern>>16;

                uint coverage=pattern&7u;
                half density=lerp(.14,1,coverage/7.0);
                half heavy=smoothstep(.45,.9,_StainLoad);
                density=lerp(density,.48+.52*density,heavy*.85);
                half features=lerp(.16,1,saturate((feature.x+feature.y+feature.z)/24.0));
                features=lerp(features,.42+.58*features,heavy*.8);
                density*=features;

                uint shade=(pattern>>8)%3u;
                half light=dot(body.rgb,half3(.2126,.7152,.0722));
                int artStyle=(int)round(_StainArtParams.w);

                // Baseline (artStyle == 0): 100% pixel-exact parity with original ZeroEngine SurfaceBlood.shader.
                if (artStyle <= 0)
                {
                    half pigment=shade==0u?.32:shade==1u?.64:1.0;
                    half alpha=mask.a*_StainOpacity*density*sourceAlpha;
                    clip(alpha-.005);
                    return half4(_BloodColor.rgb*pigment*(.82+.18*light),alpha);
                }

                // Upgraded art styles preserve the progressive multi-kill accumulation curve
                // while enriching arterial depth and adding a progressive wet sheen that dries before fading.
                half minY=_StainSpriteBounds.x, maxY=_StainSpriteBounds.y;
                half minX=_StainSpriteBounds.z, maxX=_StainSpriteBounds.w;
                half bodyY=saturate((v.sourcePosition.y-minY)/max(.01,maxY-minY));
                half midX=.5*(minX+maxX);
                half halfW=max(.01,.5*(maxX-minX));
                half bodyX=clamp((v.sourcePosition.x-midX)/halfW,-1.0,1.0);

                // Subtle directional hit-side bias (mean = 1.0, never reduces coverage) + profile-weighted hem pooling.
                half sideLean=lerp(0.93,1.07,saturate(0.5+bodyX*_StainArtParams.z*0.5));
                half heavyHem=1.0+heavy*(1.0-bodyY)*(0.06+saturate(_StainArtParams.y)*0.08);
                density=saturate(density*sideLean*heavyHem);

                bool isInk=(_ZeroBloodPalette > 0.5);
                half headSheenGuard=1.0-saturate(_StainArtParams.x)*smoothstep(0.76,0.96,bodyY)*0.28;
                half wetness=smoothstep(.52,.98,_StainOpacity)*smoothstep(.18,.72,_StainLoad)*headSheenGuard;

                half3 stainCol;
                if (isInk)
                {
                    half pigment=shade==0u?.42:shade==1u?.76:1.12;
                    stainCol=_BloodColor.rgb*pigment*(.84+.20*light);
                    if (shade==2u && wetness>.05 && ((pattern>>11)&3u)==0u)
                        stainCol=lerp(stainCol,half3(.46,.58,.74),.34*wetness);
                }
                else
                {
                    half3 tier=shade==0u?half3(.36,.10,.18):shade==1u?half3(.76,.36,.42):half3(1.04,.86,.88);
                    half dryShift=1.0-smoothstep(.35,.95,_StainOpacity);
                    tier*=lerp(1.0,0.84,dryShift);
                    stainCol=_BloodColor.rgb*tier*(.84+.18*light);
                    if (shade==2u && wetness>.05 && light>.34 && ((pattern>>11)%5u)==0u)
                        stainCol=lerp(stainCol,half3(1.0,.32,.34),.36*wetness);
                }

                half alpha=mask.a*_StainOpacity*density*sourceAlpha;
                clip(alpha-.005);
                return half4(stainCol,alpha);
            }
            ENDHLSL
        }
    }
}
