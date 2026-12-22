#nullable enable
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

// The thermal picture through the game's own FSR 2.2 or 3.0 programs, while the game itself runs one of them (its frame
// then carries the sub-pixel offsets this lives on), as EnvgUpscaler does with DLSS. The steps are those of the game's
// FSR2Wrapper and FSR3Wrapper, which can only take the whole screen: here the picture, the depth and where each point was
// are the thermal rectangle's own. Plain compute, on any card.
// Offline (2026-12-20), the game's own programs on EnvgUpscaler's test pictures: of the finest detail 85 percent kept
// standing still and 47 to 59 moving (FSR 3: 84 and 48 to 64), where DLSS keeps 95 and 52 to 63 and the chain's own
// history next to none and 7 to 13; shimmer a little over DLSS's; the whole chain as quick as with its own history. The
// game's last step, the sharpening, is left out: it made errors and shimmer larger, and the lines come from this picture.
internal static class EnvgFsr
{
    private enum Step { Pyramid, Depth, Clip, Lock, Accumulate }

    private sealed class Programs
    {
        internal readonly ComputeShader[] Of = new ComputeShader[5];
        internal bool Three;
        internal bool Whole
        {
            get
            {
                foreach (ComputeShader shader in Of)
                    if (shader == null)
                        return false;
                return true;
            }
        }
    }

    private static readonly Programs Two = new Programs(), Three = new Programs { Three = true };
    private static Programs? _use;
    internal static int Samples = 16;           // how many offsets the game goes through
    internal static Vector2 Tan = Vector2.one;  // the rectangle's half field, as slopes

    private static RenderTexture? _colour, _lines, _motion, _depth, _none, _exposure, _counter, _mips, _prepared, _dilatedDepth, _lockLuma, _newLocks, _reactive, _nearest;
    private static readonly RenderTexture?[] Moved = new RenderTexture?[2], Held = new RenderTexture?[2], Locks = new RenderTexture?[2], Luma = new RenderTexture?[2];
    private static readonly RenderTargetIdentifier[] Inputs = new RenderTargetIdentifier[3];
    private static Mesh? _quad;
    private static MaterialPropertyBlock? _from;
    private static int _drawn = -10, _w, _h, _outW, _outH, _mipCount, _turn, _frame;
    private static readonly int[] RenderSize = new int[2], DisplaySize = new int[2], MipSize = new int[2], Zero = new int[2];
    private static readonly float[] Offset = new float[2], Scale = { -1f, -1f }, Down = new float[2], NoFloat = new float[2], ToView = new float[4];

