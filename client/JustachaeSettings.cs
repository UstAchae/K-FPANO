#nullable disable
using System.Collections.Generic;
using System.Reflection;
using BepInEx;
using BepInEx.Bootstrap;
using BepInEx.Configuration;

// Where this mod's settings are kept: with the trader Justachae's client plugin installed, in that one's config, so that
// everything he sells stands under one entry in the F12 window; without it, in this mod's own as before. A value saved in
// this mod's own config is taken over once, as long as the shared one has none. The same file in each of the item mods.
internal static class JustachaeSettings
{
    internal const string HostGuid = "com.ustachae.justachae.client";

    // Two of them could have a group of the same name: "<label> · <group>" in the shared config, when a label is set.
    internal static string Label = "";

    internal static ConfigEntry<T> Bind<T>(BaseUnityPlugin plugin, string section, string key, T defaultValue, string description)
        => Bind(plugin, section, key, defaultValue, new ConfigDescription(description));

    internal static ConfigEntry<T> Bind<T>(BaseUnityPlugin plugin, string section, string key, T defaultValue, ConfigDescription description)
    {
        PluginInfo host;
        ConfigFile shared = Chainloader.PluginInfos.TryGetValue(HostGuid, out host) && host.Instance != null ? host.Instance.Config : null;
        string sharedSection = Label.Length > 0 ? Label + " · " + section : section;
        description = Lang.Shown(description, shared == null ? section : sharedSection, key);   // in the game's language
        return shared == null ? plugin.Config.Bind(section, key, defaultValue, description)
            : BindInto(shared, plugin.Config, sharedSection, section, key, defaultValue, description);
    }

    internal static ConfigEntry<T> BindInto<T>(ConfigFile shared, ConfigFile own, string sharedSection, string section, string key, T defaultValue, ConfigDescription description)
    {
        string saved;
        bool has = Saved(shared, sharedSection, key, out saved);
        ConfigEntry<T> entry = shared.Bind(sharedSection, key, defaultValue, description);
        if (!has && Saved(own, section, key, out saved))
            entry.SetSerializedValue(saved);
        return entry;
    }

    // A value in the file, of a setting not bound yet.
    private static bool Saved(ConfigFile file, string section, string key, out string value)
    {
        value = null;
        PropertyInfo property = typeof(ConfigFile).GetProperty("OrphanedEntries", BindingFlags.Instance | BindingFlags.NonPublic);
        var orphans = property == null ? null : property.GetValue(file, null) as Dictionary<ConfigDefinition, string>;
        return orphans != null && orphans.TryGetValue(new ConfigDefinition(section, key), out value);
    }
}
