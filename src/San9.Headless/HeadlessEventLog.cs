using San9.Application;
using San9.Application.Persistence;
using San9.Core.Domain;
using San9.Core.Simulation;

namespace San9.Headless;

/// <summary>Collects report counters and stages canonical events without retaining the full campaign.</summary>
internal sealed class HeadlessEventLog(string path, HeadlessReport report) : IDisposable
{
    private readonly AtomicFile.Pending _file = new(path);
    private readonly HeadlessReport _report = report;

    public void VerifyReplay(string commandLog, GameSession replayed)
    {
        _file.Stream.Position = 0;
        long eventIndex = 0;
        byte[] expected = [];
        var replay = CommandLogService.Replay(commandLog, replayed, entry =>
        {
            eventIndex++;
            var actual = CanonicalJson.Encode<DomainEvent>(entry);
            if (expected.Length < actual.Length) expected = new byte[actual.Length];
            var bytes = expected.AsSpan(0, actual.Length);
            if (_file.Stream.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false) != bytes.Length ||
                !bytes.SequenceEqual(actual) || _file.Stream.ReadByte() != '\n')
                throw new VerificationException($"Exported log replay differs at event {eventIndex}.");
        });
        if (replay.FirstFailure is { } failure)
            throw new VerificationException($"Exported log replay rejected line {failure.Line}.");
        if (_file.Stream.Position != _file.Stream.Length)
            throw new VerificationException($"Exported log replay missing event {eventIndex + 1}.");
    }

    public void Commit()
    {
        _file.Commit();
        _report.EventLog = path;
    }

    public void Dispose()
    {
        _file.Dispose();
        SetReportScope();
    }

    public void Record(DomainEvent entry)
    {
        _file.Stream.Write(CanonicalJson.Encode<DomainEvent>(entry));
        _file.Stream.WriteByte((byte)'\n');
        if (entry is BattleDamageEvent damage)
        {
            _report.BattleSoldierLoss += damage.SoldierLoss;
            _report.BattleDead += damage.Dead;
        }
        if (entry is UnitTerminatedEvent terminated) _report.UnrecoveredSoldiers += terminated.UnrecoveredSoldiers;
        string? lifecycle = entry switch
        {
            OfficerAppearedEvent => "officer-appeared",
            OfficerDiedEvent e => "officer-died-" + e.Cause.ToString().ToLowerInvariant(),
            OfficerInjuryRecoveredEvent => "injury-recovered",
            FreeOfficerMigratedEvent => "free-officer-migrated",
            OfficerAbilityGrownEvent => "ability-grown",
            TacticProficiencyGrownEvent => "proficiency-grown",
            TacticLearnedEvent => "tactic-learned",
            TraineeEvent => "trainee",
            TacticStudyOfferedEvent => "study-offered",
            TacticStudyDecidedEvent => "study-decided",
            DuelStartedEvent => "duel-started",
            DuelStrikeEvent => "duel-strike",
            DuelCompletedEvent => "duel-completed",
            DuelSuccessionRequestedEvent => "duel-succession-requested",
            _ => null
        };
        if (lifecycle is not null)
            _report.LifecycleEvents[lifecycle] = _report.LifecycleEvents.GetValueOrDefault(lifecycle) + 1;
        string? diplomacyStrategy = entry switch
        {
            GiftResolvedEvent => "gift-resolved",
            PrisonerReturnResolvedEvent => "prisoner-return-resolved",
            CompensationQuotedEvent => "compensation-quoted",
            AttackRequestResolvedEvent => "attack-request-resolved",
            AttackRequestEstablishedEvent => "attack-request-established",
            AttackRequestEndedEvent => "attack-request-ended",
            SurrenderResolvedEvent => "surrender-resolved",
            ForceSurrenderedEvent => "force-surrendered",
            AllianceFormedEvent => "alliance-formed",
            AllianceEndedEvent => "alliance-ended",
            AllianceVictoryEvent => "alliance-victory",
            AllianceParticipationDecidedEvent => "alliance-participation",
            UnitStrategyResolvedEvent strategy => "unit-strategy-" + strategy.Strategy.ToString().ToLowerInvariant(),
            BurnResolvedEvent => "burn-resolved",
            AlienateResolvedEvent => "alienate-resolved",
            SeizeResolvedEvent => "seize-resolved",
            GossipResolvedEvent => "gossip-resolved",
            _ => null
        };
        if (diplomacyStrategy is not null)
            _report.DiplomacyStrategyEvents[diplomacyStrategy] = _report.DiplomacyStrategyEvents.GetValueOrDefault(diplomacyStrategy) + 1;
        if (entry is DevelopmentCompletedEvent developed)
        {
            _report.DevelopmentCommands++;
            string activity = developed.Command.Activity.ToString();
            _report.Activities[activity] = _report.Activities.GetValueOrDefault(activity) + 1;
        }
        if (entry is ResourceChangedEvent resource)
        {
            _report.ResourceShortfall += resource.Shortfall;
            _report.SaturationLoss += resource.SaturationLoss;
        }
        string? military = entry switch
        {
            UnitDeployedEvent => "unit-deployed",
            FacilityConstructionChangedEvent { Phase: "started" } => "construction-started",
            FacilityConstructionChangedEvent { Phase: "completed" } => "construction-completed",
            FacilityConstructionChangedEvent => "construction-changed",
            TacticActivatedEvent => "tactic-activated",
            DuelStartedEvent => "duel-started",
            DuelCompletedEvent => "duel-completed",
            DuelSuccessionRequestedEvent => "duel-succession-requested",
            UnitMovedEvent { Status: NavigationStatus.Unreachable } => "unit-blocked",
            UnitMovedEvent { Status: NavigationStatus.Planning } => "unit-planning",
            UnitMovedEvent { Status: NavigationStatus.Waiting } => "unit-waiting",
            UnitMovedEvent => "unit-moved",
            UnitOrderChangedEvent { Reason: "target-invalid" } => "unit-target-invalid",
            UnitOrderChangedEvent => "unit-order-changed",
              UnitAbsorbedEvent => "unit-absorbed",
              BattleDamageEvent => "battle-damage",
              UnitTerminatedEvent => "unit-terminated",
              SettlementCapturedEvent => "settlement-captured",
              FacilityDestroyedEvent => "facility-destroyed",
              ForceEliminatedEvent => "force-eliminated",
            _ => null
        };
        if (military is not null)
            _report.MilitaryEvents[military] = _report.MilitaryEvents.GetValueOrDefault(military) + 1;
        string? personnel = entry switch
        {
            TaskStartedEvent { Task.Journey: not null } => "journey-started",
            SearchResolvedEvent { DiscoveredOfficerId: not null } => "person-discovered",
            SearchResolvedEvent => "search-no-person",
            RecruitmentResolvedEvent { Success: true } => "recruitment-success",
            RecruitmentResolvedEvent => "recruitment-failure",
            OfficerMovedEvent => "officer-moved",
            AdviserAppointedEvent => "adviser-appointed",
            OfficerRewardedEvent => "officer-rewarded",
            OfficerExiledEvent => "officer-exiled",
            CorpsDissolvedEvent => "corps-dissolved",
            CorpsCreatedEvent => "corps-created",
            CorpsChangedEvent => "corps-changed",
            CorpsLeaderChangedEvent => "corps-leader-changed",
            CommanderChangedEvent => "commander-changed",
            PersonnelReturnedEvent => "personnel-returned",
            PersonnelReturnGroupEvent => "personnel-return-group",
            PersonnelTerritoryTransferredEvent => "personnel-territory-transferred",
            PrisonerReleasedEvent => "prisoner-released",
            OfficeAssignedEvent => "office-assigned",
            TreasureTransferredEvent { Reason: "grant" } => "treasure-granted",
            TreasureTransferredEvent { Reason: "confiscate" } => "treasure-confiscated",
            _ => null
        };
        if (personnel is null) return;
        _report.PersonnelEvents[personnel] = _report.PersonnelEvents.GetValueOrDefault(personnel) + 1;
        _report.Goal = "G04";
        _report.Scope = "Personnel, corps governance and economic cycles; recorded event counts describe exercised paths, not every G04 acceptance case. No warfare or complete strategic AI.";
    }

    private void SetReportScope()
    {
        if (_report.MilitaryEvents.Count > 0)
        {
            _report.Goal = "G05";
            _report.Scope = "Military deployment, daily movement and transport/return through public commands; event counts describe exercised paths, not every G05 acceptance case. Combat and complete strategic AI remain pending.";
        }
        if (_report.MilitaryEvents.ContainsKey("battle-damage"))
        {
            _report.Goal = "G06";
            _report.Scope = "Ordinary battles, capture, force elimination and deterministic replay; event counts describe exercised paths. Advanced warfare and complete strategic AI remain pending.";
        }
        if (_report.MilitaryEvents.Keys.Any(key => key.StartsWith("construction-", StringComparison.Ordinal) || key == "tactic-activated"))
        {
            _report.Goal = "G07";
            _report.Scope = "Construction or tactics through public simulation and deterministic replay; event counts describe exercised paths, not complete G07 acceptance.";
        }
        if (_report.DiplomacyStrategyEvents.Count > 0)
        {
            _report.Goal = "G08";
            _report.Scope = "Diplomacy or strategies through public commands, explicit player decisions, save and replay; event counts describe exercised paths, not complete G08 acceptance or full strategic AI.";
        }
        if (_report.LifecycleEvents.Count > 0)
        {
            _report.Goal = "G09";
            _report.Scope = "Lifecycle and duel event counts describe exercised paths through public simulation, save and replay; they do not imply every lifecycle branch or full strategic AI was exercised.";
        }
    }
}
