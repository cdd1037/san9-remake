using Godot;
using San9.Application.Persistence;
using San9.Client.Godot.Persistence;

namespace San9.Client.Godot;

public partial class StartMenuView
{
    public SlotSaveStore Store { get; init; } = null!;
    public Func<SlotSaveDocument, Task> LoadGame { get; init; } = null!;
    private readonly SaveLoadBrowser _browser = new();
    private readonly CancellationTokenSource _lifetime = new();
    private SaveLoadView? _loadView;
    private Control? _loadRoot;
    private bool _loading;

    private void OpenLoad() => OpenPage(PrepareLoad, ShowLoad);

    private Task PrepareLoad(CancellationToken token)
    {
        _menuSkin.RequestPrefixes("save-load-", "message-");
        return Task.WhenAll(_browser.ReadCatalogAsync(Store, token), _menuSkin.WaitUntilReadyAsync(token));
    }

    private void ShowLoad()
    {
        _browser.Open(SaveLoadMode.Load, Preferences.Current.SaveLoadPage);
        _loadView = new SaveLoadView { State = _browser, Preferences = Preferences, Textures = _menuSkin, Service = Service,
            Closed = CloseLoad, Requested = LoadSlot };
        _loadRoot = OverlayPage.Create(_loadView, Colors.Black);
        AddChild(_loadRoot);
    }

    private void CloseLoad()
    {
        if (_loading) return;
        _browser.Close();
        if (_loadRoot is not null) { RemoveChild(_loadRoot); _loadRoot.QueueFree(); }
        _loadRoot = null; _loadView = null;
        _artwork.MenuVisible = true; _controls.Show();
        _controls.GetNode<StartMenuButton>("load-game").GrabFocus(); RestorePrompt();
    }

    private async void LoadSlot(SaveSlotRequest request)
    {
        if (_loading) return;
        _loading = true;
        var token = _lifetime.Token;
        try
        {
            var document = await Task.Run(() => request.AutoSaveSlot is { } slot
                ? Store.ReadAutoSaveDocument(slot) : Store.ReadDocument(request.Slot), token);
            token.ThrowIfCancellationRequested();
            await LoadGame(document);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (!token.IsCancellationRequested)
                _loadView!.ShowNotice("载入失败：\n" + (error is SaveException save ? SaveFailureMessages.Describe(save) : error.Message));
            GD.PushWarning(error.ToString());
        }
        finally
        {
            if (!token.IsCancellationRequested) _loading = false;
        }
    }
}
