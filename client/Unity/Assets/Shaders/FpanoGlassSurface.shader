// What the thermal picture needs drawn besides the main camera's own frame (ThermalScene, the plugin's LayGlass and
// CopySurfaces): the glass, which long-wave infrared does not pass, as a layer of its own; and the sights drawn late.
Shader "Justachae/FPANO/GlassSurface"
{
    Properties { _MainTex ("", 2D) = "black" {} }   // (what a Blit hands over)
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
            Texture2D_float _CameraDepthTexture, _ThermalSceneZ;
            float _ThermalSightsGone;   // 1: the frame's depth without the sights on the gun (SightLayer)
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
                float scene = LinearEyeDepth(_ThermalSightsGone > 0.5 ? _ThermalSceneZ.Load(int3(i.pos.xy, 0)).r : _CameraDepthTexture.Load(int3(i.pos.xy, 0)).r);
                clip(scene - i.eye + 0.001 + 0.0005 * i.eye);
                float3 n = normalize(i.n);
                if (dot(n, _WorldSpaceCameraPos - i.wp) < 0.0)
                    n = -n;
                layer = float4(n * 0.5 + 0.5, 1);
                far = float4(i.eye, 1, 0, 1);
            }
            ENDCG
        }
        // the sights drawn late (SightLayer): the mark the engine leaves in the stencil for its lights on what it draws
        // into the G-buffer itself
        Pass
        {
            Name "SIGHT MARK"
            ColorMask 0
            ZWrite Off
            ZTest LEqual
            Offset -1, -1
            Cull Off
            Stencil { Ref 192 WriteMask 240 Comp Always Pass Replace }
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"
            float4 vert(float4 vertex : POSITION) : SV_POSITION { return UnityObjectToClipPos(vertex.xyz); }
            float4 frag() : SV_Target { return 0; }
            ENDCG
        }
        // the frame's depth as it was before the sights were drawn
        Pass
        {
            Name "EARLY DEPTH"
            ZWrite Off
            ZTest Always
            Cull Off
            CGPROGRAM
            #pragma target 4.0
            #pragma vertex vert_img
            #pragma fragment frag
            #include "UnityCG.cginc"
            Texture2D_float _ThermalFrameZ;
            float4 frag(float4 pos : SV_POSITION) : SV_Target { return _ThermalFrameZ.Load(int3(pos.xy, 0)).r; }
            ENDCG
        }
        // and as it is at the end of the opaque scene
        Pass
        {
            Name "FRAME DEPTH"
            ZWrite Off
            ZTest Always
            Cull Off
            CGPROGRAM
            #pragma target 4.0
            #pragma vertex vert_img
            #pragma fragment frag
            #include "UnityCG.cginc"
            Texture2D_float _CameraDepthTexture;
            float4 frag(float4 pos : SV_POSITION) : SV_Target { return _CameraDepthTexture.Load(int3(pos.xy, 0)).r; }
            ENDCG
        }
        // a sight's shape: the early one put back there
        Pass
        {
            Name "SIGHT GONE"
            ZWrite Off
            ZTest Always
            Cull Off
            CGPROGRAM
            #pragma target 4.0
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"
            Texture2D_float _ThermalEarlyZ;
            float4 vert(float4 vertex : POSITION) : SV_POSITION { return UnityObjectToClipPos(vertex.xyz); }
            float4 frag(float4 pos : SV_POSITION) : SV_Target { return _ThermalEarlyZ.Load(int3(pos.xy, 0)).r; }
            ENDCG
        }
        // aimed through a magnified scope in the outline (SightLayer): where the sights' housings, drawn after the thermal
        // copies, are seen: 1
        Pass
        {
            Name "SCOPE BODY"
            ZWrite Off
            ZTest LEqual
            Offset -1, -1
            Cull Back
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"
            float4 vert(float4 vertex : POSITION) : SV_POSITION { return UnityObjectToClipPos(vertex.xyz); }
            float4 frag() : SV_Target { return 1; }
            ENDCG
        }
        // and 0 again where the lens is seen
        Pass
        {
            Name "SCOPE LENS"
            ZWrite Off
            ZTest Always
            Cull Off
            CGPROGRAM
            #pragma target 4.0
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"
            Texture2D_float _ThermalFrameZ;
            struct v2f { float4 pos : SV_POSITION; float eye : TEXCOORD0; };
            v2f vert(float4 vertex : POSITION)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(vertex.xyz);
                o.eye = -UnityObjectToViewPos(vertex.xyz).z;
                return o;
            }
            float4 frag(v2f i) : SV_Target
            {
                clip(LinearEyeDepth(_ThermalFrameZ.Load(int3(i.pos.xy, 0)).r) - i.eye + 0.001 + 0.0005 * i.eye);
                return 0;
            }
            ENDCG
        }
        // the depth in the lens: what it was before the sights
        Pass
        {
            Name "SCOPE DEPTH"
            ZWrite Off
            ZTest Always
            Cull Off
            CGPROGRAM
            #pragma target 4.0
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"
            Texture2D_float _CameraDepthTexture, _ThermalEarlyZ;
            struct v2f { float4 pos : SV_POSITION; float eye : TEXCOORD0; };
            v2f vert(float4 vertex : POSITION)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(vertex.xyz);
                o.eye = -UnityObjectToViewPos(vertex.xyz).z;
                return o;
            }
            float4 frag(v2f i) : SV_Target
            {
                clip(LinearEyeDepth(_CameraDepthTexture.Load(int3(i.pos.xy, 0)).r) - i.eye + 0.001 + 0.0005 * i.eye);
                return _ThermalEarlyZ.Load(int3(i.pos.xy, 0)).r;
            }
            ENDCG
        }
        // the frame's surfaces where the housings are seen, to lay over the copies (a: how much)
        Pass
        {
            Name "SCOPE OVER"
            ZWrite Off
            ZTest Always
            Cull Off
            CGPROGRAM
            #pragma target 4.0
            #pragma vertex vert_img
            #pragma fragment frag
            #include "UnityCG.cginc"
            Texture2D _MainTex, _ThermalScope;
            float4 frag(float4 pos : SV_POSITION) : SV_Target
            {
                float s = _ThermalScope.Load(int3(pos.xy, 0)).r;
                return float4(_MainTex.Load(int3(pos.xy, 0)).rgb * s, s);
            }
            ENDCG
        }
    }
}
