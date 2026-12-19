using San9.Core.Domain;

namespace San9.Core.Simulation;

internal static class TraineeTriggers
{
    internal static void OnUnitDefeated(WorldMutation world, UnitState defeated, BattleSource winner, PersonnelRulebook rules)
    {
        if (rules.Training is null || !world.Companion.TraineeDevelopmentEnabled) return;
        // Battle cleanup defers physical corps removal until reconciliation. Use the same survival test here.
        if (!world.Forces[defeated.OwnerId].IsEliminated && (defeated.CorpsId is not int id ||
            world.Corps.TryGetValue(id, out var corps) && (corps.IsRoot ||
                GovernanceMaintenance.CanSurvive(world, corps, GovernanceMaintenance.Members(world, corps))))) return;
        FromSource(world, winner, rules, 1);
    }

    internal static void OnCityCaptured(WorldMutation world, SettlementState previous, BattleSource winner, PersonnelRulebook rules)
    {
        if (previous.Kind == SettlementKind.City && previous.OwnerId is not null &&
            world.Settlements[previous.Id].OwnerId is not null)
            FromSource(world, winner, rules, 2);
    }

    internal static void OnOfficerCaptured(WorldMutation world, BattleSource captor, PersonnelRulebook rules) =>
        FromSource(world, captor, rules, 3);

    internal static void OnMartialTacticDoubled(WorldMutation world, BattleSource source, OfficerState actor,
        TacticRule tactic, PersonnelRulebook rules)
    {
        if (rules.Training is not { } training || !world.Companion.TraineeDevelopmentEnabled) return;
        int index = training.Catalog.Curriculum.IndexOf(tactic.Id);
        if (index is >= 0 and < 12) FromSource(world, source, rules, index + 4, actor);
    }

    private static OfficerState? Commander(WorldMutation world, BattleSource source, int owner)
    {
        int? leader = source.IsSettlement ? LeadershipMaintenance.Commander(world, source.Id)?.Id : world.Units[source.Id].CommanderId;
        if (leader is int id && world.Officers.TryGetValue(id, out var officer) && officer.IsServing && officer.OwnerId == owner)
            return officer;
        var members = source.IsSettlement ? world.ServingSettlementMembers(source.Id) : world.ServingUnitMembers(source.Id);
        return members.Where(p => p.OwnerId == owner).MinBy(p => p.Id);
    }

    private static void FromSource(WorldMutation world, BattleSource source, PersonnelRulebook rules, int trigger,
        OfficerState? actor = null)
    {
        if (!world.Companion.TraineeDevelopmentEnabled || rules.Training is not { } training || !source.IsCombatant(world)) return;
        int owner = source.Owner(world);
        if (!CorpsControl.IsPlayerRoot(world, owner, source.Corps(world)) ||
            world.Simulation.Trainees.TryGetValue(owner, out var existing) && existing.Stage != TraineeStage.Waiting ||
            world.Forces[owner].LeaderId is not int leader || !world.Officers.TryGetValue(leader, out var ruler)) return;
        actor ??= Commander(world, source, owner);
        if (actor is not { IsServing: true } || actor.OwnerId != owner) return;
        if (TraineeGeneration.Generate(world, training, owner, ruler, actor, trigger) is { } candidate)
            world.SetSimulation(world.Simulation with { Trainees = world.Simulation.Trainees.SetItem(owner, candidate) });
    }
}
