using System.Text.Json;
using Godot;
using San9.Client.Godot.Persistence;
using San9.Content.Mods;
using San9.Mod.Hosting;

namespace San9.Client.Godot;

internal sealed class ModProfileDraft(string source, ModProfile original)
{
    public string Source => source;
    public List<string> Enabled { get; } = [.. original.Enabled];
    public Dictionary<string, Dictionary<string, JsonElement>> Settings { get; } = original.CopySettings();

    public ModProfile ForSave(string name) => new([.. Enabled])
    {
        Trusted = name == source ? original.Trusted : [],
        Settings = Settings
    };

    public bool HasChanges(string name) =>
        name != source || !Enabled.SequenceEqual(original.Enabled) || Settings.Count != original.Settings.Count ||
        Settings.Any(mod => !original.Settings.TryGetValue(mod.Key, out var saved) || saved.Count != mod.Value.Count ||
            mod.Value.Any(field => !saved.TryGetValue(field.Key, out var value) || !JsonElement.DeepEquals(field.Value, value)));
}

internal sealed record ModProfileCheck(ModSelection Plan, string[]? Conflicts = null)
{
    public bool NeedsConfirmation => Plan.Untrusted.Length > 0;

    public string Summary()
    {
        string order = Plan.Mods.Length == 0 ? "不启用模组" : string.Join(" → ", Plan.Mods.Select(m => m.Manifest.Id));
        string trust = Plan.Untrusted.Length == 0 ? "" : $"需要信任的插件   {string.Join("、", Plan.Untrusted)}\n";
        if (Conflicts is null) return $"{trust}实际顺序   {order}";
        string conflicts = Conflicts.Length == 0 ? "完整检查通过，未发现覆盖冲突。" : "以下内容将被后加载的模组覆盖：\n" + string.Join("\n", Conflicts);
        return $"{trust}实际顺序   {order}\n{conflicts}";
    }
}

internal enum ModLeaveTarget { Menu, Switch, Quit }
internal enum ModLeavePrompt { None, Save, Activate, Restart }

internal static class ModManagerExit
{
    public static ModLeavePrompt Prompt(ModLeaveTarget target, bool changed, bool active, bool restartPending)
    {
        if (changed) return ModLeavePrompt.Save;
        if (target != ModLeaveTarget.Menu) return ModLeavePrompt.None;
        if (!active) return ModLeavePrompt.Activate;
        return restartPending ? ModLeavePrompt.Restart : ModLeavePrompt.None;
    }

    public static bool RequiresRestart(ModPlan? running, ModSelection saved) =>
        running is null || running.Profile != saved.Profile || !running.PluginFingerprints.SequenceEqual(saved.PluginFingerprints) ||
        running.Mods.Length != saved.Mods.Length || running.Mods.Zip(saved.Mods).Any(pair =>
            pair.First.Manifest.Id != pair.Second.Manifest.Id || pair.First.Manifest.Version != pair.Second.Manifest.Version ||
            pair.First.Settings.Count != pair.Second.Settings.Count ||
            pair.First.Settings.Any(p => !pair.Second.Settings.TryGetValue(p.Key, out var value) || !JsonElement.DeepEquals(p.Value, value)));

