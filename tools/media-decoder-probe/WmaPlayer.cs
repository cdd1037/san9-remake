using Godot;

namespace San9.Client.Godot;

// Probe-only instrumentation. The production worker owns submission and pass boundaries.
internal partial class WmaMusicPlayer
{
    private long submitted;
    private int passes;
    internal int PassLimit { get; init; }
    internal long Submitted => Interlocked.Read(ref submitted);
    internal int PeakQueued { get; private set; }
    internal int Skips { get; private set; }
    internal event Action<Vector2[]>? BlockSubmitted;
    internal event Action? PassEnded;
    internal event Action<Exception?>? Drained;

    partial void OnSubmitted(Vector2[] block)
    {
        Interlocked.Add(ref submitted, block.Length);
        PeakQueued = Math.Max(PeakQueued, capacity - sink!.GetFramesAvailable());
        Skips = sink.GetSkips();
        BlockSubmitted?.Invoke(block);
    }

    partial void OnPassEnded(ref bool repeat)
    {
        PassEnded?.Invoke();
        if (++passes == PassLimit) repeat = false;
    }

    partial void OnDrained(Exception? error) => Drained?.Invoke(error);
}
