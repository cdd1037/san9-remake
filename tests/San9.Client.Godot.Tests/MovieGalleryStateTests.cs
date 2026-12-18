using San9.Application.Profiles;
using San9.Content.Interface;

namespace San9.Client.Godot.Tests;

public sealed class MovieGalleryStateTests
{
    private static StartMenuMedia Media()
    {
        var button = new StartMenuSprite("button", 0, 0, 4);
        var rows = Enumerable.Range(1, 15).Select(i => new MediaRow(i == 15 ? "ending" : $"clip-{i}",
            $"影片{i}", button, new("preview", 0, 0))).ToArray();
        var page = new MediaPage("影片", "请选择", "播放", [], [], rows);
        return new(page, page, button, button, "事件录", [button, button, button], "没有动画资料。");
    }

    [Fact]
    public void OnlyListedRolesUnlockTheMenuAndTheFirstPageCanBeEmpty()
    {
        var media = Media();
        var other = new PlayerProfile(["movie:startup-opening", "movie:scenario-opening-0", "custom:ending"]);
        Assert.False(new MovieGalleryState(media, other).Available);
        var state = new MovieGalleryState(media, other.Complete("movie:ending"));
        Assert.True(state.Available);
        Assert.Equal(0, state.Page);
        Assert.Null(state.Selected);
        state.SelectPage(2);
        Assert.Equal("ending", state.Selected!.Role);
        Assert.Equal(state.Rows.Last(), state.Selected);
    }

    [Fact]
    public void FixedSlotsAndSelectionStayOnTheCurrentPage()
    {
        var media = Media();
        var state = new MovieGalleryState(media, new(["movie:clip-2", "movie:clip-5", "movie:ending"]));
        Assert.Equal(5, state.Rows.Count());
        Assert.Equal("clip-2", state.Selected!.Role);
        state.Select(state.Rows.Last());
        state.Select(state.Rows.First());
        state.Select(media.Gallery.Rows.Last());
        Assert.Equal("clip-5", state.Selected.Role);
        state.SelectPage(1);
        Assert.Null(state.Selected);
        Assert.DoesNotContain(state.Rows, state.Unlocked);
        state.SelectPage(0);
        Assert.Equal("clip-2", state.Selected!.Role);
    }
}
