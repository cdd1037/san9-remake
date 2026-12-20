using San9.Tests;
using System.Collections.Immutable;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Core.Tests;

public sealed class DuelContestTests
{
    internal static OfficerState Person(int id, int unit, int martial = 80) =>
        new(id, unit, null, new(martial, 50, 50, 50), false) { UnitId = unit };

    internal static WorldState World(OfficerState[] people, ulong seed = 42, IEnumerable<TreasureState>? treasures = null)
    {
        var units = new[] { 1, 2 }.Select(id => new UnitState(id, id, new(5 + id, 2), 10000)
        {
            FormationId = 1, Morale = 100,
            CommanderId = people.First(p => p.UnitId == id).Id,
            MemberPositions = San9.Tests.FormationTestData.Members(people.Where(p => p.UnitId == id).ToImmutableDictionary(p => p.Id, _ => BattleRank.Front))
        });
        return WorldState.Create(new(190, 1, 1), seed,
            [new(1, 100), new(2, 100)],
            [new(1, 1, 100, 100, 100, 100, 0, 0, 100, 0, 100), new(2, 2, 100, 100, 100, 100, 0, 0, 100, 0, 100)],
            people, units: units, treasures: treasures, corps: [new San9.Core.Domain.CorpsState(1, 1, null, new(1000, 1000)) { IsRoot = true }, new San9.Core.Domain.CorpsState(2, 2, null, new(1000, 1000)) { IsRoot = true }]);
    }

    internal static MilitaryRulebook Rules(bool doubles = false, bool water = false) => new(new(4, 1, [0, 0, 0, 0], [new(0, 1, 1)],
        [new(1, 5, 0, 100000, 100, new(1, 1), water ? TravelMode.Water : TravelMode.Land)
            { DoublesDuelChance = doubles, Tactics = new(0, 2, [], []) }], []));

    private static ulong SeedForTrigger(int roll) => TestSeeds.ForNamedRoll("duel-trigger", roll);

    [Theory]
    [InlineData(false, 1, 3)]
    [InlineData(false, 2, 6)]
    [InlineData(false, 3, 9)]
    [InlineData(true, 1, 6)]
    [InlineData(true, 2, 12)]
    [InlineData(true, 3, 18)]
    public void TriggerCountsAllFrontMembersIncludingIneligibleSupport(bool doubles, int count, int threshold)
    {
        var people = Enumerable.Range(0, count).Select(i => Person(11 + i, 1) with { Injury = i == 0 ? 0 : 1 }).Append(Person(21, 2)).ToArray();
        foreach (int roll in new[] { threshold - 1, threshold })
        {
            var world = World(people, SeedForTrigger(roll)).BeginMutation();
            var roster = DuelParticipants.Select(world, world.Units[1], world.Units[2], Rules(doubles));
            Assert.Equal(roll < threshold, roster is not null);
            Assert.DoesNotContain(world.Simulation.RandomStreams, s => s.Name == "duel-support");
        }
    }

    [Theory]
    [InlineData(0, 6)]
    [InlineData(1, 3)]
    [InlineData(2, 0)]
    public void PersonalityGateUsesChosenInitialAndDoesNotTryLowerMartialRecklessMember(int personality, int allowedDeficit)
    {
        foreach (int extra in new[] { 0, 1 })
        {
            var world = World([Person(11, 1) with { Personality = personality }, Person(12, 1, 79),
                Person(21, 2, 80 + allowedDeficit + extra) with { Personality = 3, TacticCooldown = 10 }], SeedForTrigger(0)).BeginMutation();
            var roster = DuelParticipants.Select(world, world.Units[1], world.Units[2], Rules());
            Assert.Equal(extra == 0, roster is not null);
            if (roster is not null)
            {
                Assert.Equal(11, roster.Attackers[0]);
                Assert.Equal(21, roster.Defenders[0]);
            }
            else Assert.DoesNotContain(world.Simulation.RandomStreams, s => s.Name == "duel-support");
        }
    }

    [Theory]
    [InlineData(80, 11)]
    [InlineData(90, 19)]
    public void ActedParticipantsUseHighestMartialInitialAndStableSupportOrder(int martial, int initial)
    {
        var world = World([Person(19, 1, martial) with { Acted = true, TacticLinkBonus = 100 }, Person(11, 1) with { TacticLinkBonus = 100 },
            Person(15, 1) with { TacticLinkBonus = 100 }, Person(13, 1) with { Acted = true, TacticLinkBonus = 100 },
            Person(21, 2) with { Acted = true }, Person(23, 2, 70) with { Acted = true, TacticLinkBonus = 100 }], SeedForTrigger(0)).BeginMutation();
        var roster = DuelParticipants.Select(world, world.Units[1], world.Units[2], Rules())!;
        Assert.Equal(initial, roster.Attackers[0]);
        Assert.Equal(new[] { 11, 13, 15, 19 }.Where(id => id != initial), roster.Attackers.Skip(1));
        Assert.Equal(new[] { 21, 23 }, roster.Defenders);
        Assert.DoesNotContain(world.Simulation.RandomStreams, s => s.Name == "duel-support");
    }

