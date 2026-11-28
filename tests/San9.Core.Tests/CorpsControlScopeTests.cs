using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Core.Tests;

public sealed class CorpsControlScopeTests
{
    [Theory]
    [InlineData(null)]
    [InlineData(10)]
    [InlineData(11)]
    public void AssistanceSharesAuthorityAndProtectsPlayerOrdersWithoutChangingCorps(int? reference)
    {
        int home = reference == 11 ? 2 : 1;
        var world = WorldState.Create(new(190, 1, 1), 190, [new(1, 100) { LeaderId = 1 }],
            [new(1, 1, 100, 100, 100, 50, 500, 100, 500, 100, 500) { CorpsId = reference == 11 ? 10 : reference },
             new(2, 1, 100, 100, 100, 50, 500, 100, 500, 100, 500) { CorpsId = 11 }],
            [new(1, 1, 1, new(60, 60, 60, 60), false) { Status = OfficerStatus.Ruler },
             new(2, 1, 2, new(60, 60, 60, 60), false) { Status = OfficerStatus.Governor },
             new(3, 1, null, new(60, 60, 60, 60), false) { UnitId = 1 }],
            units: [new(1, 1, new(12, 7), 100) { CorpsId = reference, ServicePlaceId = home, FormationId = 7,
                CommanderId = 3, Morale = 70, OrderClass = UnitOrderClass.Military }],
            corps: [new(10, 1, 1, new(1000, 1000)) { IsRoot = true }, new(11, 1, 2, new(1000, 1000))],
            controls: [new("player", 1, ControllerKind.Player)]);
        var engine = new SimulationEngine(world, EconomyRulebook.Empty, PersonnelRulebook.Empty, TreasureRulebook.Empty,
            military: MilitaryMovementTests.Rules());
        var settings = new CompanionSettings { AllowDelegatedCorpsOrders = true, PlayerCorpsAutomation = PlayerCorpsAutomationMode.Full };
        engine.ConfigureCompanion(settings);

        var seat = engine.ActiveControl!;
        var player = new CommandContext(seat.ControllerId);
        var automatic = new CommandContext(CorpsControl.ControllerId(reference ?? 10));
        var other = new CommandContext(CorpsControl.ControllerId(reference == 11 ? 10 : 11));
        var snapshot = engine.Snapshot;
        Assert.Equal(reference != 11, CorpsControl.CanControlUnit(snapshot, seat, player, 1));
        Assert.Equal(reference == 11, CorpsControl.CanControlUnit(snapshot, seat, automatic, 1));
        foreach (var context in new[] { player, automatic })
            Assert.True(CorpsControl.CanControlSettlement(snapshot, seat, context, home, settings));

        var order = new OrderUnitCommand(Guid.NewGuid(), 1, engine.NextCommandSequence, 1, new(MilitaryOrderKind.Return, null, home));
        Assert.Equal(CommandRejection.NotActiveController, engine.Execute(other, order).Submission.Rejection);
        Assert.Equal(CommandRejection.NotActiveController, engine.Execute(automatic, new SetCorpsDelegationCommand(
            Guid.NewGuid(), 1, engine.NextCommandSequence, reference ?? 10, new GeneralDelegation())).Submission.Rejection);
        Assert.True(engine.Validate(automatic, order).Accepted);
        Assert.True(engine.Execute(player, order).Submission.Accepted);
        Assert.True(Assert.Single(engine.Snapshot.Units).CommandedThisXun);

        var handedOver = engine.Fork();
        handedOver.SetForceControl(1, ControllerKind.Automatic);
        foreach (var command in new GameCommand[] { order with { CommandId = Guid.NewGuid() },
            new SetUnitPoliciesCommand(Guid.NewGuid(), 1, 0, 1, new()),
            new OrderUnitsCommand(Guid.NewGuid(), 1, 0, [new(1)], order.Order) })
        {
            var next = command with { Sequence = engine.NextCommandSequence };
            var before = engine.Snapshot;
            var rejected = engine.Execute(automatic, next);
            Assert.Equal(CommandRejection.NotActiveController, rejected.Submission.Rejection);
            Assert.Empty(rejected.Events);
            Assert.Same(before, engine.Snapshot);
            Assert.True(engine.Execute(player, next).Submission.Accepted);
            Assert.True(handedOver.Execute(automatic, command with { Sequence = handedOver.NextCommandSequence }).Submission.Accepted);
        }
        Assert.Equal(reference, Assert.Single(engine.Snapshot.Units).CorpsId);
    }
}
