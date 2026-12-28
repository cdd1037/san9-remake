using System.Collections.Immutable;
using San9.Core.Domain;

namespace San9.Core.Simulation;

public sealed partial class SimulationEngine
{
    public ImmutableArray<GovernorOfficeRule> GetAvailableOffices(int forceId)
    {
        int? rank = Snapshot.Forces.Single(f => f.Id == forceId).RankId;
        return _rules.Governance.Offices.Values.Where(o => _rules.Governance.CanAppoint(rank, o))
            .OrderBy(o => o.OfficeId).ToImmutableArray();
    }

    public ImmutableArray<int> GetGrantCandidates(int rulerId, int recipientId) =>
        DiplomacyTreasures.Candidates(PreparationWorld().HeldTreasures(rulerId), _rules.Treasures, rulerId, recipientId);

    public TreasureRule? GetTreasureDefinition(int treasureId) => _rules.Treasures.Items.GetValueOrDefault(treasureId);

    /// <summary>Pure attribute projection, also usable by authoring tools; does not predict recovery dice.</summary>
    public OfficerAbilities EvaluateOfficerAbilities(OfficerState officer, IEnumerable<TreasureState> holdings) =>
        _rules.Abilities.Evaluate(officer, holdings);
}
