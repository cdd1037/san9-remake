using San9.Content.Media;
using San9.Client.Godot;
using San9.Client.Godot.Media;
using Godot;
using System.Security.Cryptography;

namespace MediaProbe;

public partial class Probe : TextureRect
{
    private WmaMusicPlayer? music;
    private WeakRef? playback;
    private PlaybackCheck? playbackCheck;
    private WeakRef? closingPlayback;
    private bool checkStop;
    public override void _Ready()
    {
        try
        {
            var args = OS.GetCmdlineUserArgs();
            if (args.Length == 3 && args[0] == "--compare-music")
            {
                MusicChecks.Compare(args[1], args[2]);
                GetTree().Quit();
                return;
            }
            if (args.Length == 2 && args[0] == "--check")
            {
                var paths = Directory.Exists(args[1])
                    ? Directory.GetFiles(args[1], "*.mpg").Order().ToArray() : [args[1]];
                if (paths.Length == 0) throw new InvalidDataException("No input clips.");
                foreach (string clip in paths) Check(clip);
                GetTree().Quit();
                return;
            }
            bool checkStream = args.Length == 2 && args[0] == "--check-stream";
            checkStop = args.Length == 2 && args[0] == "--check-stop";
            bool loop = args.Length == 2 && args[0] == "--loop";
            if (args.Length != 1 && !checkStream && !checkStop && !loop)
                throw new ArgumentException("Pass a media path, --loop <WMA>, --check-stream <WMA>, or --check <movie or directory>.");
            string path = args[^1];
            if (checkStream || checkStop || loop || Path.GetExtension(path).Equals(".wma", StringComparison.OrdinalIgnoreCase))
            {
                music = new WmaMusicPlayer { SourcePath = path, Loop = loop || checkStream, PassLimit = checkStream ? 2 : 0 };
                AddChild(music);
                GetTree().AutoAcceptQuit = false;
                GetWindow().CloseRequested += CloseMusic;
                if (checkStream) playbackCheck = new PlaybackCheck(music);
                music.Drained += error =>
                {
                    if (error is not null) { Fail(error); return; }
                    try { playbackCheck?.Verify(); CloseMusic(); }
                    catch (Exception e) { Fail(e); }
                };
                GetWindow().Title = "WMA v2 · " + Path.GetFileName(path) + " · 空格暂停／继续";
                music.StartMusic();
                playback = GodotObject.WeakRef(music.GetStreamPlayback()) ?? throw new InvalidOperationException("Missing playback.");
                return;
            }
            var movie = new San9.Client.Godot.OriginalMoviePlayer();
            AddChild(movie);
            movie.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
            movie.Ended += () =>
            {
                GD.Print($"MOVIE_END slots={movie.PlayedSlots} uploads={movie.UploadedPictures} skipped_uploads={movie.SkippedUploads}");
                GetTree().Quit();
            };
            movie.Failed += Fail;
            GetWindow().Title = "Movie · " + Path.GetFileName(path);
            movie.Start(path, true);
        }
        catch (Exception e) { Fail(e); }
    }

    private static AudioStreamMP3 LoadMp3(AviMovie clip) =>
        AudioStreamMP3.LoadFromBuffer(clip.Audio) ?? throw new InvalidDataException("Godot rejected the MP3 track.");

    private static void Check(string path)
    {
        var clip = new AviMovie(path);
        string name = Path.GetFileName(path);
        using var stream = LoadMp3(clip);
        using var playback = stream.InstantiatePlayback();
        playback.Start();
        float peak = 0;
        long samples = 0;
        int rate = (int)AudioServer.GetMixRate();
        long limit = (long)Math.Ceiling((clip.Frames.Count / clip.FramesPerSecond + 5) * rate);
        while (playback.IsPlaying() && samples <= limit)
        {
            var block = playback.MixAudio(1, 4096);
            if (block.Length == 0) break;
            samples += block.Length;
            foreach (var s in block)
            {
                if (!float.IsFinite(s.X) || !float.IsFinite(s.Y)) throw new InvalidDataException("Non-finite audio.");
                peak = Math.Max(peak, Math.Max(Math.Abs(s.X), Math.Abs(s.Y)));
            }
        }
        if (peak == 0 || samples >= limit || Math.Abs(samples / (double)rate - stream.GetLength()) > 1)
            throw new InvalidDataException($"Unexpected MP3 output: {samples} samples, peak {peak}, length {stream.GetLength()}.");
        playback.Stop();
        var video = new WmvDecoder(clip.Width, clip.Height);
        int decoded = 0;
        var timer = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; i < clip.Frames.Count; i++)
        {
            var packet = clip.Frames[i];
            byte[] yuv;
            try { yuv = video.Decode(packet); }
            catch (Exception e) { throw new InvalidDataException($"{name} at frame {i}", e); }
            if (packet.IsEmpty) continue;
            GD.Print($"FRAME {name} {i} {Convert.ToHexStringLower(SHA256.HashData(yuv))}");
            decoded++;
        }
        if (decoded == 0) throw new InvalidDataException("No coded pictures.");
        GD.Print($"DECODE {name} fps_with_hash={decoded / timer.Elapsed.TotalSeconds:F1}");
        GD.Print($"CHECK {name} frames={clip.Frames.Count} coded={decoded} pcm={samples} rate={rate} peak={peak:F4}");
    }

    public override void _Process(double delta)
    {
        try
        {
            if (music is not null)
            {
                if (closingPlayback is not null)
                {
                    // Stop releases the mixer reference on a subsequent audio mix.
                    using var reference = closingPlayback.GetRef();
                    if (reference.VariantType == Variant.Type.Nil)
                    {
                        GD.Print("STREAM_RELEASED");
                        GetTree().Quit();
                    }
                    return;
                }
                playbackCheck?.Advance();
                if (checkStop && music.Submitted >= 44100) CloseMusic();
            }
        }
        catch (Exception e) { Fail(e); }
    }

    public override void _UnhandledKeyInput(InputEvent input)
    {
        if (music is not null && playbackCheck is null &&
            input is InputEventKey { Pressed: true, Echo: false, Keycode: Key.Space })
            music.StreamPaused = !music.StreamPaused;
    }

    public override void _ExitTree()
    {
        music?.Close();
        playbackCheck?.Dispose();
        playback?.Dispose();
    }

    private void CloseMusic()
    {
        if (closingPlayback is not null || music is null) return;
        closingPlayback = playback;
        music.Close();
    }

    private void Fail(Exception e)
    {
        SetProcess(false);
        GD.PushError(e.ToString());
        GetTree().Quit(1);
    }
}
