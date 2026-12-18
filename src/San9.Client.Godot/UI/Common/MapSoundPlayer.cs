using Godot;

namespace San9.Client.Godot;

/// <summary>Retains admitted loops and deduplicates animation pulses; owns every stream.</summary>
public partial class MapSoundPlayer : Node2D
{
    public string ContentRoot { get; init; } = "";
    public IReadOnlyDictionary<string, string> Sounds { get; init; } = null!;
    private AudioStreams _streams = null!;
    private readonly Dictionary<string, AudioStreamPlayer2D> _voices = [];
    private readonly MapSoundPulses _pulses = new();
    private readonly Dictionary<AudioStreamPlayer2D, double> _oneShots = [];
    public float TransitionGain { get; set; } = 1;
    public override void _Ready() => _streams = new(ContentRoot, Sounds);

    // The HUD supplies projected points, but AudioStreamPlayer2D pans global positions through the map camera.
    private Transform2D LocalToAudioWorld => AudioWorldTransform(GetGlobalTransformWithCanvas(), GetViewport().CanvasTransform);
    internal static Transform2D AudioWorldTransform(Transform2D localToViewport, Transform2D worldToViewport) =>
        worldToViewport.AffineInverse() * localToViewport;

    public void PlayOnce(string role, Vector2 point, bool enabled, double gain = 1)
    {
        if (!enabled) return;
        if (_streams.Get(role, loop: false) is not { } stream) return;
        var player = new AudioStreamPlayer2D { MaxDistance = 1000000, Attenuation = 0,
            Stream = stream, VolumeDb = Mathf.LinearToDb((float)gain * TransitionGain) };
        _oneShots.Add(player, gain); AddChild(player);
        player.GlobalPosition = LocalToAudioWorld * point;
        player.Finished += () => { _oneShots.Remove(player); player.QueueFree(); };
        player.Play();
    }

    public void UpdateVoices(IReadOnlyList<MapSoundVoice> voices, object? day)
    {
        foreach (var (player, gain) in _oneShots) player.VolumeDb = Mathf.LinearToDb((float)gain * TransitionGain);
        _pulses.Begin(day);
        var retained = voices.Where(v => v.Pulse is null && _streams.Get(v.Role, loop: true) is not null)
            .Select(v => v.Key).ToHashSet();
        foreach (string key in _voices.Keys.Where(k => !retained.Contains(k)).ToArray())
        {
            var old = _voices[key]; old.Stop(); RemoveChild(old); old.QueueFree(); _voices.Remove(key);
        }
        if (voices.Count == 0) return;
        var toWorld = LocalToAudioWorld;
        foreach (var voice in voices)
        {
            if (voice.Pulse is not null)
            {
                if (!_pulses.WasEmitted(voice))
                {
                    PlayOnce(voice.Role, new((float)voice.X, (float)voice.Y), true, voice.Gain);
                    _pulses.MarkEmitted(voice);
                }
                continue;
            }
            if (_streams.Get(voice.Role, loop: true) is not { } stream) continue;
            if (!_voices.TryGetValue(voice.Key, out var player))
            {
                player = new AudioStreamPlayer2D { MaxDistance = 1000000, Attenuation = 0 };
                AddChild(player); _voices.Add(voice.Key, player);
            }
            player.GlobalPosition = toWorld * new Vector2((float)voice.X, (float)voice.Y);
            player.VolumeDb = Mathf.LinearToDb((float)voice.Gain * TransitionGain);
            if (player.Stream == stream && player.Playing) continue;
            player.Stop(); player.Stream = stream; player.Play();
        }
    }
    public void StopOneShots()
    {
        foreach (var player in _oneShots.Keys) { player.Stop(); player.Stream = null; player.QueueFree(); }
        _oneShots.Clear();
    }
    public override void _ExitTree()
    {
        foreach (var player in _voices.Values) { player.Stop(); player.Stream = null; }
        _voices.Clear();
        foreach (var player in _oneShots.Keys) { player.Stop(); player.Stream = null; }
        _oneShots.Clear();
        _streams.Dispose();
    }
}
