using San9.Application.Authoring;
using San9.Content.Packages;

namespace San9.Client.Godot;

/// <summary>Shares the current row between page preparation, focus changes and confirmation.</summary>
internal sealed class OpeningPreparation(PlayerContentPaths player) : IDisposable
{
    private readonly CancellationTokenSource _lifetime = new();
    private OpeningScenarioReader? _reader;
    private string? _id;
    private ScenarioPreparation<OpeningAvailability>? _row;

    public ScenarioPreparation<OpeningAvailability> Preview(string id)
    {
        if (_row is not null && id == _id) return _row;
        _row?.Dispose();
        var reader = _reader ??= new(player, _lifetime.Token);
        _id = id;
        _row = new(token => Task.Run(async () => OpeningAvailability.From(await reader.LoadRosterAsync(id, token)), token));
        _ = ObserveAsync(_row.PrepareAsync());
        return _row;
    }

    // An abandoned hover has no error UI. Selection retries failed reads and reports persistent failures.
    private static async Task ObserveAsync(Task task) => await task.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);

    public Task<NewGameDraft> LoadDraftAsync(string id, CancellationToken token)
    {
        // Reuse the library once. Retries and editor saves must read a new snapshot.
        var reader = _reader ?? new OpeningScenarioReader(player, token);
        _reader = null;
        _row?.Dispose();
        _row = null;
        return Task.Run(async () =>
        {
            var content = await reader.LoadDraftAsync(id, token);
            return new NewGameDraft(content.Scenario, content.Text, content.IllustrationRoles);
        }, token);
    }

    public void Dispose()
    {
        _row?.Dispose();
        _lifetime.Cancel();
        _lifetime.Dispose();
    }
}
