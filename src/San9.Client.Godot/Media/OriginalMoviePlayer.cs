using Godot;
using San9.Content.Media;
using San9.Client.Godot.Media;

namespace San9.Client.Godot;

// Prepare compressed pictures and the audio track on a worker. Only Start creates Godot objects.
internal sealed record PreparedMovie(int Width, int Height, double FramesPerSecond, int FrameCount,
    Func<byte[]?> DecodeNext, byte[] Audio, bool IsPcm)
{
    public static PreparedMovie Open(string path, CancellationToken token = default)
    {
        if (MpegMovie.IsMpeg(path))
        {
            var movie = new MpegMovie(path, token);
            var video = new MpegVideo(movie.Video);
            return new(MpegMovie.Width, MpegMovie.Height, MpegMovie.FramesPerSecond, video.FrameCount,
                video.DecodeNext, Mp2Audio.Decode(movie.Audio, token), true);
        }

        var avi = new AviMovie(path);
        var decoder = new WmvDecoder(avi.Width, avi.Height);
        int index = 0;
        byte[]? Next()
        {
            var packet = avi.Frames[index++];
            return packet.IsEmpty ? null : decoder.Decode(packet);
        }
        return new(avi.Width, avi.Height, avi.FramesPerSecond, avi.Frames.Count, Next, avi.Audio, false);
    }
}

internal partial class OriginalMoviePlayer : TextureRect
{
    private PreparedMovie movie = null!;
    private byte[] rgb = [];
    private AudioStreamPlayer? player;
    private ImageTexture? texture;
    private int nextFrame;
    private double movieTime, outputLatency;
    private bool audioEnded;
    public int UploadedPictures { get; private set; }
    public int SkippedUploads { get; private set; }
    public int PlayedSlots => nextFrame;
    internal event Action? Ended;
    internal event Action<Exception>? Failed;

    internal void Start(string file, bool soundEnabled) => Start(PreparedMovie.Open(file), soundEnabled);

    internal void Start(PreparedMovie clip, bool soundEnabled)
    {
        movie = clip with { Audio = [] }; // Godot retains its own copy of the audio.
        rgb = new byte[movie.Width * movie.Height * 3];
        AudioStream stream = clip.IsPcm
            ? new AudioStreamWav { Format = AudioStreamWav.FormatEnum.Format16Bits, MixRate = 44100, Stereo = true, Data = clip.Audio }
            : AudioStreamMP3.LoadFromBuffer(clip.Audio) ?? throw new InvalidDataException("Invalid movie MP3.");
        player = new AudioStreamPlayer { Stream = stream, VolumeLinear = soundEnabled ? 1 : 0 };
        AddChild(player);
        player.Finished += () => audioEnded = true;
        outputLatency = AudioServer.GetOutputLatency();
        Present(0);
        player.Play();
    }

    public override void _Process(double delta)
    {
        if (player is null) return;
        try
        {
            if (audioEnded) movieTime += delta;
            else if (player.Playing)
                movieTime = Math.Max(movieTime, player.GetPlaybackPosition() + AudioServer.GetTimeSinceLastMix() - outputLatency);
            Present((int)(movieTime * movie.FramesPerSecond));
            if (audioEnded && movieTime >= movie.FrameCount / movie.FramesPerSecond)
            {
                Stop();
                Ended?.Invoke();
            }
        }
        catch (Exception error)
        {
            Stop();
            Failed?.Invoke(error);
        }
    }

    internal void Stop()
    {
        SetProcess(false);
        if (player is null) return;
        player.Stop();
        var stream = player.Stream;
        player.Stream = null;
        stream?.Dispose();
        player = null;
    }

    public override void _ExitTree()
    {
        Stop();
        Texture = null;
        texture?.Dispose();
        texture = null;
        movie = null!;
        rgb = [];
    }

    private void Present(int through)
    {
        var clip = movie;
        byte[]? yuv = null;
        while (nextFrame <= through && nextFrame < clip.FrameCount)
        {
            var picture = clip.DecodeNext();
            nextFrame++;
            if (picture is null) continue;
            if (yuv is not null) SkippedUploads++;
            yuv = picture;
        }
        if (yuv is null) return;
        UploadedPictures++;
        int size = clip.Width * clip.Height;
        for (int i = 0; i < size; i++)
        {
            int chroma = (i / clip.Width / 2) * (clip.Width / 2) + (i % clip.Width) / 2;
            int y = 298 * (yuv[i] - 16) + 128;
            int u = yuv[size + chroma] - 128, v = yuv[size + size / 4 + chroma] - 128;
            rgb[i * 3] = (byte)Math.Clamp((y + 409 * v) >> 8, 0, 255);
            rgb[i * 3 + 1] = (byte)Math.Clamp((y - 100 * u - 208 * v) >> 8, 0, 255);
            rgb[i * 3 + 2] = (byte)Math.Clamp((y + 516 * u) >> 8, 0, 255);
        }
        using var image = Image.CreateFromData(clip.Width, clip.Height, false, Image.Format.Rgb8, rgb);
        if (texture is null) Texture = texture = ImageTexture.CreateFromImage(image);
        else texture.Update(image);
    }

}
