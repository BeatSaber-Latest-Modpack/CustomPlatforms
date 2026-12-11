// From Beat Saber Custom Avatars (LGPL-3.0). Stand-in for platform materials whose shader has no pass URP can draw (e.g. built-in Standard or surface shaders,
// which only have ForwardBase passes) and would otherwise be invisible. Property names follow Unity's Standard shader
// so most materials keep their texture, colour, cutout, blending and emission when the shader is swapped.
Shader "Custom Platforms/Legacy Fallback"
{
	Properties
	{
		[HideInInspector] _CustomAvatarsBrightness("Custom Avatars Brightness", Float) = 1

		_Color("Color", Color) = (1, 1, 1, 1)
		_MainTex("Albedo", 2D) = "white" {}
		_Cutoff("Alpha Cutoff", Range(0, 1)) = 0.5
		[Toggle(_ALPHATEST_ON)] _AlphaTest("Alpha Test", Float) = 0
		_EmissionColor("Emission Color", Color) = (0, 0, 0, 1)
		_EmissionMap("Emission", 2D) = "white" {}

		[HideInInspector] _Mode("Mode", Float) = 0
		[HideInInspector] _SrcBlend("Src Blend", Float) = 1
		[HideInInspector] _DstBlend("Dst Blend", Float) = 0
		[HideInInspector] _ZWrite("ZWrite", Float) = 1
		[HideInInspector] _Cull("Cull", Float) = 2
	}

	SubShader
	{
		Tags { "RenderType"="Opaque" }

		Pass
		{
			// No LightMode tag: drawn as SRPDefaultUnlit, like the other avatar shaders
			Blend [_SrcBlend] [_DstBlend]
			ZWrite [_ZWrite]
			Cull [_Cull]

			// Beat Saber treats the alpha channel as bloom; don't make avatars glow
			ColorMask RGB

			CGPROGRAM
			#pragma vertex vert
			#pragma fragment frag
			#pragma multi_compile_local __ _ALPHATEST_ON

			#include "UnityCG.cginc"

			struct appdata
			{
				float4 vertex : POSITION;
				float3 normal : NORMAL;
				float2 uv : TEXCOORD0;

				UNITY_VERTEX_INPUT_INSTANCE_ID
			};

			struct v2f
			{
				float4 vertex : SV_POSITION;
				float2 uv : TEXCOORD0;
				float3 normal : TEXCOORD1;

				UNITY_VERTEX_OUTPUT_STEREO
			};

			fixed4 _Color;
			sampler2D _MainTex;
			float4 _MainTex_ST;
			fixed _Cutoff;
			fixed4 _EmissionColor;
			sampler2D _EmissionMap;

			v2f vert(appdata v)
			{
				v2f o;

				UNITY_SETUP_INSTANCE_ID(v);
				UNITY_INITIALIZE_OUTPUT(v2f, o);
				UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);

				o.vertex = UnityObjectToClipPos(v.vertex);
				o.uv = TRANSFORM_TEX(v.uv, _MainTex);
				o.normal = UnityObjectToWorldNormal(v.normal);

				return o;
			}

			fixed4 fragUnadjusted(v2f i)
			{
				UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);

				fixed4 col = tex2D(_MainTex, i.uv) * _Color;

				#ifdef _ALPHATEST_ON
				clip(col.a - _Cutoff);
				#endif

				// Simple fixed light from above and in front so shapes stay readable
				float3 lightDir = normalize(float3(0.3, 1, 0.5));
				float diffuse = saturate(dot(normalize(i.normal), lightDir)) * 0.6 + 0.4;

				col.rgb = col.rgb * diffuse + tex2D(_EmissionMap, i.uv).rgb * _EmissionColor.rgb;

				return col;
			}
			// Custom Avatars: per-avatar brightness option (colour only; alpha is bloom in Beat Saber)
			float _CustomAvatarsBrightness;

			fixed4 frag(v2f i) : SV_Target
			{
			    fixed4 color = fragUnadjusted(i);
			    color.rgb *= _CustomAvatarsBrightness;
			    return color;
			}
			ENDCG
		}
	}
}
