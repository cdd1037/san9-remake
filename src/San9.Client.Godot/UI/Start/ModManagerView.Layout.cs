using Godot;
using San9.Mod.Hosting;

namespace San9.Client.Godot;

public partial class ModManagerView
{
    private static readonly Color Jade = new("97dfc2"), Warning = new("ffb297");
    private readonly Label _count = new();
    private Label _emptyTitle = null!;
    private Label _emptyHint = null!;
    private readonly HBoxContainer _body = new() { SizeFlagsVertical = SizeFlags.ExpandFill };
    private readonly CenterContainer _empty = new() { SizeFlagsVertical = SizeFlags.ExpandFill };
    private Button _toggle = null!, _up = null!, _down = null!, _disableAll = null!, _export = null!;

    private HBoxContainer BuildLayout()
    {
        var surface = new PanelContainer();
        surface.AddThemeStyleboxOverride("panel", new StyleBoxFlat { BgColor = new("141b24"),
            ContentMarginLeft = 24, ContentMarginRight = 24, ContentMarginTop = 16, ContentMarginBottom = 20 });
        AddChild(surface);
        surface.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        var column = new VBoxContainer();
        column.AddThemeConstantOverride("separation", 16);
        surface.AddChild(column);

        var header = Row(column);
        header.AddChild(new TextureRect
        {
            Texture = GD.Load<Texture2D>("res://assets/icons/mods.svg"), CustomMinimumSize = new(48, 48),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            TextureFilter = TextureFilterEnum.LinearWithMipmaps
        });
        Caption(header, "模组管理", 26, ContentEditorStyle.Accent);
        var active = Caption(header, DataPaths.Mods is { } mods ? $"   运行中 · {mods.Plan.Profile}" : "   未启动", 16, Jade);
        active.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        active.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        active.TooltipText = active.Text;
        active.MouseFilter = MouseFilterEnum.Pass;
        Caption(header, $"接口 v{LogicModHost.HostApiVersion}  ·  {LogicModHost.GameBuild}  ", 14, ContentEditorStyle.Muted);
        ButtonFor(header, Failure is null ? "返回" : "退出", Closed).SizeFlagsVertical = SizeFlags.ShrinkCenter;

        var settings = Section(column);
        var profile = Row(settings);
        Caption(profile, "加载方案", 16, ContentEditorStyle.Accent);
        profile.AddChild(_profiles);
        _profiles.ItemSelected += i => SelectProfile(_profiles.GetItemText((int)i));
        Caption(profile, "保存为", 16, ContentEditorStyle.Muted);
        profile.AddChild(_name);
        _name.TextChanged += _ => Invalidate();
        Caption(profile, "输入新名称可另存方案  ", 14, ContentEditorStyle.Muted);
        var author = BuildAuthorTools(settings);
        var tools = ButtonFor(profile, "发布与升级", () => author.Visible = !author.Visible);
        tools.ToggleMode = true;
        CompanionPanelStyle.Toggle(tools);

        column.AddChild(_body);
        _body.AddThemeConstantOverride("separation", 16);
        BuildLibrary();
        BuildEmptyState(column);

        var status = Section(column);
        _report.AddThemeConstantOverride("line_separation", 4);
        status.AddChild(_report);
        status.AddChild(_trust);
        _trust.Toggled += _ => SetApplyState();
        var footer = Row(status);
        Caption(footer, "检查时自动补齐已安装的依赖，并校验全部剧本。\n各方案独立保存草稿和存档，重启游戏后切换。", 15, ContentEditorStyle.Muted)
            .SizeFlagsHorizontal = SizeFlags.ExpandFill;
        var check = ButtonFor(footer, "检查顺序与冲突", Check);
        check.AddThemeStyleboxOverride("normal", ContentEditorStyle.Surface("294f4b", "60958b", 12));
        check.AddThemeColorOverride("font_color", new("d7f4e8"));
        _apply = ButtonFor(footer, "保存并启用方案", Apply);
        CompanionPanelStyle.Primary(_apply);
        _apply.AddThemeColorOverride("font_focus_color", new("20242a"));
        return footer;
    }

    private VBoxContainer BuildAuthorTools(Control parent)
    {
        var tools = new VBoxContainer { Visible = false };
        parent.AddChild(tools);
        Caption(tools, DataPaths.Mods is null ? "将旧玩家资料转为独立模组，保留原件。" :
            "发布运行中方案的编辑器草稿，保留源稿。建议用新方案试玩。", 14, ContentEditorStyle.Muted);
        var author = Row(tools);
        author.AddChild(_id);
        author.AddChild(_title);
        author.AddChild(_version);
        if (DataPaths.Mods is not null) ButtonFor(author, "发布草稿", () => Publish(false));
        ButtonFor(author, "升级旧资料", () => Publish(true)).TooltipText =
            "将旧玩家资料转为独立模组，保留原件。未填 ID 时使用 local.legacy。";
        return tools;
    }

