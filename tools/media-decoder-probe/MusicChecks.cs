using San9.Client.Godot.Media;
using San9.Client.Godot;
using Godot;
using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace MediaProbe;

internal static class MusicChecks
{
    public static void Compare(string path, string referencePath)
    {
        using var reference = File.OpenRead(referencePath);
        byte[] bytes = new byte[WmaMusic.FrameSize * 4];
        int peak = 0;
        long count = 0;
        double squares = 0;
        foreach (var block in WmaMusic.Blocks(File.ReadAllBytes(path)))
        {
            reference.ReadExactly(bytes);
            var samples = MemoryMarshal.Cast<Vector2, float>(block);
            for (int i = 0; i < samples.Length; i++)
            {
                int diff = (int)(samples[i] * 32768) - BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(2 * i));
                peak = Math.Max(peak, Math.Abs(diff));
                squares += (double)diff * diff;
            }
            count += block.Length;
        }
        if (count == 0 || reference.Position != reference.Length)
            throw new InvalidDataException("PCM lengths differ.");
        double rms = Math.Sqrt(squares / (2 * count));
        GD.Print($"MUSIC {Path.GetFileName(path)} stereo_frames={count} max_error={peak} rms_error={rms:F5}");
        if (peak > 2 || rms > 0.1) throw new InvalidDataException("PCM exceeds reference tolerance.");
    }
}

internal sealed class PlaybackCheck : IDisposable
{
    private readonly WmaMusicPlayer player;
    private readonly Stopwatch pause = new();
    private readonly IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    private readonly AudioEffectCapture capture = new() { BufferLength = 0.5f };
    private readonly int effectIndex;
    private byte[]? firstHash;
    private int passCount;
    private long pausedAt, passLength;
    private int? pausedFree;
    private long? pausedSubmitted;
    private bool stalled;
    private int stallFrames;
    private float stallPeak;

    public PlaybackCheck(WmaMusicPlayer player)
    {
        this.player = player;
        effectIndex = AudioServer.GetBusEffectCount(0);
        AudioServer.AddBusEffect(0, capture);
        player.BlockSubmitted += Append;
        player.PassEnded += EndPass;
    }

    private void Append(Vector2[] block) => hash.AppendData(MemoryMarshal.AsBytes(block.AsSpan()));

    private void EndPass()
    {
        byte[] digest = hash.GetHashAndReset();
        if (passCount == 0)
        {
            firstHash = digest;
            passLength = player.Submitted;
        }
        else if (!digest.SequenceEqual(firstHash!) || player.Submitted != 2 * passLength)
            throw new InvalidDataException("Sample sequence changed across the loop.");
        passCount++;
    }

    public void Advance()
    {
        if (pausedAt == 0 && player.Submitted >= 44100)
        {
            player.StreamPaused = true;
            pausedAt = player.Submitted;
            pause.Start();
        }
        if (player.StreamPaused)
        {
            if (pause.ElapsedMilliseconds < 120) return;
            var sink = (AudioStreamGeneratorPlayback)player.GetStreamPlayback();
            // Allow the producer to finish filling the ring after the mixer pauses.
            pausedSubmitted ??= player.Submitted;
            if (player.Submitted != pausedSubmitted) throw new InvalidOperationException("Decoded during stable pause.");
            pausedFree ??= sink.GetFramesAvailable();
            if (pausedFree != sink.GetFramesAvailable()) throw new InvalidOperationException("Consumed during pause.");
            if (pause.ElapsedMilliseconds < 400) return;
            player.StreamPaused = false;
        }
        if (!stalled && pausedAt > 0 && player.Submitted >= pausedAt + 22050)
        {
            stalled = true;
            capture.ClearBuffer();
            Thread.Sleep(250); // Block the main thread while the production worker and mixer continue.
            var mixed = capture.GetBuffer(capture.GetFramesAvailable());
            stallFrames = mixed.Length;
            foreach (var sample in mixed)
                stallPeak = Math.Max(stallPeak, Math.Max(Math.Abs(sample.X), Math.Abs(sample.Y)));
        }
    }

    public void Verify()
    {
        if (passCount != 2 || pausedFree is null || !stalled || stallFrames == 0 || player.Skips != 0)
            throw new InvalidDataException($"Stream check failed: passes={passCount}, underruns={player.Skips}.");
        GD.Print($"STREAM_OK passes=2 frames_per_pass={passLength} peak_queued={player.PeakQueued} " +
            $"pause_ms=400 main_thread_stall_ms=250 mixed_during_stall={stallFrames} " +
            $"stall_peak={stallPeak:F5} underruns={player.Skips}");
    }

    public void Dispose()
    {
        player.BlockSubmitted -= Append;
        player.PassEnded -= EndPass;
        AudioServer.RemoveBusEffect(0, effectIndex);
        capture.Dispose();
        hash.Dispose();
    }
}
