#nullable enable
using UnityEngine;
using UnityEngine.Rendering;

// The thermal picture's own instance of the game's DLSS (DLSSWrapper, with the native library the game ships): with it
// the thermal picture is as clear as the game's, over the thermal rectangle only. (The user's, 2026-12-20: "我希望热融合
// 也能这么清晰帧率又高".) Offline, the game's own library on a moving test picture at the game's sizes, against a picture
// drawn 64 times as fine: of the finest detail 94 percent kept standing still, 55 to 57 moving, where the history of the
// chain (its passes 22 and 24) kept 17 and 10 to 15; shimmer moving about 0.6 of it; 0.17 ms for 0.12. Used only while
// the game itself runs DLSS (its frame then carries the sub-pixel offsets this lives on); else the chain's own history.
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
                _material = new Material(Shader) { name = "Justachae FPANO upscale", hideFlags = HideFlags.DontSave };
                _dlss = new DLSSWrapper(_material, null) { Sharpness = 0f };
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
        if (_dlss == null || _material == null)
            return;
        // (the modes by how much they enlarge, as the library gave them for these sizes: 3 three times, 0 twice, 1 1.72, 2 1.5)
        _dlss.Quality = Ratio >= 2.6f ? 3 : Ratio >= 1.85f ? 0 : Ratio >= 1.6f ? 1 : 2;
        cb.SetGlobalTexture(RawId, heat);
        cb.SetGlobalVector(RangeId, new Vector4(range.x, range.y, anew ? 1f : 0f, 0f));
        _dlss.CopyDepthMotion(heat, result, DLSSWrapper.DEPTH_COPY_MODE.NO_MODIFICATION, cb);
        _dlss.OnRenderImage(heat, result, false, Jitter, cb);
        if (!_noted)
        {
            _noted = true;
            EnvgChain.Note?.Invoke("thermal picture by a DLSS of its own: " + heat.width + "x" + heat.height + " of the frame's own pixels to " + result.width + "x" + result.height
                + " (mode " + _dlss.Quality + ", offset " + Jitter.x.ToString("F3") + "," + Jitter.y.ToString("F3") + " of a pixel)");
        }
    }

    internal static void Release()
    {
        _dlss?.OnDestroy();
        _dlss = null;
        if (_material != null)
            Object.Destroy(_material);
        _material = null;
    }
}
