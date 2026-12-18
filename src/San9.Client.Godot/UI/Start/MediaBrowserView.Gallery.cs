using Godot;
using San9.Content.Packages;

namespace San9.Client.Godot;

internal partial class MediaBrowserView
{
    private readonly List<StartMenuButton> _tabs = [];
    private readonly CancellationTokenSource _lifetime = new();
    private MovieCatalog? _catalog;
    private bool _playing;

    private void BuildGallery()
    {
        var heading = new Label { Text = Media.GalleryHeading, MouseFilter = MouseFilterEnum.Ignore };
        AddChild(heading);
        _text.ApplyAtGlyphCell(heading, new(18, Colors.White, GameTextEffect.Outline, Colors.Black), new(18, 77));
        for (int index = 0; index < Media.Tabs.Length; index++)
        {
            int page = index;
            var tab = Button(Media.Tabs[index], $"Page{index + 1}", (index + 1).ToString(),
                textRole: GameButtonTextRole.Help);
            tab.ToggleMode = true;
            tab.Pressed += () => ChangePage(page);
            tab.FocusEntered += RestorePrompt;
            _tabs.Add(tab);
        }
        BuildRows();
    }

    private void ChangePage(int page)
    {
        if (Gallery!.Page != page)
        {
            Gallery.SelectPage(page);
            foreach (var button in _rows.Values)
            {
                RemoveChild(button);
                button.QueueFree();
            }
            _rows.Clear();
            BuildRows();
        }
        _tabs[page].SetPressedNoSignal(true);
        FocusSelection();
    }

    private void BuildRows()
    {
        var gallery = Gallery!;
        RestorePrompt();
        for (int i = 0; i < _tabs.Count; i++) _tabs[i].SetPressedNoSignal(i == gallery.Page);
        int index = 0;
        foreach (var row in gallery.Rows)
        {
            bool unlocked = gallery.Unlocked(row);
            var button = Button(row.Button, $"Movie{++index}", unlocked ? row.Title : "",
                new(128, 48), disabled: !unlocked, inset: 12);
            _rows.Add(row, button);
            if (!unlocked) continue;
            button.MouseEntered += () => _hint.Text = Page.Hint;
            button.FocusEntered += () =>
            {
                gallery.Select(row);
                _hint.Text = Page.Hint;
                QueueRedraw();
            };
            button.MouseExited += RestorePrompt;
            button.Pressed += () => Replay(row.Role);
        }
        QueueRedraw();
    }

    private async void Replay(string role)
    {
        if (_playing) return;
        if (!Settings.MoviesEnabled) { _hint.Text = "影片播放已关闭。"; return; }
        _playing = true;
        var token = _lifetime.Token;
        SceneMovieView? view = null;
        try
        {
            _catalog ??= await MovieCatalogFiles.LoadAsync(Music.ContentRoot, token);
            token.ThrowIfCancellationRequested();
            if (!_catalog.Movies.TryGetValue(role, out string? path))
            {
                _hint.Text = "未安装这段影片。";
                return;
            }
            view = new SceneMovieView { Name = "Replay", Size = Size, SoundEnabled = Settings.SoundEnabled,
                MoviePath = PackageFiles.ResolveRead(Music.ContentRoot, path) };
            Music.SetMapTrack(null);
            AddChild(view);
            await view.Completion.WaitAsync(token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (!token.IsCancellationRequested) _hint.Text = "无法播放这段影片。";
            GD.PushWarning(error.ToString());
        }
        finally
        {
            if (!token.IsCancellationRequested && view is not null)
            {
                RemoveChild(view);
                view.QueueFree();
                Music.SetMapTrack(MenuTrack);
                FocusSelection();
            }
            _playing = false;
        }
    }
}
