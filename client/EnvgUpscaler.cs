#nullable enable
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;

// The thermal picture's own instance of the game's DLSS (DLSSWrapper, with the native library the game ships): with it
// the thermal picture is as clear as the game's, over the thermal rectangle only. (The user's, 2026-12-20: "我希望热融合
// 也能这么清晰帧率又高".) Offline, the game's own library on a moving test picture at the game's sizes, against a picture
// drawn 64 times as fine: of the finest detail 94 percent kept standing still, 55 to 57 moving, where the history of the
// chain (its passes 22 and 24) kept 17 and 10 to 15; shimmer moving about 0.6 of it; 0.17 ms for 0.12. Used only while
// the game itself runs DLSS (its frame then carries the sub-pixel offsets this lives on); while it runs FSR 2 or 3, its
// programs for those (EnvgFsr); else the chain's own history.
internal static class EnvgUpscaler
{
    private static DLSSWrapper? _dlss;
    private static Material? _material;
    private static bool _failed, _noted;
    internal static Shader? Shader;             // (from the bundle)
    internal static Vector2 Jitter;             // the frame's sub-pixel offset, in its own pixels
    internal static float Ratio = 1.5f;         // the screen's pixels to one of the frame's
    private static readonly int RangeId = UnityEngine.Shader.PropertyToID("_EnvgUpRange");

    private static readonly int RawId = UnityEngine.Shader.PropertyToID("_EnvgUpRaw");

    // The library has one set of sizes for making an upscaler (SetCreateDLSSFeatureParameters), read only when the render
    // thread comes to that upscaler's first use, a frame or two after it was asked for. Ours asked for in between, the
    // game's own was made at our sizes: from then on every use of it failed (0xBAD00005, its output all zero) and the
    // whole picture was black until something made it anew (the hideout, 2026-12-20). So ours is not made while another's
    // may still be waiting, and where another came in after ours, ours is the one made again.
    private const int Apart = 10;               // frames
    private static int _othersMade = -1000, _oursMade = -1000, _inW, _inH, _outW, _outH;
    private static bool _remake;
    private static int _askedAt = -1;   // the frame the present upscaler was asked for
    private static readonly AccessTools.FieldRef<DLSSWrapper, int> Handle = AccessTools.FieldRefAccess<DLSSWrapper, int>("_dlssHandle");
    private static readonly AccessTools.FieldRef<DLSSWrapper, System.Collections.Generic.List<int>> ToRelease =
        AccessTools.FieldRefAccess<DLSSWrapper, System.Collections.Generic.List<int>>("_dlssHandlesToRelease");

    internal static void Watch(Harmony harmony)
    {
        System.Reflection.MethodInfo? sized = AccessTools.Method(typeof(DLSSWrapper), "InitializeResourcesIfNeeded");
        if (sized == null)
        {
            Fail("its sizing step was not found");
            return;
        }
        harmony.Patch(sized, postfix: new HarmonyMethod(AccessTools.Method(typeof(EnvgUpscaler), nameof(Sized))));
    }

    // (any upscaler, the game's, a scope's or ours; with no handle after this step it is made next)
    private static void Sized(DLSSWrapper __instance, int ____dlssHandle)
    {
        if (____dlssHandle != -1)
            return;
        int now = Time.frameCount;
        if (ReferenceEquals(__instance, _dlss))
        {
            _oursMade = now;
            Warmup.Mark('D');
            return;
        }
        _othersMade = now;
        if (_dlss != null && now - _oursMade < Apart)
            _remake = true;
    }

    // Where people were, last frame and this one (EnvgUpscale.shader, pass 3): the place someone has just left starts anew.
    private static readonly RenderTexture?[] _was = new RenderTexture?[2];
    private static int _wasNow;
    private static readonly int WasId = UnityEngine.Shader.PropertyToID("_EnvgUpWas"), NowId = UnityEngine.Shader.PropertyToID("_EnvgUpNow"),
        SizeId = UnityEngine.Shader.PropertyToID("_EnvgUpSize");

