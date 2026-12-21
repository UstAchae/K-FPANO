using System.Text;
using Comfort.Common;
using EFT;
using EFT.CameraControl;
using EFT.InputSystem;
using EFT.InventoryLogic;
using HarmonyLib;
using UnityEngine;

namespace EnvgFusion;

// MEASURING (0.2.120, to be taken out once read): the user's head lights do nothing in the hideout and the strobes do
// not light in a raid. Each press of a light key writes what stands in its way, and 1.6 s later what the lights became.
internal static class FpanoLightLog
{
    private static readonly AccessTools.FieldRef<Player, System.Collections.Generic.IEnumerable<TacticalComboVisualController>> Controllers =
        AccessTools.FieldRefAccess<Player, System.Collections.Generic.IEnumerable<TacticalComboVisualController>>("_helmetLightControllers");
    private static int _left = 60;
    private static float _after = -1f;
    internal static int DomeDraws, IrDraws, IrInTubes;

    internal static void Patch(Harmony harmony)
    {
        var command = AccessTools.DeclaredMethod(typeof(HideoutPlayerOwner), "TranslateCommand");
        if (command != null)
            harmony.Patch(command, prefix: new HarmonyMethod(typeof(FpanoLightLog), nameof(HideoutCommand)));
    }

    private static void HideoutCommand(ECommand command)
    {
        if (command == ECommand.ToggleHeadLight || command == ECommand.SwitchHeadLight)
            Write("the hideout was given " + command);
    }

    internal static void Write(string text)
    {
        if (_left <= 0)
            return;
        _left--;
        EnvgFusionPlugin.Log?.LogInfo("LIGHT LOG " + text);
    }

    internal static void Update()
    {
        if (_left <= 0)
            return;
        bool h = Input.GetKeyUp(KeyCode.H), ctrl = Input.GetKey(KeyCode.LeftControl);
        bool arrow = ctrl && (Input.GetKeyDown(KeyCode.LeftArrow) || Input.GetKeyDown(KeyCode.RightArrow));
        bool after = _after > 0f && Time.time >= _after;
        if (!h && !arrow && !after)
            return;
        try
        {
            if (after)
                _after = -1f;
            Player? player = Singleton<GameWorld>.Instantiated ? Singleton<GameWorld>.Instance.MainPlayer : null;
            if (h || arrow)
            {
                _after = Time.time + 1.6f;
                DomeDraws = IrDraws = IrInTubes = 0;
            }
            Write((after ? "after" : (ctrl ? "Ctrl+" : "") + (h ? "H" : "arrow") + " pressed") + ": " + Describe(player));
        }
        catch (System.Exception e)
        {
            Write("failed: " + e.Message);
        }
    }

    private static string Describe(Player? player)
    {
        if (player == null)
            return "no main player, world " + (Singleton<GameWorld>.Instantiated ? Singleton<GameWorld>.Instance.GetType().Name : "none") + ", cursor " + Cursor.visible;
        var text = new StringBuilder();
        text.Append(Singleton<GameWorld>.Instance.GetType().Name).Append(", state ").Append(player.CurrentState.Name).Append(player.StateIsSuitableForHandInput ? " (free)" : " (HANDS NOT FREE)")
            .Append(", busy ").Append(FpanoLights.Busy(player)).Append(", cursor ").Append(Cursor.visible).Append(", view ").Append(player.PointOfView)
            .Append(", night vision ").Append(FpanoGlow.NightVisionOn()).Append(", clip-on keys ").Append(ClipOnLink.TakesModeArrows);
        var known = new System.Collections.Generic.HashSet<TacticalComboVisualController>(Controllers(player));
        var head = player.PlayerBones.Head.Original.GetComponentsInChildren<TacticalComboVisualController>(true);
        text.Append(", lights known ").Append(known.Count).Append(", on the head ").Append(head.Length);
        Camera? camera = CameraManager.Instance?.Camera;
        foreach (var c in head)
        {
            LightComponent? state = c.LightMod;
            Item? item = state?.Item;
            string id = item != null ? item.TemplateId.ToString() : "??";
            text.Append(" | ").Append(id.Substring(id.Length - 2)).Append(known.Contains(c) ? "" : " UNKNOWN").Append(c.gameObject.activeInHierarchy ? "" : " OFF IN SCENE")
                .Append(" on ").Append(state?.IsActive).Append(" mode ").Append(state?.SelectedMode).Append(" owner ").Append(item?.CurrentAddress?.Container?.ID);
            foreach (Light l in c.GetComponentsInChildren<Light>(false))
                text.Append(" [").Append(l.name).Append(l.isActiveAndEnabled ? " lit " : " not lit ").Append(l.intensity.ToString("0.00")).Append(" range ").Append(l.range.ToString("0.0"))
                    .Append(" mask ").Append(l.cullingMask.ToString("X")).Append(camera != null ? " at " + Vector3.Distance(camera.transform.position, l.transform.position).ToString("0.00") + " m" : "").Append(']');
            var strobe = c.GetComponentInChildren<FpanoStrobe>(true);
            if (strobe != null)
                text.Append(strobe.Describe(state));
        }
        text.Append(" | flashes drawn: dome ").Append(DomeDraws).Append(", infrared in the tubes ").Append(IrInTubes).Append(", infrared in the frame ").Append(IrDraws);
        return text.ToString();
    }
}
