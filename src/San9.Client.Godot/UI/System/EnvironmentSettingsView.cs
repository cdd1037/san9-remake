using San9.Application.Presentation;
using San9.Client.Godot.Settings;

namespace San9.Client.Godot;

/// <summary>Edits a private draft; cancel and failed writes leave the active preferences intact.</summary>
public partial class EnvironmentSettingsView : SettingsView
{
    public UserSettings Initial { get; init; } = null!;
    public Action<UserSettings> Apply { get; init; } = null!;
    private UserSettings _draft = null!;
    protected override string Title => "设定环境";
    protected override string[] Labels => Rows.Select(row => row.Label).ToArray();
    protected override int LabelWidth => 128;
    protected override int ColumnCount => 3;
    protected override int LabelFontSize => 14;
    protected override int ButtonFontSize => 22;

    private sealed record Row(string Label, Action<EnvironmentSettingsView, int> Build);
    private static readonly Row[] Rows =
    [
        Toggle("全屏", s => s.FullscreenEnabled, (s, v) => s with { FullscreenEnabled = v }),
        Toggle("锁定鼠标", s => s.MouseConfined, (s, v) => s with { MouseConfined = v }),
        Choices("进行速度", s => s.PlaybackSpeed, (s, v) => s with { PlaybackSpeed = v },
            ("×1", PlaybackSpeed.Normal), ("×2", PlaybackSpeed.Double), ("×4", PlaybackSpeed.Quadruple)),
        Choices("讯息速度", s => s.MessageSpeed, (s, v) => s with { MessageSpeed = v },
            ("普通", MessageSpeed.Normal), ("快", MessageSpeed.Fast), ("暂停", MessageSpeed.Pause)),
        Choices("讯息演出", s => s.MessageScenes, (s, v) => s with { MessageScenes = v },
            ("标准", MessageSceneMode.Standard), ("精简", MessageSceneMode.Brief), ("静默", MessageSceneMode.Silent)),
        Choices("进行记录", s => s.ProgressReport, (s, v) => s with { ProgressReport = v },
            ("详细", ProgressReportMode.Detailed), ("要约", ProgressReportMode.Summary), ("OFF", ProgressReportMode.Off)),
        Toggle("BGM", s => s.MusicEnabled, (s, v) => s with { MusicEnabled = v }),
        Toggle("音效", s => s.SoundEnabled, (s, v) => s with { SoundEnabled = v }),
        Toggle("电影", s => s.MoviesEnabled, (s, v) => s with { MoviesEnabled = v })
    ];

    private static Row Toggle(string label, Func<UserSettings, bool> read, Func<UserSettings, bool, UserSettings> write) =>
        Choices(label, read, write, ("ON", true), ("OFF", false));

    private static Row Choices<T>(string label, Func<UserSettings, T> read, Func<UserSettings, T, UserSettings> write,
        params (string Title, T Value)[] choices) => new(label, (view, row) =>
    {
        int column = 0;
        foreach (var (title, value) in choices)
            view.Option(title, column++, row, () => view._draft = write(view._draft, value),
                () => EqualityComparer<T>.Default.Equals(read(view._draft), value));
    });

    protected override void BuildOptions()
    {
        _draft = Initial;
        for (int row = 0; row < Rows.Length; row++) Rows[row].Build(this, row);
    }

    protected override void Confirm()
    {
        try { Apply(_draft); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            ShowFailure($"环境设定保存失败：\n{error.Message}");
            return;
        }
        Closed();
    }
}
