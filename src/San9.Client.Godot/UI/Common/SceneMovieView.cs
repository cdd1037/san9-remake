using Godot;
using San9.Application.Presentation;

namespace San9.Client.Godot;

public partial class SceneMovieView : ModalView
{
    public string MoviePath { get; init; } = "";
    public bool SoundEnabled { get; init; }
    public MovieBackdrop Backdrop { get; init; } = MovieBackdrop.Black;
    private readonly TaskCompletionSource _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _firstFrame = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private VideoStreamPlayer? _player;
    private OriginalMoviePlayer? _original;
    private CancellationTokenSource? _preparing;
    private Control _surface = null!;
    private Vector2 _nativeSize;
    public Task Completion => _completion.Task;
    public Task FirstFrame => _firstFrame.Task;

    public override async void _Ready()
    {
        MouseFilter = MouseFilterEnum.Stop;
        if (Backdrop == MovieBackdrop.Black)
        {
            var background = new ColorRect { Color = Colors.Black, MouseFilter = MouseFilterEnum.Ignore };
            AddChild(background);
            background.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        }
        try
        {
            if (Path.GetExtension(MoviePath).Equals(".ogv", StringComparison.OrdinalIgnoreCase))
            {
                _player = new VideoStreamPlayer
                {
                    Stream = new VideoStreamTheora { File = MoviePath }, Expand = true,
                    Volume = SoundEnabled ? 1 : 0
                };
                _surface = _player;
                AddChild(_player);
                _player.Finished += Finish;
                _player.Play();
            }
            else
            {
                var path = MoviePath;
                using var source = _preparing = new CancellationTokenSource();
                var token = source.Token;
                PreparedMovie clip;
                try { clip = await Task.Run(() => PreparedMovie.Open(path, token), token); }
                finally { _preparing = null; }
                if (Completion.IsCompleted) return;
                _original = new OriginalMoviePlayer { ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize };
                _surface = _original;
                AddChild(_original);
                _original.Ended += Finish;
                _original.Failed += Fail;
                _original.Start(clip, SoundEnabled);
            }
            _surface.MouseFilter = MouseFilterEnum.Ignore;
            _surface.TextureFilter = TextureFilterEnum.Linear;
            Resized += LayoutVideo;
            LayoutVideo();
            if (_original?.Texture is not null) _firstFrame.TrySetResult();
        }
        catch (Exception error) { if (!Completion.IsCompleted) Fail(error); }
    }

    private Vector2 VideoSize => (_original?.Texture ?? _player?.GetVideoTexture())?.GetSize() ?? Vector2.Zero;

    private void LayoutVideo()
    {
        Vector2 native = VideoSize;
        if (native.X <= 0 || native.Y <= 0) return;
        _nativeSize = native;
        float scale = Math.Min(1, Math.Min(Size.X / native.X, Size.Y / native.Y));
        _surface.Size = native * scale;
        _surface.Position = (Size - _surface.Size) / 2;
    }

    public override void _Process(double delta)
    {
        if (_player is null) return;
        if (VideoSize != _nativeSize) LayoutVideo();
        if (_player.StreamPosition > 0 && _nativeSize.X > 0) _firstFrame.TrySetResult();
    }

    private void Fail(Exception error)
    {
        _original?.Stop();
        _completion.TrySetException(error);
        _firstFrame.TrySetCanceled();
    }

    public override void _Input(InputEvent input)
    {
        if (!IsVisibleInTree()) return;
        if (input is InputEventKey { Pressed: true, Echo: false, Keycode: Key.Escape or Key.Enter or Key.Space } ||
            input is InputEventMouseButton { Pressed: false, ButtonIndex: MouseButton.Left or MouseButton.Right })
        {
            GetViewport().SetInputAsHandled();
            Finish();
        }
    }

    private void Finish()
    {
        _preparing?.Cancel();
        _original?.Stop();
        _player?.Stop();
        _completion.TrySetResult();
    }

    public override void _ExitTree()
    {
        _preparing?.Cancel();
        _original?.Stop();
        _player?.Stop();
        if (_player is not null) _player.Stream = null;
        _completion.TrySetCanceled();
        _firstFrame.TrySetCanceled();
    }
}
