#nullable enable
using System.Diagnostics;
using UnityEngine;
using EnvgFusion;

// (global, as EnvgChain and the upscalers are)

// The first flip-down without a stutter (the user's, 2026-12-22: "能不能让它还临时加载，但是只有等热融合准备好了才出现"):
// the thermal picture's textures, some hundreds of MB, were all made in the one frame the goggle came down. Now they
// are made a few a frame, within a budget, while the tubes' picture alone shows; the thermal picture comes in once a
// frame has gone by with nothing left to make, faded in. The shaders are loaded and readied before any raid.
internal static class Warmup
{
    internal sealed class NotYetException : System.Exception { }
    // thrown where a texture is put off to a later frame (caught where the thermal picture is worked out)
    internal static readonly NotYetException NotYet = new NotYetException();

    private const long BytesPerFrame = 48L << 20;   // made in one frame at most (always at least one texture)
    private const double MsPerFrame = 4.0;          // the same, in time spent making them
    private const float FadeIn = 0.3f;              // seconds
    private const float ReportAfter = 4f;           // seconds after the flip

    // set while the thermal picture is worked out (RenderThermal): only there is a texture put off
    internal static bool Budgeted;

    private static int _frame = -1, _madeNow, _lastMade = -100, _clean = -100;
    private static long _bytesNow;
    private static readonly Stopwatch _clock = new Stopwatch();
    private static double _oneFrom;
    private static string _oneName = "";
    private static float _shownSince = -1f;

    // what one flip-down cost, logged a few seconds after it
    private static bool _wasActive, _reported = true;
    private static int _flipFrame, _made, _framesMaking, _waited, _lastCounted = -100, _worstFrame;
    private static long _madeBytes;
    private static double _madeMs, _slowestMs;
    private static string _slowestName = "";
    private static float _flipAt, _readyAfter, _worstDelta, _worstAt;

    internal static float SinceFlip => Time.unscaledTime - _flipAt;

    // each of the first frames after the flip: its length, the textures made in it, and what it was
    // (w waiting for the eyepieces, m making, r ready); kept in arrays, written out only in the report
    private const int Traced = 160;
    private static readonly float[] _traceMs = new float[Traced];
    private static readonly int[] _traceMade = new int[Traced];
    private static readonly char[] _traceState = new char[Traced];
    private static readonly char[] _traceMark = new char[Traced];
    private static int TraceAt => Time.frameCount - _flipFrame;

    // something worth seeing in the trace this frame (D: our DLSS made, S: the thermal picture first run, unseen)
    internal static void Mark(char what)
    {
        if (!_reported && TraceAt >= 0 && TraceAt < Traced)
            _traceMark[TraceAt] = what;
    }

    // before a texture is made: within this frame's budget, else (while budgeted) NotYet
    internal static void Making(int width, int height, int bytesPerPixel, string name)
    {
        int f = Time.frameCount;
        if (f != _frame)
        {
            _frame = f;
            _madeNow = 0;
            _bytesNow = 0;
            _clock.Reset();
        }
        if (Budgeted && _madeNow > 0 && (_bytesNow >= BytesPerFrame || _clock.Elapsed.TotalMilliseconds >= MsPerFrame))
            throw NotYet;
        if (_lastCounted != f)
        {
            _lastCounted = f;
            _framesMaking++;
        }
        long bytes = (long)width * height * bytesPerPixel;
        _madeNow++;
        if (!_reported && TraceAt >= 0 && TraceAt < Traced)
            _traceMade[TraceAt]++;
        _bytesNow += bytes;
        _made++;
        _madeBytes += bytes;
        _lastMade = f;
        _shownSince = -1f;
        _oneName = name;
        _oneFrom = _clock.Elapsed.TotalMilliseconds;
        _clock.Start();
    }

    // after it is made
    internal static void Made()
    {
        _clock.Stop();
        double ms = _clock.Elapsed.TotalMilliseconds - _oneFrom;
        _madeMs += ms;
        if (ms > _slowestMs)
        {
            _slowestMs = ms;
            _slowestName = _oneName;
        }
    }

    internal static int Bytes(RenderTextureFormat format)
    {
        switch (format)
        {
            case RenderTextureFormat.ARGBFloat: return 16;
            case RenderTextureFormat.ARGBHalf: case RenderTextureFormat.RGFloat: return 8;
            case RenderTextureFormat.RHalf: case RenderTextureFormat.R8: return 2;
            default: return 4;
        }
    }

