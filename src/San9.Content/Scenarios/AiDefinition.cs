using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace San9.Content.Scenarios;

public enum AiMode { General, Domestic, TargetForce, TargetSettlement, NoFrontier, MilitaryPreparation }
public enum AiWork
{
    Patrol, Commerce, Cultivation, Repair, Recruit, Train, Attack, CreateCorps, Adviser, Offices,
    Reward, GrantTreasure, ConfiscateTreasure, MoveOfficers, Search, RecruitLocal, RecruitEnemy,
    FalseReport, Confuse, Encourage, Reinforce, Alienate, Burn, Seize, Gossip,
    Gift, RequestAttack, ReturnPrisoner, Surrender, Transport, DisposePrisoner, Retreat, Deploy,
    FulfillRequest, Trade, Residual,
}

public sealed record AiWorkRule(int OpeningWaitDays, int PeriodDays, int MaximumAttempts,
    bool AllowsBarbarians, bool AllowsChildCorps, int MaximumGeometricDays = 255);

/// <summary>Authored policy, independent of executable offsets and source object slots.</summary>
public sealed record AiDefinition
{
    [JsonRequired] public MilitaryAiDefinition Military { get; init; } = new();
    [JsonRequired] public ImmutableDictionary<int, int> DiplomacyFacilityPriorities { get; init; } = ImmutableDictionary<int, int>.Empty;
    [JsonRequired] public bool Advanced { get; init; } = true;
    [JsonRequired] public bool RecruitmentEnabled { get; init; } = true;
    [JsonRequired] public ImmutableDictionary<int, int> FamilyRankBonuses { get; init; } = ImmutableDictionary<int, int>.Empty;
    [JsonRequired] public ImmutableArray<int> PreferredStrategyRulerIds { get; init; } = [];
    [JsonRequired] public ImmutableDictionary<AiWork, AiWorkRule> WorkRules { get; init; } = DefaultRules;
    [JsonRequired] public ImmutableDictionary<AiMode, ImmutableArray<AiWork>> SecondaryBatches { get; init; } = DefaultBatches;


    public void ValidateStructure()
    {
        if (DiplomacyFacilityPriorities is null || DiplomacyFacilityPriorities.Any(p => p.Key < 0 || p.Value < 0) || FamilyRankBonuses is null || FamilyRankBonuses.Any(p => p.Key < 0 || p.Value < 0) ||
            PreferredStrategyRulerIds.IsDefault || PreferredStrategyRulerIds.Distinct().Count() != PreferredStrategyRulerIds.Length ||
            PreferredStrategyRulerIds.Any(id => id < 0) || WorkRules is null || SecondaryBatches is null ||
            DefaultRules.Keys.Any(w => !WorkRules.ContainsKey(w)) || WorkRules.Any(p => !Enum.IsDefined(p.Key) || p.Value is null ||
                p.Value.OpeningWaitDays < 0 || p.Value.PeriodDays < 0 || p.Value.MaximumAttempts < 1 || p.Value.MaximumGeometricDays < 0) ||
            Enum.GetValues<AiMode>().Any(m => !SecondaryBatches.ContainsKey(m)) ||
            SecondaryBatches.Any(p => !Enum.IsDefined(p.Key) || p.Value.IsDefault || p.Value.Any(w => !Enum.IsDefined(w))))
            throw new InvalidDataException("Invalid AI policy.");
    }

    public void Validate(IReadOnlySet<int> people, San9.Core.Domain.MilitaryDefinition? military)
    {
        ValidateStructure();
        if (PreferredStrategyRulerIds.Any(id => !people.Contains(id)))
            throw new InvalidDataException("Unknown AI ruler reference.");
        var facilities = military?.Facilities.Select(f => f.Id).ToHashSet() ?? [];
        if (DiplomacyFacilityPriorities.Keys.Any(id => !facilities.Contains(id)))
            throw new InvalidDataException("Unknown AI diplomacy facility reference.");
    }

