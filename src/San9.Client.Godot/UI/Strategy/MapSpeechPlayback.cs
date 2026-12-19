using San9.Application.Presentation;
using San9.Content.Interface;
using San9.Rendering;

namespace San9.Client.Godot;

/// <summary>Independent elapsed visual time. Pausing simulation does not stop the visible lifetime.</summary>
public sealed class MapSpeechPlayback
{
    private readonly HashSet<string> _published = [];
    private readonly List<Speech> _entries = [];
    private bool _enabled = true;
    private long _nextOrder;
    public IReadOnlyList<Speech> Entries => _entries.AsReadOnly();

    public sealed class Speech(MapSpeechMessage message)
    {
        public MapSpeechMessage Message { get; } = message;
        private double _elapsed;
        internal long? StartOrder { get; set; }
        internal CommandMapObject? BoundObject { get; set; }
        internal bool Ready { get; set; }
        internal double VisibleSeconds => _elapsed - Message.DelaySeconds;
        public bool Visible => _elapsed + 1e-9 >= Message.DelaySeconds && !Expired;
        public bool Expired => _elapsed + 1e-9 >= Message.DelaySeconds + 5;
        public void Advance(double seconds) => _elapsed += seconds;
    }

    public void SetEnabled(bool enabled)
    {
        _enabled = enabled;
        if (!enabled) _entries.Clear();
    }

    public bool Publish(MapSpeechMessage message)
    {
        if (message.Id == string.Empty || !Enum.IsDefined(message.Placement) ||
            !double.IsFinite(message.DelaySeconds) || message.DelaySeconds < 0 || string.IsNullOrWhiteSpace(message.SpeakerName))
            throw new ArgumentException("Invalid retained map speech.", nameof(message));
        // Retain skipped IDs so waiting narrations complete and old speeches cannot replay.
        if (!_published.Add(message.Id) || !_enabled) return false;
        _entries.Add(new(message));
        return true;
    }

    public void Advance(double seconds, Func<MapSpeechMessage, bool> ready)
    {
        if (!double.IsFinite(seconds) || seconds < 0) throw new ArgumentOutOfRangeException(nameof(seconds));
        foreach (var entry in _entries)
        {
            entry.Ready = ready(entry.Message);
            if (entry.Ready) entry.Advance(seconds);
        }
        _entries.RemoveAll(entry => entry.Expired);
    }

    /// <summary>Resolve conflicts once at visual onset. Later camera and unit motion only update placement.</summary>
    public void Arrange(Func<CommandMapObject, bool> isBound,
        Func<MapSpeechMessage, IReadOnlyList<OverlayBounds>, OverlayBounds?> place)
    {
        if (_entries.Count == 0) return;
        List<Speech> placed = [];
        List<OverlayBounds> hits = [];
        void End(int index)
        {
            _entries.Remove(placed[index]);
            placed.RemoveAt(index);
            hits.RemoveAt(index);
        }

        // A delayed reply may have been published before an already visible speech.
        // Break simultaneous starts by publication order, including after a long frame.
        var visible = _entries.Where(e => e.Visible && (e.Ready || e.StartOrder.HasValue))
            .OrderBy(e => e.StartOrder ?? long.MaxValue).ThenByDescending(e => e.VisibleSeconds).ToArray();
        foreach (var entry in visible)
        {
            bool starting = entry.StartOrder is null;
            if (starting)
            {
                entry.StartOrder = _nextOrder++;
                if (entry.Message.AnchorObject is { } key && isBound(key))
                {
                    entry.BoundObject = key;
                    for (int i = placed.Count - 1; i >= 0; i--)
                        if (placed[i].BoundObject == key) End(i);
                }
            }
            var hit = place(entry.Message, hits);
            if (starting && hit is { } rect)
                for (int i = hits.Count - 1; i >= 0; i--)
                    if (rect.Overlap(hits[i]) > 0) End(i);
            placed.Add(entry);
            // Offscreen objects still participate in replacement, with no occupied screen area.
            hits.Add(hit ?? default);
        }
    }

    public void Dismiss(string id) => _entries.RemoveAll(entry => entry.Message.Id == id);
    public bool IsComplete(string id) => _published.Contains(id) && _entries.All(entry => entry.Message.Id != id);
}
