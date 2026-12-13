using Godot;
using San9.Content.Media;
using San9.Client.Godot.Media;

namespace San9.Client.Godot;

internal partial class OriginalMoviePlayer : TextureRect
{
    private AviMovie movie = null!;
    private WmvDecoder video = null!;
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

    internal void Start(string file, bool soundEnabled) => Start(new AviMovie(file), soundEnabled);

    internal void Start(AviMovie clip, bool soundEnabled)
    {
        movie = clip;
        video = new WmvDecoder(movie.Width, movie.Height);
        rgb = new byte[movie.Width * movie.Height * 3];
        var stream = AudioStreamMP3.LoadFromBuffer(movie.Audio) ?? throw new InvalidDataException("Invalid movie MP3.");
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
            if (audioEnded && movieTime >= movie.Frames.Count / movie.FramesPerSecond)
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
        video = null!;
        rgb = [];
    }

    private void Present(int through)
    {
        var clip = movie;
        byte[]? yuv = null;
        while (nextFrame <= through && nextFrame < clip.Frames.Count)
        {
            var packet = clip.Frames[nextFrame++];
            if (packet.IsEmpty) continue;
            if (yuv is not null) SkippedUploads++;
            yuv = video!.Decode(packet);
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
