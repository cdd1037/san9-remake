using San9.Application.Profiles;

namespace San9.Client.Godot.Profiles;

/// <summary>One profile across menu and world replacements. Failed writes remain pending.</summary>
internal sealed class PlayerProfileSession(PlayerProfileStore store)
{
    public PlayerProfile? Current { get; private set; }
    private PlayerProfile? _pending;

    public void Load() => Current ??= store.Load();

    public static bool HasMovie(PlayerProfile profile, string role) =>
        profile.CompletedMilestones.Contains("movie:" + role);

    public void RecordMovieRequest(string role)
    {
        Load();
        var updated = (_pending ?? Current!).Complete("movie:" + role);
        if (updated == Current) return;
        _pending = updated;
        RetrySave();
    }

    public void RetrySave()
    {
        if (_pending is null) return;
        store.Save(_pending);
        Current = _pending;
        _pending = null;
    }
}
