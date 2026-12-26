using System.Collections.Immutable;
using San9.Content.Scenarios;
using San9.Core.Domain;

namespace San9.Application.AI.Planning;

internal readonly record struct WorkWindow(AiWorkEnd? Denied, int Attempts = 0, bool PendingOnly = false)
{
    internal bool Open => Attempts > 0;
    internal bool CanStart => Open && !PendingOnly;
}

// Read the account after emergency defense, when the size of the garrison and
// the actual cost of the sortie are known. Neither branch repeats a work item.
internal static class CorpsSchedule
{
    private static readonly ImmutableArray<AiWork> Ordinary = [AiWork.Confuse, AiWork.FalseReport,
        AiWork.Reinforce, AiWork.Encourage, AiWork.Transport, AiWork.Recruit, AiWork.Train,
        AiWork.RecruitEnemy, AiWork.Commerce, AiWork.Cultivation, AiWork.Patrol, AiWork.Repair,
        AiWork.Search, AiWork.Alienate, AiWork.Burn, AiWork.Seize, AiWork.Gossip, AiWork.Residual];
    private static readonly ImmutableArray<AiWork> Root = [AiWork.Gift, AiWork.Surrender, AiWork.RecruitLocal,
        AiWork.ReturnPrisoner, AiWork.MoveOfficers, AiWork.Adviser, AiWork.ConfiscateTreasure,
        AiWork.DisposePrisoner, AiWork.GrantTreasure, AiWork.Reward, AiWork.RequestAttack];
    private static readonly ImmutableArray<AiWork> Child = [AiWork.RecruitLocal, AiWork.MoveOfficers];
    private static readonly ImmutableArray<AiWork> Barbarian = [AiWork.Retreat, AiWork.Deploy, AiWork.Attack,
        AiWork.FulfillRequest, AiWork.Train, AiWork.Recruit, AiWork.Repair, AiWork.Gift, AiWork.Residual];

    internal static IEnumerable<AiWork> Order(bool root, bool barbarian, Func<bool> needsTrade)
    {
        if (barbarian)
        {
            foreach (var work in Barbarian) yield return work;
            yield break;
        }
        if (root)
        {
            yield return AiWork.Offices;
            yield return AiWork.CreateCorps;
        }
        yield return AiWork.Retreat;
        yield return AiWork.Deploy;
        bool tradeFirst = needsTrade();
        if (tradeFirst) yield return AiWork.Trade;
        yield return AiWork.Attack;
        yield return AiWork.FulfillRequest;
        if (!tradeFirst) yield return AiWork.Trade;
        foreach (var work in root ? Root : Child) yield return work;
        foreach (var work in Ordinary) yield return work;
    }

    internal static bool Allows(CorpsState corps, AiWork work, bool domesticRecruitment) =>
        corps.Delegation is not DomesticDelegation || work switch
        {
            AiWork.Attack or AiWork.FulfillRequest or AiWork.RecruitEnemy or
                AiWork.Alienate or AiWork.Burn or AiWork.Seize or AiWork.Gossip or AiWork.RequestAttack => false,
            AiWork.Recruit => domesticRecruitment,
            _ => true
        };
}