    private void BuildLibrary()
    {
        var left = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsStretchRatio = 1.4f };
        left.AddThemeConstantOverride("separation", 10);
        _body.AddChild(left);
        var header = Row(left);
        Caption(header, "加载顺序", 19, ContentEditorStyle.Accent);
        _count.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _count.AddThemeColorOverride("font_color", Jade);
        header.AddChild(_count);
        FileActions(header);
        left.AddChild(_list);
        string[] titles = ["顺序", "模组名称", "版本", "类型", "状态"];
        _list.Columns = titles.Length;
        for (int i = 0; i < titles.Length; i++)
        {
            _list.SetColumnTitle(i, titles[i]);
            _list.SetColumnTitleAlignment(i, i == 0 ? HorizontalAlignment.Center : HorizontalAlignment.Left);
            _list.SetColumnExpand(i, i == 1);
            _list.SetColumnClipContent(i, true);
        }
        _list.SetColumnCustomMinimumWidth(0, 60);
        _list.SetColumnCustomMinimumWidth(2, 84);
        _list.SetColumnCustomMinimumWidth(3, 86);
        _list.SetColumnCustomMinimumWidth(4, 80);
        _list.AddThemeConstantOverride("v_separation", 4);
        _list.ItemSelected += DescribeSelected;
        _list.ItemActivated += Toggle;
        var actions = Row(left);
        _toggle = ButtonFor(actions, "启用", Toggle);
        _up = ButtonFor(actions, "上移", () => Reorder(-1));
        _down = ButtonFor(actions, "下移", () => Reorder(1));
        Caption(actions, "靠后的修改优先", 14, ContentEditorStyle.Muted).SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _disableAll = ButtonFor(actions, "全部停用", () => { _enabled.Clear(); ShowOrder(); });

        var right = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        right.AddThemeConstantOverride("separation", 10);
        _body.AddChild(right);
        var detailHeader = Row(right);
        _detailTitle = Caption(detailHeader, "模组详情", 19, ContentEditorStyle.Accent);
        _detailTitle.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _settingsToggle = ButtonFor(detailHeader, "参数设置", DescribeSelected);
        _settingsToggle.ToggleMode = true;
        CompanionPanelStyle.Toggle(_settingsToggle);
        _export = ButtonFor(detailHeader, "导出 ZIP", () => ZipDialog(true));
        var details = new PanelContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
        details.AddThemeStyleboxOverride("panel", ContentEditorStyle.Surface("1e2834", "374555", 18));
        right.AddChild(details);
        _detail.AddThemeConstantOverride("line_separation", 5);
        details.AddChild(_detail);
        BuildSettings(details);
    }

    private Button FileActions(Control row)
    {
        var import = ButtonFor(row, "导入 ZIP", () => ZipDialog(false));
        ButtonFor(row, "打开目录", () => ClientFolderAccess.Open(_library.ModsRoot));
        ButtonFor(row, "刷新", () => Refresh(Selected));
        return import;
    }

    private void BuildEmptyState(Control column)
    {
        column.AddChild(_empty);
        var group = new VBoxContainer();
        group.AddThemeConstantOverride("separation", 16);
        _empty.AddChild(group);
        group.AddChild(new TextureRect
        {
            Texture = GD.Load<Texture2D>("res://assets/mod-library.svg"),
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered
        });
        _emptyTitle = Caption(group, "尚未安装模组", 23, ContentEditorStyle.Accent);
        _emptyTitle.HorizontalAlignment = HorizontalAlignment.Center;
        _emptyHint = Caption(group, "", 16, ContentEditorStyle.Muted);
        _emptyHint.HorizontalAlignment = HorizontalAlignment.Center;
        var actions = Row(group);
        actions.Alignment = BoxContainer.AlignmentMode.Center;
        CompanionPanelStyle.Primary(FileActions(actions));
    }

    private static Label Caption(Control parent, string text, int size, Color color)
    {
        var label = new Label { Text = text };
        label.AddThemeFontSizeOverride("font_size", size);
        label.AddThemeColorOverride("font_color", color);
        parent.AddChild(label);
        return label;
    }

    private static VBoxContainer Section(Control parent)
    {
        var panel = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        panel.AddThemeStyleboxOverride("panel", ContentEditorStyle.Surface("1e2834", "374555", 14));
        parent.AddChild(panel);
        var content = new VBoxContainer();
        content.AddThemeConstantOverride("separation", 12);
        panel.AddChild(content);
        return content;
    }

    private static LineEdit Field(string placeholder) => new() { PlaceholderText = placeholder, SizeFlagsHorizontal = SizeFlags.ExpandFill };
    private static HBoxContainer Row(Control parent)
    {
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 10);
        parent.AddChild(row);
        return row;
    }

    private Button ButtonFor(Control parent, string title, Action action)
    {
        var button = new Button { Text = title };
        button.Pressed += () =>
        {
            if (_busy) return;
            try { action(); }
            catch (Exception error) { Report(error.Message, Warning); }
        };
        _buttons.Add(button);
        parent.AddChild(button);
        return button;
    }
}
