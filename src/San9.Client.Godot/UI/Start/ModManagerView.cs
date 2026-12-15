using Godot;
using San9.Client.Godot.Persistence;
using San9.Content.Mods;
using San9.Mod.Hosting;

namespace San9.Client.Godot;

/// <summary>Edits a pending profile. Only the next process may load the selected assemblies.</summary>
public partial class ModManagerView : ModalView
{
    public ClientDataPaths DataPaths { get; init; } = null!;
    public string BaseRoot { get; init; } = "";
    public string? Failure { get; init; }
    public Action Closed { get; set; } = null!;
    private ModLibrary _library = null!;
    private readonly OptionButton _profiles = new() { CustomMinimumSize = new(160, 0), FitToLongestItem = false };
    private readonly LineEdit _name = Field("输入新名称可另存方案");
    private readonly LineEdit _id = Field("新模组 ID，如 my.story");
    private readonly LineEdit _title = Field("名称");
    private readonly LineEdit _version = new() { Text = "1.0.0", CustomMinimumSize = new(92, 0) };
    private readonly ItemList _list = new() { SizeFlagsVertical = SizeFlags.ExpandFill };
    private readonly RichTextLabel _detail = new() { SizeFlagsVertical = SizeFlags.ExpandFill, SelectionEnabled = true };
    private readonly RichTextLabel _report = new() { CustomMinimumSize = new(0, 106), SelectionEnabled = true };
    private readonly CheckBox _trust = new() { Text = "我信任以上新增或变更的插件，允许它们以我的权限运行代码", Visible = false };
    private readonly List<string> _enabled = [];
    private readonly List<string> _rows = [];
    private readonly List<BaseButton> _buttons = [];
    private InstalledMod[] _installed = [];
    private ModProfiles _config = ModProfiles.Empty;
    private ModPlan? _plan;
    private Button _apply = null!;
    private bool _busy;
    private bool _closed;
    private string? Selected => _list.GetSelectedItems() is [var index] ? _rows[index] : null;
    private string Profile => _name.Text.Trim();

