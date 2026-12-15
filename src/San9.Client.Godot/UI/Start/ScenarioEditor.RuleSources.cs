using Godot;

namespace San9.Client.Godot;

public partial class ScenarioEditor
{
    private void ShowRuleSources()
    {
        if (_busy || _workspace is not { } workspace) return;
        var original = workspace.Document;
        var dialog = new ConfirmationDialog
        {
            Title = "规则来源", Name = "RuleSources", OkButtonText = "应用到本剧本", CancelButtonText = "取消",
            Exclusive = true, DialogHideOnOk = false
        };
        var layout = new VBoxContainer();
        layout.AddThemeConstantOverride("separation", 12);
        dialog.AddChild(layout);
        var grid = new GridContainer { Columns = 4 };
        grid.AddThemeConstantOverride("h_separation", 20);
        grid.AddThemeConstantOverride("v_separation", 8);
        layout.AddChild(grid);
        foreach (string header in new[] { "规则", "共享值", "来源", "本剧本生效值" })
            grid.AddChild(new Label { Text = header, Modulate = ContentEditorStyle.Accent });
        Func<int?> NumberSource(string label, string name, int baseline, int? current, int min, int max)
        {
            ContentEditorControls.Caption(grid, label);
            ContentEditorControls.Caption(grid, baseline.ToString());
            var source = new OptionButton { Name = name + "Source" };
            source.AddItem("跟随共享");
            source.AddItem("本剧本指定");
            source.Select(current is null ? 0 : 1);
            grid.AddChild(source);
            var field = ContentEditorControls.NumericInput(grid, current ?? baseline, min, max, null, name);
            field.Editable = current is not null;
            int last = current ?? baseline;
            source.ItemSelected += index =>
            {
                if (field.Editable) last = (int)field.Value;
                field.Editable = index == 1;
                field.SetValueNoSignal(field.Editable ? last : baseline);
            };
            return () => field.Editable ? (int)field.Value : null;
        }
        var local = original.DefinitionOverrides;
        var loyalty = NumberSource("默认忠诚", "ScenarioLoyalty", workspace.SharedDefaultLoyalty, local.DefaultLoyalty?.Value, 0, 255);
        var rate = NumberSource("初始粮价", "ScenarioGrainPrice", workspace.SharedFoodExchangeRate, local.FoodExchangeRate?.Value, 1, int.MaxValue);

        var options = workspace.IndependentRules();
        layout.AddChild(new Label { Text = options.Count == 0 ? "其余规则均跟随共享资料。" :
            $"另有 {options.Count} 组规则由本剧本指定。勾选要恢复共享的组，右侧显示恢复后的变化。",
            Modulate = ContentEditorStyle.Muted, MaxLinesVisible = 2, AutowrapMode = TextServer.AutowrapMode.WordSmart });
        var scroll = new ScrollContainer { HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, SizeFlagsVertical = SizeFlags.ExpandFill };
        scroll.Visible = options.Count > 0;
        layout.AddChild(scroll);
        var rows = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        rows.AddThemeConstantOverride("separation", 10);
        scroll.AddChild(rows);
        var inherit = new HashSet<string>();
        var status = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart, MaxLinesVisible = 3,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis, MouseFilter = MouseFilterEnum.Pass };
        layout.AddChild(status);
        void Refresh()
        {
            status.Modulate = ContentEditorStyle.Muted;
            status.Text = status.TooltipText = inherit.Count == 0 ? "跟随共享的值会随资料更新。指定值会保留在本剧本中。" :
                $"将清除勾选的 {inherit.Count} 组独立配置。应用前会检查能否开局，应用后可撤销。";
            dialog.GetOkButton().Disabled = inherit.Count == 0 && loyalty() == local.DefaultLoyalty?.Value && rate() == local.FoodExchangeRate?.Value;
        }
        foreach (var item in options)
        {
            var row = new HBoxContainer();
            rows.AddChild(row);
            var box = new CheckBox { Name = "Inherit" + item.Key, Text = item.Name, CustomMinimumSize = new(175, 0) };
            row.AddChild(box);
            row.AddChild(new Label { Text = item.WhenInherited, AutowrapMode = TextServer.AutowrapMode.WordSmart, SizeFlagsHorizontal = SizeFlags.ExpandFill });
            box.Toggled += enabled => { if (enabled) inherit.Add(item.Key); else inherit.Remove(item.Key); Refresh(); };
        }
        foreach (var option in grid.GetChildren().OfType<OptionButton>()) option.ItemSelected += _ => Refresh();
        foreach (var field in grid.GetChildren().OfType<SpinBox>()) field.ValueChanged += _ => Refresh();
        dialog.Confirmed += () =>
        {
            if (dialog.IsQueuedForDeletion() || dialog.GetOkButton().Disabled) return;
            try
            {
                if (!ReferenceEquals(workspace.Document, original)) throw new InvalidDataException("剧本已改变，请重新打开规则来源。");
                workspace.SetRuleSources(loyalty(), rate(), inherit);
            }
            catch (Exception error)
            {
                status.Text = status.TooltipText = "无法应用，请检查所选规则的依赖。" + error.Message;
                status.Modulate = new Color("ffb4a8");
                return;
            }
            dialog.QueueFree();
            BuildPages(_pages.CurrentTab);
            Status("已更新本剧本的规则来源，尚未保存。");
        };
        dialog.Canceled += dialog.QueueFree;
        ContentEditorControls.AttachDialog(this, dialog);
        Refresh();
        dialog.PopupCentered(new(720, options.Count == 0 ? 250 : Math.Min(295 + options.Count * 56, 540)));
    }
}
