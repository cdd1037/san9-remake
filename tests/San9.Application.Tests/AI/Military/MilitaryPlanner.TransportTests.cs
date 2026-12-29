using System.Collections.Immutable;
using San9.Content.Scenarios;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Application.Tests.AI.Military;

public sealed partial class CampaignMilitaryPlannerTests : MilitaryPlannerFixture
{
    [Theory]
    [InlineData(100, 5, 10, "open", 10000u)]
    [InlineData(100, 5, 2, "open", 9000u)] // 60,000 mobile in three turns, weighted at 65%.
    [InlineData(100, 5, 1, "open", 0u)]
    [InlineData(40, 5, 10, "open", 0u)]
    [InlineData(100, 1, 10, "open", 0u)]
    [InlineData(100, 5, 10, "blocked", 0u)]
    [InlineData(100, 5, 10, "shared", 0u)] // The second, fully stocked front still shares this threat.
    [InlineData(100, 2, 10, "converging", 5000u)] // 30,000 plus half of the second 10,000.
    [InlineData(100, 2, 10, "open", 7500u, PlayerPressureLevel.Normal)]
    [InlineData(100, 5, 10, "shared", 10000u, PlayerPressureLevel.Strong)]
    [InlineData(100, 5, 10, "blocked", 0u, PlayerPressureLevel.Extreme)]
    [InlineData(100, 1, 10, "open", 10000u, PlayerPressureLevel.Off, 200000u)]
    [InlineData(100, 1, 10, "blocked", 0u, PlayerPressureLevel.Off, 200000u)]
    public void ExtraStockTracksReachableEnemyColumnsOnce(int morale, int officers, int speed,
        string layout, uint expected, PlayerPressureLevel stock = PlayerPressureLevel.Off, uint rear = 30000)
    {
        var basis = SplitTransportFixture();
        var enemy = basis.Officers.Single(o => o.State.Id == 100);
        var content = basis with
        {
            Settlements = basis.Settlements.Select(s => s.Id == 1 ? s with { Soldiers = 40000 } :
                s.Id == 2 ? s with { Soldiers = 70000, Morale = morale } :
                s with { Soldiers = rear, Y = layout == "blocked" ? s.Y : 0 }).ToArray(),
            Officers = [.. basis.Officers, .. Enumerable.Range(101, officers).Select(id => enemy with
                { State = enemy.State with { Id = id, Status = OfficerStatus.Serving } })],
            Military = basis.Military! with
            {
                Places = basis.Military.Places.Select(p => p.Id == 3 && layout != "blocked"
                    ? p with { Position = new(17, 2) } : p).ToImmutableArray(),
                Formations = basis.Military.Formations.Select(f => f.Id == 400
                    ? f with { MovementBudget = speed } : f).ToImmutableArray()
            }
        };
        if (layout is "shared" or "converging")
        {
            bool shared = layout == "shared";
            int x = shared ? 17 : 6, y = shared ? 1 : 2, neighbor = shared ? 2 : 1;
            var other = content.Settlements[shared ? 0 : 1] with { Id = 4, X = x, Y = y, Soldiers = 90000 };
            content = content with
            {
                Settlements = [.. content.Settlements, other],
                Officers = shared ? content.Officers : [.. content.Officers, .. Enumerable.Range(110, 2).Select(id =>
                    enemy with { State = enemy.State with { Id = id, SettlementId = 4, Status = OfficerStatus.Serving } })],
                RegionCityIds = new(content.RegionCityIds) { [4] = 4 },
                RegionNameKeys = new(content.RegionNameKeys) { [4] = "other-front" },
                CityConnections = [.. content.CityConnections, new(4, neighbor), new(neighbor, 4)],
                Military = content.Military with
                {
                    Places = content.Military.Places.Add(new(4, MapCoordinates.Center(new(x, y)), new(1, 1))),
                    RegionIds = content.Military.RegionIds.Select((r, i) => (shared ? i % 20 >= 16 : i == y * 20 + x) ? 4 : r).ToImmutableArray()
                }
            };
        }
        var h = new Harness(content, w => WithPlayerSeats(w, 2));
        h.Engine.ConfigureCompanion(new() { PlayerFrontierStock = stock });
        h.Run(AiWork.Transport);
        Assert.Equal(expected, h.Commands.Cast<TransportUnitCommand>().SingleOrDefault()?.Soldiers ?? 0);
        Assert.Equal(0, h.Run(AiWork.Transport).Submitted);
    }

