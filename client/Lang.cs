#nullable disable
using System;
using System.IO;
using System.Linq;
using BepInEx.Configuration;
using UnityEngine;
using EnvgFusion;

// The language of the F12 window and of this mod's messages: Chinese when the game is set to Chinese, English otherwise
// (read once at start from the game's own settings file). Settings keep their Chinese names in the config file: only
// what is shown changes, so saved values stay. The same file in ENVG-B, F-PANO and ECOTI but for the namespace above.
internal static partial class Lang
{
    internal static readonly bool Zh = ReadZh();

    private static bool ReadZh()
    {
        try
        {
            // SPT keeps the game's settings in its own folder (SPT_Runtime/user/sptSettings), not in the player's AppData:
            // the AppData file is the live game's, read only when SPT's is not there.
            string path = new[]
            {
                Path.Combine(BepInEx.Paths.GameRootPath, "SPT_Runtime", "user", "sptSettings", "Game.ini"),
                Path.Combine(BepInEx.Paths.GameRootPath, "user", "sptSettings", "Game.ini"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Battlestate Games", "Escape from Tarkov", "Settings", "Game.ini"),
            }.FirstOrDefault(File.Exists);
            if (path == null)
                return false;
            System.Text.RegularExpressions.Match m = System.Text.RegularExpressions.Regex.Match(File.ReadAllText(path), "\"Language\"\\s*:\\s*\"([^\"]*)\"");
            bool zh = m.Success && (m.Groups[1].Value.StartsWith("ch", StringComparison.OrdinalIgnoreCase) || m.Groups[1].Value.StartsWith("zh", StringComparison.OrdinalIgnoreCase));
            EnvgFusionPlugin.Log?.LogInfo("F12 language: " + (zh ? "Chinese" : "English") + " (the game's \"" + (m.Success ? m.Groups[1].Value : "?") + "\", " + path + ")");
            return zh;
        }
        catch { return false; }
    }

    // The text to show for a Chinese text: itself in Chinese, else its English (as it is when it has none).
    internal static string T(string zh)
    {
        if (zh == null || Zh) return zh ?? "";
        string en;
        if (En.TryGetValue(zh, out en)) return en;
        if (zh.Any(c => c >= '\u4e00' && c <= '\u9fff'))
            EnvgFusionPlugin.Log?.LogWarning("No English for: " + zh);
        return zh;
    }

    // A colon after a label: the full-width one in Chinese.
    private static GUIStyle _choice;

    internal static string Colon => Zh ? "：" : ": ";

    // The description a setting is bound with, given the name, group and description to show in English (and its list
    // of words as buttons that show their English, the stored values staying Chinese). Unchanged in Chinese.
    internal static ConfigDescription Shown(ConfigDescription description, string section, string key)
    {
        if (Zh) return description;
        object[] tags = description.Tags ?? new object[0];
        ConfigurationManagerAttributes attributes = tags.OfType<ConfigurationManagerAttributes>().FirstOrDefault();
        if (attributes == null)
        {
            attributes = new ConfigurationManagerAttributes();
            tags = tags.Concat(new object[] { attributes }).ToArray();
        }
        attributes.DispName = T(key);
        attributes.Category = string.Join(" · ", section.Split(new[] { " · " }, StringSplitOptions.None).Select(T).ToArray());
        attributes.Description = T(description.Description);
        if (attributes.CustomDrawer == null && description.AcceptableValues is AcceptableValueList<string> list)
        {
            object[] values = list.AcceptableValues.Cast<object>().ToArray();
            // At most two to a row, the words wrapped in the button: wider, they widened the whole F12 window (six ECOTI
            // modes in one row, the user's, 2026-12-22).
            attributes.CustomDrawer = entry =>
            {
                if (_choice == null) _choice = new GUIStyle(GUI.skin.button) { wordWrap = true };
                GUILayout.BeginVertical();
                for (int row = 0; row < values.Length; row += 2)
                {
                    GUILayout.BeginHorizontal();
                    for (int i = row; i < Math.Min(row + 2, values.Length); i++)
                    {
                        bool on = Equals(entry.BoxedValue, values[i]);
                        if (GUILayout.Toggle(on, T((string)values[i]), _choice, GUILayout.MinWidth(0f), GUILayout.ExpandWidth(true)) && !on)
                            entry.BoxedValue = values[i];
                    }
                    GUILayout.EndHorizontal();
                }
                GUILayout.EndVertical();
            };
        }
        return new ConfigDescription(description.Description, description.AcceptableValues, tags);
    }
}