    private static int Id(string name) => Shader.PropertyToID(name);
    private static readonly int MainTexId = Id("_MainTex");
    private static readonly int RenderSizeId = Id("iRenderSize"), MaxRenderSizeId = Id("iMaxRenderSize"), DisplaySizeId = Id("iDisplaySize"), InputSizeId = Id("iInputColorResourceDimensions"),
        LumaMipSizeId = Id("iLumaMipDimensions"), LumaMipId = Id("iLumaMipLevelToUse"), FrameId = Id("iFrameIndex"), ToViewId = Id("fDeviceToViewDepth"), JitterId = Id("fJitter"),
        MotionScaleId = Id("fMotionVectorScale"), DownId = Id("fDownscaleFactor"), CancelId = Id("fMotionVectorJitterCancellation"), PreId = Id("fPreExposure"), PreWasId = Id("fPreviousFramePreExposure"),
        TanId = Id("fTanHalfFOV"), SamplesId = Id("fJitterSequenceLength"), DeltaId = Id("fDeltaTime"), DynamicId = Id("fDynamicResChangeFactor"), MetresId = Id("fViewSpaceToMetersFactor"),
        MipsId = Id("mips"), GroupsId = Id("numWorkGroups"), GroupOffsetId = Id("workGroupOffset"), PyramidSizeId = Id("renderSize");
    private static readonly int ColourId = Id("r_input_color_jittered"), CounterId = Id("rw_spd_global_atomic"), ChangeMipId = Id("rw_img_mip_shading_change"), Mip5Id = Id("rw_img_mip_5"),
        AutoExposureId = Id("rw_auto_exposure"), MotionId = Id("r_input_motion_vectors"), DepthId = Id("r_input_depth"), ExposureId = Id("r_input_exposure"),
        NearestOutId = Id("rw_reconstructed_previous_nearest_depth"), MovedOutId = Id("rw_dilated_motion_vectors"), LockLumaOutId = Id("rw_lock_input_luma"),
        NearestId = Id("r_reconstructed_previous_nearest_depth"), MovedId = Id("r_dilated_motion_vectors"), ReactiveId = Id("r_reactive_mask"), ComposedId = Id("r_transparency_and_composition_mask"),
        MovedWasId = Id("r_previous_dilated_motion_vectors"), ReactiveOutId = Id("rw_dilated_reactive_masks"), PreparedOutId = Id("rw_prepared_input_color"), LockLumaId = Id("r_lock_input_luma"),
        NewLocksId = Id("rw_new_locks"), DilatedReactiveId = Id("r_dilated_reactive_masks"), HeldId = Id("r_internal_upscaled_color"), LocksId = Id("r_lock_status"), PreparedId = Id("r_prepared_input_color"),
        LanczosId = Id("r_lanczos_lut"), BiasId = Id("r_upsample_maximum_bias_lut"), MipsTexId = Id("r_imgMips"), AutoExposureInId = Id("r_auto_exposure"), LumaId = Id("r_luma_history"),
        HeldOutId = Id("rw_internal_upscaled_color"), LocksOutId = Id("rw_lock_status"), OutId = Id("rw_upscaled_output"), LumaOutId = Id("rw_luma_history");
    // (the one name the two differ in)
    private static readonly int[] DilatedOutId = { Id("rw_dilatedDepth"), Id("rw_dilated_depth") }, DilatedId = { Id("r_dilatedDepth"), Id("r_dilated_depth") };

    internal static void Give(bool three, ComputeShader pyramid, ComputeShader depth, ComputeShader clip, ComputeShader locks, ComputeShader accumulate)
    {
        ComputeShader[] of = (three ? Three : Two).Of;
        of[0] = pyramid; of[1] = depth; of[2] = clip; of[3] = locks; of[4] = accumulate;
    }

    internal static bool Choose(bool three)
    {
        Programs use = three ? Three : Two;
        if (!SystemInfo.supportsComputeShaders || !use.Whole)
            return false;
        if (_use != use)
            _frame = 0;
        _use = use;
        return true;
    }

    internal static string Name => _use != null && _use.Three ? "FSR 3" : "FSR 2";

    private static void Make(ref RenderTexture? rt, int w, int h, GraphicsFormat format, string name, bool write = true, int mips = 1)
    {
        if (rt != null && rt.IsCreated() && rt.width == w && rt.height == h && rt.graphicsFormat == format && rt.enableRandomWrite == write && rt.mipmapCount == mips)
            return;
        Warmup.Making(w, h, (int)UnityEngine.Experimental.Rendering.GraphicsFormatUtility.GetBlockSize(format), "FSR " + name);
        Free(ref rt);
        rt = new RenderTexture(w, h, 0, format, mips)
        {
            enableRandomWrite = write, name = "Justachae FPANO FSR " + name, hideFlags = HideFlags.DontSave,
            useMipMap = mips > 1, autoGenerateMips = false, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp
        };
        rt.Create();
        Warmup.Made();
    }

    private static void Free(ref RenderTexture? rt)
    {
        if (rt == null)
            return;
        rt.Release();
        Object.Destroy(rt);
        rt = null;
    }