    [Theory]
    [InlineData(1000u, 54000u, 4000u)]
    [InlineData(50000u, 54000u, 0u)]
    [InlineData(50000u, 64000u, 4000u)]
    public void AFrontOnlySharesStockAboveItsOwnMobileTarget(uint rival, uint donor, uint expected)
    {
        var basis = SeparateFronts();
        var enemy = basis.Officers[^1];
        var h = new Harness(basis with
        {
            Settlements = basis.Settlements.Select(s => s with
                { Soldiers = s.Id switch { 1 => 40000, 2 => 70000, 3 => donor, _ => rival } }).ToArray(),
            Officers = [.. basis.Officers.Select(o => o.State.Id is >= 6 and <= 8
                    ? o with { State = o.State with { SettlementId = 3 } } : o),
                .. Enumerable.Range(101, 10).Select(id => enemy with { State = enemy.State with
                    { Id = id, SettlementId = id <= 105 ? 2 : 4, Status = OfficerStatus.Serving } })]
        });
        h.Run(AiWork.Transport);
        Assert.Equal(expected, h.Commands.Cast<TransportUnitCommand>().SingleOrDefault()?.Soldiers ?? 0);
        Assert.Equal(0, h.Run(AiWork.Transport).Submitted);
    }

    private static Harness ReturnRisk(int[] residents, uint defenders = 14000, int confusion = 0,
        int? enemyDelay = 0, int enemyX = 1, bool secondDonor = false, uint attackers = 20000) =>
        new(secondDonor ? Logistics(defenders) : SplitTransportFixture(), w =>
        {
            if (enemyDelay is int delay)
            {
                w = EnemyArmy(w, wait: delay);
                w = w with { Units = [w.Units.Single() with { Position = new(enemyX, 7), Soldiers = attackers }] };
            }
            return w with
            {
                Settlements = w.Settlements.Select(s => s.Id == 1 ? s with
                    { ConfusionDaysRemaining = confusion, Soldiers = defenders, MaxDurability = 900, Durability = 900 } : s).ToArray(),
                Officers = w.Officers.Select(p => p.OwnerId != 1 ? p : p with
                    { SettlementId = residents.Contains(p.Id) ? 3 : secondDonor && p.Id != 1 ? 4 : 1 }).ToArray()
            };
        });

    [Theory]
    [InlineData(0, null, 1, true)]
    [InlineData(1, null, 1, true)]
    [InlineData(9, null, 1, false)]
    [InlineData(0, 0, 6, false)]
    [InlineData(0, 0, 1, false)]
    [InlineData(0, 6, 1, true)]
    public void RoutineConvoyProtectsTheOnlyResidentWhenReturnIsAtRisk(int confusion, int? enemyDelay, int enemyX, bool send)
    {
        // Keep the approach threatening to the officer without forecasting a garrison collapse.
        var h = ReturnRisk([2], 30000, confusion, enemyDelay, enemyX, attackers: 1000);
        Assert.Equal(confusion == 0 && enemyX == 1, h.Engine.CanStartSettlementWork(1));
        Assert.Equal(send ? 1 : 0, h.Run(AiWork.Transport).Submitted);
        if (!send) Assert.Empty(h.Commands);
    }

    [Theory]
    [InlineData(new[] { 2 }, 2, 30000u)]
    [InlineData(new[] { 1 }, null)]
    [InlineData(new[] { 1, 3 }, 3)]
    [InlineData(new[] { 2 }, 2)]
    public void UrgentConvoyCanRiskTheLastOrdinaryOfficerButNotTheRuler(int[] residents, int? expectedOfficer,
        uint defenders = 14000)
    {
        var h = ReturnRisk(residents, defenders);
        Assert.Equal(expectedOfficer.HasValue ? 1 : 0, h.Run(AiWork.Transport).Submitted);
        if (expectedOfficer is null) return;
        var command = Assert.IsType<TransportUnitCommand>(Assert.Single(h.Commands));
        Assert.Equal(expectedOfficer, Assert.Single(command.OfficerIds));
        Assert.False(command.StationOfficers);
    }