    public override void _Ready()
    {
        _library = new(DataPaths.Root);
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        MouseFilter = MouseFilterEnum.Stop;
        Theme = ContentEditorStyle.Create(GetThemeFont("font"));
        var background = new ColorRect { Color = new("111820") };
        AddChild(background);
        background.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        var panel = new PanelContainer { AnchorRight = 1, AnchorBottom = 1,
            OffsetLeft = 24, OffsetRight = -24, OffsetTop = 24, OffsetBottom = -24 };
        AddChild(panel);
        var margin = new MarginContainer();
        foreach (var side in new[] { "left", "right", "top", "bottom" }) margin.AddThemeConstantOverride("margin_" + side, 18);
        panel.AddChild(margin);
        var column = new VBoxContainer();
        column.AddThemeConstantOverride("separation", 10);
        margin.AddChild(column);

        var header = Row(column);
        Label heading = new() { Text = "模组管理", SizeFlagsHorizontal = SizeFlags.ExpandFill };
        heading.AddThemeFontSizeOverride("font_size", 24);
        heading.AddThemeColorOverride("font_color", ContentEditorStyle.Accent);
        header.AddChild(heading);
        header.AddChild(new Label { Text = $"运行中 · {DataPaths.Mods?.Plan.Profile ?? "未启动"}    接口 v{LogicModHost.HostApiVersion}    {LogicModHost.GameBuild}" });
        ButtonFor(header, Failure is null ? "返回" : "退出", Closed);

        var profile = Row(column);
        profile.AddChild(new Label { Text = "已有方案" });
        profile.AddChild(_profiles);
        _profiles.ItemSelected += i => SelectProfile(_profiles.GetItemText((int)i));
        profile.AddChild(new Label { Text = "保存为" });
        profile.AddChild(_name);
        _name.TextChanged += _ => Invalidate();
        ButtonFor(profile, "全部停用", () => { _enabled.Clear(); Refresh(); });
        ButtonFor(profile, "刷新", () => Refresh(Selected));
        ButtonFor(profile, "打开目录", () => ClientFolderAccess.Open(_library.ModsRoot));

        var body = Row(column);
        body.SizeFlagsVertical = SizeFlags.ExpandFill;
        var left = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        body.AddChild(left);
        left.AddChild(new Label { Text = "启用顺序 · 靠后的修改优先" });
        left.AddChild(_list);
        _list.ItemSelected += _ => DescribeSelected();
        _list.ItemActivated += _ => Toggle();
        var actions = Row(left);
        ButtonFor(actions, "启用 / 停用", Toggle);
        ButtonFor(actions, "上移", () => Reorder(-1));
        ButtonFor(actions, "下移", () => Reorder(1));
        ButtonFor(actions, "导入", () => ZipDialog(false));
        ButtonFor(actions, "导出", () => ZipDialog(true));
        var right = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        body.AddChild(right);
        right.AddChild(new Label { Text = "模组详情" });
        right.AddChild(_detail);

        column.AddChild(new HSeparator());
        column.AddChild(new Label { Text = "发布运行中方案的编辑器草稿 · 保留源稿，建议用新方案试玩" });
        var author = Row(column);
        author.AddChild(_id);
        author.AddChild(_title);
        author.AddChild(_version);
        if (DataPaths.Mods is not null) ButtonFor(author, "发布草稿", () => Publish(false));
        ButtonFor(author, "升级旧资料", () => Publish(true)).TooltipText =
            "将旧玩家资料转为独立模组，保留原件。未填 ID 时使用 local.legacy。";
        column.AddChild(_report);
        column.AddChild(_trust);
        var footer = Row(column);
        footer.AddChild(new Label { Text = "每个方案各自保存草稿和存档，重启后切换。", SizeFlagsHorizontal = SizeFlags.ExpandFill });
        ButtonFor(footer, "检查顺序与冲突", Check);
        _apply = ButtonFor(footer, "保存并启用方案", Apply);
        _trust.Toggled += _ => SetApplyState();
        try { LoadProfiles(DataPaths.Mods?.Plan.Profile); }
        catch (Exception error)
        {
            Invalidate();
            _report.Text = error.Message;
            if (error is InvalidDataException)
            {
                var repair = ButtonFor(footer, "备份并重置方案", () =>
                {
                    string backup = _library.BackupInvalidProfiles();
                    LoadProfiles();
                    _report.Text = $"已备份损坏的配置到 {backup}。模组与旧方案的草稿、存档均保留。";
                });
                repair.Pressed += () => repair.Visible = _profiles.ItemCount == 0;
            }
        }
        if (Failure is not null) _report.Text = $"启动失败，调整方案后请重启。可用 --no-mods 恢复。\n{Failure}\n{_report.Text}";
        _list.GrabFocus();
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
            catch (Exception error) { _report.Text = error.Message; }
        };
        _buttons.Add(button);
        parent.AddChild(button);
        return button;
    }

    private void LoadProfiles(string? preferred = null)
    {
        _config = _library.LoadProfiles();
        _profiles.Clear();
        foreach (string profile in _config.Profiles.Keys) _profiles.AddItem(profile);
        SelectProfile(preferred is not null && _config.Profiles.ContainsKey(preferred) ? preferred : _config.Active);
    }

    private void SelectProfile(string name)
    {
        _profiles.Select(Array.IndexOf(_config.Profiles.Keys.ToArray(), name));
        _name.Text = name;
        _enabled.Clear();
        _enabled.AddRange(_config.Profiles[name].Enabled);
        Refresh();
    }

    private void Refresh(string? focus = null)
    {
        Invalidate();
        var errors = new List<string>();
        _installed = _library.Discover(errors);
        _rows.Clear();
        _rows.AddRange(_enabled.Union(_installed.Select(m => m.Manifest.Id)));
        _list.Clear();
        foreach (string id in _rows)
        {
            var m = _installed.FirstOrDefault(mod => mod.Manifest.Id == id)?.Manifest;
            int i = _enabled.IndexOf(id);
            string prefix = i < 0 ? "未启用" : $"{i + 1:00}  已启用";
            string suffix = m?.Assembly is null ? "" : m.UseHarmony ? "  [Harmony]" : "  [C#]";
            _list.AddItem($"{prefix}   {m?.Name ?? "缺失 · " + id}  {m?.Version}{suffix}");
        }
        if (_rows.Count > 0)
        {
            _list.Select(focus is null ? 0 : Math.Max(0, _rows.IndexOf(focus)));
            _list.EnsureCurrentIsVisible();
        }
        DescribeSelected();
        if (errors.Count > 0) _report.Text = string.Join("\n", errors);
    }

    private void DescribeSelected()
    {
        if (_installed.FirstOrDefault(m => m.Manifest.Id == Selected) is not { } mod)
        {
            _detail.Text = Selected is null ? "导入 ZIP 包，或将含 mod.json 的文件夹放进模组目录后刷新。" : "该模组缺失，请重新安装或停用。";
            return;
        }
        var m = mod.Manifest;
        static string Join(string[] ids) => ids.Length == 0 ? "无" : string.Join("、", ids);
        string kind = m.Type == "total" ? "整合包" : "扩展";
        _detail.Text = $"{m.Name}  {m.Version}    {kind}\n{m.Id}    {m.Author}\n\n{m.Description}\n\n" +
            $"依赖   {Join(m.Dependencies)}\n排在其后   {Join(m.LoadAfter)}\n互斥   {Join(m.Conflicts)}\n" +
            (m.Assembly is null ? "" : $"\n代码   {m.Assembly} · 接口 v{m.HostApiVersion}\n" +
                (m.UseHarmony ? "请求 Harmony 补丁，可修改游戏内部逻辑。\n" : "") +
                "插件拥有与游戏相同的系统权限，请核实来源。\n") + $"\n{mod.Directory}";
    }

    private void Toggle()
    {
        if (_busy || Selected is not { } id) return;
        if (!_enabled.Remove(id)) _enabled.Add(id);
        Refresh(id);
    }

    private void Reorder(int delta)
    {
        if (Selected is not { } id) return;
        int index = _enabled.IndexOf(id), target = index + delta;
        if (index < 0 || target < 0 || target >= _enabled.Count) return;
        (_enabled[index], _enabled[target]) = (_enabled[target], _enabled[index]);
        Refresh(id);
    }

    private void Invalidate()
    {
        _plan = null;
        _trust.Visible = _trust.ButtonPressed = false;
        _report.Text = "检查将自动补齐已安装的依赖，并校验全部剧本。输入新方案名可以保留旧方案。";
        SetApplyState();
    }

    private void SetApplyState() => _apply.Disabled = _busy || _plan is null || _trust.Visible && !_trust.ButtonPressed;

    private async void Run(string status, Func<Task> action)
    {
        if (_busy) return;
        _busy = true;
        _report.Text = status;
        SetBusy(true);
        try { await action(); }
        catch (Exception error) { if (!_closed) _report.Text = error.Message; }
        finally { if (!_closed) { _busy = false; SetBusy(false); } }
    }

    private void SetBusy(bool value)
    {
        foreach (var button in _buttons) button.Disabled = value;
        _profiles.Disabled = _trust.Disabled = value;
        _name.Editable = _title.Editable = _id.Editable = _version.Editable = !value;
        SetApplyState();
    }

    private void Check()
    {
        Invalidate();
        string name = Profile;
        if (_profiles.Selected >= 0 && name != _profiles.GetItemText(_profiles.Selected) && _config.Profiles.ContainsKey(name))
            throw new InvalidDataException("该名称已存在，请先选择对应方案或使用新名称。");
        var choice = new ModProfile([.. _enabled]) { Trusted = _config.Profiles.GetValueOrDefault(name)?.Trusted ?? [] };
        Run("正在检查模组、合并内容并校验剧本…", async () =>
        {
            var (plan, report) = await Task.Run(async () =>
            {
                var plan = _library.Plan(name, choice);
                LogicModHost.Validate(plan.Mods);
                using var composition = await _library.ComposeAsync(BaseRoot, plan);
                return (plan, composition.Conflicts);
            });
            if (_closed) return;
            _plan = plan;
            _trust.Visible = plan.Untrusted.Length > 0;
            string order = plan.Mods.Length == 0 ? "不启用模组" : string.Join(" → ", plan.Mods.Select(m => m.Manifest.Id));
            _report.Text = (_trust.Visible ? $"需要信任的插件   {string.Join("、", plan.Untrusted)}\n" : "") +
                $"实际顺序   {order}\n" + (report.Length == 0 ? "校验通过，未发现覆盖冲突。" : string.Join("\n", report));
        });
    }

    private void Apply()
    {
        if (_plan is not { } plan) return;
        bool trust = _trust.ButtonPressed;
        Run("正在保存方案…", async () =>
        {
            await Task.Run(() => _library.SaveProfile(plan, trust));
            if (_closed) return;
            LoadProfiles();
            _report.Text = $"方案 {plan.Profile} 已保存，重启游戏后生效。";
        });
    }

    private void Publish(bool legacy)
    {
        string id = _id.Text.Trim();
        if (legacy && id.Length == 0) id = "local.legacy";
        var manifest = new ModManifest(id, string.IsNullOrWhiteSpace(_title.Text) ? id : _title.Text.Trim(), _version.Text.Trim());
        Run("正在生成差异包并验证剧本…", async () =>
        {
            var mod = await Task.Run(() => legacy ? _library.UpgradeAsync(BaseRoot, DataPaths.Root, id)
                : _library.PublishAsync(BaseRoot, DataPaths.Mods!.Plan, manifest));
            if (_closed) return;
            if (!legacy)
            {
                _enabled.Clear();
                _enabled.Add(mod.Manifest.Id);
                _name.Text = mod.Manifest.Id + ".play";
            }
            Refresh(mod.Manifest.Id);
            _report.Text = legacy ? $"已将旧资料转换为 {id}，原件保留。选中它并启用后请检查方案。"
                : $"已发布 {id}。已预填独立试玩方案，请检查后保存或选择导出。";
        });
    }

    private void ZipDialog(bool export)
    {
        var selected = _installed.FirstOrDefault(mod => mod.Manifest.Id == Selected);
        if (export && selected is null) throw new InvalidDataException("请先选择已安装的模组。");
        var dialog = new FileDialog { Title = export ? "导出模组" : "导入模组", Access = FileDialog.AccessEnum.Filesystem,
            FileMode = export ? FileDialog.FileModeEnum.SaveFile : FileDialog.FileModeEnum.OpenFile,
            UseNativeDialog = true, Filters = ["*.zip; ZIP"] };
        if (export) dialog.CurrentFile = selected!.Manifest.Id + ".zip";
        dialog.Canceled += dialog.QueueFree;
        dialog.FileSelected += path =>
        {
            dialog.QueueFree();
            Run("正在处理模组文件…", async () =>
            {
                if (export)
                {
                    await Task.Run(() => _library.Export(selected!, path));
                    if (!_closed) _report.Text = $"已导出 {path}";
                    return;
                }
                var installed = await Task.Run(() => _library.Install(path));
                if (_closed) return;
                Refresh(installed.Manifest.Id);
                _report.Text = $"已安装 {installed.Manifest.Name}，请手动启用。";
            });
        };
        AddChild(dialog);
        dialog.PopupCentered(new(800, 560));
    }

    public override void _Input(InputEvent input)
    {
        if (input is not InputEventKey { Pressed: true, Echo: false, Keycode: Key.Escape }) return;
        GetViewport().SetInputAsHandled();
        if (!_busy) Closed();
    }

    public override void _ExitTree() => _closed = true;
}
