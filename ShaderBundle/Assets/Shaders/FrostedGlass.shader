// Stand-in for "BeatSaber/FrostyNoBlurTexLight" (tinted, normal-mapped glass from older platforms), which used a
// GrabPass; URP doesn't support GrabPass. Samples the URP camera Opaque Texture through the normal map instead,
// tints it with the glass color and adds the light texture on top. Property names match the original so the material
// values carry over. Based on CustomWalls' Refraction shader (MIT). Custom Platforms turns the Opaque Texture on
// when this material is used.
Shader "Custom Platforms/Frosted Glass"
{
    Properties
    {
        _Color ("Color", Color) = (1,1,1,1)
        _Alpha ("Tint Strength", Range(0, 1)) = 1
        [NoScaleOffset] _NormalTex ("Normal Map", 2D) = "bump" {}
        _BumpScale ("Refraction Strength", Float) = 1
        _LightTexture ("Light Texture", 2D) = "black" {}
        _LightIntensity ("Light Intensity", Float) = 1
    }

    SubShader
    {
        Tags { "RenderType"="Transparent" "Queue"="Transparent+1" "IgnoreProjector"="True" }

        Pass
        {
            // No LightMode tag: drawn as SRPDefaultUnlit
            ZWrite Off

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #include "UnityCG.cginc"

            UNITY_DECLARE_SCREENSPACE_TEXTURE(_CameraOpaqueTexture);
            fixed4 _Color;
            float _Alpha;
            sampler2D _NormalTex;
            float _BumpScale;
            sampler2D _LightTexture; float4 _LightTexture_ST;
            float _LightIntensity;

            struct appdata
            {
                float4 vertex : POSITION;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
                float4 screenPos : TEXCOORD1;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            v2f vert(appdata v)
            {
                v2f o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_OUTPUT(v2f, o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = v.uv;
                o.screenPos = ComputeScreenPos(o.pos);
                return o;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                float2 screenUV = i.screenPos.xy / i.screenPos.w;

                float2 offset = UnpackNormal(tex2D(_NormalTex, i.uv)).xy * _BumpScale * 0.02;
                fixed3 scene = UNITY_SAMPLE_SCREENSPACE_TEXTURE(_CameraOpaqueTexture, saturate(screenUV + offset)).rgb;

                // Glass tints what's behind it; _Alpha controls how strongly
                fixed3 tinted = lerp(scene, scene * _Color.rgb * 2 + _Color.rgb * 0.5, saturate(_Alpha));
                fixed3 light = tex2D(_LightTexture, TRANSFORM_TEX(i.uv, _LightTexture)).rgb * _LightIntensity * _Color.rgb;

                // Beat Saber treats the alpha channel as bloom; glass shouldn't glow
                return fixed4(tinted + light, 0);
            }
            ENDCG
        }
    }
}
