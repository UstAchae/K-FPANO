using System.Collections.Generic;
using EFT.CameraControl;
using UnityEngine;
using UnityEngine.Rendering;

namespace EnvgFusion;

// The thermal picture sees through the glass of the red dots and holographic sights on the gun in the hands, and only
// through the glass: the housing hides what is behind it (the user's, 2026-12-19: "瞄具要改成只有玻璃里面能看到后面").
// That is the outline's; in the full heat (white hot, black hot) the glass blocks, as a magnified scope's lens does (the
// user's, 2026-12-20: "给我改成挡住"): DrawWindows.
// Aiming through a magnified scope in the outline, its lens shows the outlines of what is behind it, not magnified (the
// user's, 2026-12-20: "正常显示后面的轮廓，但是不放大轮廓"): then the sights are drawn late whole, and the plugin lays
// their housing back over the copies everywhere but in the lens. With them whatever of the gun stands ahead of that lens (a
// clip-on sight, its riser, a front sight): the scope hides it, and its rings and screws were drawn in the lens (the
// user's, 2026-12-21: "热轮廓模式画出了夹式瞄具内幕的线条，而且还是被白光瞄具挡住的前提下").
// Most windows are drawn after the opaque scene and are not in its copies at all. Some are drawn with it (the EOTech's
// back lens): those are drawn a step later, after the thermal picture has taken its copies.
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
        public bool Scope;                  // a housing drawn late for a magnified scope's lens
    }

    private static readonly List<Part> _parts = new List<Part>();
    private static readonly List<Material> _now = new List<Material>();
    private static readonly ShaderTagId LightMode = new ShaderTagId("LightMode");
    private static readonly int[] ShA = { Shader.PropertyToID("unity_SHAr"), Shader.PropertyToID("unity_SHAg"), Shader.PropertyToID("unity_SHAb") };
    private static readonly int[] ShB = { Shader.PropertyToID("unity_SHBr"), Shader.PropertyToID("unity_SHBg"), Shader.PropertyToID("unity_SHBb") };
    private static readonly int ShC = Shader.PropertyToID("unity_SHC");

    internal static int Count => _parts.Count;

    // ---- which they are: the glass faces of the sights the game aims the gun in the hands through (its own list),
    // each sight's own model only. A magnified scope is left as it is: its lens shows its own picture. Collected when
    // the list changes ----
    internal static System.Action<string>? Note;
    private static readonly List<ScopePrefabCache> _sights = new List<ScopePrefabCache>(), _listed = new List<ScopePrefabCache>();
    private static readonly List<Renderer> _found = new List<Renderer>();
    private static readonly List<LODGroup> _lods = new List<LODGroup>();
    private static readonly List<OpticSight> _optics = new List<OpticSight>();
    private static readonly HashSet<Renderer> _skip = new HashSet<Renderer>();
    private static readonly HashSet<string> _noted = new HashSet<string>();
    // each sight's window: the mesh the game marks as its collimator's own (CollimatorSight), the one it draws black and
    // solid under its own thermal goggles; in the game's files as wide as the sight's window
    private static readonly List<Renderer> _windows = new List<Renderer>();
    private static readonly List<int> _windowFaces = new List<int>();
    private static bool _again;
    private static int _tries, _steady;
    private static bool _whole;
    private static Renderer? _lens;
    private const float AheadWithin = 0.06f;   // m from the line of the lens, beyond its own radius

    private static bool IsSlot(Transform t) => t.name.StartsWith("mod_", System.StringComparison.OrdinalIgnoreCase) && !t.name.StartsWith("mod_aim", System.StringComparison.OrdinalIgnoreCase);
    private static bool Named(string name) => name.IndexOf("linza", System.StringComparison.OrdinalIgnoreCase) >= 0 || name.IndexOf("lens", System.StringComparison.OrdinalIgnoreCase) >= 0;

    // at the start of the main camera's frame: how many of their parts are drawn late in it
    // (lens: of the magnified scope aimed through in the outline, then the housings as well)
    internal static int Frame(EFT.Player? player, Renderer? lens)
    {
        bool whole = lens != null;
        _listed.Clear();
        var aims = player?.ProceduralWeaponAnimation?.ScopeAimTransforms;
        if (aims != null)
            foreach (var aim in aims)
                if (aim?.ScopePrefabCache != null && !_listed.Contains(aim.ScopePrefabCache))
                    _listed.Add(aim.ScopePrefabCache);
        bool same = _listed.Count == _sights.Count;
        for (int i = 0; same && i < _listed.Count; i++)
            same = _listed[i] == _sights[i];
        if (whole != _whole || lens != _lens)
        {
            _whole = whole;
            _lens = lens;
            same = false;
        }
        if (!same)
            _tries = 0;
        if (!same || (_again && _tries < 10))
        {
            // (a part whose materials something else keeps changing is left to the game after a few times)
            _tries++;
            Drop();
            _sights.AddRange(_listed);
            foreach (ScopePrefabCache sight in _sights)
            {
                Collect(sight.transform);
                for (int i = 0; i < sight.ModesCount; i++)
                {
                    CollimatorSight? red = sight.GetScopeModeInfo(i).CollimatorSight;
                    Renderer? window = red == null ? null : red.CollimatorMeshRenderer != null ? red.CollimatorMeshRenderer : red.GetComponent<Renderer>();
                    if (window == null || _windows.Contains(window))
                        continue;
                    _windows.Add(window);
                    _windowFaces.Add(Mathf.Max(1, window.sharedMaterials.Length));
                    if (_noted.Add("window " + sight.name + i))
                        Note?.Invoke("the sight " + sight.name + ": its window " + window.name + " blocks the full thermal picture");
                }
            }
            if (lens != null)
                Ahead(lens, player?.ProceduralWeaponAnimation?.CurrentScope?.Bone);
        }
        _again = !Begin(out int late);
        _steady = _again ? 0 : _steady + 1;
        if (_steady > 60)
            _tries = 0;   // (changed once at every aim is not changed all the time)
        return late;
    }

    // what of the gun is in the lens's view: ahead of it, by the line from where the game puts the eye through its middle.
    // Taken generously: what is not in the lens is laid back as the housings are.
    private static void Ahead(Renderer lens, Transform? eye)
    {
        WeaponPrefab? gun = lens.GetComponentInParent<WeaponPrefab>();
        if (gun == null || eye == null)
            return;
        Bounds glass = lens.bounds;
        Vector3 middle = glass.center, along = (middle - eye.position).normalized;
        if (along == Vector3.zero)
            return;
        float within = Mathf.Min(glass.extents.x, Mathf.Min(glass.extents.y, glass.extents.z)) + glass.extents.magnitude * 0.6f + AheadWithin;
        Lods(gun.transform);
        gun.GetComponentsInChildren(false, _found);
        int taken = 0;
        foreach (Renderer r in _found)
        {
            if (r is not MeshRenderer || r == lens || _skip.Contains(r))
                continue;
            Bounds b = r.bounds;
            float far = Vector3.Dot(b.center - middle, along)
                + Mathf.Abs(along.x) * b.extents.x + Mathf.Abs(along.y) * b.extents.y + Mathf.Abs(along.z) * b.extents.z;
            if (far <= 0.005f)
                continue;
            Vector3 onLine = middle + along * Mathf.Max(0f, Vector3.Dot(b.center - middle, along));
            if ((b.ClosestPoint(onLine) - onLine).magnitude < within && Take(r, true))
                taken++;
        }
        _found.Clear(); _lods.Clear(); _skip.Clear();
        if (_noted.Add("ahead " + gun.name + taken))
            Note?.Invoke("aimed through a magnified scope in the outline: " + taken + " part(s) of the gun ahead of its lens left out of the lens");
    }

    // the parts of the models' lesser levels of detail, into _skip
    private static void Lods(Transform root)
    {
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
    }

    private static void Collect(Transform sight)
    {
        Transform root = sight;
        for (int k = 0; k < 24 && root.parent != null && !IsSlot(root.parent); k++)
            root = root.parent;
        if (root.parent == null)
            return;   // (not on a gun)
        root.GetComponentsInChildren(true, _optics);
        bool magnified = _optics.Count > 0;
        if (magnified && !_whole)
        {
            _optics.Clear();
            return;
        }
        Lods(root);
        // (the lens itself shows the scope's own picture: the game's)
        foreach (OpticSight optic in _optics)
            if (optic != null && optic.LensRenderer != null)
                _skip.Add(optic.LensRenderer);
        _optics.Clear();
        root.GetComponentsInChildren(true, _found);
        int taken = 0, housings = 0;
        foreach (Renderer r in _found)
        {
            if (r is not MeshRenderer || _skip.Contains(r))
                continue;
            bool other = false;
            for (Transform? t = r.transform; t != null && t != root && !other; t = t.parent)
                other = IsSlot(t);
            if (other)
                continue;
            if (!magnified && Take(r, false)) taken++;
            else if (_whole && Take(r, true)) housings++;
        }
        _found.Clear(); _lods.Clear(); _skip.Clear();
        if (_whole)
        {
            if (_noted.Add("whole " + root.name))
                Note?.Invoke("the sight " + root.name + ": aimed through a magnified scope in the outline, " + housings + " part(s) put after the thermal copies and laid back around the lens");
        }
        else if (_noted.Add(root.name))
            Note?.Invoke("the sight " + root.name + ": the thermal picture sees through its glass only; " + taken + " glass part(s) drawn with the opaque scene, put after its copies");
    }

    internal static bool Take(Renderer r, bool housing)
    {
        foreach (Part known in _parts)
            if (known.Renderer == r)
                return false;
        Material?[] game = r.sharedMaterials;
        var part = new Part { Renderer = r, Game = game, Own = new Material?[game.Length], Pass = new int[game.Length], Solid = new bool[game.Length], Scope = housing };
        bool any = false;
        for (int i = 0; i < game.Length; i++)
        {
            Material? m = game[i];
            if (m == null || m.renderQueue > 2500 || !(housing || Named(r.name) || Named(m.name)))
                continue;
            part.Solid[i] = true;   // (a glass face; of a housing, every face)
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
        _windows.Clear();
        _windowFaces.Clear();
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

    // the sights' glass as one solid surface, with the window glass: the window's own mesh (the game lays it on the frame
    // itself, its renderer is out of the cameras' scene: forceRenderingOff is no sign it is not shown), and the faces drawn
    // late. How many were drawn
    internal static int DrawWindows(CommandBuffer cb, Material material, int pass)
    {
        int drawn = 0;
        for (int w = 0; w < _windows.Count; w++)
        {
            Renderer r = _windows[w];
            if (r == null || !r.enabled || !r.gameObject.activeInHierarchy)
                continue;
            for (int i = 0; i < _windowFaces[w]; i++)
                cb.DrawRenderer(r, material, i, pass);
            drawn++;
        }
        DrawShape(cb, material, pass);
        return drawn;
    }

    // their shape alone
    internal static void DrawShape(CommandBuffer cb, Material material, int pass)
    {
        foreach (Part part in _parts)
            if (part.Late && !part.Scope)
                for (int i = 0; i < part.Solid.Length; i++)
                    if (part.Solid[i])
                        cb.DrawRenderer(part.Renderer, material, i, pass);
    }

    // the housings drawn late, their shape
    internal static void DrawHousings(CommandBuffer cb, Material material, int pass)
    {
        foreach (Part part in _parts)
            if (part.Late && part.Scope)
                for (int i = 0; i < part.Own.Length; i++)
                    if (part.Own[i] != null)
                        cb.DrawRenderer(part.Renderer, material, i, pass);
    }
}
