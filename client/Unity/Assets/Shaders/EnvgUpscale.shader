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
    float4 _EnvgUpEnds;    // x, y: the coldest and the hottest there can be (C/100)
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
    // Where people were (pass 3 keeps it): x 1 where a person is, y how many frames since one was within a pixel (32: none).
    sampler2D _EnvgUpWas, _EnvgUpNow;
    float4 _EnvgUpSize;   // xy: one pixel (uv)
    bool personAt(float2 cuv) { return tex2Dlod(_EnvgRpBody, float4(cuv, 0, 0)).g > 0.25; }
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
            struct O { float4 colour : SV_Target0; float4 motion : SV_Target1; float4 depth : SV_Target2; };
            // Where a person has just gone, last time's picture is of them, not of what lies behind; the upscaler kept it, a
            // copy of the legs left on the snow for a third of a second and a ring about the feet for seconds (the user's
            // video, 2026-12-21; the motion given was right, asked of the game). So none of it is kept there. A person who
            // stands still has an edge that comes and goes with the frame's sub-pixel offset, by less than a pixel: gone is
            // only where one was and now none is within a pixel. What goes slower than that is cleared once, when no one has
            // been there for all of the offsets in turn.
            bool leftBehind(float2 cuv, float2 then)
            {
                float2 was = tex2Dlod(_EnvgUpWas, float4(then, 0, 0)).xy, now = tex2Dlod(_EnvgUpNow, float4(cuv, 0, 0)).xy;
                if (now.x > 0.5)
                    return was.y > 0.5;   // (a limb come out from behind something: no one was there)
                return now.y > 0.5 && (was.x > 0.5 || (now.y > 17.5 && now.y < 18.5));
            }
            O frag(v2f i)
            {
                O o;
                // the heat, and its base layer (a) beside it: both settle and are sharpened alike
                float4 c = tex2D(_MainTex, i.uv);
                o.colour = float4(toPicture(max(float3(c.r, c.a, c.r), _EnvgUpEnds.x)), 1);
                float d = tex2Dlod(_EnvgDepth, float4(i.uv, 0, 0)).r;
                d = d > 0.0 ? d : 1000.0;
                // (started anew: every point from far outside last time's picture, so none of it is kept)
                float2 then = previous(i.uv, d);
                float2 m = _EnvgUpRange.z > 0.5 || leftBehind(i.uv, then) ? float2(4, 4) : i.uv - then;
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
                    return float4(max(raw.r, _EnvgUpEnds.x), 0, 0, max(raw.a, _EnvgUpEnds.x));
                }
                // (no colder and no hotter than anything there is. The sky lies in the last hundredth of the picture's range:
                // the upscaler's own overshoot at an edge, less than that, read back as -157 C, and the display's sharp
                // reading of the pixels beside it (its weights are below zero there) made a tree's edge as bright as skin.
                // With the head swaying the edges move over the pixels, and these came and went: the user's video,
                // 2026-12-21, crouching; lying down, nothing moved)
                float3 h = clamp(toHeat(p), _EnvgUpEnds.x, _EnvgUpEnds.y);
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
        // 3: where people are, and how long since (kept from frame to frame, the still world followed)
        Pass
        {
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment frag
            float4 frag(v2f_img i) : SV_Target
            {
                float near = 0.0;
                [unroll] for (int y = -1; y <= 1; y++)
                    [unroll] for (int x = -1; x <= 1; x++)
                        near = max(near, personAt(i.uv + float2(x, y) * _EnvgUpSize.xy) ? 1.0 : 0.0);
                if (near > 0.5)
                    return float4(personAt(i.uv) ? 1.0 : 0.0, 0, 0, 0);
                float d = tex2Dlod(_EnvgDepth, float4(i.uv, 0, 0)).r;
                float2 then = previous(i.uv, d > 0.0 ? d : 1000.0);
                bool outside = _EnvgUpRange.z > 0.5 || any(then < 0.0) || any(then > 1.0);
                return float4(0, outside ? 32.0 : min(tex2Dlod(_EnvgUpWas, float4(then, 0, 0)).y + 1.0, 32.0), 0, 0);
            }
            ENDCG
        }
    }
}
