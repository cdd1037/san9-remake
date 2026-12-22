using System.Collections.Immutable;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application;

/// <summary>One scenario-owned compilation of authored definitions, shared by simulation and projections.</summary>
internal sealed class ScenarioRules
{
    private readonly SimulationRules _simulation;
    internal EconomyRulebook Economy { get; }
    internal PersonnelRulebook Personnel { get; }
    internal TreasureRulebook Treasures { get; }
    internal GovernanceRulebook Governance { get; }
    internal MilitaryRulebook? Military { get; }
    internal AI.Military.Navigation.MarchRanges? MarchRanges { get; }
    internal AI.Planning.BaseRoutes CampaignRoutes { get; } = new();
    internal PoliticalRulebook Politics { get; }
    internal OfficerAbilityRules Abilities { get; }

    internal ScenarioRules(ScenarioInitialState definition)
    {
        Economy = new EconomyRulebook(definition.Information.Offices.Select(o => new OfficeSalary(o.Id, o.Salary)).ToImmutableArray(),
            definition.DomesticPairs, definition.ImperialSealId)
        { FoodMarket = definition.FoodMarket, ImperialCourt = definition.ImperialCourt, RegionCityIds = definition.RegionCityIds.ToImmutableDictionary() };
        Personnel = new PersonnelRulebook(definition.Settlements.Select(s => new PersonPlace(s.Id, s.Position)).Concat(definition.UnbuiltPlaces), definition.RegionCityIds, definition.CityConnections, definition.CityProvinceIds, definition.TacticCourses, definition.SearchEvents)
        {
            Training = definition.Trainees is { } training
                ? new TraineeRules(training, definition.Military!.Tactics,
                    definition.OfficerCatalog.ToDictionary(p => p.Key, p => p.Value.Name),
                    definition.OfficerCatalog.Where(p => p.Value.PortraitKey is not null).ToDictionary(p => p.Key, p => p.Value.PortraitKey!))
                : null
        };
        Treasures = new TreasureRulebook(definition.Information.Treasures.Select(t => t.ToRule()));
        Governance = new GovernanceRulebook(definition.Information.Offices.Select(o => new GovernorOfficeRule(o.Id, o.CommandCapacity, o.GovernorPriority)
            { AbilityBonuses = o.AbilityBonuses, Salary = o.Salary, RequiredRankId = o.RequiredRankId }),
            definition.Information.Ranks.ToDictionary(r => r.Id, r => r.Precedence),
            definition.Information.Ranks.ToDictionary(r => r.Id, r => r.CommandCapacity));
        var roles = definition.AiPolicy.Military.Formations;
        Military = definition.Military is { } militaryDefinition ? new MilitaryRulebook(militaryDefinition)
        {
            RetreatFormation = roles.TryGetValue(AiFormationRole.March, out int march)
                ? new(march, roles.Where(p => p.Key is AiFormationRole.SiegeTower or AiFormationRole.Ram or AiFormationRole.Catapult)
                    .Select(p => p.Value).ToImmutableHashSet(), Treasures)
                : null
        } : null;
        if (Military is not null) MarchRanges = new(definition, Military);
        Politics = new PoliticalRulebook(definition.PoliticalEvents,
            definition.Information.Ranks.Select(r => r.ToRule()),
            definition.Information.CountryTitles.Select(t => t.Rule), definition.ProvinceCountryTitleIds);
        Abilities = new(Treasures, Governance, definition.OfficerGrowth);
        _simulation = new()
        {
            Economy = Economy, Personnel = Personnel, Treasures = Treasures, Governance = Governance, OfficerGrowth = definition.OfficerGrowth,
            Military = Military, Terminal = definition.Terminal, Politics = Politics,
            QiaoMarriage = definition.QiaoMarriage, SunMarriage = definition.SunMarriage,
            HanzhongKing = definition.HanzhongKing, FiveTigers = definition.FiveTigers,
            ExpeditionMemorial = definition.ExpeditionMemorial, ThreeVisits = definition.ThreeVisits,
            ChainedPlot = definition.ChainedPlot, RedCliffs = definition.RedCliffs,
            ShanyangGong = definition.ShanyangGong, Guandu = definition.Guandu
        };
    }

    internal SimulationEngine CreateEngine(WorldState world) => new(world, _simulation);
}
