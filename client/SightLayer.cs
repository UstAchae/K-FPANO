using System.Collections.Generic;
using EFT.CameraControl;
using UnityEngine;
using UnityEngine.Rendering;

namespace EnvgFusion;

// The sights on the gun in the hands, drawn a step later than the rest of the frame: after the thermal picture has taken
// its copies of the surfaces, so the thermal picture has what stands behind them (the user's, 2026-12-19: "改成热像里也能看到瞄具后面").
// Nothing is drawn twice and the game's own picture is the same: the same material pass into the same buffers, at the end
// of the G-buffer step, before the game's decals, its reflections and its lights; shadows, motion and depth as ever.
// Each material is a copy of the game's with its G-buffer pass left out while the main camera draws (the game's own one
// may be on another player's gun as well); the game's own are put back when the goggles are off.
internal static class SightLayer
{
    private sealed class Part
    {
        public Renderer Renderer = null!;
        public Material?[] Game = null!;    // as the game had them
        public Material?[] Own = null!;     // ours (null: left as it is)
        public int[] Pass = null!;
        public bool[] Solid = null!;        // drawn with the opaque scene, by whichever pass: in the frame's depth
        public bool Late;
    }

    private static readonly List<Part> _parts = new List<Part>();
    private static readonly List<Material> _now = new List<Material>();
    private static readonly ShaderTagId LightMode = new ShaderTagId("LightMode");
    private static readonly int[] ShA = { Shader.PropertyToID("unity_SHAr"), Shader.PropertyToID("unity_SHAg"), Shader.PropertyToID("unity_SHAb") };
    private static readonly int[] ShB = { Shader.PropertyToID("unity_SHBr"), Shader.PropertyToID("unity_SHBg"), Shader.PropertyToID("unity_SHBb") };
    private static readonly int ShC = Shader.PropertyToID("unity_SHC");

    internal static int Count => _parts.Count;

    // ---- which they are: the sights the game aims the gun in the hands through (its own list; irons have no model of
    // their own in it), each with the mounts it stands on as far as they are fitted in a sight's slot; what is fitted
    // into any other slot of theirs is left. Collected when the list changes ----
    internal static System.Action<string>? Note;
    private static readonly List<ScopePrefabCache> _sights = new List<ScopePrefabCache>(), _listed = new List<ScopePrefabCache>();
    private static readonly List<Renderer> _found = new List<Renderer>();
    private static readonly List<LODGroup> _lods = new List<LODGroup>();
    private static readonly List<OpticSight> _optics = new List<OpticSight>();
    private static readonly HashSet<Renderer> _skip = new HashSet<Renderer>();
    private static readonly HashSet<string> _noted = new HashSet<string>();
    private static bool _again;
    private static int _tries;

    private static bool IsSlot(Transform t) => t.name.StartsWith("mod_", System.StringComparison.OrdinalIgnoreCase) && !t.name.StartsWith("mod_aim", System.StringComparison.OrdinalIgnoreCase);
    private static bool IsSightSlot(Transform t) => t.name.StartsWith("mod_scope", System.StringComparison.OrdinalIgnoreCase);

    // at the start of the main camera's frame: how many of their parts are drawn late in it
    internal static int Frame(EFT.Player? player)
    {
        _listed.Clear();
        var aims = player?.ProceduralWeaponAnimation?.ScopeAimTransforms;
        if (aims != null)
            foreach (var aim in aims)
                if (aim?.ScopePrefabCache != null && !_listed.Contains(aim.ScopePrefabCache))
                    _listed.Add(aim.ScopePrefabCache);
        bool same = _listed.Count == _sights.Count;
        for (int i = 0; same && i < _listed.Count; i++)
            same = _listed[i] == _sights[i];
        if (!same)
            _tries = 0;
        if (!same || (_again && _tries < 10))
        {
            // (a part whose materials something else keeps changing is left to the game after a few times)
            _tries++;
            Drop();
            _sights.AddRange(_listed);
            foreach (ScopePrefabCache sight in _sights)
                Collect(sight.transform);
        }
        _again = !Begin(out int late);
        return late;
    }

