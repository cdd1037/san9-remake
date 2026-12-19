using Godot;
using San9.Content.Scenarios;

namespace San9.Client.Godot;

public partial class TreasureEditorPage
{
    private void BuildIllustration(Node parent, int id, TreasureDefinition treasure)
    {
        var column = new VBoxContainer { SizeFlagsVertical = SizeFlags.ShrinkBegin };
        column.AddThemeConstantOverride("separation", 8); parent.AddChild(column);
        var image = new PanelContainer();
        image.AddThemeStyleboxOverride("panel", ContentEditorStyle.Surface("151c24", "465260", 6)); column.AddChild(image);
        image.AddChild(new SharedImagePreview { Service = Service, Illustrations = Workspace.Illustrations,
            ImageKey = treasure.ImageKey, Name = "TreasureImage", CustomMinimumSize = new(148, 148) });
        var buttons = new HBoxContainer(); buttons.AddThemeConstantOverride("separation", 6); column.AddChild(buttons);
        var change = Guard<string?>(key => { Edit(id, t => t with { ImageKey = key }); Rebuild(); });
        var choose = ContentEditorControls.ActionButton(buttons, "更换", () =>
            SharedIllustrationPicker.Show(this, Workspace, Service, treasure.ImageKey, key => change(key), () => ImportImage(id)), "ChooseTreasureImage");
        var clear = ContentEditorControls.ActionButton(buttons, "清除", () => change(null), "ClearTreasureImage");
        foreach (var button in new[] { choose, clear }) ContentEditorStyle.Compact(button);
        choose.Disabled = Workspace.Illustrations is null;
        clear.Disabled = treasure.ImageKey is null;
        choose.TooltipText = "选择已有插画或导入图片。";
        clear.TooltipText = "清除当前宝物的插画引用。";
    }

    private void ImportImage(int id)
    {
        var imported = Guard<string>(path =>
        {
            try
            {
                var pixels = SharedIllustrationPicker.ReadImage(path, preserveGray: false);
                string name = Path.GetFileNameWithoutExtension(path);
                if (string.IsNullOrWhiteSpace(name)) name = "宝物插画";
                Workspace.ImportTreasureImage(id, name, pixels);
                Rebuild();
            }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
            { ShowImageError(error.Message); }
        });
        SharedIllustrationPicker.Import(this, "导入宝物插画", path => imported(path));
    }

    private void ShowImageError(string message)
    {
        var dialog = new AcceptDialog { Title = "插画操作失败", DialogText = message, OkButtonText = "关闭", Exclusive = true };
        dialog.Confirmed += () => dialog.QueueFree(); dialog.Canceled += () => dialog.QueueFree();
        AddChild(dialog); dialog.PopupCentered(new(560, 180));
    }
}
