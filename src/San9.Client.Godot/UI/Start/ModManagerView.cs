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
    private readonly OptionButton _profiles = new() { CustomMinimumSize = new(200, 0), FitToLongestItem = false, ClipText = true };
    private readonly LineEdit _name = Field("方案名称");
    private readonly LineEdit _id = Field("新模组 ID，如 my.story");
    private readonly LineEdit _title = Field("名称");
    private readonly LineEdit _version = new() { Text = "1.0.0", CustomMinimumSize = new(92, 0) };
    private readonly Tree _list = new() { HideRoot = true, ColumnTitlesVisible = true,
        SelectMode = Tree.SelectModeEnum.Row, SizeFlagsVertical = SizeFlags.ExpandFill };
    private readonly RichTextLabel _detail = new() { SizeFlagsVertical = SizeFlags.ExpandFill, SelectionEnabled = true };
    private readonly RichTextLabel _report = new() { Visible = false, SelectionEnabled = true };
    private readonly CheckBox _trust = new() { Text = "我信任以上新增或变更的插件，允许它们以我的权限运行代码", Visible = false };
    private readonly List<string> _enabled = [];
    private readonly List<BaseButton> _buttons = [];
    private readonly List<string> _discoveryErrors = [];
    private readonly Dictionary<string, InstalledMod> _installed = [];
    private ModProfiles _config = ModProfiles.Empty;
    private ModPlan? _plan;
    private Button _apply = null!;
    private bool _busy;
    private bool _closed;
    private string? Selected => _list.GetSelected()?.GetMetadata(0).AsString();
    private InstalledMod? SelectedMod => Selected is { } id ? _installed.GetValueOrDefault(id) : null;
    private string Profile => _name.Text.Trim();

    public override void _Ready()
    {
        _library = new(DataPaths.Root);
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        MouseFilter = MouseFilterEnum.Stop;
        Theme = ContentEditorStyle.Create(GetThemeFont("font"));
        var footer = BuildLayout();
        try { LoadProfiles(DataPaths.Mods?.Plan.Profile); }
        catch (Exception error)
        {
            Invalidate();
            _body.Hide();
            _empty.Show();
            _emptyTitle.Text = "无法读取模组方案";
            _emptyHint.Text = "请查看下方的错误信息，修复方案后重启游戏。";
            Report(error.Message, Warning);
            if (error is InvalidDataException)
            {
                var repair = ButtonFor(footer, "备份并重置方案", () =>
                {
                    string backup = _library.BackupInvalidProfiles();
                    LoadProfiles();
                    Report($"已备份损坏的配置到 {backup}。模组与旧方案的草稿、存档均保留。", Jade);
                });
                repair.Pressed += () => repair.Visible = _profiles.ItemCount == 0;
                _emptyHint.Text = "可在下方备份并重置方案，已安装的模组、草稿和存档都会保留。";
            }
        }
        if (Failure is not null) Report($"启动失败，调整方案后请重启。可用 --no-mods 恢复。\n{Failure}\n{_report.Text}", Warning);
        if (_body.Visible) _list.GrabFocus();
        else _profiles.GrabFocus();
    }

    private void LoadProfiles(string? preferred = null, string? focus = null)
    {
        _config = _library.LoadProfiles();
        _profiles.Clear();
        foreach (string profile in _config.Profiles.Keys) _profiles.AddItem(profile);
        SelectProfile(preferred is not null && _config.Profiles.ContainsKey(preferred) ? preferred : _config.Active, focus);
    }

    private void SelectProfile(string name, string? focus = null)
    {
        _profiles.Select(Array.IndexOf(_config.Profiles.Keys.ToArray(), name));
        _name.Text = name;
        _enabled.Clear();
        _enabled.AddRange(_config.Profiles[name].Enabled);
        _settings = _config.Profiles[name].CopySettings();
        Refresh(focus);
    }

    private void Refresh(string? focus = null)
    {
        _discoveryErrors.Clear();
        _installed.Clear();
        foreach (var mod in _library.Discover(_discoveryErrors))
            _installed.TryAdd(mod.Manifest.Id, mod);
        ShowOrder(focus);
    }

    private void ShowOrder(string? focus = null)
    {
        Invalidate();
        var ids = _enabled.Union(_installed.Keys).ToArray();
        _body.Visible = ids.Length > 0;
        _empty.Visible = !_body.Visible;
        _emptyTitle.Text = _discoveryErrors.Count == 0 ? "尚未安装模组" : "未找到可用的模组";
        _emptyHint.Text = "导入 ZIP 包，或将含 mod.json 的文件夹放入模组目录后刷新。";
        _count.Text = $"已启用 {_enabled.Count} / {ids.Length}";
        _list.Clear();
        var root = _list.CreateItem();
        TreeItem? selection = null;
        foreach (string id in ids)
        {
            var m = _installed.GetValueOrDefault(id)?.Manifest;
            int index = _enabled.IndexOf(id);
            var row = _list.CreateItem(root);
            row.SetMetadata(0, id);
            row.SetText(0, index < 0 ? "—" : $"{index + 1:00}");
            row.SetTextAlignment(0, HorizontalAlignment.Center);
            row.SetCustomColor(0, index < 0 ? ContentEditorStyle.Muted : ContentEditorStyle.Accent);
            row.SetText(1, m?.Name ?? id);
            row.SetText(2, m?.Version ?? "—");
            row.SetText(3, m switch
            {
                null => "—",
                { Assembly: null } => Kind(m),
                { UseHarmony: true } => "Harmony",
                _ => "C#"
            });
            row.SetText(4, m is null ? "缺失" : index < 0 ? "未启用" : "已启用");
            row.SetCustomColor(4, m is null ? Warning : index < 0 ? ContentEditorStyle.Muted : Jade);
            if (selection is null || id == focus) selection = row;
        }
        if (selection is not null)
        {
            selection.Select(0);
            _list.ScrollToItem(selection);
        }
        else DescribeSelected();
        if (_discoveryErrors.Count > 0) Report(string.Join("\n", _discoveryErrors), Warning);
    }

    private static string Kind(ModManifest manifest) => manifest.Type == "total" ? "整合包" : "扩展";

    private void DescribeSelected()
    {
        UpdateActions();
        var mod = SelectedMod;
        ShowSettings(mod);
        if (!_detail.Visible) return;
        _detail.Clear();
        _detail.ScrollToLine(0);
        if (mod is null)
        {
            if (Selected is { } id) Detail($"缺少模组  {id}\n\n请重新安装该模组，或将它停用。", Warning);
            return;
        }
        var m = mod.Manifest;
        Detail(m.Name, ContentEditorStyle.Accent, 22);
        Detail($"   {m.Version}\n", Jade);
        Detail($"{Kind(m)}  ·  {m.Id}" + (string.IsNullOrWhiteSpace(m.Author) ? "" : $"  ·  {m.Author}"), ContentEditorStyle.Muted);
        if (!string.IsNullOrWhiteSpace(m.Description)) _detail.AddText($"\n\n{m.Description}");
        void Relation(string label, string[] ids)
        {
            Detail($"\n{label}    ", ContentEditorStyle.Muted);
            _detail.AddText(ids.Length == 0 ? "无" : string.Join("、", ids));
        }
        _detail.AddText("\n");
        Relation("依赖模组", m.Dependencies);
        Relation("排在其后", m.LoadAfter);
        Relation("互斥模组", m.Conflicts);
        if (m.Assembly is not null)
        {
            Detail($"\n\n代码   {m.Assembly} · 接口 v{m.HostApiVersion}\n", ContentEditorStyle.Accent);
            if (m.UseHarmony) Detail("请求 Harmony 补丁，可修改游戏内部逻辑。\n", Warning);
            Detail("插件拥有与游戏相同的系统权限，请核实来源。", Warning);
        }
        Detail($"\n\n{mod.Directory}", ContentEditorStyle.Muted, 14);
    }

    private void Detail(string text, Color color, int size = 16)
    {
        _detail.PushColor(color);
        _detail.PushFontSize(size);
        _detail.AddText(text);
        _detail.Pop();
        _detail.Pop();
    }

    private void UpdateActions()
    {
        var selected = Selected;
        int index = selected is null ? -1 : _enabled.IndexOf(selected);
        _toggle.Text = index < 0 ? "启用" : "停用";
        _toggle.Disabled = _busy || selected is null;
        _up.Disabled = _busy || index <= 0;
        _down.Disabled = _busy || index < 0 || index >= _enabled.Count - 1;
        _disableAll.Disabled = _busy || _enabled.Count == 0;
        _export.Disabled = _busy || SelectedMod is null;
    }

    private void Report(string text, Color color)
    {
        _report.CustomMinimumSize = new(0, text.Contains('\n') || text.Length > 50 ? 72 : 24);
        _report.Show();
        _report.AddThemeColorOverride("default_color", color);
        _report.Text = text;
        _report.ScrollToLine(0);
    }

    private void Toggle()
    {
        if (_busy || Selected is not { } id) return;
        if (!_enabled.Remove(id)) _enabled.Add(id);
        ShowOrder(id);
    }

    private void Reorder(int delta)
    {
        if (Selected is not { } id) return;
        int index = _enabled.IndexOf(id), target = index + delta;
        if (index < 0 || target < 0 || target >= _enabled.Count) return;
        (_enabled[index], _enabled[target]) = (_enabled[target], _enabled[index]);
        ShowOrder(id);
    }

    private void Invalidate()
    {
        _plan = null;
        _trust.Visible = _trust.ButtonPressed = false;
        _report.Text = "";
        _report.Hide();
        SetApplyState();
    }

    private void SetApplyState() => _apply.Disabled = _busy || _plan is null || _trust.Visible && !_trust.ButtonPressed;

    private async void Run(string status, Func<Task> action)
    {
        if (_busy) return;
        Report(status, ContentEditorStyle.Accent);
        SetBusy(true);
        try { await action(); }
        catch (Exception error) { if (!_closed) Report(error.Message, Warning); }
        finally { if (!_closed) SetBusy(false); }
    }

    private void SetBusy(bool value)
    {
        _busy = value;
        foreach (var button in _buttons) button.Disabled = value;
        _profiles.Disabled = _trust.Disabled = value;
        _settingsPage.MouseBehaviorRecursive = value ? MouseBehaviorRecursiveEnum.Disabled : MouseBehaviorRecursiveEnum.Inherited;
        _settingsPage.FocusBehaviorRecursive = value ? FocusBehaviorRecursiveEnum.Disabled : FocusBehaviorRecursiveEnum.Inherited;
        _name.Editable = _title.Editable = _id.Editable = _version.Editable = !value;
        UpdateActions();
        SetApplyState();
    }

    private void Check()
    {
        Invalidate();
        string name = Profile;
        if (_profiles.Selected >= 0 && name != _profiles.GetItemText(_profiles.Selected) && _config.Profiles.ContainsKey(name))
            throw new InvalidDataException("该名称已存在，请先选择对应方案或使用新名称。");
        var choice = new ModProfile([.. _enabled])
        {
            Trusted = _config.Profiles.GetValueOrDefault(name)?.Trusted ?? [],
            Settings = _settings
        };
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
            Report((_trust.Visible ? $"需要信任的插件   {string.Join("、", plan.Untrusted)}\n" : "") +
                $"实际顺序   {order}\n" + (report.Length == 0 ? "校验通过，未发现覆盖冲突。" : string.Join("\n", report)),
                _trust.Visible || report.Length > 0 ? Warning : Jade);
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
            LoadProfiles(focus: Selected);
            Report($"方案 {plan.Profile} 已保存，重启游戏后生效。", Jade);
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
            Report(legacy ? $"已将旧资料转换为 {id}，原件保留。选中它并启用后请检查方案。"
                : $"已发布 {id}。已预填独立试玩方案，请检查后保存或选择导出。", Jade);
        });
    }

    private void ZipDialog(bool export)
    {
        var selected = SelectedMod;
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
                    if (!_closed) Report($"已导出 {path}", Jade);
                    return;
                }
                var installed = await Task.Run(() => _library.Install(path));
                if (_closed) return;
                Refresh(installed.Manifest.Id);
                Report($"已安装 {installed.Manifest.Name}，请手动启用。", Jade);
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
