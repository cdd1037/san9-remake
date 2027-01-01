using System.Collections.Immutable;
using San9.Core.Domain;
using static San9.Core.Simulation.TrainingStats;

namespace San9.Core.Simulation;

/// <summary>One player entry, resumed only by a validated training answer. Never runs on save restoration.</summary>
internal sealed partial class TraineeDevelopment
{
    private readonly WorldMutation _world;
    private readonly TraineeRules _rules;
    private readonly List<DomainEvent> _events;
    private readonly TrainingRolls _rolls;
    private TraineeState _student;
    private int Force => _student.ForceId;
    private OfficerState Ruler => _world.Officers[_world.Forces[Force].LeaderId!.Value];
    private OfficerState Mentor => _world.Officers[_student.MentorId!.Value];

    private TraineeDevelopment(WorldMutation world, TraineeRules rules, List<DomainEvent> events, TraineeState student, int index = 0)
    {
        _world = world;
        _rules = rules;
        _events = events;
        _student = student;
        _rolls = new(world, student.Abilities, index);
    }

    internal static void EnterControl(WorldMutation world, SimulationRules rules, List<DomainEvent> events)
    {
        var sim = world.Simulation;
        if (sim.Boundary != SimulationBoundary.Stable || sim.ActiveControl >= sim.Controls.Length ||
            !world.Companion.TraineeDevelopmentEnabled || rules.Personnel.Training is not { } training) return;
        var seat = sim.Controls[sim.ActiveControl];
        if (seat.Kind != ControllerKind.Player || !sim.Trainees.TryGetValue(seat.ForceId, out var student) ||
            world.Forces[seat.ForceId].LeaderId is not int leader ||
            !world.Officers.TryGetValue(leader, out var ruler) || !ruler.IsServing || ruler.OwnerId != seat.ForceId) return;
        var entry = new TraineeDevelopment(world, training, events, student);
        entry.Advance();
    }

    internal static CommandRejection Respond(WorldMutation world, ChooseTrainingCommand answer, SimulationRules rules,
        List<DomainEvent> events)
    {
        var sim = world.Simulation;
        if (sim.PendingTraining is not { } pending || answer.IssuerId != pending.ForceId ||
            pending.Choice != answer.Choice || !pending.Options.Contains(answer.Selection) ||
            rules.Personnel.Training is not { } training) return CommandRejection.InvalidDecision;
        var entry = new TraineeDevelopment(world, training, events, sim.Trainees[pending.ForceId], pending.RollIndex);
        world.SetSimulation(sim with { Boundary = SimulationBoundary.Stable, PendingTraining = null });
        entry.Continue(pending, answer.Selection);
        return CommandRejection.None;
    }

    private TraineeEvent Notice(TrainingNotice notice, int? code = null) =>
        new(_world.Clock, Force, _student.Identity, notice, _student.MentorId, code);

    private bool Serving(int? id) => id is int key && _world.Officers.TryGetValue(key, out var officer) &&
        officer.IsServing && officer.OwnerId == Force;

    private IEnumerable<OfficerState> Teachers() =>
        _world.OwnedOfficers(Force).Where(p => p.IsServing).OrderBy(p => p.Id);

    private IEnumerable<OfficerState> OtherTeachers() =>
        Teachers().Where(p => p.Id != _student.MentorId && p.Id != Ruler.Id);

    internal static int ActivationChance(int graduates, int people) => Math.Max(10 * (10 - graduates) - people, 10);

    private void Advance()
    {
        if (_student.Stage == TraineeStage.AwaitingPlacement)
        {
            Place();
            return;
        }
        if (_student.Stage == TraineeStage.Waiting)
        {
            Activate();
            return;
        }

        bool returning = _student.Away;
        if (returning)
        {
            if (!_rolls.Chance(5 * _student.Remaining) && !_rolls.Chance(2 * _student.Righteousness + 10))
            {
                if (_rolls.Chance(100 / (_student.Remaining + 3)))
                {
                    _events.Add(Notice(TrainingNotice.Lost, _student.History[^1]));
                    Remove();
                }
                return;
            }
            _student = _student with { Away = false };
            _events.Add(Notice(TrainingNotice.Returned, _student.History[^1]));
        }
        else if (_student.Remaining > 0) _student = _student with { Remaining = _student.Remaining - 1 };

        if (!Serving(_student.MentorId))
        {
            SelectMentor();
            return;
        }
        if (!returning) Schedule();
        if (_world.Simulation.PendingTraining is null) Finish();
    }

    private void Activate()
    {
        if (_world.Clock.Day > 10 || _world.Clock.DayNumber - _world.Simulation.Started.DayNumber < 10) return;
        var people = _world.OwnedOfficers(Force).ToArray();
        int trained = people.Count(p => _world.Simulation.Graduates.ContainsKey(p.Id));
        if (!people.Any(p => p.IsServing) || !_rolls.Chance(ActivationChance(trained, people.Length))) return;
        if (!Serving(_student.DiscovererId))
        {
            int strongest = Enumerable.Range(0, 4).MaxBy(i => Get(_student.Current, i));
            int id = Teachers().OrderBy(p => p.Id == Ruler.Id).ThenByDescending(p => Get(_world.Abilities(p), strongest))
                .ThenBy(p => p.Id).First().Id;
            // A captive can still belong to the force. Only repair the discovery reference if it left.
            _student = _world.AllOfficers[_student.DiscovererId].OwnerId == Force
                ? _student with { SubstituteIntroducerId = id }
                : _student with { DiscovererId = id };
        }
        _events.Add(Notice(TrainingNotice.Discovered));
        SelectMentor();
    }