    public static string[] RestartArguments(string? project, string[] userArgs)
    {
        var args = new List<string>();
        if (project is not null) args.AddRange(["--path", Path.TrimEndingDirectorySeparator(project)]);
        // Let the newly saved active profile take precedence over one-off startup overrides.
        args.Add("--");
        for (int i = 0; i < userArgs.Length; i++)
        {
            if (userArgs[i] == "--mod-profile") i++;
            else if (userArgs[i] != "--no-mods") args.Add(userArgs[i]);
        }
        return [.. args];
    }
}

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
    private readonly List<BaseButton> _buttons = [];
    private readonly List<string> _discoveryErrors = [];
    private readonly Dictionary<string, InstalledMod> _installed = [];
    private ModProfiles _config = ModProfiles.Empty;
    private ModProfileDraft _draft = new("", new([]));
    private Button _apply = null!, _preview = null!;
    private bool _previousAutoQuit;
    private bool _confirming;
    private bool _restartPending;
    private bool _busy;
    private bool _closed;
    private string? Selected => _list.GetSelected()?.GetMetadata(0).AsString();
    private InstalledMod? SelectedMod => Selected is { } id ? _installed.GetValueOrDefault(id) : null;
    private string Profile => _name.Text.Trim();

    public override void _Ready()
    {
        _library = DataPaths.Library;
        _previousAutoQuit = GetTree().AutoAcceptQuit;
        GetTree().AutoAcceptQuit = false;
        GetWindow().CloseRequested += RequestQuit;
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        MouseFilter = MouseFilterEnum.Stop;
        Theme = ContentEditorStyle.Create(GetThemeFont("font"));
        var footer = BuildLayout();
        try { LoadProfiles(); }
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

    private void LoadProfiles(string? focus = null)
    {
        _config = _library.LoadProfiles();
        _profiles.Clear();
        foreach (string profile in _config.Profiles.Keys) _profiles.AddItem(profile);
        SelectProfile(_config.Active, focus);
    }

    private void ShowProfile(string name) => _profiles.Select(Array.IndexOf(_config.Profiles.Keys.ToArray(), name));

    private void SelectProfile(string name, string? focus = null)
    {
        ShowProfile(name);
        _draft = new(name, _config.Profiles[name]);
        _name.Text = name;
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
        var order = new Dictionary<string, int>();
        foreach (string id in _draft.Enabled) order.TryAdd(id, order.Count);
        foreach (string id in _installed.Keys) order.TryAdd(id, -1);
        _body.Visible = order.Count > 0;
        _empty.Visible = !_body.Visible;
        _emptyTitle.Text = _discoveryErrors.Count == 0 ? "尚未安装模组" : "未找到可用的模组";
        _emptyHint.Text = "导入 ZIP 包，或将含 mod.json 的文件夹放入模组目录后刷新。";
        _count.Text = $"已启用 {_draft.Enabled.Count} / {order.Count}";
        _list.Clear();
        var root = _list.CreateItem();
        TreeItem? selection = null;
        foreach (var (id, index) in order)
        {
            var m = _installed.GetValueOrDefault(id)?.Manifest;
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
        if (m.AffectsGameplay is bool gameplay)
            Detail(gameplay ? "\n作者声明影响玩法，存档和回放需要此模组。" : "\n作者声明仅改表现，存档和回放不要求此模组。", Jade);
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
        int index = selected is null ? -1 : _draft.Enabled.IndexOf(selected);
        _toggle.Text = index < 0 ? "启用" : "停用";
        _toggle.Disabled = _busy || selected is null;
        _up.Disabled = _busy || index <= 0;
        _down.Disabled = _busy || index < 0 || index >= _draft.Enabled.Count - 1;
        _disableAll.Disabled = _busy || _draft.Enabled.Count == 0;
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
        if (!_draft.Enabled.Remove(id)) _draft.Enabled.Add(id);
        ShowOrder(id);
    }

    private void Reorder(int delta)
    {
        if (Selected is not { } id) return;
        int index = _draft.Enabled.IndexOf(id), target = index + delta;
        if (index < 0 || target < 0 || target >= _draft.Enabled.Count) return;
        (_draft.Enabled[index], _draft.Enabled[target]) = (_draft.Enabled[target], _draft.Enabled[index]);
        ShowOrder(id);
    }

    private void Invalidate()
    {
        _report.Text = "";
        _report.Hide();
        SetApplyState();
    }

    private void SetApplyState()
    {
        bool loaded = _profiles.Selected >= 0;
        bool changed = _draft.HasChanges(Profile);
        bool active = _draft.Source == _config.Active;
        _apply.Disabled = _preview.Disabled = _busy || !loaded;
        _profileStatus.Text = !loaded ? "" : changed ? "有未保存的修改" : active ? "下次启动使用" : "尚未启用";
        _profileStatus.AddThemeColorOverride("font_color", active && !changed ? Jade : Warning);
    }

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
        _profiles.Disabled = value;
        _settingsPage.MouseBehaviorRecursive = value ? MouseBehaviorRecursiveEnum.Disabled : MouseBehaviorRecursiveEnum.Inherited;
        _settingsPage.FocusBehaviorRecursive = value ? FocusBehaviorRecursiveEnum.Disabled : FocusBehaviorRecursiveEnum.Inherited;
        _name.Editable = _title.Editable = _id.Editable = _version.Editable = !value;
        UpdateActions();
        SetApplyState();
    }

    private Task<ModProfileCheck> CheckDraft(bool saving)
    {
        string name = Profile;
        if (name != _draft.Source && _config.Profiles.ContainsKey(name))
            throw new InvalidDataException("该名称已存在，请先选择对应方案或使用新名称。");
        var choice = _draft.ForSave(name);
        string root = BaseRoot;
        var library = _library;
        return Task.Run(async () =>
        {
            if (saving) return new ModProfileCheck(library.PrepareSave(name, choice));
            var plan = library.Plan(name, choice);
            return new ModProfileCheck(plan, await ModRuntime.CheckAsync(library, root, plan));
        });
    }

    private void Check(bool save, Action? next = null)
    {
        CommitFocusedSetting();
        Run(save ? "正在保存方案…" : "正在检查模组、资源和全部剧本…", async () =>
        {
            var check = await CheckDraft(save);
            if (_closed) return;
            string summary = check.Summary();
            Report(summary, check.NeedsConfirmation || check.Conflicts is { Length: > 0 } ? Warning : Jade);
            if (!save) return;
            if (check.NeedsConfirmation) ConfirmPlan(check.Plan, summary, next);
            else await Save(check.Plan, false, next);
        });
    }

    private void ConfirmPlan(ModSelection plan, string summary, Action? next)
    {
        var dialog = new ConfirmationDialog { Title = "请核对模组方案", OkButtonText = "确认保存并启用", CancelButtonText = "继续编辑" };
        var body = new VBoxContainer();
        dialog.AddChild(body);
        body.AddChild(new RichTextLabel { Text = summary, SelectionEnabled = true, SizeFlagsVertical = SizeFlags.ExpandFill });
        var trust = new CheckBox { Text = "我信任以上新增或变更的插件，允许它们以我的权限运行代码" };
        body.AddChild(trust);
        dialog.GetOkButton().Disabled = true;
        trust.Toggled += value => dialog.GetOkButton().Disabled = !value;
        dialog.Confirmed += () => Run("正在保存方案…", () => Save(plan, trust.ButtonPressed, next));
        ShowConfirmation(dialog, new(720, 360));
    }

    private async Task Save(ModSelection plan, bool trust, Action? next)
    {
        Report("正在保存方案…", ContentEditorStyle.Accent);
        await Task.Run(() => _library.SaveProfile(plan, trust));
        if (_closed) return;
        LoadProfiles(focus: Selected);
        _restartPending = ModManagerExit.RequiresRestart(DataPaths.Mods?.Plan, plan);
        Report(_restartPending ? $"方案 {plan.Profile} 已保存，重启游戏后生效。" : $"方案 {plan.Profile} 已保存，无需重启。", Jade);
        next?.Invoke();
    }

    private void RequestSwitch(string target)
    {
        if (target == _draft.Source) return;
        // OptionButton has already selected the target. Keep the source visible until the switch succeeds.
        ShowProfile(_draft.Source);
        RequestLeave(ModLeaveTarget.Switch, () => SelectProfile(target));
    }

    private void RequestBack() => RequestLeave(Failure is null ? ModLeaveTarget.Menu : ModLeaveTarget.Quit, Closed);
    private void RequestQuit() => RequestLeave(ModLeaveTarget.Quit, () => GetTree().Quit(Failure is null ? 0 : 1));

    private void RequestLeave(ModLeaveTarget target, Action next)
    {
        if (_busy || _confirming) return;
        CommitFocusedSetting();
        var prompt = _profiles.Selected < 0 ? ModLeavePrompt.None :
            ModManagerExit.Prompt(target, _draft.HasChanges(Profile), _draft.Source == _config.Active, _restartPending);
        if (prompt == ModLeavePrompt.None)
        {
            next();
            return;
        }
        if (prompt == ModLeavePrompt.Restart)
        {
            ConfirmRestart(next);
            return;
        }
        bool changed = prompt == ModLeavePrompt.Save;
        var dialog = new ConfirmationDialog
        {
            Title = changed ? "方案有未保存的修改" : "尚未启用所选方案",
            DialogText = changed ? "是否保存并启用当前方案？重启游戏后生效。" : "是否启用所选方案？重启游戏后生效。",
            OkButtonText = target switch
            {
                ModLeaveTarget.Menu => changed ? "保存并返回" : "启用并返回",
                ModLeaveTarget.Switch => "保存并切换",
                _ => "保存并退出游戏"
            },
            CancelButtonText = "继续编辑"
        };
        dialog.AddButton(changed ? "放弃修改" : "不启用", false, "discard");
        dialog.Confirmed += () => Check(save: true, next);
        dialog.CustomAction += action =>
        {
            if (action != "discard") return;
            dialog.Hide();
            next();
        };
        ShowConfirmation(dialog, new(570, 190));
    }

    private void ConfirmRestart(Action next)
    {
        bool canRestart = OS.HasFeature("pc") && !Engine.IsEmbeddedInEditor() && !EngineDebugger.IsActive();
        var dialog = new ConfirmationDialog
        {
            Title = "模组方案已更改",
            DialogText = canRestart ? "新方案将在重启游戏后生效。是否立即重启？" : "请手动重启游戏以使用新方案。",
            OkButtonText = canRestart ? "立即重启" : "返回主菜单",
            CancelButtonText = canRestart ? "稍后重启" : "继续编辑"
        };
        if (canRestart)
        {
            dialog.Confirmed += () =>
            {
                string? project = OS.HasFeature("template") ? null : ProjectSettings.GlobalizePath("res://");
                OS.SetRestartOnExit(true, ModManagerExit.RestartArguments(project, OS.GetCmdlineUserArgs()));
                GetTree().Quit();
            };
            dialog.Canceled += next;
        }
        else dialog.Confirmed += next;
        ShowConfirmation(dialog, new(570, 190));
    }

    private void ShowConfirmation(ConfirmationDialog dialog, Vector2I size)
    {
        dialog.Exclusive = true;
        ContentEditorControls.AttachDialog(this, dialog);
        _confirming = true;
        dialog.VisibilityChanged += () =>
        {
            if (dialog.Visible) return;
            _confirming = false;
            dialog.QueueFree();
        };
        dialog.PopupCentered(size);
    }

    private void Publish()
    {
        string id = _id.Text.Trim();
        var manifest = new ModManifest(id, string.IsNullOrWhiteSpace(_title.Text) ? id : _title.Text.Trim(), _version.Text.Trim());
        Run("正在生成差异包并验证剧本…", async () =>
        {
            var mod = await Task.Run(() => _library.PublishAsync(BaseRoot, DataPaths.Mods!.Plan, manifest));
            if (_closed) return;
            bool keepDraft = _draft.HasChanges(Profile);
            if (!keepDraft)
            {
                _draft.Enabled.Clear();
                _draft.Enabled.Add(mod.Manifest.Id);
                _name.Text = mod.Manifest.Id + ".play";
            }
            Refresh(mod.Manifest.Id);
            Report(keepDraft
                ? $"已发布 {id}。已保留当前修改，可另存方案试玩或直接导出。"
                : $"已发布 {id}。已预填独立试玩方案，可保存并启用或直接导出。", Jade);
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
        RequestBack();
    }

    public override void _ExitTree()
    {
        _closed = true;
        GetWindow().CloseRequested -= RequestQuit;
        GetTree().AutoAcceptQuit = _previousAutoQuit;
    }
}
