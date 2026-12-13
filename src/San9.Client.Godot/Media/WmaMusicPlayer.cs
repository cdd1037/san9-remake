using Godot;
using San9.Client.Godot.Media;

namespace San9.Client.Godot;

/// <summary>The worker is the sole producer of the engine's PCM ring. The mixer owns consumption.</summary>
internal partial class WmaMusicPlayer : AudioStreamPlayer
{
    internal string SourcePath { get; init; } = "";
    internal bool Loop { get; init; }
    private CancellationTokenSource? lifetime;
    private Task? producer;
    private AudioStreamGeneratorPlayback? sink;
    private int capacity;

    internal void StartMusic()
    {
        var source = File.ReadAllBytes(SourcePath);
        var cursor = WmaMusic.Blocks(source).GetEnumerator();
        try
        {
            if (!cursor.MoveNext()) throw new InvalidDataException("Empty WMA: " + SourcePath);
            Stream = new AudioStreamGenerator { MixRate = 44100, BufferLength = 0.5f };
            Play();
            sink = (AudioStreamGeneratorPlayback)GetStreamPlayback();
            capacity = sink.GetFramesAvailable();
            if (!sink.PushBuffer(cursor.Current)) throw new IOException("Cannot prime WMA playback.");
            OnSubmitted(cursor.Current);
            lifetime = new();
            var token = lifetime.Token;
            var playback = sink;
            bool loop = Loop;
            producer = Task.Run(() => Produce(playback, source, cursor, loop, token));
        }
        catch
        {
            cursor.Dispose();
            Close();
            throw;
        }
    }

    // Optional observations are compiled only by the standalone playback probe.
    partial void OnSubmitted(Vector2[] block);
    partial void OnPassEnded(ref bool repeat);
    partial void OnDrained(Exception? error);

    private void Produce(AudioStreamGeneratorPlayback playback, byte[] source,
        IEnumerator<Vector2[]> cursor, bool loop, CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                if (!playback.CanPushBuffer(WmaMusic.FrameSize))
                {
                    token.WaitHandle.WaitOne(10);
                    continue;
                }
                if (!cursor.MoveNext())
                {
                    bool repeat = loop;
                    OnPassEnded(ref repeat);
                    if (!repeat)
                    {
                        // Flush the native resampler's last input frames before stopping.
                        playback.PushBuffer(new Vector2[WmaMusic.FrameSize]);
                        return;
                    }
                    cursor.Dispose();
                    cursor = WmaMusic.Blocks(source).GetEnumerator();
                    if (!cursor.MoveNext()) throw new InvalidDataException("Empty WMA loop.");
                }
                if (!playback.PushBuffer(cursor.Current)) throw new IOException("Cannot queue WMA audio.");
                OnSubmitted(cursor.Current);
            }
        }
        finally { cursor.Dispose(); }
    }

    public override void _Process(double delta)
    {
        if (producer is not { IsCompleted: true }) return;
        if (!producer.IsFaulted && sink!.GetFramesAvailable() < capacity) return;
        var error = producer.Exception?.GetBaseException();
        Close();
        OnDrained(error);
    }

    internal void Close()
    {
        lifetime?.Cancel();
        try { producer?.GetAwaiter().GetResult(); }
        catch (Exception e) { GD.PushError($"Unable to decode {SourcePath}: {e.Message}"); }
        producer = null;
        lifetime?.Dispose();
        lifetime = null;
        Stop();
        sink?.Dispose();
        sink = null;
        var generator = Stream;
        Stream = null;
        generator?.Dispose();
    }

    public override void _ExitTree() => Close();
}
