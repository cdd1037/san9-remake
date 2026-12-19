using San9.Core.Domain;

namespace San9.Core.Simulation;

internal readonly record struct ResponseResolution(CommandRejection Rejection, GameClock? ResumeFrom = null);

/// <summary>Resolves mandatory decisions and selects the pipeline stage to resume.</summary>
internal static class PendingResponseCoordinator
{
    internal static bool IsResponse(GameCommand command) => command is
        ChooseSnipingSuccessorCommand or ChooseCapturedRulerDispositionCommand or RespondEmperorTransferCommand or
        ChooseCountryTitleCommand or RespondOfficeRequestCommand or ChooseDuelSuccessorCommand or
        AllianceParticipationCommand or RespondDailyTaskCommand or ChooseExecutionSuccessorCommand or
        ChooseNaturalSuccessorCommand or ChooseTacticStudentCommand or ChooseTrainingCommand;

    internal static ResponseResolution Resolve(WorldMutation mutation, GameCommand command,
        SimulationRules rules, ResolutionPipeline pipeline, List<DomainEvent> events)
    {
        if (mutation.Simulation.PendingEvent is { } pending)
        {
            var rejection = command switch
            {
                RespondOfficeRequestCommand office => OfficeRequests.Respond(mutation, rules, office, events),
                AllianceParticipationCommand alliance => AllianceFormation.Respond(mutation, alliance, rules, events),
                ChooseNaturalSuccessorCommand natural => NaturalMortality.Respond(mutation, natural, rules, events),
                RespondEmperorTransferCommand transfer => EmperorTransfer.Respond(mutation, rules, transfer, events),
                ChooseCountryTitleCommand title => PoliticalEvents.Respond(mutation, rules, title, events),
                _ => CommandRejection.InvalidDecision
            };
            // An answer can queue another decision in the same stage or end the game.
            if (rejection == CommandRejection.None && mutation.Simulation.PendingEvent is null &&
                mutation.Simulation.Boundary != SimulationBoundary.Terminal)
                pipeline.Prepare(mutation, events, pending.Stage);
            return new(rejection);
        }

        GameClock? resume = null;
        switch (command)
        {
            case ChooseTrainingCommand training:
                var trainingRejection = TraineeDevelopment.Respond(mutation, training, rules, events);
                if (trainingRejection == CommandRejection.None && mutation.Simulation.PendingTraining is null)
                    ThreeVisits.EnterControl(mutation, rules, events);
                return new(trainingRejection);
            case ChooseTacticStudentCommand student:
                var studyRejection = TacticStudy.Respond(mutation, student, rules, events);
                if (studyRejection != CommandRejection.None) return new(studyRejection);
                if (mutation.Simulation.PendingTacticStudy is null)
                    pipeline.Prepare(mutation, events, ResolutionStage.QuarterStudyOffers);
                break;
            case ChooseSnipingSuccessorCommand snipingSuccessor:
                var sniping = mutation.Simulation.PendingSniping!;
                if (sniping.RulerId != snipingSuccessor.RulerId || snipingSuccessor.SuccessorId is int heir &&
                    !RulerSuccession.IsCandidate(mutation, sniping.RulerId, heir)) return new(CommandRejection.InvalidDecision);
                int snipingHeir = snipingSuccessor.SuccessorId ?? RulerSuccession.Automatic(mutation, mutation.Officers[sniping.RulerId])!.Id;
                pipeline.ResumeSniping(mutation, events, snipingHeir);
                resume = sniping.Exchange!.XunStarted;
                break;
            case ChooseDuelSuccessorCommand duelSuccessor:
                var duel = mutation.Simulation.PendingDuel!;
                if (duel.Aftermath.PendingRulerId != duelSuccessor.RulerId ||
                    duelSuccessor.SuccessorId is int selected && !RulerSuccession.IsCandidate(mutation, duelSuccessor.RulerId, selected))
                    return new(CommandRejection.InvalidDecision);
                int duelHeir = duelSuccessor.SuccessorId ?? RulerSuccession.Automatic(mutation, mutation.Officers[duelSuccessor.RulerId])!.Id;
                pipeline.ResumeDuel(mutation, events, duelHeir);
                resume = duel.XunStarted;
                break;
            case ChooseCapturedRulerDispositionCommand disposition:
                var captive = mutation.Simulation.PendingCapturedRuler!;
                if (disposition.RulerId != captive.RulerId || !Enum.IsDefined(disposition.Action)) return new(CommandRejection.InvalidDecision);
                mutation.SetSimulation(mutation.Simulation with { PendingCapturedRuler = null, Boundary = SimulationBoundary.Stable });
                CapturedRulerDisposition.Resolve(mutation, rules, events, captive, disposition.Action);
                if (!mutation.Simulation.HasPendingDailyResolution)
                    pipeline.FinishDay(mutation, events, captive.XunStarted, captive.RulerId);
                resume = captive.XunStarted;
                break;
            case ChooseExecutionSuccessorCommand successor:
                var executionPending = mutation.Simulation.PendingExecutionSuccession!;
                var successionRejection = PrisonerExecution.Respond(mutation, successor, rules, events);
                if (successionRejection != CommandRejection.None) return new(successionRejection);
                if (executionPending.XunStarted is { } executionStart)
                {
                    pipeline.FinishDay(mutation, events, executionStart, executionPending.RulerId);
                    resume = executionStart;
                }
                break;
            case RespondDailyTaskCommand response:
                var waiting = mutation.Simulation.PendingDailyTask!;
                if (waiting.RemainingTaskIds[0] != response.TaskId) return new(CommandRejection.InvalidDecision);
                var respondingTask = mutation.Simulation.Tasks.Single(t => t.Id == response.TaskId);
                if (response.Step != respondingTask.ResolutionStep) return new(CommandRejection.InvalidDecision);
                if (response.MerchantInvestment is not null && respondingTask.SearchEncounter is not MerchantInvestmentEncounter ||
                    response.CountryTitleId is not null && respondingTask.SearchEncounter is not ShanyangGongEncounter ||
                    !rules.FindTask(respondingTask.Kind)!.AcceptsResponse(mutation, respondingTask, response))
                    return new(CommandRejection.InvalidDecision);
                pipeline.Respond(mutation, response, events);
                resume = waiting.XunStarted;
                break;
            default: throw new ArgumentException("Not a response command.", nameof(command));
        }
        return new(CommandRejection.None, resume);
    }
}
