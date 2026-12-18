using San9.Content.Images;
using San9.Content.Interface;
using San9.Content.Packages;

namespace San9.Content.Tests;

public sealed class StartMenuPresentationTests
{
    [Fact]
    public void MediaChecksPagesPreviewsAndAudioWithoutEagerlyRequestingTheirArtwork()
    {
        ImageAsset[] images = [new("button", "button.png", 160, 40), new("preview", "preview.png", 48, 48)];
        var button = new StartMenuSprite("button", 0, 0, 4);
        var animation = new StartMenuAnimation(["button"], 4, 0, 0, .2);
        var entry = new StartMenuEntry("music", "音乐", "试听", button, animation, []);
        var track = new MediaRow("track", "开头", button);
        var movie = new MediaRow("ending", "结局", button, new("preview", 0, 0));
        var music = new MediaPage("音乐", "选择曲目", "播放", [], [], [track]);
        var gallery = new MediaPage("影片", "选择影片", "播放", [], [], [movie]);
        var media = new StartMenuMedia(music, gallery, button, button, "事件录", [button], "尚无影片");
        var scene = new StartMenuPresentation([], [], [], button, button, "请选择", [entry])
            { QuitPrompt = "退出？", Media = media };
        scene.Validate(images);
        Assert.DoesNotContain("preview", scene.Assets);
        foreach (var invalid in new[]
        {
            media with { Tabs = [] },
            media with { Tabs = [button, button] },
            media with { Gallery = gallery with { Rows = [movie, movie] } },
            media with { Gallery = gallery with { Rows = [movie with { Preview = null }] } },
            media with { Gallery = gallery with { Rows = [movie with { Preview = new("missing", 0, 0) }] } },
            media with { Marker = button with { Columns = 1 } }
        })
            Assert.Throws<InvalidDataException>(() => (scene with { Media = invalid }).Validate(images));

        var audio = new OpeningAudioDefinition("setup", "start", new() { ["setup"] = "setup.ogg", ["start"] = "start.wav" });
        Assert.Throws<InvalidDataException>(() => audio.Validate(".", media));
        audio.Sounds.Add("track", "optional.ogg");
        audio.Validate(".", media);
    }

    [Fact]
    public void ValidateRejectsBrokenAnimationResourcesAndControlIdentities()
    {
        ImageAsset[] images = [new("button", "button.png", 160, 40), new("sky", "sky.png", 1024, 432),
            new("other-sky", "other.png", 1024, 400)];
        var button = new StartMenuSprite("button", 0, 0, 4);
        var animation = new StartMenuAnimation(["sky"], 1, 0, 0, .2);
        var entry = new StartMenuEntry("new-game", "开始", "开始游戏。", button, animation, []);
        var scene = new StartMenuPresentation([], [animation], [], button, button, "请选择。", [entry]) { QuitPrompt = "确认结束？" };
        scene.Validate(images);
        foreach (var invalid in new[]
        {
            scene with { QuitPrompt = "" },
            scene with { Entries = [entry, entry] },
            scene with { Entries = [entry with { Illustration = animation with { Frames = ["missing"] } }] },
            scene with { Ambience = [animation with { Frames = [] }] },
            scene with { Ambience = [animation with { Frames = ["sky", "other-sky"] }] },
            scene with { Ambience = [animation with { Columns = 3 }] },
            scene with { Ambience = [animation with { FrameSeconds = double.NaN }] },
            scene with { Ambience = [animation with { Opacity = 2 }] }
        })
            Assert.Throws<InvalidDataException>(() => invalid.Validate(images));
    }
}
