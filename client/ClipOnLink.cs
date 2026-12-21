using System;
using System.Reflection;

namespace EnvgFusion;

// The clip-on sights' gain knob (Justachae's Clip-on Sight 0.2.3 on, found by name: neither mod needs the other) is on
// the same arrow keys. While the shooter aims through a night-vision clip-on the keys are its alone (the user's,
// 2026-12-21). Read through a delegate bound once, so nothing allocates.
internal static class ClipOnLink
{
    private static Func<bool>? _takesArrows;
    private static bool _bound;

    internal static bool TakesArrows
    {
        get
        {
            if (!_bound)
                Bind();
            return _takesArrows != null && _takesArrows();
        }
    }

    // On the first key check in a raid: every plugin is loaded by then.
    private static void Bind()
    {
        _bound = true;
        foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            if (assembly.GetName().Name != "UstAchae.ClipOnSight.Client")
                continue;
            MethodInfo? getter = assembly.GetType("UstAchae.PVS22.TubeGain", false)?.GetProperty("TakesArrows", BindingFlags.Public | BindingFlags.Static)?.GetGetMethod();
            if (getter != null)
                _takesArrows = (Func<bool>)Delegate.CreateDelegate(typeof(Func<bool>), getter);
            EnvgFusionPlugin.Log?.LogInfo($"clip-on sight found; the arrow keys are its own while aiming through it: {(getter != null ? "yes" : "no, its version is older")}");
            return;
        }
    }
}
