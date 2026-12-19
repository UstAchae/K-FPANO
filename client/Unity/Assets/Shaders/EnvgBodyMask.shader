// Where people are in the frame: their body and gear drawn again over the frame's own depth (equal depth passes), as
// a mask for body heat in the long-wave picture.
Shader "Justachae/FPANO/BodyMask"
{
    SubShader
    {
        Tags { "RenderType" = "Opaque" }
        Pass
        {
            ZWrite Off
            ZTest LEqual
            Cull Off
            Offset -1, -1
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            struct v2f { float4 pos : SV_POSITION; float3 world : TEXCOORD0; };
            v2f vert(float4 vertex : POSITION)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(vertex);
                o.world = mul(unity_ObjectToWorld, vertex).xyz;
                return o;
            }

            // x: how warm this part shows between the air (0) and bare skin (1); y: 1 where it is the body's own mesh,
            // which holds the hands: bare skin round the palms (xyz, metres; w 1 when known)
            float4 _EnvgBodyPart;
            float4 _EnvgPalmL, _EnvgPalmR;

            // how far this body has cooled toward the air (0 alive; a corpse cools after death): the mask holds its
            // warmth, 1 at a living body's surface temperature
            float _EnvgBodyCool;
            // r: the warmth; g: a person is here at all, whatever the part's warmth (the people move on their own: their
            // history is followed by the game's vectors)
            float4 frag(v2f i) : SV_Target
            {
                float here = 1.0 - saturate(_EnvgBodyCool);
                float part = _EnvgBodyPart.x;
                if (_EnvgBodyPart.y > 0.5)
                {
                    float l = _EnvgPalmL.w > 0.5 ? distance(i.world, _EnvgPalmL.xyz) : 1e3;
                    float rr = _EnvgPalmR.w > 0.5 ? distance(i.world, _EnvgPalmR.xyz) : 1e3;
                    part = lerp(1.0, part, smoothstep(0.09, 0.12, min(l, rr)));
                }
                return float4(part * here, here, 0, 1);
            }
            ENDCG
        }
    }
}