    private static void Sizes(int w, int h, int outW, int outH)
    {
        // (all of them made: one put off to the next frame makes it come back here, the ones made kept, Warmup)
        if (_sized && _colour != null && _colour.IsCreated() && w == _w && h == _h && outW == _outW && outH == _outH)
            return;
        _sized = false;
        _w = w; _h = h; _outW = outW; _outH = outH;
        _frame = 0;
        Make(ref _colour, w, h, GraphicsFormat.R16G16B16A16_SFloat, "picture", false);
        Make(ref _lines, w, h, GraphicsFormat.R16G16B16A16_SFloat, "lines", false);
        Make(ref _motion, w, h, GraphicsFormat.R16G16_SFloat, "motion", false);
        Make(ref _depth, w, h, GraphicsFormat.R32_SFloat, "depth", false);
        Make(ref _none, 1, 1, GraphicsFormat.R8_UNorm, "no mask", false);
        Make(ref _exposure, 1, 1, GraphicsFormat.R32G32_SFloat, "exposure");
        Make(ref _counter, 1, 1, GraphicsFormat.R32_UInt, "counter");
        Make(ref _prepared, w, h, GraphicsFormat.R16G16B16A16_SFloat, "prepared");
        Make(ref _dilatedDepth, w, h, GraphicsFormat.R32_SFloat, "near depth");
        Make(ref _lockLuma, w, h, GraphicsFormat.R16_SFloat, "lock luma");
        Make(ref _newLocks, outW, outH, GraphicsFormat.R8_UNorm, "new locks");
        Make(ref _reactive, w, h, GraphicsFormat.R8G8_UNorm, "masks");
        Make(ref _nearest, w, h, GraphicsFormat.R32_UInt, "last frame's depth");
        _mipCount = Mathf.FloorToInt(Mathf.Log(Mathf.Max(w / 2, h / 2)) / Mathf.Log(2f)) + 1;
        Make(ref _mips, w / 2, h / 2, GraphicsFormat.R16_SFloat, "pyramid", true, _mipCount);
        for (int i = 0; i < 2; i++)
        {
            Make(ref Moved[i], w, h, GraphicsFormat.R16G16_SFloat, "near motion");
            Make(ref Held[i], outW, outH, GraphicsFormat.R16G16B16A16_SFloat, "held");
            Make(ref Locks[i], outW, outH, GraphicsFormat.R16G16_SFloat, "locks");
            Make(ref Luma[i], outW, outH, GraphicsFormat.R8G8B8A8_UNorm, "luma");
        }
        _sized = true;
    }
    private static bool _sized;

    private static void Clear(CommandBuffer cb, RenderTexture? rt)
    {
        cb.SetRenderTarget(rt);
        cb.ClearRenderTarget(false, true, Color.clear);
    }

    private static void Constants(CommandBuffer cb, ComputeShader s)
    {
        cb.SetComputeIntParams(s, RenderSizeId, RenderSize);
        cb.SetComputeIntParams(s, MaxRenderSizeId, RenderSize);
        cb.SetComputeIntParams(s, DisplaySizeId, DisplaySize);
        cb.SetComputeIntParams(s, InputSizeId, RenderSize);
        cb.SetComputeIntParams(s, LumaMipSizeId, MipSize);
        cb.SetComputeIntParam(s, LumaMipId, 4);
        cb.SetComputeIntParam(s, FrameId, _frame);
        cb.SetComputeFloatParams(s, ToViewId, ToView);
        cb.SetComputeFloatParams(s, JitterId, Offset);
        cb.SetComputeFloatParams(s, MotionScaleId, Scale);
        cb.SetComputeFloatParams(s, DownId, Down);
        cb.SetComputeFloatParams(s, CancelId, NoFloat);
        cb.SetComputeFloatParam(s, PreId, 1f);
        cb.SetComputeFloatParam(s, PreWasId, 1f);
        cb.SetComputeFloatParam(s, TanId, Tan.x);
        cb.SetComputeFloatParam(s, SamplesId, Samples);
        cb.SetComputeFloatParam(s, DeltaId, Mathf.Clamp01(Time.deltaTime));
        cb.SetComputeFloatParam(s, DynamicId, 0f);
        cb.SetComputeFloatParam(s, MetresId, 1f);
    }

    private static int Over(int size, int by) => (size + by - 1) / by;

