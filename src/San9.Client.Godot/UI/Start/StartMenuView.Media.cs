using Godot;
using San9.Client.Godot.Profiles;
using San9.Client.Godot.Settings;

namespace San9.Client.Godot;

public partial class StartMenuView
{
    internal PlayerProfileSession Profile { get; init; } = null!;
    public SceneMusicPlayer Music { get; init; } = null!;
    public string MenuTrack { get; init; } = "";
    public UserSettings Settings { get; init; } = UserSettings.Default;
    private MediaBrowserView? _mediaBrowser;
    private MovieGalleryState? _gallery;
    private string? _profileNotice;

    private void LoadGallery()
    {
        if (Definition.Media is not { } media) return;
        try { Profile.Load(); Profile.RetrySave(); }
        catch (Exception error)
        {
            _profileNotice = Profile.Current is null ? "无法读取玩家档案。" : "影片解锁进度保存失败，稍后将重试。";
            GD.PushWarning(_profileNotice + error.Message);
        }
        if (Profile.Current is { } current) _gallery = new(media, current);
    }

    private void OpenMedia(bool gallery)
    {
        var media = Definition.Media!;
        var page = gallery ? media.Gallery : media.Music;
        TextureScope? scope = null;
        Task Prepare(CancellationToken token)
        {
            scope = Service.CreateScope(Service.LibraryAssets);
            var sprites = page.Sprites().Append(SelectionDefinition.Back).Append(Definition.Help).Append(Definition.Close);
            if (gallery)
                sprites = sprites.Concat(media.Tabs).Concat(page.Rows.Where(_gallery!.Unlocked).Select(r => r.Preview!));
            else
                sprites = sprites.Append(media.Marker).Append(media.EmptyTrack);
            scope.Request(sprites.Select(s => s.Asset));
            return scope.WaitUntilReadyAsync(token);
        }
        void ShowPage()
        {
            var view = new MediaBrowserView
            {
                Name = gallery ? "MovieGallery" : "MusicHall", Size = Size, Textures = scope!,
                Media = media, Gallery = gallery ? _gallery : null, Music = Music, MenuTrack = MenuTrack,
                Help = Definition.Help, Close = Definition.Close, QuitRequested = RequestQuit,
                Back = SelectionDefinition.Back, BackLabel = SelectionDefinition.BackLabel, Settings = Settings
            };
            view.Closed = () =>
            {
                RemoveChild(view);
                view.QueueFree();
                _mediaBrowser = null;
                _artwork.MenuVisible = true;
                _controls.Show();
                _controls.GetNode<StartMenuButton>(gallery ? "gallery" : "music").GrabFocus();
            };
            _mediaBrowser = view;
            AddChild(view);
            scope = null; // The page now owns its texture leases.
            view.FocusSelection();
        }
        OpenPage(Prepare, ShowPage, () => scope?.Dispose());
    }
}
