// The thermal picture through an instance of the game's own DLSS (EnvgUpscaler.cs): the heat of the frame's own pixels,
// as its sub-pixel offset left them, with its depth and where each point was last frame, made into a picture at the
// screen's density over several frames. The two passes are the ones DLSSWrapper draws with the material it is given.
Shader "Hidden/Justachae/EnvgUpscale"
{
    Properties { _MainTex ("source", 2D) = "black" {} }
    CGINCLUDE
    #include "UnityCG.cginc"
    sampler2D _MainTex;
    float4 _EnvgUpRange;   // x: the display's lowest temperature (C/100), y: 1 / its span, z: 1 to start anew, w: 1 for FSR
    struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; };
    // the wrapper's quad, its uv 0 on the texture's first row whichever way the graphics API has its rows
    v2f vert(float4 v : POSITION, float2 uv : TEXCOORD0)
    {
        v2f o;
        #if UNITY_UV_STARTS_AT_TOP
        o.pos = float4(v.x, -v.y, 0.5, 1);
        #else
        o.pos = float4(v.xy, 0.5, 1);
        #endif
        o.uv = uv;
        return o;
    }
    // The temperatures as the upscaler wants a picture, within 0 to 1: the display's range over 0.15 to 0.85, what lies
    // beyond it (a face, the sky) squeezed into the rest, so it comes back as it was.
    float3 toPicture(float3 h)
    {
        float3 x = 0.15 + 0.7 * (h - _EnvgUpRange.x) * _EnvgUpRange.y;
        float3 up = max(x - 0.85, 0), down = max(0.15 - x, 0);
        return clamp(x, 0.15, 0.85) + 0.15 * up / (up + 0.15) - 0.15 * down / (down + 0.15);
    }
    float3 toHeat(float3 p)
    {
        float3 up = clamp(p - 0.85, 0, 0.1485), down = clamp(0.15 - p, 0, 0.1485);
        float3 x = clamp(p, 0.15, 0.85) + 0.15 * up / (0.15 - up) - 0.15 * down / (0.15 - down);
        return (x - 0.15) / 0.7 / _EnvgUpRange.y + _EnvgUpRange.x;
    }
    ENDCG
    SubShader
    {
        Cull Off ZWrite Off ZTest Always
        // 0: what goes in
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            // (the same as EnvgOutline.shader's: the thermal picture's part of the screen, the camera now and last frame)
            float4 _EnvgCrop, _EnvgCropPrev;
            sampler2D _EnvgDepth, _EnvgRpMotion, _EnvgRpBody;
            float4x4 _EnvgRpCamToWorld, _EnvgRpPrevWorldToCam;
            float4 _EnvgRpTan;
            float4 cropOf(float4 c) { return c.z > 0.0 ? c : float4(0, 0, 1, 1); }
            float2 toChainPrev(float2 suv) { float4 c = cropOf(_EnvgCropPrev); return (suv - c.xy) / c.zw; }
            // Where this point was: the still world by the camera itself; people, and the gun and the hands (nearer than
            // 1.2 m), by the game's own vectors.
            float2 previous(float2 cuv, float d)
            {
                float4 crop = cropOf(_EnvgCrop);
                float2 su = crop.xy + cuv * crop.zw;
                if (d < 1.2 || tex2Dlod(_EnvgRpBody, float4(cuv, 0, 0)).g > 0.25)
                    return toChainPrev(su - tex2Dlod(_EnvgRpMotion, float4(cuv, 0, 0)).xy);
                float3 view = float3((su * 2.0 - 1.0) * _EnvgRpTan.xy, -1.0) * d;
                float3 before = mul(_EnvgRpPrevWorldToCam, float4(mul(_EnvgRpCamToWorld, float4(view, 1.0)).xyz, 1.0)).xyz;
                if (before.z > -1e-4)
                    return cuv;
                return toChainPrev(before.xy / (-before.z) / _EnvgRpTan.zw * 0.5 + 0.5);
            }
            struct O { float4 colour : SV_Target0; float4 motion : SV_Target1; float4 depth : SV_Target2; };
            O frag(v2f i)
            {
                O o;
                // the heat, and its base layer (a) beside it: both settle and are sharpened alike
                float4 c = tex2D(_MainTex, i.uv);
                o.colour = float4(toPicture(float3(c.r, c.a, c.r)), 1);
                float d = tex2Dlod(_EnvgDepth, float4(i.uv, 0, 0)).r;
                d = d > 0.0 ? d : 1000.0;
                // (started anew: every point from far outside last time's picture, so none of it is kept)
                float2 m = _EnvgUpRange.z > 0.5 ? float2(4, 4) : i.uv - previous(i.uv, d);
                o.motion = float4(m.x, _EnvgUpRange.w > 0.5 ? m.y : -m.y, 0, 0);   // (DLSS's wrapper turns y over; FSR, w = 1, takes it as it is)
                o.depth = 0.3 / max(d, 0.3);
                return o;
            }
            ENDCG
        }
        // 1: what comes out, as temperatures again
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            sampler2D _EnvgUpRaw;
            float4 frag(v2f i) : SV_Target
            {
                float3 p = tex2D(_MainTex, i.uv).rgb;
                // (an instance just made gives a black first frame, which no picture given to it is: the frame's own heat
                // then. Read as a temperature it was far below zero, and the lines' gain was off for seconds)
                if (max(p.r, p.g) < 0.002)
                {
                    float4 raw = tex2D(_EnvgUpRaw, i.uv);
                    return float4(raw.r, 0, 0, raw.a);
                }
                float3 h = toHeat(p);
                return float4(0.5 * (h.r + h.b), 0, 0, h.g);
            }
            ENDCG
        }
        // 2: for FSR, what it looks for thin lines in. It holds a line thinner than a pixel only where it is a third
        // brighter or darker than beside it; in a thermal picture the rings of a target or a wire on a wall are a few
        // hundredths apart, and came out as dashes. So here a point's step from its surroundings is a ratio: 0 to 1 of
        // the picture as 60 stops. (Offline: from 120 on, lines leave a double behind as the view moves.)
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            float4 _MainTex_TexelSize;
            float4 frag(v2f i) : SV_Target
            {
                float here = toPicture(tex2D(_MainTex, i.uv).rrr).r, round = 0.0;
                [unroll] for (int y = -1; y <= 1; y++)
                    [unroll] for (int x = -1; x <= 1; x++)
                        round += toPicture(tex2D(_MainTex, i.uv + float2(x, y) * 2.0 * _MainTex_TexelSize.xy).rrr).r / 9.0;
                return float4(exp2(clamp(60.0 * (here - round), -9.0, 12.0)).xxx, 1);
            }
            ENDCG
        }
    }
}
