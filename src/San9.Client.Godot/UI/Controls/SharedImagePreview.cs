using Godot;
using San9.Application.Authoring;

namespace San9.Client.Godot;

public partial class SharedImagePreview : TextureRect
{
    public TextureService? Service { get; init; }
    public SharedIllustrationWorkspace? Illustrations { get; init; }
    public string? ImageKey { get; init; }
    private TextureScope? _scope;
    private ImageTexture? _owned;
    private readonly CancellationTokenSource _lifetime = new();

    public override async void _Ready()
    {
        ExpandMode = ExpandModeEnum.IgnoreSize; StretchMode = StretchModeEnum.KeepAspectCentered;
        MouseFilter = MouseFilterEnum.Ignore;
        try
        {
            if (ImageKey is { } key && Illustrations?.IsLocal(key) == true)
            {
                var token = _lifetime.Token;
                using var image = await Task.Run(() =>
                {
                    var preview = ClientImageFiles.CreateImage(Illustrations.ReadImage(key));
                    int w = preview.GetWidth(), h = preview.GetHeight();
                    float scale = 240f / Math.Max(w, h);
                    if (scale < 1) preview.Resize(Math.Max(1, (int)Math.Round(w * scale)),
                        Math.Max(1, (int)Math.Round(h * scale)), Image.Interpolation.Lanczos);
                    return preview;
                }, token);
                token.ThrowIfCancellationRequested();
                _owned = ImageTexture.CreateFromImage(image); Texture = _owned;
            }
            else if (ImageKey is not null && Service is { } service && service.ImageAssets.ContainsKey(ImageKey))
            {
                _scope = service.CreateImageScope();
                _scope.Request([ImageKey]); Texture = _scope.Get(ImageKey, this);
            }
            else ShowUnavailable(ImageKey is null ? "未设置图片" : "图片不可用");
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
        { if (!_lifetime.IsCancellationRequested) { ShowUnavailable("图片不可用"); TooltipText = error.Message; } }
    }

    private void ShowUnavailable(string message)
    {
        var label = new Label { Text = message, HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center, MouseFilter = MouseFilterEnum.Ignore };
        AddChild(label); label.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
    }

    public override void _ExitTree()
    {
        _lifetime.Cancel(); _lifetime.Dispose();
        Texture = null; _scope?.Dispose();
        if (_owned is not null)
        {
            if (Service is { } service) service.Defer(_owned.Dispose);
            else _owned.Dispose();
        }
    }
}