    [Fact]
    public void UrgentConvoyUsesASpareOfficerBeforeEmptyingTheNearerPost()
    {
        var h = ReturnRisk([2], secondDonor: true);
        Assert.Equal(1, h.Run(AiWork.Transport, 1).Submitted);
        Assert.Equal(4, Assert.IsType<TransportUnitCommand>(Assert.Single(h.Commands)).SettlementId);
    }

    [Theory]
    [InlineData(30000u, false)]
    [InlineData(25000u, true)]
    public void RoutineConvoyUsesTheLastResidentOnlyForUnfilledDemand(uint defenders, bool traveling)
    {
        var h = ReturnRisk(traveling ? [2, 3] : [2], defenders, enemyDelay: null, secondDonor: true);
        if (traveling)
            Assert.True(h.Engine.Execute(new("player"), new SearchCommand(Guid.NewGuid(), 1,
                h.Engine.Snapshot.Simulation.NextSequence, [3], 3)).Submission.Accepted);

        h.Run(AiWork.Transport);
        (int, uint)[] expected = defenders == 30000 ? [(4, 10000)] : [(4, 10000), (3, 5000)];
        Assert.Equal(expected, h.Commands.Cast<TransportUnitCommand>().Select(c => (c.SettlementId, c.Soldiers)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ConvoysFillAnUnderfundedFrontAndOnlyChargeAcceptedLoads(bool refuseFirst)
    {
        var h = new Harness(Logistics(25000), rejectCommand: c =>
            refuseFirst && c is TransportUnitCommand { SettlementId: 3 });
        var result = h.Run(AiWork.Transport);
        Assert.Equal(refuseFirst ? 1 : 2, result.Submitted);
        Assert.Equal(refuseFirst ? 1 : 0, result.Rejected);
        var commands = h.Commands.Cast<TransportUnitCommand>().ToArray();
        Assert.Equal(new[] { 3, 4 }, commands.Select(c => c.SettlementId));
        Assert.Equal(new[] { 10000u, refuseFirst ? 10000u : 5000u }, commands.Select(c => c.Soldiers));
        Assert.All(commands, c => { Assert.Equal(1, c.DestinationId); Assert.True(c.StationOfficers); });
        Assert.Equal(refuseFirst ? 10000L : 15000L, h.Engine.Snapshot.Units.Sum(u => (long)u.Soldiers));
        Assert.Equal(refuseFirst ? 80000u : 70000u, h.Engine.Snapshot.Settlements.Single(s => s.Id == 3).Soldiers);
        if (!refuseFirst) Assert.Equal(0, h.Run(AiWork.Transport).Submitted);
    }

    [Theory]
    [InlineData(200000u, 40000u, 1)]
    [InlineData(200000u, 50000u, 0)]
    [InlineData(80000u, 40000u, 0)]
    public void DistantRearStockCountsOneCommanderWhoCanStay(uint rear, uint front, int expected)
    {
        var basis = SplitTransportFixture();
        var h = new Harness(basis with
        {
            Settlements = basis.Settlements.Select(s => s.Id == 3 ? s with { X = 11, Y = 0, Soldiers = rear } :
                s.Id == 1 ? s with { Soldiers = front } : s).ToArray(),
            Officers = basis.Officers.Select(o => o.State.Id is >= 7 and <= 10
                ? o with { State = o.State with { SettlementId = 3 } } : o).ToArray(),
            Military = basis.Military! with
            {
                Places = basis.Military.Places.Select(p => p.Id == 3 ? p with { Position = new(57, 2) } : p).ToImmutableArray(),
                Formations = basis.Military.Formations.Select(f => f.Id == 500
                    ? f with { MovementBudget = 1 } : f).ToImmutableArray(),
                RegionIds = Enumerable.Range(0, 60).Select(i => (int?)(i == 11 ? 3 : i % 20 >= 13 ? 2 : 1)).ToImmutableArray()
            }
        });
        Assert.Equal(expected, h.Run(AiWork.Transport).Submitted);
        if (expected == 0) return;
        var order = Assert.IsType<TransportUnitCommand>(Assert.Single(h.Commands));
        Assert.True(order.StationOfficers);
        Assert.Equal(10000u, order.Soldiers);
        Assert.Equal(0, h.Run(AiWork.Transport).Submitted);
    }

    [Theory]
    [InlineData(false, 10000u, 0u)]
    [InlineData(true, 10000u, 10000u)]
    [InlineData(true, 25000u, 5000u)]
    [InlineData(true, 30000u, 0u)]
    public void RearStockOnlyGoesToASupportCityWithTwoNearbyFronts(bool connected, uint stock, uint expected)
    {
        var basis = Logistics(100000);
        var other = basis.Settlements[0] with { Id = 5, X = 14, Y = 0 };
        var h = new Harness(basis with
        {
            Settlements = [.. basis.Settlements.Select(s => s.Id == 4 ? s with { Soldiers = stock } : s), other],
            RegionCityIds = new(basis.RegionCityIds) { [5] = 5 },
            RegionNameKeys = new(basis.RegionNameKeys) { [5] = "other-front" },
            CityConnections = connected ? [.. basis.CityConnections, new(4, 5)] : basis.CityConnections,
            Military = basis.Military! with
            {
                Places = basis.Military.Places.Add(new(5, MapCoordinates.Center(new(14, 0)), new(1, 1))),
                RegionIds = basis.Military.RegionIds.Select((r, i) => i == 14 ? 5 : r).ToImmutableArray()
            }
        });
        h.Run(AiWork.Transport);
        var order = h.Commands.Cast<TransportUnitCommand>().SingleOrDefault();
        Assert.Equal(expected, order?.Soldiers ?? 0);
        if (order is not null) Assert.Equal((3, 4), (order.SettlementId, order.DestinationId));
        Assert.Equal(0, h.Run(AiWork.Transport).Submitted);
    }

    [Theory]
    [InlineData(30000u, 20000u)]
    [InlineData(15000u, 15000u)]
    [InlineData(30000u, 20000u, SettlementKind.Facility)]
    public void RoutineTransportUsesTheCommanderAndFormationLimits(uint capacity, uint expected,
        SettlementKind origin = SettlementKind.City)
    {
        var basis = Logistics(15000);
        var h = new Harness(basis with
        {
            Officers = basis.Officers.Select(o => o.State.OwnerId != 1 ? o :
                o with { State = o.State with { SettlementId = o.State.Id == 1 ? 3 : 1 } }).ToArray(),
            Military = basis.Military! with
            {
                Formations = basis.Military.Formations.Select(f => f.Id == 500
                    ? f with { SoldierCapacity = capacity } : f).ToImmutableArray()
            }
        }, w => w with { Settlements = w.Settlements.Select(s => s.Id == 3 ? s with { Kind = origin } : s).ToArray() });
        Assert.Equal(1, h.Run(AiWork.Transport).Submitted);
        Assert.Equal(expected, Assert.IsType<TransportUnitCommand>(Assert.Single(h.Commands)).Soldiers);
    }

    [Theory]
    [InlineData(0, 50000u, 0u)]
    [InlineData(9, 50000u, 6000u)]
    [InlineData(9, 44500u, 4000u)]
    [InlineData(9, 42500u, 2000u)]
    [InlineData(9, 40639u, 0u)] // Only 139 places remain after counting the late convoy.
    [InlineData(9, 40500u, 0u)]
    public void LateConvoysClaimSpaceButCannotCoverAnImmediateShortage(int delay, uint capacity, uint expected)
    {
        var h = new Harness(Logistics(14000), w =>
        {
            var enemy = EnemyArmy(w, wait: 6);
            return enemy with
            {
                Settlements = w.Settlements.Select(s => s.Id == 1 ? s with
                    { SoldierCapacity = capacity, Wounded = 500, Durability = 900, MaxDurability = 900 } : s).ToArray(),
                Officers = enemy.Officers.Select(p => p.Id == 12 ? p with { SettlementId = null, UnitId = 901 } : p).ToArray(),
                Units = [enemy.Units.Single() with { Position = new(2, 7) }, new(901, 1, new(37, 7), 26000)
                {
                    FormationId = 500, CommanderId = 12, Morale = 90, CorpsId = 1, ServicePlaceId = 4,
                    DepartureDaysRemaining = delay, Order = new(MilitaryOrderKind.Transport, null, 1)
                }],
                Simulation = w.Simulation with { NextUnitId = 902 }
            };
        });
        Assert.Equal(expected == 0 ? 0 : 1, h.Run(AiWork.Transport).Submitted);
        if (expected != 0)
        {
            var order = Assert.IsType<TransportUnitCommand>(Assert.Single(h.Commands));
            Assert.Equal(1, order.DestinationId);
            Assert.Equal(expected, order.Soldiers);
        }
        Assert.Equal(0, h.Run(AiWork.Transport).Submitted);
    }

    [Theory]
    [InlineData(10, false, 1)]
    [InlineData(1, false, 0)]
    [InlineData(10, true, 0)]
    [InlineData(30, true, 0)]
    [InlineData(50, true, 1)]
    public void AThreatenedOutpostOnlyReceivesTimelyConvoys(int speed, bool breach, int expected)
    {
        var h = ThreatenedConvoy(speed, breach ? 0 : 9, SettlementKind.Facility, breach ? 1 : 100, 300);
        Assert.Equal(expected, h.Run(AiWork.Transport).Submitted);
        if (expected > 0)
            Assert.Equal(1, Assert.IsType<TransportUnitCommand>(Assert.Single(h.Commands)).DestinationId);
    }

    // At speed 2 the convoy takes 19 days. Ten days of wall fire cost 340 durability by entry.
    [Theory]
    [InlineData(2, 341, 1, 0u, 10000u)]
    [InlineData(2, 340, 1, 0u, 0u)]
    [InlineData(1, 1000, 1, 0u, 10000u)] // A rear donor can still arrive in 38 days.
    [InlineData(2, 900, 200, 6000u, 0u)] // A second trip would depend on the first to keep the city standing.
    [InlineData(2, 900, 1, 24000u, 4000u)]
    [InlineData(2, 900, 1, 28000u, 0u)]
    public void DistantSuppliesRequireBothStandingDefendersAndMissingStock(int speed, int walls, int attack, uint inbound, uint expected)
    {
        var h = ThreatenedConvoy(speed, 9, SettlementKind.City, walls, attack, inbound);
        h.Run(AiWork.Transport);
        Assert.Equal(expected, h.Commands.Cast<TransportUnitCommand>().SingleOrDefault()?.Soldiers ?? 0);
    }

    private static Harness ThreatenedConvoy(int speed, int wait, SettlementKind kind, int walls, int attack, uint inbound = 0)
    {
        var basis = SplitTransportFixture();
        var content = basis with
        {
            Military = basis.Military! with
            {
                Formations = basis.Military.Formations.Select(f => f.Id == 500
                    ? f with { MovementBudget = speed } : f.Id == 400
                        ? f with { Combat = f.Combat! with { AgainstGarrison = attack } } : f).ToImmutableArray(),
                Places = basis.Military.Places.Select(p => p.Id == 3
                    ? p with { Position = new(47, 7) } : p).ToImmutableArray(),
                RegionIds = Enumerable.Range(0, 60).Select(i => (int?)((i % 20) switch
                    { 9 => 3, >= 12 => 2, _ => 1 })).ToImmutableArray()
            },
            Settlements = basis.Settlements.Select(s => s.Id == 3 ? s with { X = 9 } : s).ToArray()
        };
        return new Harness(content, w =>
        {
            var enemy = EnemyArmy(w, wait);
            var attacker = enemy.Units.Single() with { Position = new(2, 7) };
            var world = inbound == 0 ? enemy with { Units = [attacker] } : MilitaryScenario.WithUnits(enemy, attacker,
                MilitaryScenario.Column(901, 12, 17, inbound, new(MilitaryOrderKind.Transport, null, 1), 3) with
                    { FormationId = 500, DepartureDaysRemaining = 9 });
            return world with
            {
                Settlements = w.Settlements.Select(s => s.Id == 1 ? s with
                    { Kind = kind, Soldiers = 12000, Durability = walls, MaxDurability = 1000 } : s).ToArray()
            };
        });
    }

    [Theory]
    [InlineData(MilitaryOrderKind.Return, true)]
    [InlineData(MilitaryOrderKind.Transport, false)]
    public void ResupplyDoesNotChainFromOldReliefOrAnotherConvoy(MilitaryOrderKind kind, bool entered)
    {
        var h = new Harness(Logistics(12000), w =>
        {
            var enemy = EnemyArmy(w, wait: 6);
            return enemy with
            {
                Settlements = w.Settlements.Select(s => s.Id == 1 ? s with { SoldierCapacity = 18000 }
                    : s.Id == 3 ? s with { Soldiers = 10000 } : s).ToArray(),
                Units = [enemy.Units.Single() with { Position = new(2, 7) }, new(901, 1, new(12, 7), 6000)
                {
                    HasEnteredDailyCycle = entered, FormationId = kind == MilitaryOrderKind.Return ? 400 : 500,
                    ServicePlaceId = 3, CorpsId = 1, Morale = 90, Order = new(kind, null, 1)
                }],
                Simulation = w.Simulation with { NextUnitId = 902 }
            };
        });
        Assert.Equal(0, h.Run(AiWork.Transport).Submitted);
        Assert.Empty(h.Commands);
    }

    [Theory]
    [InlineData(50000u, 18000u, 3, 6000u)]
    [InlineData(13000u, 18000u, 3, 3000u)]
    [InlineData(10000u, 18000u, 0, 0u)]
    [InlineData(50000u, 28000u, 1, 10000u)]
    public void RearCityReplacesAnActualReliefColumnAfterFrontLineNeeds(
        uint rear, uint capacity, int destination, uint expected)
    {
        var basis = Logistics(12000);
        var h = new Harness(basis, w =>
        {
            var enemy = EnemyArmy(w);
            return enemy with
            {
                Settlements = w.Settlements.Select(s => s.Id switch
                {
                    1 => s with { SoldierCapacity = capacity, Durability = 900, MaxDurability = 900 },
                    3 => s with { Soldiers = 16000 },
                    4 => s with { Soldiers = rear },
                    _ => s
                }).ToArray(),
                Units = [enemy.Units.Single() with { Position = new(2, 7), DepartureDaysRemaining = 6, Soldiers = 18000 }]
            };
        });
        Assert.Equal(1, h.Run(AiWork.Deploy, 1).Submitted);
        var relief = h.SingleDeployment();
        Assert.Equal(3, relief.SettlementId);
        Assert.Equal(1, relief.Order.SettlementId);
        Assert.Equal(6000u, relief.Soldiers);
        Assert.Equal(expected == 0 ? 0 : 1, h.Run(AiWork.Transport).Submitted);
        if (expected == 0) return;
        var convoy = Assert.Single(h.Commands.OfType<TransportUnitCommand>());
        Assert.Equal(4, convoy.SettlementId);
        Assert.Equal(destination, convoy.DestinationId);
        Assert.Equal(expected, convoy.Soldiers);
        if (destination == 3 && expected == relief.Soldiers)
            Assert.Equal(0, h.Run(AiWork.Transport).Submitted);
    }

    [Theory]
    [InlineData(10000u, 50000u, 1, 10000u)]
    [InlineData(10000u, 50000u, 1, 0u, true)]
    [InlineData(16000u, 50000u, 1, 4000u)]
    [InlineData(10000u, 40000u, 1, 0u)]
    [InlineData(25000u, 80000u, null, 10000u)]
    [InlineData(25000u, 54000u, null, 4000u)]
    [InlineData(25000u, 48000u, null, 0u)]
    [InlineData(25000u, 80000u, 3, 0u)]
    [InlineData(90000u, 150000u, null, 0u)]
    public void OnlyASafeFrontSendsLocalSurplusForARealShortage(uint receiver, uint donor, int? besieged,
        uint expected, bool counterattack = false)
    {
        var content = Logistics(receiver, forwardDonor: true);
        if (counterattack)
        {
            var enemy = content.Officers.Single(o => o.State.Id == 100);
            content = content with
            {
                Settlements = content.Settlements.Select(s => s.Id == 2 ? s with { X = 3, Y = 0, Soldiers = 70000 } : s).ToArray(),
                Military = content.Military! with
                {
                    Places = content.Military.Places.Select(p => p.Id == 2 ? p with { Position = new(17, 2) } : p).ToImmutableArray()
                },
                Officers = [.. content.Officers, .. Enumerable.Range(101, 4).Select(id => enemy with
                    { State = enemy.State with { Id = id, Status = OfficerStatus.Serving } })]
            };
        }
        var h = new Harness(content, w =>
        {
            var world = besieged is int target ? EnemyArmy(w, wait: target == 1 ? 3 : 0, target: target) : w;
            return world with { Settlements = world.Settlements.Select(s => s.Id == 3 ? s with { Soldiers = donor } : s).ToArray() };
        });
        var result = h.Run(AiWork.Transport);
        Assert.Equal(expected > 0 ? 1 : 0, result.Submitted);
        Assert.Equal(donor - expected, h.Engine.Snapshot.Settlements.Single(s => s.Id == 3).Soldiers);
        if (expected == 0) return;
        var command = Assert.IsType<TransportUnitCommand>(Assert.Single(h.Commands));
        Assert.Equal(1, command.DestinationId);
        Assert.Equal(expected, command.Soldiers);
    }

    [Theory]
    [InlineData(false, false, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    public void ConvoyOfficersStayOnlyWhenBothPostsCanAffordIt(bool incomingStays, bool shortStaff, bool expected)
    {
        var h = new Harness(Logistics(19000), w => w with
        {
            Officers = w.Officers.Select(p => p.Id == 12 ? p with { SettlementId = null, UnitId = 900 }
                : p.Id == 11 ? p with { SettlementId = 1 }
                : shortStaff && p.Id is >= 4 and <= 6 ? p with { SettlementId = 4 } : p).ToArray(),
            Units = [new(900, 1, new(32, 7), 10000)
            {
                FormationId = 500, CommanderId = 12, Morale = 90, CorpsId = 1, ServicePlaceId = 4,
                Order = new(MilitaryOrderKind.Transport, null, 1) { StationOfficers = incomingStays }
            }],
            Simulation = w.Simulation with { NextUnitId = 901 }
        });
        Assert.Equal(1, h.Run(AiWork.Transport, 1).Submitted);
        var command = Assert.IsType<TransportUnitCommand>(Assert.Single(h.Commands));
        Assert.Equal(3, command.SettlementId);
        Assert.Equal(expected, command.StationOfficers);
    }

    [Theory]
    [InlineData(true, 30000u, false, 4, 10000u)]
    [InlineData(false, 30000u, false, 3, 10000u)]
    [InlineData(false, 39000u, false, 3, 1000u)]
    [InlineData(false, 39000u, true, 0, 0u)]
    [InlineData(false, 40000u, true, 0, 0u)]
    [InlineData(false, 30000u, false, 3, 10000u, true)]
    [InlineData(false, 30000u, false, 0, 0u, true, true)]
    public void ALongSafeRouteRemainsAvailableForUncoveredDemandOrStaffing(
        bool nearbyDonor, uint defenders, bool staffed, int source, uint soldiers, bool border = false, bool counter = false)
    {
        var basis = Logistics(defenders);
        var enemy = basis.Officers.Single(o => o.State.Id == 100);
        var content = basis with
        {
            Settlements = basis.Settlements.Select(s => s.Id == 3 ? s with { X = 11 }
                : s.Id == 2 && counter ? s with { Soldiers = 70000 }
                : s.Id == 4 && !nearbyDonor ? s with { Soldiers = 0, Morale = 0 } : s).ToArray(),
            Officers = [.. basis.Officers.Select(o => staffed && o.State.Id is 7 or 8
                ? o with { State = o.State with { SettlementId = 1 } } : o),
                .. Enumerable.Range(101, counter ? 4 : 0).Select(id => enemy with
                    { State = enemy.State with { Id = id, Status = OfficerStatus.Serving } })],
            Military = basis.Military! with
            {
                Places = basis.Military.Places.Select(p => p.Id == 3
                    ? p with { Position = new(57, 7) } : p).ToImmutableArray(),
                Formations = basis.Military.Formations.Select(f => f.Id == 500
                    ? f with { MovementBudget = 1 } : f).ToImmutableArray(),
                RegionIds = Enumerable.Range(0, 60).Select(i => (int?)((i % 20) switch
                    { 5 => 4, 11 => 3, 12 when border && i < 20 => 2, >= 13 => 2, _ => 1 })).ToImmutableArray()
            }
        };
        var h = new Harness(content);
        var report = h.Run(AiWork.Transport);
        Assert.Equal(source == 0 ? 0 : 1, report.Submitted);
        if (source == 0)
        {
            if (!counter) Assert.Equal(0, report.PathSearches);
            return;
        }
        var command = Assert.IsType<TransportUnitCommand>(Assert.Single(h.Commands));
        Assert.Equal(source, command.SettlementId);
        Assert.Equal(soldiers, command.Soldiers);
        Assert.Equal(1, command.DestinationId);
        var world = h.Engine.Snapshot;
        var arrival = new MilitaryArrivalForecast(world, new(content.Military!)).Estimate(world.Units.Single().Id);
        Assert.Equal(ArrivalEstimateStatus.Known, arrival.Status);
        Assert.Equal(!nearbyDonor, arrival.Days > 45);
    }

    [Theory]
    [InlineData(19500u, false)]
    [InlineData(15000u, true)]
    [InlineData(15000u, false, 1999u)]
    [InlineData(15000u, true, 2000u)]
    public void MusterSkipsSlowSmallLoadsButChecksAUsefulShipment(uint garrison, bool expected, uint capacity = 30000)
    {
        var basis = RearSupply();
        var content = basis with
        {
            Settlements = basis.Settlements.Select(s => s.Id switch
            {
                1 => s with { Soldiers = garrison },
                2 => s with { Soldiers = 1000 },
                _ => s
            }).ToArray(),
            AiPolicy = basis.AiPolicy.Without(AiWork.Recruit),
            Military = basis.Military! with
            {
                Formations = basis.Military.Formations.Select(f => f.Id == 500
                    ? f with { MovementBudget = 1, SoldierCapacity = capacity } : f).ToImmutableArray()
            }
        };
        var h = new Harness(content);
        var result = h.Run(AiWork.Attack, 1);
        Assert.Equal(expected, result.PathSearches > 0);
        Assert.Equal(expected, h.Military.Campaigns.Any(c => c.BaseId == 1 && c.Preparing));
    }

    [Theory]
    [InlineData(false, false, false, 0)]
    [InlineData(true, false, false, 1)]
    [InlineData(false, true, false, 1)]
    [InlineData(false, false, true, 1)]
    public void DistantConvoysCheckOtherCorridorsAndStaffingBeforeDiscardingARiskyApproach(
        bool alternate, bool station, bool friendly, int searches)
    {
        var basis = Logistics(25000);
        var map = basis.Military!;
        // The rear donor 3 reaches 1 through 4 and 5. A second route of
        // equal length can avoid 5 through the unbuilt region 6.
        int? Region(int i) => (i % 20) switch
        {
            0 => 2,
            < 4 => 1,
            < 8 => alternate && i < 20 ? 6 : 5,
            < 11 => 4,
            _ => 3
        };
        var content = basis with
        {
            Settlements = [.. basis.Settlements.Select(s => s.Id switch
            {
                3 => s with { X = 16 },
                4 => s with { X = 9, Morale = 0, Soldiers = s.SoldierCapacity },
                2 => s with { X = 0 },
                _ => s
            }), basis.Settlements[0] with { Id = 5, X = 6, Y = 2, OwnerId = friendly ? 1 : 2,
                CorpsId = friendly ? 1 : 2, Soldiers = 50000, Morale = 0 }],
            Officers = basis.Officers.Select(p => !station && p.State.Id is 7 or 8
                ? p with { State = p.State with { SettlementId = 1 } } : p).ToArray(),
            RegionCityIds = new(basis.RegionCityIds) { [5] = 5, [6] = 1 },
            RegionNameKeys = new(basis.RegionNameKeys) { [5] = "pass", [6] = "detour" },
            UnbuiltPlaces = alternate ? [new(6, new(27, 2))] : [],
            Military = map with
            {
                Formations = map.Formations.Select(f => f.Id == 500
                    ? f with { MovementBudget = 1 } : f).ToImmutableArray(),
                Places = [.. map.Places.Select(p => p.Id switch
                {
                    2 => p with { Position = new(2, 7) },
                    3 => p with { Position = new(82, 7) },
                    4 => p with { Position = new(47, 7) },
                    _ => p
                }), new(5, new(32, 12), new(1, 1))],
                RegionIds = Enumerable.Range(0, 60).Select(Region).ToImmutableArray()
            }
        };
        var h = new Harness(content);
        var result = h.Run(AiWork.Transport, 1);
        Assert.Equal(searches, result.PathSearches);
        if (friendly) Assert.Equal(1, Assert.IsType<TransportUnitCommand>(Assert.Single(h.Commands)).DestinationId);
        else Assert.Empty(h.Commands);
    }
}