    [Fact]
    public void WaterAndNoEligibleInitialConsumeNoRandom()
    {
        var world = World([Person(11, 1), Person(21, 2)]).BeginMutation();
        Assert.Null(DuelParticipants.Select(world, world.Units[1], world.Units[2], Rules(water: true)));
        Assert.Null(DuelParticipants.Select(world, world.Units[1], world.Units[2] with { Condition = UnitCondition.NoFormation }, Rules()));
        world.Replace(world.Officers[11] with { Personality = 3 });
        Assert.Null(DuelParticipants.Select(world, world.Units[1], world.Units[2], Rules()));
        Assert.Empty(world.Simulation.RandomStreams);
    }

    [Fact]
    public void SupportsDrawInAttackingThenDefendingIdentityOrder()
    {
        const ulong seed = 14UL;
        Assert.True(new StableRandom(StableRandom.DeriveSeed(seed, "duel-trigger")).NextUInt64() % 100 < 9);
        var support = new StableRandom(StableRandom.DeriveSeed(seed, "duel-support"));
        Assert.True(support.NextUInt64() % 100 < 50 && support.NextUInt64() % 100 >= 50 &&
            support.NextUInt64() % 100 >= 50 && support.NextUInt64() % 100 < 50);
        var world = World([Person(11, 1, 100), Person(19, 1), Person(12, 1),
            Person(21, 2, 100), Person(29, 2), Person(22, 2)], seed).BeginMutation();
        var roster = DuelParticipants.Select(world, world.Units[1], world.Units[2], Rules())!;
        Assert.Equal(new[] { 11, 12 }, roster.Attackers);
        Assert.Equal(new[] { 21, 29 }, roster.Defenders);
        var expected = new StableRandom(StableRandom.DeriveSeed(seed, "duel-support"));
        for (int i = 0; i < 4; i++) expected.NextUInt64();
        Assert.Equal(expected.State, world.Simulation.RandomStreams.Single(s => s.Name == "duel-support").State);
    }

    [Fact]
    public void SupportQualificationAllowsActedButExcludesInjuredCooldownAndNonFrontMembers()
    {
        var world = World([Person(11, 1, 100), Person(12, 1) with { Injury = 1 },
            Person(13, 1) with { TacticCooldown = 1 }, Person(14, 1) with { Acted = true, TacticLinkBonus = 100 }, Person(15, 1),
            Person(21, 2, 100)], SeedForTrigger(0)).BeginMutation();
        world.Replace(world.Units[1] with { MemberPositions = world.Units[1].MemberPositions.SetItem(15, new(0, BattleRank.Rear)) });
        var roster = DuelParticipants.Select(world, world.Units[1], world.Units[2], Rules())!;
        Assert.Equal(new[] { 11, 14 }, roster.Attackers);
        Assert.DoesNotContain(world.Simulation.RandomStreams, s => s.Name == "duel-support");
    }

    [Fact]
    public void ContestPreservesFirstStrikeHitPointConservationReplacementsAndUnboundedRosters()
    {
        var people = Enumerable.Range(0, 7).Select(i => Person(11 + i, 1))
            .Concat(Enumerable.Range(0, 7).Select(i => Person(21 + i, 2))).ToArray();
        var world = World(people).BeginMutation();
        var roster = new DuelRoster(1, 2, [11, 12, 13, 14, 15, 16, 17], [21, 22, 23, 24, 25, 26, 27]);
        var events = new List<DomainEvent>();
        var outcome = DuelContest.Resolve(world, roster, events);
        Assert.Equal(people, Assert.IsType<DuelStartedEvent>(events[0]).Participants.ToArray());
        Assert.True(outcome.Pairs.Length >= 7);
        var hp = people.ToDictionary(p => p.Id, _ => 100);
        int attackIndex = 0, defenseIndex = 0;
        bool attackingTurn = true;
        foreach (var item in events.Skip(1))
        {
            if (item is DuelStrikeEvent strike)
            {
                Assert.Equal(attackingTurn ? roster.Attackers[attackIndex] : roster.Defenders[defenseIndex], strike.AttackerId);
                Assert.True(hp[strike.AttackerId] > 0);
                Assert.Equal(hp[strike.DefenderId] - strike.Damage, strike.DefenderHitPoints);
                hp[strike.DefenderId] = strike.DefenderHitPoints;
                attackingTurn = !attackingTurn;
            }
            else if (item is DuelPairWonEvent pair)
            {
                Assert.Equal(0, hp[pair.LoserId]);
                Assert.Equal(hp[pair.WinnerId], pair.RemainingHitPoints);
                hp[pair.WinnerId] = Math.Min(100, hp[pair.WinnerId] + 20);
                if (roster.Attackers.Contains(pair.LoserId)) attackIndex++;
                else defenseIndex++;
                attackingTurn = true;
            }
        }
        Assert.All(outcome.Pairs, p => { Assert.Equal(80, p.WinnerInitialMartial); Assert.Equal(80, p.LoserInitialMartial); });
        Assert.InRange(outcome.SurvivorHitPoints, 1, 100);
        Assert.Equal(events.OfType<DuelPairWonEvent>().Last().RemainingHitPoints, outcome.SurvivorHitPoints);
        Assert.Contains(world.Officers.Values, p => p.Injury > 0);
    }
}
