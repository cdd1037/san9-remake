using Godot;

namespace San9.Client.Godot;

public partial class OpeningColorButton : BaseButton
{
    private Color _swatch;

    public void ShowColor(int? choice, Color swatch)
    {
        AccessibilityName = choice is int code ? $"势力颜色 {San9.Core.Domain.ForceColors.Label(code)}" : "势力颜色，自动";
        _swatch = swatch;
        QueueRedraw();
    }
    public override void _Draw()
    {
        var edge = IsHovered() || HasFocus() ? new Color("ffff80") : new Color("c79b54");
        var bounds = new Rect2(Vector2.Zero, Size);
        DrawRect(bounds, edge);
        DrawRect(bounds.Grow(-1), new Color("0b1326"));
        DrawRect(bounds.Grow(IsPressed() ? -4 : -2), _swatch);
    }
}
