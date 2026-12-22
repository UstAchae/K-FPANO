using BepInEx.Configuration;
using UnityEngine;

// The device's keys read as K-3PS-C reads the T-7's: the main key and the wanted modifiers (Ctrl, Shift, Alt), whatever
// else is held. BepInEx's own IsDown/IsPressed refuse while any other key is down, so walking (W held) blocked every
// mode change and knob: the user's report, 2026-12-22.
internal static class KeyCheck
{
    private static readonly KeyCode[][] Groups =
    {
        new[] { KeyCode.LeftControl, KeyCode.RightControl },
        new[] { KeyCode.LeftShift, KeyCode.RightShift },
        new[] { KeyCode.LeftAlt, KeyCode.RightAlt },
    };

    internal static bool Down(KeyboardShortcut key) => key.MainKey != KeyCode.None && Input.GetKeyDown(key.MainKey) && Modifiers(key);

    internal static bool Held(KeyboardShortcut key) => key.MainKey != KeyCode.None && Input.GetKey(key.MainKey) && Modifiers(key);

    private static bool Modifiers(KeyboardShortcut key)
    {
        foreach (KeyCode[] group in Groups)
        {
            bool wanted = false;
            foreach (KeyCode modifier in key.Modifiers)
                wanted |= modifier == group[0] || modifier == group[1];
            if (wanted != (Input.GetKey(group[0]) || Input.GetKey(group[1])))
                return false;
        }
        return true;
    }
}