    // heat at the frame's pixels into result at the screen's; made of the material's two passes, as DLSS's is
    internal static void Draw(CommandBuffer cb, Material material, RenderTexture heat, RenderTexture result, Vector2 jitter, bool anew)
    {
        if (_use == null)
            return;
        Sizes(heat.width, heat.height, result.width, result.height);
        if (_quad == null)
            _quad = new Mesh
            {
                hideFlags = HideFlags.DontSave,
                vertices = new[] { new Vector3(-1f, -1f, 0f), new Vector3(1f, -1f, 0f), new Vector3(1f, 1f, 0f), new Vector3(-1f, 1f, 0f) },
                uv = new[] { new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(1f, 1f), new Vector2(0f, 1f) },
                triangles = new[] { 0, 1, 2, 2, 3, 0 }
            };
        ComputeShader[] of = _use.Of;
        int names = _use.Three ? 1 : 0;
        // (after a stretch without it too: DLSS chosen in between)
        if (anew || Time.frameCount - _drawn > 1)
            _frame = 0;                         // (the programs keep nothing of before at their frame 0)
        RenderSize[0] = _w; RenderSize[1] = _h;
        DisplaySize[0] = _outW; DisplaySize[1] = _outH;
        MipSize[0] = _w / 32; MipSize[1] = _h / 32;
        Down[0] = (float)_w / _outW; Down[1] = (float)_h / _outH;
        Offset[0] = jitter.x; Offset[1] = jitter.y;   // (the way round measured offline: the other three lose most of the detail)
        // (the material's depth is 0.3 m over the distance)
        ToView[0] = 0f; ToView[1] = 0.3f; ToView[2] = Tan.x; ToView[3] = Tan.y;
        cb.BeginSample("Justachae FPANO FSR");
        if (_frame == 0)
        {
            Clear(cb, _none);
            Clear(cb, _exposure);
            for (int i = 0; i < 2; i++)
            {
                Clear(cb, Moved[i]); Clear(cb, Held[i]); Clear(cb, Locks[i]); Clear(cb, Luma[i]);
            }
            cb.SetRenderTarget(_nearest);
            cb.ClearRenderTarget(false, true, Color.clear);
        }
        Inputs[0] = _colour; Inputs[1] = _motion; Inputs[2] = _depth;
        _from ??= new MaterialPropertyBlock();
        _from.SetTexture(MainTexId, heat);
        cb.SetRenderTarget(Inputs, _colour);
        cb.DrawMesh(_quad, Matrix4x4.identity, material, 0, 0, _from);
        cb.SetRenderTarget(_lines);
        cb.DrawMesh(_quad, Matrix4x4.identity, material, 0, 2, _from);

        RenderTexture moved = Moved[_turn]!, movedWas = Moved[1 - _turn]!;
        int gx = Over(_w, 8), gy = Over(_h, 8);

        ComputeShader s = of[(int)Step.Pyramid];
        cb.SetComputeTextureParam(s, 0, ColourId, _colour);
        cb.SetComputeTextureParam(s, 0, CounterId, _counter);
        cb.SetComputeTextureParam(s, 0, ChangeMipId, _mips, Mathf.Min(4, _mipCount - 1));
        cb.SetComputeTextureParam(s, 0, Mip5Id, _mips, Mathf.Min(5, _mipCount - 1));
        cb.SetComputeTextureParam(s, 0, AutoExposureId, _exposure);
        Constants(cb, s);
        int px = Over(_w, 64), py = Over(_h, 64);
        cb.SetComputeIntParam(s, MipsId, _mipCount);
        cb.SetComputeIntParam(s, GroupsId, px * py);
        cb.SetComputeIntParams(s, GroupOffsetId, Zero);
        cb.SetComputeIntParams(s, PyramidSizeId, RenderSize);
        cb.DispatchCompute(s, 0, px, py, 1);

        s = of[(int)Step.Depth];
        cb.SetComputeTextureParam(s, 0, MotionId, _motion);
        cb.SetComputeTextureParam(s, 0, DepthId, _depth);
        cb.SetComputeTextureParam(s, 0, ColourId, _lines);
        cb.SetComputeTextureParam(s, 0, ExposureId, _exposure);
        cb.SetComputeTextureParam(s, 0, NearestOutId, _nearest);
        cb.SetComputeTextureParam(s, 0, MovedOutId, moved);
        cb.SetComputeTextureParam(s, 0, DilatedOutId[names], _dilatedDepth);
        cb.SetComputeTextureParam(s, 0, LockLumaOutId, _lockLuma);
        Constants(cb, s);
        cb.DispatchCompute(s, 0, gx, gy, 1);

        s = of[(int)Step.Clip];
        cb.SetComputeTextureParam(s, 0, NearestId, _nearest);
        cb.SetComputeTextureParam(s, 0, MovedId, moved);
        cb.SetComputeTextureParam(s, 0, DilatedId[names], _dilatedDepth);
        cb.SetComputeTextureParam(s, 0, ReactiveId, _none);
        cb.SetComputeTextureParam(s, 0, ComposedId, _none);
        cb.SetComputeTextureParam(s, 0, MovedWasId, movedWas);
        cb.SetComputeTextureParam(s, 0, MotionId, _motion);
        cb.SetComputeTextureParam(s, 0, ColourId, _colour);
        cb.SetComputeTextureParam(s, 0, DepthId, _depth);
        cb.SetComputeTextureParam(s, 0, ExposureId, _exposure);
        cb.SetComputeTextureParam(s, 0, ReactiveOutId, _reactive);
        cb.SetComputeTextureParam(s, 0, PreparedOutId, _prepared);
        Constants(cb, s);
        cb.DispatchCompute(s, 0, gx, gy, 1);

        s = of[(int)Step.Lock];
        cb.SetComputeTextureParam(s, 0, LockLumaId, _lockLuma);
        cb.SetComputeTextureParam(s, 0, NewLocksId, _newLocks);
        cb.SetComputeTextureParam(s, 0, NearestOutId, _nearest);
        Constants(cb, s);
        cb.DispatchCompute(s, 0, gx, gy, 1);

        RenderTexture held = Held[1 - _turn]!;
        s = of[(int)Step.Accumulate];
        cb.SetComputeTextureParam(s, 0, ExposureId, _exposure);
        cb.SetComputeTextureParam(s, 0, DilatedReactiveId, _reactive);
        cb.SetComputeTextureParam(s, 0, MovedId, moved);
        cb.SetComputeTextureParam(s, 0, MotionId, _motion);
        cb.SetComputeTextureParam(s, 0, HeldId, Held[_turn]);
        cb.SetComputeTextureParam(s, 0, LocksId, Locks[_turn]);
        cb.SetComputeTextureParam(s, 0, PreparedId, _prepared);
        cb.SetComputeTextureParam(s, 0, LanczosId, Texture2D.blackTexture);
        cb.SetComputeTextureParam(s, 0, BiasId, Texture2D.blackTexture);
        cb.SetComputeTextureParam(s, 0, MipsTexId, _mips);
        cb.SetComputeTextureParam(s, 0, AutoExposureInId, _exposure);
        cb.SetComputeTextureParam(s, 0, LumaId, Luma[_turn]);
        cb.SetComputeTextureParam(s, 0, HeldOutId, held);
        cb.SetComputeTextureParam(s, 0, LocksOutId, Locks[1 - _turn]);
        cb.SetComputeTextureParam(s, 0, OutId, held);
        cb.SetComputeTextureParam(s, 0, NewLocksId, _newLocks);
        cb.SetComputeTextureParam(s, 0, LumaOutId, Luma[1 - _turn]);
        Constants(cb, s);
        cb.DispatchCompute(s, 0, Over(_outW, 8), Over(_outH, 8), 1);

        _from.SetTexture(MainTexId, held);
        cb.SetRenderTarget(result);
        cb.DrawMesh(_quad, Matrix4x4.identity, material, 0, 1, _from);
        cb.EndSample("Justachae FPANO FSR");
        _drawn = Time.frameCount;
        _turn = 1 - _turn;
        _frame++;
    }

    internal static void Release()
    {
        _use = null;
        if (_w == 0)
            return;
        Free(ref _colour); Free(ref _lines); Free(ref _motion); Free(ref _depth); Free(ref _none); Free(ref _exposure); Free(ref _counter); Free(ref _mips); Free(ref _prepared);
        Free(ref _dilatedDepth); Free(ref _lockLuma); Free(ref _newLocks); Free(ref _reactive); Free(ref _nearest);
        for (int i = 0; i < 2; i++)
        {
            Free(ref Moved[i]); Free(ref Held[i]); Free(ref Locks[i]); Free(ref Luma[i]);
        }
        _w = 0;
    }
}
