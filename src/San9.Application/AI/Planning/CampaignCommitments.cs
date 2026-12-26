using System.Collections.Immutable;
using San9.Application.AI.Strategy;
using San9.Core.Domain;

namespace San9.Application.AI.Planning;

// A rendezvous is the only campaign commitment that survives a work item.
// Use current garrisons, never a cached balance from before a command.
internal readonly struct CampaignCommitments
{
    private readonly Dictionary<int, long>? soldiers;
    private readonly HashSet<int>? officers;

    internal CampaignCommitments(ImmutableArray<Campaign> campaigns, int corpsId)
    {
        foreach (var campaign in campaigns)
        {
            if (campaign.CorpsId != corpsId || campaign.Pending.IsEmpty) continue;
            soldiers ??= [];
            officers ??= [];
            foreach (var part in campaign.Pending)
            {
                soldiers[part.HomeId] = soldiers.GetValueOrDefault(part.HomeId) + part.Soldiers;
                officers.UnionWith(part.OfficerIds);
            }
            foreach (var reserve in campaign.Reserves)
            {
                soldiers[reserve.HomeId] = soldiers.GetValueOrDefault(reserve.HomeId) + reserve.Soldiers;
                officers.Add(reserve.CommanderId);
            }
        }
    }

    internal long Available(SettlementState home) => home.Soldiers - (soldiers?.GetValueOrDefault(home.Id) ?? 0);
    internal bool HasOfficers => officers is not null;
    internal bool Free(OfficerState officer) => officers?.Contains(officer.Id) != true;
}