    private static void People(CommandBuffer cb, Material material, RenderTexture heat)
    {
        for (int i = 0; i < 2; i++)
        {
            RenderTexture? t = _was[i];
            if (t != null && t.width == heat.width && t.height == heat.height)
                continue;
            Warmup.Making(heat.width, heat.height, 4, "people were here");
            Free(t);
            _was[i] = null;
            t = new RenderTexture(heat.width, heat.height, 0, RenderTextureFormat.RGHalf, RenderTextureReadWrite.Linear)
            {
                name = "Justachae people were here", filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.DontSave,
            };
            t.Create();
            _was[i] = t;
            Warmup.Made();
        }
        RenderTexture before = _was[_wasNow]!;
        _wasNow = 1 - _wasNow;
        RenderTexture now = _was[_wasNow]!;
        cb.SetGlobalVector(SizeId, new Vector4(1f / heat.width, 1f / heat.height, 0f, 0f));
        cb.SetGlobalTexture(WasId, before);
        cb.Blit(heat, now, material, 3);
        cb.SetGlobalTexture(NowId, now);
    }

    private static void Free(RenderTexture? t)
    {
        if (t == null)
            return;
        t.Release();
        Object.DestroyImmediate(t);
    }

    private static bool _fsr;
    private static SSAAPropagator? _programs;
    private static SSAAImpl? _programsOf;

    // what the game makes its own picture finer with, ours too
    internal static bool Fits(SSAAImpl game)
    {
        _fsr = false;
        if (game.UsesDLSSUpscaler())
        {
            EnvgFsr.Release();
            return Ready;
        }
        bool three = game.UsesFSR3Upscaler();
        if ((!three && !game.UsesFSR2Upscaler()) || Shader == null)
        {
            EnvgFsr.Release();
            return false;
        }
        if (!ReferenceEquals(_programsOf, game))
        {
            _programsOf = game;
            _programs = game.GetComponent<SSAAPropagator>();
            if (_programs != null)
            {
                EnvgFsr.Give(false, _programs.ComputeLuminancePyramidShader, _programs.ReconstructPreviousDepthShader, _programs.DepthClipShader, _programs.LockShader, _programs.AccumulateShader);
                EnvgFsr.Give(true, _programs.FSR3ComputeLuminancePyramidShader, _programs.FSR3ReconstructPreviousDepthShader, _programs.FSR3DepthClipShader, _programs.FSR3LockShader, _programs.FSR3AccumulateShader);
            }
        }
        if (_programs == null || !EnvgFsr.Choose(three))
        {
            if (!_notedFsr)
            {
                _notedFsr = true;
                EnvgChain.Note?.Invoke("thermal picture without FSR (the game's programs were not found): its own history instead");
            }
            return false;
        }
        EnvgFsr.Samples = UnityEngine.Rendering.PostProcessing.TemporalAntialiasing.k_SampleCount;
        _fsr = true;
        return true;
    }

    private static bool _notedFsr;

    private static Material? MaterialOf()
    {
        if (_material == null && Shader != null)
            _material = new Material(Shader) { name = "Justachae FPANO upscale", hideFlags = HideFlags.DontSave };
        return _material;
    }

    internal static bool Ready
    {
        get
        {
            if (_failed || Shader == null)
                return false;
            if (_dlss != null)
                return true;
            try
            {
                if (!DLSSWrapper.IsDLSSSupported())
                {
                    _failed = true;
                    return false;
                }
                _dlss = new DLSSWrapper(MaterialOf(), null) { Sharpness = 0f };
                if (!_dlss.IsDLSSLibraryLoaded() && _dlss.InitializeDLSS() != DLSSWrapper.InitErrors.INIT_SUCCESS)
                    Fail("the library did not start");
            }
            catch (System.Exception e)
            {
                Fail(e.GetType().Name + " " + e.Message);
            }
            return !_failed;
        }
    }

    private static void Fail(string why)
    {
        _failed = true;
        _dlss = null;
        EnvgChain.Note?.Invoke("thermal picture without DLSS (" + why + "): its own history instead");
    }

