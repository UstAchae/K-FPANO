using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Servers;

namespace UstAchae.Fpano;

// RAILINK rails from before 0.2.119, when their lights were items of their own: once the profiles are loaded, every one
// gets the lights it misses, and a light in the other one's place becomes the one that belongs there. Loose lights stay.
[Injectable(InjectionType.Transient, TypePriority = OnLoadOrder.PostLoad + 50000)]
public class BuiltInLights(ISptLogger<BuiltInLights> logger, SaveServer saveServer) : IOnLoad
{
    public Task OnLoadAsync(CancellationToken cancellationToken)
    {
        int added = 0, changed = 0;
        foreach (var profile in saveServer.GetProfiles().Values)
        {
            var lists = new List<List<Item>?> { profile.CharacterData?.PmcData?.Inventory?.Items, profile.CharacterData?.ScavData?.Inventory?.Items };
            lists.AddRange((profile.DialogueRecords?.Values ?? Enumerable.Empty<SPTarkov.Server.Core.Models.Eft.Profile.Dialogue>()).SelectMany(d => d.Messages ?? []).Select(m => m.Items?.Data));
            lists.AddRange((profile.InsuranceList ?? []).Select(i => i.Items));
            lists.AddRange((profile.UserBuildData?.EquipmentBuilds ?? []).Select(b => (List<Item>?)b.Items));
            foreach (var items in lists)
            {
                if (items is null) continue;
                foreach (var rails in items.Where(i => FpanoMod.BuiltIn.ContainsKey(i.Template)).ToList())
                    foreach (var (slot, light) in FpanoMod.BuiltIn[rails.Template])
                    {
                        var there = items.FirstOrDefault(i => i.SlotId == slot && i.ParentId == rails.Id.ToString());
                        if (there is null)
                        {
                            items.Add(new Item { Id = new MongoId(), Template = light, ParentId = rails.Id.ToString(), SlotId = slot });
                            added++;
                        }
                        else if (there.Template != light) { there.Template = light; changed++; }
                    }
            }
        }
        if (added + changed > 0) logger.Success($"F-PANO: lights built into the profiles' RAILINK rails: {added} added, {changed} changed places");
        return Task.CompletedTask;
    }
}
