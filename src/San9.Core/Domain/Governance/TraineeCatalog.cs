using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace San9.Core.Domain;

public sealed record TraineeSurname([property: JsonRequired] string Name, [property: JsonRequired] int FlagGlyph);
public enum PortraitGender { Unspecified, Male, Female }
public sealed record TraineePortrait([property: JsonRequired] string Key, [property: JsonRequired] PortraitGender Gender);

/// <summary>Curriculum order is independent of the authored tactic IDs. Repeated given names carry weight.</summary>
public sealed record TraineeCatalog(
    [property: JsonRequired] ImmutableArray<TraineeSurname> Surnames,
    [property: JsonRequired] ImmutableArray<string> MaleNames,
    [property: JsonRequired] ImmutableArray<string> FemaleNames,
    [property: JsonRequired] ImmutableArray<TraineePortrait> Portraits,
    [property: JsonRequired] ImmutableArray<int> Curriculum)
{
    public void Validate(IEnumerable<TacticRule> tactics)
    {
        if (Surnames.IsDefaultOrEmpty || Surnames.Any(s => s is null || !Valid(s.Name) || s.FlagGlyph < -1) ||
            Surnames.Select(s => s.Name).Distinct(StringComparer.Ordinal).Count() != Surnames.Length ||
            MaleNames.IsDefaultOrEmpty || FemaleNames.IsDefaultOrEmpty || MaleNames.Concat(FemaleNames).Any(n => !Valid(n)) ||
            (long)Surnames.Length * Math.Max(MaleNames.Length, FemaleNames.Length) > int.MaxValue ||
            Portraits.IsDefault || Portraits.Any(p => p is null || string.IsNullOrWhiteSpace(p.Key) || !Enum.IsDefined(p.Gender)) ||
            Portraits.Select(p => p.Key).Distinct(StringComparer.Ordinal).Count() != Portraits.Length)
            throw new ArgumentException("Invalid trainee identity catalog.");
        if (Curriculum.IsDefault || Curriculum.Length != 31 || Curriculum.Distinct().Count() != Curriculum.Length)
            throw new ArgumentException("Expected 31 distinct training tactics.");
        var categories = tactics.ToDictionary(t => t.Id, t => t.Category);
        for (int i = 0; i < Curriculum.Length; i++)
            if (categories.GetValueOrDefault(Curriculum[i]) != (i < 15 ? i / 3 : 5 + (i - 15) / 4))
                throw new ArgumentException($"Invalid training tactic at position {i}.");
    }

    private static bool Valid(string name) => !string.IsNullOrWhiteSpace(name) && !name.Any(char.IsControl);
}
