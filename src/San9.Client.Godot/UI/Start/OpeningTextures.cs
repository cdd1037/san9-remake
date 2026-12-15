using San9.Content.Interface;

namespace San9.Client.Godot;

/// <summary>One opening menu owns the artwork and skin shared by all new-game pages.</summary>
public sealed class OpeningTextures : IDisposable
{
    public TextureService Service => Art.Service;
    public StartMenuSprite Help { get; }
    public StartMenuSprite Close { get; }
    public TextureScope Art { get; }
    public TextureScope Skin { get; }

    public OpeningTextures(TextureService service, ScenarioSelectionPresentation selection, StartMenuPresentation menu)
    {
        Help = menu.Help;
        Close = menu.Close;
        var roles = service.Roles.ToDictionary();
        foreach (var (role, asset) in selection.Forces.MapSkin) roles[role] = asset;
        Art = service.CreateScope(service.LibraryAssets);
        Skin = service.CreateScope(roles);
        Art.Request(selection.Assets.Concat([Help.Asset, Close.Asset]));
        Skin.RequestPrefixes("opening-", "information-", "catalog-", "dialog-", "deployment-number-", "message-", "text-icon-");
    }

    public Task WaitUntilReadyAsync(CancellationToken token) =>
        Task.WhenAll(Art.WaitUntilReadyAsync(token), Skin.WaitUntilReadyAsync(token));

    public void Dispose() { Art.Dispose(); Skin.Dispose(); }
}