    // the thermal picture worked out this frame with nothing left to make
    internal static void Rendered()
    {
        if (_lastMade != Time.frameCount)
            _clean = Time.frameCount;
        if (!_reported && TraceAt >= 0 && TraceAt < Traced)
            _traceState[TraceAt] = _clean == Time.frameCount ? 'r' : 'm';
    }

    // waiting for the eyepieces' rectangle before anything is sized
    internal static void Waiting()
    {
        _waited++;
        _shownSince = -1f;
        if (!_reported && TraceAt >= 0 && TraceAt < Traced)
            _traceState[TraceAt] = 'w';
    }

    // everything there this frame: the thermal picture may be shown
    internal static bool Ready => _clean == Time.frameCount;

    // how far it has faded in (0 on the first ready frame: it runs once unseen)
    internal static float Fade
    {
        get
        {
            if (!Ready)
            {
                _shownSince = -1f;
                return 0f;
            }
            if (_shownSince < 0f)
            {
                _shownSince = Time.unscaledTime;
                Mark('S');
                if (_readyAfter < 0f && !_reported)
                    _readyAfter = Time.unscaledTime - _flipAt;
            }
            return Mathf.SmoothStep(0f, 1f, (Time.unscaledTime - _shownSince) / FadeIn);
        }
    }

    // once a frame (the plugin's Update): the device coming down starts a count, logged a few seconds later
    internal static void Watch(bool active, string who)
    {
        int f = Time.frameCount;
        if (active && !_wasActive)
        {
            _flipAt = Time.unscaledTime;
            _flipFrame = f;
            _reported = false;
            _made = _framesMaking = _waited = 0;
            _madeBytes = 0;
            _madeMs = _slowestMs = 0;
            _slowestName = "";
            _readyAfter = -1f;
            _worstDelta = 0f;
            for (int i = 0; i < Traced; i++)
            {
                _traceMs[i] = 0f;
                _traceMade[i] = 0;
                _traceState[i] = '-';
                _traceMark[i] = ' ';
            }
        }
        _wasActive = active;
        if (_reported)
            return;
        // (this frame's delta is the last frame's length: from the frame after the flip on)
        if (f > _flipFrame && f - _flipFrame - 1 < Traced)
            _traceMs[f - _flipFrame - 1] = Time.unscaledDeltaTime * 1000f;
        if (f > _flipFrame && Time.unscaledDeltaTime > _worstDelta)
        {
            _worstDelta = Time.unscaledDeltaTime;
            _worstAt = SinceFlip;
            _worstFrame = f - _flipFrame;
        }
        if (SinceFlip < ReportAfter)
            return;
        _reported = true;
        EnvgFusionPlugin.Log?.LogInfo(who + " flip-down: " + _made + " textures made (" + (_madeBytes >> 20) + " MB) over " + _framesMaking + " frames, "
            + _madeMs.ToString("F1") + " ms making them (the slowest " + _slowestMs.ToString("F1") + " ms, " + _slowestName + "); "
            + _waited + " frames waited for the eyepieces; thermal shown " + (_readyAfter >= 0f ? _readyAfter.ToString("F2") + " s" : "not yet") + " after it; "
            + "the slowest frame in the " + ReportAfter.ToString("F0") + " s after it " + (_worstDelta * 1000f).ToString("F1") + " ms (frame " + _worstFrame + ", at " + _worstAt.ToString("F2") + " s)");
        var frames = new System.Text.StringBuilder(who + " flip-down, frame by frame (ms, textures made, w waiting / m making / r ready):");
        // (the frames spent waiting written as one span, with their slowest)
        int w0 = -1;
        float wMax = 0f;
        for (int i = 0; i <= Traced; i++)
        {
            bool plain = i < Traced && _traceState[i] == 'w' && _traceMade[i] == 0 && _traceMark[i] == ' ';
            if (plain)
            {
                if (w0 < 0) { w0 = i; wMax = 0f; }
                wMax = Mathf.Max(wMax, _traceMs[i]);
                continue;
            }
            if (w0 >= 0)
            {
                frames.Append(' ').Append(w0).Append('-').Append(i - 1).Append(":w<=").Append(wMax.ToString("F0"));
                w0 = -1;
            }
            if (i < Traced)
                frames.Append(' ').Append(i).Append(':').Append(_traceMs[i].ToString("F0")).Append(_traceMade[i] > 0 ? "+" + _traceMade[i] : "").Append(_traceState[i])
                    .Append(_traceMark[i] != ' ' ? _traceMark[i].ToString() : "");
        }
        EnvgFusionPlugin.Log?.LogInfo(frames.ToString());
    }
}
