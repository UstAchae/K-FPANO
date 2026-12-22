namespace EnvgFusion;

// Read by BepInEx's Configuration Manager (by name) to order settings and fold some under "Advanced settings".
#pragma warning disable 0649
internal sealed class ConfigurationManagerAttributes
{
    public bool? IsAdvanced;
    public int? Order;
    public string DispName;      // the name shown in place of the key
    public string Category;      // the group shown in place of the section
    public string Description;   // the description shown
    public System.Action<BepInEx.Configuration.ConfigEntryBase> CustomDrawer;   // draws the value itself
}
#pragma warning restore 0649
