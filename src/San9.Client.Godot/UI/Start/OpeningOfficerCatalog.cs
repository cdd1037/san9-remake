using San9.Application.Authoring;
using San9.Application.Presentation;
using San9.Content.Authoring;
using San9.Content.Scenarios;
using San9.Content.Text;
using San9.Core.Simulation;

namespace San9.Client.Godot;

/// <summary>The opening roster has its own summary followed by the nine shared tactics pages.</summary>
public static class OpeningOfficerCatalog
{
    internal static IReadOnlyList<CatalogPage> Pages(ScenarioInitialState source, TextCatalog texts, OpeningAction mode)
    {
        var columns = OfficerCatalog.CorePages[0].Columns.Take(6).ToList();
        if (mode != OpeningAction.Create)
        {
            var personal = OfficerCatalog.CorePages[3].Columns.ToDictionary(c => c.Id);
            columns.InsertRange(1, [personal["age"], personal["parent"]]);
            columns.Add(personal["personality"]);
            columns.Add(new("appearance-year", "登场年", 8, CatalogAlignment.Right));
            if (mode == OpeningAction.Cancel) columns.Add(new("destination", "地域", 10, CatalogAlignment.Center));
        }
        var summary = new CatalogPage(mode == OpeningAction.Create ? "君主" : "部署", columns.ToArray());
        return [summary, .. OfficerCatalog.Pages(source.Information.Tactics, source.Military?.Tactics ?? [], texts).Skip(4)];
    }

    public static CatalogCell Cell(OfficerDefaults person, string field, NewGameDraft? draft = null)
    {
        if (field.StartsWith("mastery.", StringComparison.Ordinal))
        {
            bool mastered = person.MasteredCategories.Contains(int.Parse(field.AsSpan(8)));
            return new(mastered ? "☆" : "", mastered ? 1 : 0);
        }
        if (field.StartsWith("proficiency.", StringComparison.Ordinal)) return person.TacticProficiencies[int.Parse(field.AsSpan(12))];
        if (field.StartsWith("tactic.", StringComparison.Ordinal))
        {
            bool learned = person.LearnedTactics.Contains(int.Parse(field.AsSpan(7)));
            return new(learned ? "○" : "", learned ? 1 : 0);
        }
        if (field == "destination" && draft is not null)
        {
            if (draft.Setup.AppearanceIds.Contains(person.Id)) return "随机地域";
            if (draft.Setup.Placements.FirstOrDefault(p => p.OfficerId == person.Id) is { } placement)
                return draft.Text.Resolve(draft.Source.Settlements.Single(s => s.Id == placement.CityId).NameKey);
            return CatalogCell.Unavailable;
        }
        return field switch
        {
            "age" when draft is not null => Age(person, draft.Source),
            "parent" => person.ParentId is int id && draft?.Source.OfficerCatalog.GetValueOrDefault(id) is { } parent
                ? new(parent.Name, id) : new("", IsUnavailable: true),
            "personality" => new(OfficerCatalog.PersonalityName(person.Personality), -person.Personality),
            "appearance-year" => new(CalendarText.Year(person.AppearanceYear), person.AppearanceYear),
            "name" => person.Name, "leadership" => person.Leadership, "war" => person.War,
            "intelligence" => person.Intelligence, "politics" => person.Politics,
            "learned" => person.LearnedTactics.Count, _ => throw new ArgumentOutOfRangeException(nameof(field))
        };
    }

    private static CatalogCell Age(OfficerDefaults person, ScenarioInitialState source)
    {
        if (!source.Information.ShowOfficerAges) return new("**", IsUnavailable: true);
        if (person.AgeAtScenarioStart is int offset) return offset + 1L;
        if (person.BirthYear == 0 || person.BirthYear > source.Year) return CatalogCell.Unavailable;
        return GameYear.InclusiveYears(person.BirthYear, source.Year);
    }
}