    private void SelectMentor(int? changingEvent = null)
    {
        var choices = changingEvent.HasValue ? OtherTeachers() : Teachers();
        var options = choices.Select(p => p.Id).ToImmutableArray();
        if (options.IsEmpty) { Store(); return; }
        Offer(TrainingChoice.Mentor, options, changingEvent: changingEvent);
    }

    private void Offer(TrainingChoice choice, ImmutableArray<int> options, int? mentor = null, int? fallback = null,
        int? changingEvent = null)
    {
        var sim = _world.Simulation;
        _world.SetSimulation(sim with
        {
            Boundary = SimulationBoundary.AwaitingDecision,
            Trainees = sim.Trainees.SetItem(Force, _student),
            PendingTraining = new(Force, choice, options, _rolls.Index, mentor, fallback, changingEvent)
        });
    }

    private void Continue(TrainingDecision pending, int selection)
    {
        switch (pending.Choice)
        {
            case TrainingChoice.Mentor:
                Offer(TrainingChoice.Policy, [0, 1, 2], selection, changingEvent: pending.ChangingEvent);
                return;
            case TrainingChoice.Policy:
                bool initial = _student.Stage == TraineeStage.Waiting;
                var policy = (TrainingPolicy)selection;
                _student = _student with
                {
                    Stage = TraineeStage.Training, MentorId = pending.SelectedMentor, Policy = policy,
                    Evaluation = policy == TrainingPolicy.Personal ? 2 : 1,
                    Remaining = initial ? 9 : _student.Remaining
                };
                _events.Add(Notice(initial ? TrainingNotice.Started : TrainingNotice.ChangedMentor, pending.ChangingEvent));
                break;
            case TrainingChoice.Lesson:
                int lesson = selection == TrainingLessons.DelegateToMentor ? pending.Fallback!.Value : selection;
                Reward(25, new TrainingLessons(_rules, Mentor, _student).Study(lesson, _rolls), lesson);
                break;
            default:
                throw new InvalidOperationException("Unknown training decision.");
        }
        Finish();
    }

    private void Finish()
    {
        if (!_student.Away)
        {
            if (_student.Remaining is 8 or 6 or 4 or 2) Grow();
            if (_student.Remaining == 5 && !_student.Extended)
            {
                _events.Add(Notice(TrainingNotice.Midpoint) with { Practice = _student.MidpointPractice });
                _student = _student with { MidpointPractice = null };
            }
            if (_student.Remaining == 0)
            {
                _student = _student with { Stage = TraineeStage.AwaitingPlacement };
                _events.Add(Notice(TrainingNotice.Completed));
                Place();
                return;
            }
        }
        Store();
    }

    private void Store() => _world.SetSimulation(_world.Simulation with
        { Trainees = _world.Simulation.Trainees.SetItem(Force, _student) });

    private void Remove() => _world.SetSimulation(_world.Simulation with
        { Trainees = _world.Simulation.Trainees.Remove(Force) });

    private void Place()
    {
        var ruler = Ruler;
        if (PersonnelLocations.ServicePlace(_world, ruler) is not int location ||
            !_world.Settlements.TryGetValue(location, out var place) || place.OwnerId != Force || !PersonnelLocations.CanReceive(place))
        {
            Store();
            return;
        }

        int last = Math.Max(_world.AllOfficers.Keys.Max(), _rules.OfficerNames.Keys.DefaultIfEmpty(-1).Max());
        int id = last < int.MaxValue ? last + 1 :
            Enumerable.Range(0, int.MaxValue).First(i => !_world.AllOfficers.ContainsKey(i) && !_rules.OfficerNames.ContainsKey(i));
        var identity = _student.Identity;
        var graduate = new TraineeGraduate(identity, Force, ruler.Id, _world.Forces[Force].CountryTitleId,
            _student.DiscovererId, _student.MentorId!.Value, _student.Policy,
            _world.Clock, _student.Initial, _student.Abilities, _student.Proficiencies, _student.History);
        var officer = new OfficerState(id, Force, location, _student.Abilities, false)
        {
            BirthYear = identity.BirthYear, AppearanceYear = _world.Clock.Year, StatusStartYear = _world.Clock.Year,
            Surname = identity.Surname, IsFemale = identity.Female, Affinity = _student.Affinity,
            Righteousness = _student.Righteousness, Ambition = _student.Ambition, Personality = _student.Personality,
            LifespanTier = _student.LifespanTier, LearnedTactics = _student.LearnedTactics,
            MasteredCategories = _student.MasteredCategories, TacticProficiencies = _student.Proficiencies
        };
        int loyalty = 75 + (50 - Distance(ruler.Affinity, officer.Affinity)) / 2;
        _world.AddOfficer(officer.WithLoyaltyDefault(_world.DefaultLoyalty).WithLoyalty(Force, loyalty));
        var sim = _world.Simulation;
        _world.SetSimulation(sim with { Graduates = sim.Graduates.Add(id, graduate), Trainees = sim.Trainees.Remove(Force) });
        _events.Add(Notice(TrainingNotice.Promoted) with { Promotion = new(_world.Officers[id], graduate) });
    }
}
