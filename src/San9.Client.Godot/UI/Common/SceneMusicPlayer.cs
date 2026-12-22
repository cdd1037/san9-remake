using Godot;

namespace San9.Client.Godot;

/// <summary>App-owned music survives session UI replacement; scenes temporarily lease playback.</summary>
public partial class SceneMusicPlayer : Node
{
    public string ContentRoot { get; init; } = "";
    public IReadOnlyDictionary<string,string> Tracks { get; init; } = null!;
    private readonly MusicPlaybackState _state;
    private readonly Dictionary<MusicPlaybackState.Track, AudioStreamPlayer> _players = [];
    private readonly HashSet<MusicPlaybackState.Track> _started = [];
    private AudioStreams _streams = null!;
    private float _mapGain = 1;
    public bool Enabled => _state.Enabled;

    public SceneMusicPlayer() =>
        _state = new(track => _players.TryGetValue(track, out var player) && player.Playing);

    public override void _Ready()
    {
        _streams = new(ContentRoot, Tracks);
        _state.Changed += Synchronize;
        Synchronize();
    }

    public void SetEnabled(bool enabled) => _state.SetEnabled(enabled);
    public void SetMapTrack(string? role) => _state.SetMapTrack(role is null ? null : Tracks[role]);
    public bool RestartPreview(string role)
    {
        SetMapTrack(null);
        SetMapTrack(role);
        return _state.MapTrack is { } track && _started.Contains(track);
    }

    public MusicPlaybackState.Lease Begin(string role, bool loop) => _state.Begin(Tracks[role], loop);
    public IDisposable Suspend() => _state.Suspend();
    public override void _Process(double delta) => _state.Advance(delta);
    public void SetMapTransitionGain(float gain)
    {
        if (_mapGain == gain) return;
        _mapGain = gain;
        UpdateGains();
    }

    private void Synchronize()
    {
        var live = _state.Tracks.ToHashSet();
        foreach (var track in _players.Keys.Where(t => !live.Contains(t)).ToArray())
        {
            var player = _players[track];
            StopPlayer(player);
            RemoveChild(player); player.QueueFree();
            _players.Remove(track); _started.Remove(track);
        }
        foreach (var track in live)
        {
            if (!_players.TryGetValue(track, out var player))
            {
                player = _streams.CreateMusicPlayer(track.Resource, track.Loop);
                if (player is null) continue;
                AddChild(player); _players.Add(track, player);
            }
            bool audible = ReferenceEquals(track, _state.Audible);
            player.StreamPaused = !audible;
            // A finished one-shot remains finished until its owner closes it.
            if (audible && _started.Add(track))
            {
                if (player is WmaMusicPlayer wma) wma.StartMusic();
                else player.Play();
            }
        }
        UpdateGains();
    }

    private static void StopPlayer(AudioStreamPlayer player)
    {
        if (player is WmaMusicPlayer wma) wma.Close();
        else { player.Stop(); player.Stream = null; }
    }

    private void UpdateGains()
    {
        foreach (var (track, player) in _players)
        {
            float gain = _state.HasScene && ReferenceEquals(track, _state.Audible) ? _state.SceneGain :
                ReferenceEquals(track, _state.MapTrack) ? _mapGain : 1;
            player.VolumeDb = Mathf.LinearToDb(Math.Max(.00001f, gain));
        }
    }

    public override void _ExitTree()
    {
        _state.Changed -= Synchronize;
        foreach (var player in _players.Values) { StopPlayer(player); }
        _players.Clear(); _started.Clear();
        _streams.Dispose();
    }
}