    private static ImmutableDictionary<AiWork, AiWorkRule> DefaultRules { get; } = new Dictionary<AiWork, AiWorkRule>
    {
        [AiWork.Patrol] = new(0, 0, 255, false, true),
        [AiWork.Commerce] = new(0, 0, 255, false, true),
        [AiWork.Cultivation] = new(0, 0, 255, false, true),
        [AiWork.Repair] = new(0, 0, 255, true, true),
        [AiWork.Recruit] = new(60, 0, 255, true, true),
        [AiWork.Train] = new(0, 0, 255, true, true),
        [AiWork.Trade] = new(60, 0, 1, false, true),
        [AiWork.CreateCorps] = new(120, 90, 1, false, false),
        [AiWork.Adviser] = new(40, 30, 1, false, false),
        [AiWork.Offices] = new(120, 30, 1, false, false),
        [AiWork.Reward] = new(90, 30, 1, false, false),
        [AiWork.GrantTreasure] = new(120, 30, 1, false, false),
        [AiWork.ConfiscateTreasure] = new(120, 30, 1, false, false),
        [AiWork.MoveOfficers] = new(60, 0, 255, false, true),
        [AiWork.Search] = new(40, 0, 3, false, true),
        [AiWork.RecruitLocal] = new(90, 20, 3, false, true),
        [AiWork.RecruitEnemy] = new(90, 20, 3, false, true),
        [AiWork.DisposePrisoner] = new(150, 45, 2, false, false),
        [AiWork.Residual] = new(0, 0, 255, true, true),
        [AiWork.Attack] = new(120, 0, 255, true, true),
        [AiWork.Retreat] = new(0, 0, 5, true, true),
        [AiWork.Deploy] = new(0, 0, 255, true, true),
        [AiWork.Transport] = new(90, 20, 3, false, true),
        [AiWork.FalseReport] = new(0, 0, 3, false, true, 20),
        [AiWork.Confuse] = new(0, 0, 3, false, true, 30),
        [AiWork.Encourage] = new(100, 0, 3, false, true, 20),
        [AiWork.Reinforce] = new(100, 0, 3, false, true, 20),
        [AiWork.Alienate] = new(90, 20, 3, false, true, 255),
        [AiWork.Burn] = new(90, 20, 3, false, true, 30),
        [AiWork.Seize] = new(90, 20, 3, false, true, 30),
        [AiWork.Gossip] = new(120, 20, 3, false, true, 30),
        [AiWork.Gift] = new(180, 30, 1, true, false, 255),
        [AiWork.RequestAttack] = new(120, 30, 1, false, false, 30),
        [AiWork.ReturnPrisoner] = new(150, 30, 1, false, false, 255),
        [AiWork.Surrender] = new(180, 30, 1, false, false, 255),
        [AiWork.FulfillRequest] = new(10, 0, 255, false, true),
    }.ToImmutableDictionary();

    private static ImmutableDictionary<AiMode, ImmutableArray<AiWork>> DefaultBatches { get; } =
        new Dictionary<AiMode, ImmutableArray<AiWork>>
        {
            [AiMode.General] = [AiWork.Attack, AiWork.FulfillRequest, AiWork.Confuse, AiWork.FalseReport, AiWork.Reinforce, AiWork.Encourage, AiWork.Transport, AiWork.Recruit, AiWork.Train, AiWork.RecruitEnemy, AiWork.Commerce, AiWork.Cultivation, AiWork.Patrol, AiWork.Repair, AiWork.Search, AiWork.Alienate, AiWork.Burn, AiWork.Seize, AiWork.Gossip],
            [AiMode.Domestic] = [AiWork.Confuse, AiWork.FalseReport, AiWork.Reinforce, AiWork.Encourage, AiWork.Transport, AiWork.Train, AiWork.Commerce, AiWork.Cultivation, AiWork.Patrol, AiWork.Repair, AiWork.Seize, AiWork.Search],
            [AiMode.TargetForce] = [AiWork.Attack, AiWork.FulfillRequest, AiWork.Confuse, AiWork.FalseReport, AiWork.Reinforce, AiWork.Encourage, AiWork.Transport, AiWork.Recruit, AiWork.Train, AiWork.RecruitEnemy, AiWork.Commerce, AiWork.Cultivation, AiWork.Patrol, AiWork.Repair, AiWork.Burn, AiWork.Seize, AiWork.Alienate, AiWork.Gossip, AiWork.Search],
            [AiMode.TargetSettlement] = [AiWork.Attack, AiWork.FulfillRequest, AiWork.Confuse, AiWork.FalseReport, AiWork.Reinforce, AiWork.Encourage, AiWork.Transport, AiWork.Recruit, AiWork.Train, AiWork.RecruitEnemy, AiWork.Commerce, AiWork.Cultivation, AiWork.Patrol, AiWork.Repair, AiWork.Burn, AiWork.Seize, AiWork.Alienate, AiWork.Gossip, AiWork.Search],
            [AiMode.NoFrontier] = [AiWork.FulfillRequest, AiWork.Confuse, AiWork.FalseReport, AiWork.Reinforce, AiWork.Encourage, AiWork.Transport, AiWork.Recruit, AiWork.Train, AiWork.RecruitEnemy, AiWork.Commerce, AiWork.Cultivation, AiWork.Patrol, AiWork.Repair, AiWork.Search, AiWork.Seize],
            [AiMode.MilitaryPreparation] = [AiWork.Confuse, AiWork.FalseReport, AiWork.Reinforce, AiWork.Encourage, AiWork.Transport, AiWork.Recruit, AiWork.Train, AiWork.Repair, AiWork.Commerce, AiWork.Cultivation, AiWork.Patrol, AiWork.Search, AiWork.Seize],
        }.ToImmutableDictionary();

    public static AiDefinition Default { get; } = new();
}