    private static void Collect(Transform sight)
    {
        Transform root = sight;
        for (int k = 0; k < 24 && root.parent != null; k++)
        {
            if (IsSlot(root.parent))
            {
                // fitted in a sight's slot of a mount that is itself in a sight's slot: the mount too
                Transform? up = IsSightSlot(root.parent) ? root.parent.parent : null;
                while (up != null && up.parent != null && !IsSlot(up.parent))
                    up = up.parent;
                if (up == null || up.parent == null || !IsSightSlot(up.parent))
                    break;
                root = up;
                continue;
            }
            root = root.parent;
        }
        if (root.parent == null)
            return;   // (not on a gun)
        _skip.Clear();
        root.GetComponentsInChildren(true, _lods);
        foreach (LODGroup g in _lods)
        {
            LOD[] lods = g.GetLODs();
            for (int l = 1; l < lods.Length; l++)
                foreach (Renderer r in lods[l].renderers)
                    if (r != null)
                        _skip.Add(r);
            if (lods.Length > 0)
                foreach (Renderer r in lods[0].renderers)
                    if (r != null)
                        _skip.Remove(r);
        }
        // (the lens the game aims through stays: it shows the scope's own picture, and covers the thermal one)
        root.GetComponentsInChildren(true, _optics);
        foreach (OpticSight optic in _optics)
            if (optic.LensRenderer != null)
                _skip.Add(optic.LensRenderer);
        root.GetComponentsInChildren(true, _found);
        int taken = 0, left = 0;
        foreach (Renderer r in _found)
        {
            if (r is not MeshRenderer || _skip.Contains(r))
                continue;
            bool other = false;
            for (Transform? t = r.transform; t != null && t != root && !other; t = t.parent)
                other = IsSlot(t) && !IsSightSlot(t);
            if (other)
                continue;
            if (Take(r)) taken++; else left++;
        }
        _found.Clear(); _lods.Clear(); _optics.Clear(); _skip.Clear();
        if (_noted.Add(root.name))
            Note?.Invoke("the thermal picture looks past the sight " + root.name + " (in " + root.parent.name + "): " + taken + " part(s) drawn after its copies, " + left + " left as they are");
    }

    internal static bool Take(Renderer r)
    {
        foreach (Part known in _parts)
            if (known.Renderer == r)
                return false;
        Material?[] game = r.sharedMaterials;
        var part = new Part { Renderer = r, Game = game, Own = new Material?[game.Length], Pass = new int[game.Length], Solid = new bool[game.Length] };
        bool any = false;
        for (int i = 0; i < game.Length; i++)
        {
            Material? m = game[i];
            if (m == null || m.renderQueue > 2500)
                continue;
            part.Solid[i] = true;
            int pass = -1;
            for (int p = 0; p < m.passCount && pass < 0; p++)
                if (string.Equals(m.shader.FindPassTagValue(p, LightMode).name, "Deferred", System.StringComparison.OrdinalIgnoreCase))
                    pass = p;
            if (pass < 0 || !m.GetShaderPassEnabled("Deferred"))
                continue;
            part.Own[i] = new Material(m) { name = m.name, hideFlags = HideFlags.DontSave };
            part.Pass[i] = pass;
            any = true;
        }
        if (!any)
            return false;
        Put(part, part.Own);
        _parts.Add(part);
        return true;
    }

    // ours where there is one, the game's elsewhere
    private static void Put(Part part, Material?[]? own)
    {
        part.Renderer.GetSharedMaterials(_now);
        if (_now.Count != part.Game.Length)
            return;
        var set = new Material?[part.Game.Length];
        for (int i = 0; i < set.Length; i++)
        {
            // (one the game has changed meanwhile stays)
            Material? from = own != null ? part.Game[i] : part.Own[i], to = own != null ? part.Own[i] : part.Game[i];
            set[i] = to != null && from != null && _now[i] == from ? to : _now[i];
        }
        part.Renderer.sharedMaterials = set;
    }

