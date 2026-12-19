using Godot;
using San9.Application;
using San9.Application.Presentation;

namespace San9.Client.Godot;

public partial class InformationMenuView : HudDropdown, IInformationPage
{
    public InformationQuery Query { get; init; } = null!;
    public TextureScope Textures { get; init; } = null!;
    public Action<InformationCategory> Open { get; init; } = null!;
    public Action Back { get; init; } = null!;
    private static IReadOnlyList<InformationCategory> Categories => InformationQuery.MenuCategories;
    protected override Vector2 MenuSize => new(104, 32 + Categories.Count * 24);
    public InformationMenuButton? HoverButton => GetChildren().OfType<InformationMenuButton>().FirstOrDefault(b => b.IsHovered());
    public override void _Ready()
    {
        Size = GetViewportRect().Size; MouseFilter = MouseFilterEnum.Stop;
        for (int i = 0; i < Categories.Count; i++)
        {
            var category = Categories[i];
            var button = new InformationMenuButton
            {
                Title = InformationQuery.MenuTitle(category),
                HintText = Query.MenuHint(category),
                Textures = Textures, Position = new(16, 16 + i * 24), Size = new(72, 24),
                Disabled = !Query.Available(category)
            };
            button.Pressed += () => Open(category);
            AddChild(button);
        }
        _Process(0);
    }
    public void RefreshData()
    {
        var buttons = GetChildren().OfType<InformationMenuButton>().ToArray();
        for (int i = 0; i < buttons.Length; i++)
        {
            bool disabled = !Query.Available(Categories[i]);
            if (buttons[i].Disabled == disabled) continue;
            buttons[i].Disabled = disabled;
            buttons[i].HintText = Query.MenuHint(Categories[i]);
        }
    }
    public override void _Input(InputEvent input)
    {
        if (input is InputEventKey { Pressed: true, Keycode: Key.Escape } ||
            input is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Right })
        { GetViewport().SetInputAsHandled(); Back(); }
    }
    public override void _GuiInput(InputEvent input)
    {
        AcceptEvent();
        if (input is InputEventMouseButton { Pressed: true } mouse && !MenuBounds.HasPoint(mouse.Position)) Back();
    }
    public override void _Draw() => DrawFrame(Textures);
}
