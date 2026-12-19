using Godot;
using San9.Content.Text;
using static San9.Client.Godot.DeploymentPresetStyle;

namespace San9.Client.Godot;

public abstract partial class PresetShortcutBar : Control
{
    public TextCatalog Texts { get; init; } = null!;
    public TextureScope Textures { get; init; } = null!;
    public int InitialScroll { get; init; }
    public int ScrollPosition => _scroll?.ScrollVertical ?? InitialScroll;
    private ScrollContainer? _scroll;
    private readonly GameTextPresenter _text = new();

    protected virtual int BottomInset => 4;
    protected abstract void Populate(VBoxContainer rows);

    public sealed override void _Ready()
    {
        MouseFilter = MouseFilterEnum.Stop;
        var background = new Panel { Size = Size, MouseFilter = MouseFilterEnum.Ignore };
        background.AddThemeStyleboxOverride("panel", Surface("111e2d", "566273")); AddChild(background);
        Text(this, "快捷编队", new(0, 0, Size.X, 24), 14, Gold);
        _scroll = new ScrollContainer
        {
            Position = new(4, 28), Size = new(Size.X - 8, Size.Y - BottomInset - 28),
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled
        };
        AddChild(_scroll);
        var rows = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        rows.AddThemeConstantOverride("separation", 6); _scroll.AddChild(rows);
        Populate(rows);
        _scroll.SetDeferred(ScrollContainer.PropertyName.ScrollVertical, InitialScroll);
    }

    protected static Button Slot(Control parent, Vector2 size, bool selected = false, bool warning = false)
    {
        var button = new Button
        {
            CustomMinimumSize = size, SizeFlagsHorizontal = SizeFlags.ShrinkCenter, FocusMode = FocusModeEnum.None
        };
        StyleButton(button, warning, selected);
        parent.AddChild(button);
        return button;
    }

    protected void Portrait(Button slot, int? officerId, Rect2 bounds)
    {
        if (officerId is not int id)
        {
            Text(slot, "—", bounds, 18, Muted);
            return;
        }
        slot.AddChild(new AsyncPortrait
        {
            Service = Textures.Service, Role = $"catalog-person-{id}", View = San9.Content.Images.PortraitView.Face,
            Position = bounds.Position, Size = bounds.Size, MouseFilter = MouseFilterEnum.Ignore,
            Modulate = slot.Disabled ? new Color("858585") : Colors.White
        });
    }

    protected void Text(Control parent, string value, Rect2 bounds, int size, Color color)
    {
        var label = new Label
        {
            Text = value, Position = bounds.Position, Size = bounds.Size,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            MouseFilter = MouseFilterEnum.Ignore, ClipText = true
        };
        parent.AddChild(label); _text.Apply(label, new(size, color, GameTextEffect.None, Colors.Transparent));
    }
    public override void _ExitTree() => _text.Dispose();
}
