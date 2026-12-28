using System.Collections.Immutable;
using San9.Content.Scenarios;
using San9.Core.Domain;

namespace San9.Content.Tests;

public sealed class AiDefinitionTests
{
    [Fact]
    public void StandalonePolicyUsesAuthoredReferencesAndRejectsIncompleteOrInvalidRules()
    {
        var policy = AiDefinition.Default with { Military = new() { AggressiveRulerIds = [9001] } };
        policy.Validate(new HashSet<int> { 9001 }, null);
        Assert.Throws<InvalidDataException>(() => policy.Validate(new HashSet<int>(), null));
        Assert.Throws<InvalidDataException>(() => (policy with { WorkRules = policy.WorkRules.Remove(AiWork.Trade) }).Validate(new HashSet<int> { 9001 }, null));
        Assert.Throws<InvalidDataException>(() => (policy with { WorkRules = policy.WorkRules.SetItem(AiWork.Trade, new(0, 0, 0, false, true)) }).Validate(new HashSet<int> { 9001 }, null));
        Assert.All(policy.WorkRules.Values, rule => Assert.True(rule.Enabled));
    }

    [Fact]
    public void StandingAppointmentsCannotBeScheduledAndInvalidStrategyReferencesAreRejected()
    {
        var policy = AiDefinition.Default;
        AiWork[] appointments = [AiWork.Adviser, AiWork.Offices, AiWork.Reward];
        Assert.Equal(Enum.GetValues<AiWork>().Except(appointments).Order(), policy.WorkRules.Keys.Order());
        foreach (var work in appointments)
            Assert.Throws<InvalidDataException>(() => (policy with
                { WorkRules = policy.WorkRules.Add(work, new(90, 30, 1, false, false)) }).ValidateStructure());
        Assert.Throws<InvalidDataException>(() => (policy with { WorkRules = policy.WorkRules.SetItem(AiWork.FalseReport,
            policy.WorkRules[AiWork.FalseReport] with { MaximumGeometricDays = -1 }) }).Validate(new HashSet<int>(), null));
        Assert.Throws<InvalidDataException>(() => (policy with { DiplomacyFacilityPriorities =
            ImmutableDictionary<int, int>.Empty.Add(9001, 5) }).Validate(new HashSet<int>(), null));
    }

    [Fact]
    public void MilitaryPolicyValidatesSemanticReferencesAndTravelRoles()
    {
        var military = new MilitaryDefinition(1, 1, [0], [new(0, 1, 1)],
            [new(7001, 1, 0, 10000, 5, new(1, 1), TravelMode.Land),
             new(8001, 1, 0, 10000, 5, new(1, 1), TravelMode.Water)], []);
        var policy = new MilitaryAiDefinition { Formations = ImmutableDictionary<AiFormationRole, int>.Empty
            .Add(AiFormationRole.March, 7001), NavalPriority = [8001], AggressiveRulerIds = [9001] };
        policy.Validate(new HashSet<int> { 9001 }, military);
        Assert.Throws<InvalidDataException>(() => policy.Validate(new HashSet<int>(), military));
        Assert.Throws<InvalidDataException>(() => (policy with { NavalPriority = [7001] }).Validate(new HashSet<int> { 9001 }, military));
        Assert.Throws<InvalidDataException>(() => (policy with { OrdinaryFacilityIds = [123] }).Validate(new HashSet<int> { 9001 }, military));
        Assert.Throws<InvalidDataException>(() => (policy with { HarborReliefTacticId = 123 }).Validate(new HashSet<int> { 9001 }, military));
    }
}