    // heat (r the heat, a its base) at the frame's pixels into result at the screen's
    internal static void Draw(CommandBuffer cb, RenderTexture heat, RenderTexture result, Vector4 range, bool anew)
    {
        if (_fsr)
        {
            Material? material = MaterialOf();
            if (material == null)
                return;
            cb.SetGlobalTexture(RawId, heat);
            cb.SetGlobalVector(RangeId, new Vector4(range.x, range.y, anew ? 1f : 0f, 1f));
            People(cb, material, heat);
            EnvgFsr.Draw(cb, material, heat, result, Jitter, anew);
            if (!_notedFsr)
            {
                _notedFsr = true;
                EnvgChain.Note?.Invoke("thermal picture by the game's " + EnvgFsr.Name + " programs: " + heat.width + "x" + heat.height + " of the frame's own pixels to " + result.width + "x" + result.height
                    + " (offset " + Jitter.x.ToString("F3") + "," + Jitter.y.ToString("F3") + " of a pixel, " + EnvgFsr.Samples + " of them)");
            }
            return;
        }
        if (_dlss == null || _material == null)
            return;
        int handleBefore = Handle(_dlss);
        if (_remake || Handle(_dlss) == -1 || heat.width != _inW || heat.height != _inH || result.width != _outW || result.height != _outH)
        {
            if (Time.frameCount - _othersMade < Apart)
            {
                cb.Blit(heat, result);          // (the few frames until it may be made)
                return;
            }
            // One asked for but never run (the chain's buffer, which makes it, not run since: the thermal picture not yet
            // shown, Warmup): the library never made it, and releasing it crashed the game (ReleaseFeature on nothing, the
            // user's raid of 2026-12-22 16:04). Forgotten instead of released.
            if (Handle(_dlss) != -1 && EnvgChain.Ran < _askedAt)
            {
                Handle(_dlss) = -1;
                _remake = false;
                EnvgChain.Note?.Invoke("thermal picture's DLSS asked for again at new sizes before the first was ever run: the first forgotten, not released");
            }
            if (_remake && Handle(_dlss) != -1)
            {
                ToRelease(_dlss).Add(Handle(_dlss));
                Handle(_dlss) = -1;
                EnvgChain.Note?.Invoke("thermal picture's DLSS made again: another was made in the same moment");
            }
            _remake = false;
            _inW = heat.width; _inH = heat.height; _outW = result.width; _outH = result.height;
        }
        // (the modes by how much they enlarge, as the library gave them for these sizes: 3 three times, 0 twice, 1 1.72, 2 1.5)
        _dlss.Quality = Ratio >= 2.6f ? 3 : Ratio >= 1.85f ? 0 : Ratio >= 1.6f ? 1 : 2;
        cb.SetGlobalTexture(RawId, heat);
        cb.SetGlobalVector(RangeId, new Vector4(range.x, range.y, anew ? 1f : 0f, 0f));
        People(cb, _material, heat);
        _dlss.CopyDepthMotion(heat, result, DLSSWrapper.DEPTH_COPY_MODE.NO_MODIFICATION, cb);
        _dlss.OnRenderImage(heat, result, false, Jitter, cb);
        if (Handle(_dlss) != handleBefore)
            _askedAt = Time.frameCount;   // (made when this buffer runs)
        if (!_noted)
        {
            _noted = true;
            EnvgChain.Note?.Invoke("thermal picture by a DLSS of its own: " + heat.width + "x" + heat.height + " of the frame's own pixels to " + result.width + "x" + result.height
                + " (mode " + _dlss.Quality + ", offset " + Jitter.x.ToString("F3") + "," + Jitter.y.ToString("F3") + " of a pixel)");
        }
    }

    internal static void Release()
    {
        EnvgFsr.Release();
        _fsr = false;
        _programsOf = null;
        _dlss?.OnDestroy();
        _dlss = null;
        _inW = 0;
        _remake = false;
        for (int i = 0; i < 2; i++)
        {
            Free(_was[i]);
            _was[i] = null;
        }
        if (_material != null)
            Object.Destroy(_material);
        _material = null;
    }
}
