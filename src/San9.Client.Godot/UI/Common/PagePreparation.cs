namespace San9.Client.Godot;

/// <summary>Keep the current page until the replacement is ready. Fast paths never show a busy state.</summary>
internal static class PagePreparation
{
    public static async Task WaitAsync(Task preparation, Action showBusy, CancellationToken token)
    {
        if (!preparation.IsCompleted)
        {
            await Task.WhenAny(preparation, Task.Delay(250, token));
            if (!preparation.IsCompleted && !token.IsCancellationRequested) showBusy();
        }
        await preparation.WaitAsync(token);
        token.ThrowIfCancellationRequested();
    }
}