    internal static void Drop()
    {
        foreach (Part part in _parts)
            Drop(part);
        _parts.Clear();
        _sights.Clear();
        _again = false;
    }

    private static void Drop(Part part)
    {
        if (part.Renderer != null)
            Put(part, null);
        foreach (Material? m in part.Own)
            if (m != null)
                Object.Destroy(m);
    }

    // the main camera's frame begins (its culling done): which of them are in it. False: the game changed one's
    // materials or one is gone, they are to be collected again.
    internal static bool Begin(out int late)
    {
        bool whole = true;
        late = 0;
        for (int p = _parts.Count - 1; p >= 0; p--)
        {
            Part part = _parts[p];
            bool same = part.Renderer != null;
            if (same)
            {
                part.Renderer!.GetSharedMaterials(_now);
                same = _now.Count == part.Own.Length;
                for (int i = 0; same && i < _now.Count; i++)
                    same = part.Own[i] == null || _now[i] == part.Own[i];
            }
            if (!same)
            {
                Drop(part);
                _parts.RemoveAt(p);
                whole = false;
                continue;
            }
            Renderer r = part.Renderer!;
            part.Late = r.enabled && !r.forceRenderingOff && r.gameObject.activeInHierarchy && r.isVisible;
            if (!part.Late)
                continue;
            late++;
            foreach (Material? m in part.Own)
                m?.SetShaderPassEnabled("Deferred", false);
        }
        return whole;
    }

    // the main camera is done: any other camera draws them as the game does
    internal static void End()
    {
        foreach (Part part in _parts)
            if (part.Late)
                foreach (Material? m in part.Own)
                    if (m != null)
                        m.SetShaderPassEnabled("Deferred", true);
    }

    // into the G-buffer, with what the engine gives a renderer there itself: the light probes' light where it stands,
    // and the mark in the stencil that the lights go by
    internal static void Draw(CommandBuffer cb, Material material, int markPass)
    {
        cb.SetRenderTarget(GBuffer, BuiltinRenderTextureType.CameraTarget);
        foreach (Part part in _parts)
        {
            if (!part.Late)
                continue;
            Renderer r = part.Renderer;
            LightProbes.GetInterpolatedProbe(r.probeAnchor != null ? r.probeAnchor.position : r.bounds.center, r, out SphericalHarmonicsL2 sh);
            for (int c = 0; c < 3; c++)
            {
                cb.SetGlobalVector(ShA[c], new Vector4(sh[c, 3], sh[c, 1], sh[c, 2], sh[c, 0] - sh[c, 6]));
                cb.SetGlobalVector(ShB[c], new Vector4(sh[c, 4], sh[c, 5], sh[c, 6] * 3f, sh[c, 7]));
            }
            cb.SetGlobalVector(ShC, new Vector4(sh[0, 8], sh[1, 8], sh[2, 8], 1f));
            cb.EnableShaderKeyword("LIGHTPROBE_SH");
            for (int i = 0; i < part.Own.Length; i++)
                if (part.Own[i] != null)
                    cb.DrawRenderer(r, part.Own[i], i, part.Pass[i]);
            cb.DisableShaderKeyword("LIGHTPROBE_SH");
            for (int i = 0; i < part.Own.Length; i++)
                if (part.Own[i] != null)
                    cb.DrawRenderer(r, material, i, markPass);
        }
    }

    private static readonly RenderTargetIdentifier[] GBuffer = { BuiltinRenderTextureType.GBuffer0, BuiltinRenderTextureType.GBuffer1, BuiltinRenderTextureType.GBuffer2, BuiltinRenderTextureType.CameraTarget };

    // their shape alone
    internal static void DrawShape(CommandBuffer cb, Material material, int pass)
    {
        foreach (Part part in _parts)
            if (part.Late)
                for (int i = 0; i < part.Solid.Length; i++)
                    if (part.Solid[i])
                        cb.DrawRenderer(part.Renderer, material, i, pass);
    }
}
