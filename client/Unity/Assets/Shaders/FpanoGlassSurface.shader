// What the thermal picture needs drawn besides the main camera's own frame (ThermalScene, the plugin's LayGlass and
// CopySurfaces): the glass, which long-wave infrared does not pass, as a layer of its own; and where the game's wall
// paint (decals) lies, to be left out of the thermal picture's copies.
Shader "Justachae/FPANO/GlassSurface"
{
    SubShader
    {
        // the glass in front of the frame's opaque surfaces, the nearest of it: its normal and that it is there; its
        // distance and that it is there
        Pass
        {
            Name "GLASS"
            ZWrite On
            ZTest LEqual
            Cull Off
            CGPROGRAM
            #pragma target 4.0
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"
            Texture2D_float _CameraDepthTexture;
            struct v2f { float4 pos : SV_POSITION; float3 n : TEXCOORD0; float3 wp : TEXCOORD1; float eye : TEXCOORD2; };
            v2f vert(float4 vertex : POSITION, float3 normal : NORMAL)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(vertex.xyz);
                o.n = UnityObjectToWorldNormal(normal);
                o.wp = mul(unity_ObjectToWorld, float4(vertex.xyz, 1)).xyz;
                o.eye = -mul(UNITY_MATRIX_V, float4(o.wp, 1)).z;
                return o;
            }
            void frag(v2f i, out float4 layer : SV_Target0, out float4 far : SV_Target1)
            {
                float scene = LinearEyeDepth(_CameraDepthTexture.Load(int3(i.pos.xy, 0)).r);
                clip(scene - i.eye + 0.001 + 0.0005 * i.eye);
                float3 n = normalize(i.n);
                if (dot(n, _WorldSpaceCameraPos - i.wp) < 0.0)
                    n = -n;
                layer = float4(n * 0.5 + 0.5, 1);
                far = float4(i.eye, 1, 0, 1);
            }
            ENDCG
        }
        // the decals' cover, as the game's own decal shader has it: the texture's alpha times the colour's alpha (r: how
        // much of the surface's colour it replaces), times the normals' strength (g); several add up as they are laid
        // over one another. Merged ones carry both in the vertex.
        Pass
        {
            Name "DECALS"
            ZWrite Off
            ZTest LEqual
            Offset -1, -1
            Cull Off
            Blend One OneMinusSrcColor
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"
            sampler2D _ThermalDecalTex;
            struct v2f { float4 pos : SV_POSITION; float4 uv : TEXCOORD0; };
            v2f vert(float4 vertex : POSITION, float4 uv : TEXCOORD0)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(vertex.xyz);
                o.uv = uv;
                return o;
            }
            float4 frag(v2f i) : SV_Target { return float4(tex2D(_ThermalDecalTex, i.uv.xy).a * i.uv.zw, 0, 0); }
            ENDCG
        }
        // one drawn on its own (on a door): its own mesh, the rest given
        Pass
        {
            Name "DECAL"
            ZWrite Off
            ZTest LEqual
            Offset -1, -1
            Cull Off
            Blend One OneMinusSrcColor
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"
            sampler2D _ThermalDecalTex;
            float4 _ThermalDecalPlace, _ThermalDecalCover;
            struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; };
            v2f vert(float4 vertex : POSITION, float2 uv : TEXCOORD0)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(vertex.xyz);
                o.uv = uv * _ThermalDecalPlace.xy + _ThermalDecalPlace.zw;
                return o;
            }
            float4 frag(v2f i) : SV_Target { return float4(tex2D(_ThermalDecalTex, i.uv).a * _ThermalDecalCover.xy, 0, 0); }
            ENDCG
        }
    }
}
