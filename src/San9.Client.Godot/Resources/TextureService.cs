using Godot;
using San9.Content.Images;
using San9.Content.Interface;
using San9.Content.Packages;
using San9.Rendering;

namespace San9.Client.Godot;

public partial class TextureService : Node
{
    private Dictionary<string, PortraitDefinition> _portraits = [];
    private IReadOnlyDictionary<string, string> _imageSources = new Dictionary<string, string>();
    public IReadOnlyDictionary<string, ImageAsset> ImageAssets { get; private set; } = null!;
    public IReadOnlyDictionary<string, PortraitDefinition> Portraits => _portraits;
    private FlagTextures _flags = null!;
    public bool TraditionalFlagLetters => _flags.Traditional;
    internal ImageTexture? PreviewLetter(Font font, string text, int color, int row, int phase) =>
        _flags.Preview(font, text, color, row, phase) is { } pixels
            ? CreateTexture(pixels, new Vector2I(FlagFrames.CellWidth, FlagFrames.CellHeight)) : null;
    public bool SupportsFlagLetter(string text) => _flags.Supports(text);
    public void ConfigureFlags(Settings.CompanionConfiguration settings)
    {
        if (!_flags.Configure(settings.DynamicFlags, settings.TraditionalFlagLetters, settings.HighResolutionFlagLetters)) return;
        foreach (var scope in _scopes)
            if (ReferenceEquals(scope.Assets, MapAssets)) scope.RebindFlags();
    }

    private readonly Dictionary<string, PngImage?> _patterns = [];
    private Func<ImageFile, CancellationToken, PngImage> _load = null!;

    internal PngImage? GetPattern(string? key)
    {
        if (key is null || !ImageAssets.TryGetValue(key, out var asset)) return null;
        if (_patterns.TryGetValue(key, out var cached)) return cached;
        try
        {
            var region = ImageAssetFiles.Region(_load(asset.File, default), asset);
            return _patterns[key] = FormationPattern.Prepare(region);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            GD.PushWarning($"无法使用阵纹 {key}，保留阵位底图。{error.Message}");
            return _patterns[key] = null;
        }
    }

    private TextureCache<ImageTexture> _cache = null!;
    private readonly Dictionary<ImageAsset, AlphaMask> _masks = [];
    private readonly Dictionary<ImageFile, ImageAsset[]> _maskSources = [];
    private TextureCache<ImageTexture>.Lease? _strategySkin;
    private readonly HashSet<TextureScope> _scopes = [];
    private readonly List<TextureScope> _refreshing = [];
    private readonly List<(long Frame, Action Release)> _retired = [];
    private long _frame;
    private bool _closed;
    private double _frameUploadMilliseconds;
    private long _generatedUploadOverruns;
    public bool CanUpload => _frameUploadMilliseconds < 2;
    public IReadOnlyDictionary<string, ImageAsset> MapAssets { get; private set; } = null!;
    private TextureLibrary _library = null!;
    public TextureScope CreateImageScope() => CreateScope(ImageAssets);
    public IReadOnlyDictionary<string, San9.Content.Maps.MapAnimationClip> AnimationClips { get; private set; } = null!;
    private Dictionary<string, ImageAsset> _roles = [];
    public IReadOnlyDictionary<string, ImageAsset> Roles => _roles;

    internal void BindPersonPortrait(int id, string key)
    {
        var portrait = _portraits[key].Image;
        _roles[$"information-person-{id}"] = _roles[$"catalog-person-{id}"] = portrait;
    }
    public IReadOnlyDictionary<int, TargetMarkerOffset> BuildingTargetOffsets { get; private set; } = null!;
    public IReadOnlyDictionary<int, TargetMarkerOffset> BuildingArrowOffsets { get; private set; } = null!;
    public IReadOnlyDictionary<string, CursorDefinition> Cursors { get; private set; } = null!;
    public IReadOnlyDictionary<string, ImageAsset> CursorAssets { get; private set; } = null!;
    public TextureCache<ImageTexture> Cache => _cache;
    public OverviewMapRenderer OverviewMap { get; private set; } = null!;
    public ImageTexture MinimapTerrain { get; private set; } = null!;
    public void Initialize(ClientContentPackage package, string root)
    {
        _imageSources = package.ImageSources;
        Initialize(package, (file, token) => ClientImageFiles.LoadFile(root, file, token, _imageSources));
        var map = package.Map;
        OverviewMap = new(map.Width, map.Height, map.Squares, package.Scenario.RegionCityIds);
        MinimapTerrain = CreateTexture(MinimapRenderer.Compile(map.Width, map.Height, map.Squares, map.MinimapColors));
    }
    public void Initialize(TexturePackage package, string root)
    {
        _imageSources = package.ImageSources;
        Initialize(package.Portraits, package.Map.Assets, package.Library, package.Map.Clips, package.Skin, package.Map.Units,
            (file, token) => ClientImageFiles.LoadFile(root, file, token, _imageSources));
        UpdateSharedIllustrations(package.SharedIllustrations);
    }

    public void UpdatePortraitCatalog(PortraitCatalog catalog)
    {
        _portraits = catalog.Portraits.ToDictionary(p => p.Image.Id);
        _imageSources = _imageSources.Where(p => !p.Key.StartsWith("portrait-packs/", StringComparison.Ordinal))
            .Concat(catalog.ImageSources).ToDictionary();
        var roles = Roles.Where(p => !p.Key.StartsWith("user/", StringComparison.Ordinal)).ToDictionary();
        foreach (var portrait in catalog.Portraits) roles[portrait.Image.Id] = portrait.Image;
        _roles = roles;
    }

    internal void Initialize(ClientContentPackage package, Func<ImageFile, CancellationToken, PngImage> load)
    {
        Initialize(package.Portraits, package.Map.Assets, package.Textures, package.Map.Animations.Clips, package.Skin, package.Map.Units, load);
        UpdateSharedIllustrations(package.SharedIllustrations);
    }

    public void UpdateSharedIllustrations(SharedIllustrationCatalog catalog)
    {
        _patterns.Clear();
        ImageAssets = _library.CreateIndex(catalog);
        _imageSources = _imageSources.Where(p => !p.Key.StartsWith(SharedIllustrationPack.DirectoryName + "/", StringComparison.Ordinal)
                && !catalog.ImageSources.ContainsKey(p.Key))
            .Concat(catalog.ImageSources).ToDictionary();
    }

    private void Initialize(PortraitDefinition[] portraits, ImageAsset[] mapAssets, TextureLibrary library,
        San9.Content.Maps.MapAnimationClip[] clips, InterfaceSkin skin, San9.Content.Maps.MapUnitCatalog units,
        Func<ImageFile, CancellationToken, PngImage> load)
    {
        _portraits = portraits.ToDictionary(p => p.Image.Id);
        MapAssets = mapAssets.ToDictionary(a => a.Id);
        _library = library;
        AnimationClips = FlagVisuals.Clips(clips);
        var ui = skin.Assets.ToDictionary(a => a.Id);
        _roles = skin.Roles.Select(p => KeyValuePair.Create(p.Key, ui[p.Value]))
            .Concat(portraits.Select(p => KeyValuePair.Create(p.Image.Id, p.Image))).ToDictionary();
        BuildingTargetOffsets = skin.BuildingTargetOffsets;
        BuildingArrowOffsets = skin.BuildingArrowOffsets;
        Cursors = skin.Cursors;
        CursorAssets = Cursors.ToDictionary(p => p.Key, p => ui[p.Value.Asset]);
        var unitClips = units.Bodies.SelectMany(body => body.DirectionClips
            .Concat(body.Attacks.SelectMany(a => a.Actions).SelectMany(a => a.DirectionClips))).ToHashSet();
        var unitFrames = clips.Where(clip => unitClips.Contains(clip.Id) ||
                clip.Id.StartsWith("unit-flag-", StringComparison.Ordinal))
            .SelectMany(clip => clip.Frames.Concat(clip.SeasonFrames.Values.SelectMany(frames => frames)))
            .ToHashSet();
        var hitImages = MapAssets.Values.Where(a => a.Id.StartsWith("building-", StringComparison.Ordinal) || unitFrames.Contains(a.Id))
            .Concat(Roles.Where(p => p.Key is "top-frame" or "radar-frame" or "sidebar-frame" or "ruler-frame" or "target-footer" || p.Key.StartsWith("target-title-", StringComparison.Ordinal) || p.Key.StartsWith("button-overview-", StringComparison.Ordinal)).Select(p => p.Value));
        foreach (var group in hitImages.Distinct().GroupBy(a => a.File)) _maskSources[group.Key] = group.ToArray();
        _flags = new(skin);
        MapAssets = new FlagCatalog<ImageAsset>(MapAssets, _flags.Resolve);
        _load = load;
        _cache = new((file, token) => _flags.Load(file) ?? load(file, token), Upload, t => t.Dispose());
        ProcessPriority = -100;
    }
    private ImageTexture Upload(ImageFile file, PngImage pixels)
    {
        if (_maskSources.TryGetValue(file, out var assets))
            foreach (var asset in assets)
                if (!_masks.ContainsKey(asset)) _masks.Add(asset, new(pixels, asset, asset.Id.StartsWith("building-", StringComparison.Ordinal) ? (byte)128 : (byte)1));
        return CreateTexture(pixels, FlagTextures.IsGlyphAtlas(file)
            ? new Vector2I(FlagFrames.AtlasWidth, FlagFrames.AtlasHeight) : null);
    }
    private readonly Dictionary<(ForceMarker Shape, string Rgb, int Frame), ImageTexture> _markers = [];
    public Texture2D Marker(ForceMarker shape, string rgb, int frame = 0)
    {
        var key = (shape, frame == 3 ? "000000" : rgb, frame);
        if (!_markers.TryGetValue(key, out var texture))
            _markers.Add(key, texture = CreateTexture(ForceMarkers.Draw(shape, Convert.ToInt32(rgb, 16), frame)));
        return texture;
    }

    private static ImageTexture CreateTexture(PngImage pixels, Vector2I? logicalSize = null)
    {
        using var image = ClientImageFiles.CreateImage(pixels);
        var texture = ImageTexture.CreateFromImage(image);
        if (logicalSize is { } size) texture.SetSizeOverride(size);
        return texture;
    }
    public ImageTexture UploadGenerated(PngImage pixels)
    {
        if (!CanUpload) throw new InvalidOperationException("The frame upload budget is exhausted.");
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var texture = CreateTexture(pixels);
        double elapsed = watch.Elapsed.TotalMilliseconds;
        _frameUploadMilliseconds += elapsed; if (elapsed > 2) _generatedUploadOverruns++;
        return texture;
    }
    public Rect2 HitBounds(ImageAsset asset)
    {
        if (!_masks.TryGetValue(asset, out var mask)) return default;
        var bounds = mask.Bounds;
        return new(bounds.X, bounds.Y, bounds.Width, bounds.Height);
    }
    public bool Hit(ImageAsset asset, int x, int y) => _masks.TryGetValue(asset, out var mask) && mask.Contains(x, y);
    public Bitmap? ClickMask(ImageAsset asset)
    {
        if (!_masks.TryGetValue(asset, out var mask)) return null;
        var bitmap = new Bitmap(); bitmap.Create(new(mask.Width, mask.Height));
        for (int y = 0; y < mask.Height; y++) for (int x = 0; x < mask.Width; x++) bitmap.SetBit(x, y, mask.Contains(x, y));
        return bitmap;
    }
    // Keep only the physical atlases pinned. Windows own their individual region views.
    internal TextureCache<ImageTexture>.Lease PinStrategySkin() => _strategySkin ??= _cache.Acquire(
        InterfaceSkin.RequiredUiAssets.Where(key => !TextureGroups.IsPortrait(key))
            .Concat(Roles.Keys.Where(key => key.StartsWith("formation-", StringComparison.Ordinal)))
            .Select(key => Roles[key].File));

    public TextureScope CreatePortraitScope(string role, PortraitView view)
    {
        var image = Roles[role];
        if (_portraits.TryGetValue(image.Id, out var portrait)) image = portrait.GetView(view);
        return CreateScope(new Dictionary<string, ImageAsset> { [role] = image });
    }
    public TextureScope CreateScope(IReadOnlyDictionary<string, ImageAsset>? assets = null)
    {
        var scope = new TextureScope(this, assets ?? Roles);
        _scopes.Add(scope); return scope;
    }
    public bool ActiveReady => _scopes.All(s => s.IsReady);
    public Exception? ActiveError => _scopes.Select(s => s.Error).FirstOrDefault(e => e is not null);
    public void Defer(Action release) { if (_closed) release(); else _retired.Add((_frame + 2, release)); }
    internal void ScheduleRefresh(TextureScope scope)
    {
        if (!_refreshing.Contains(scope)) _refreshing.Add(scope);
    }
    internal void RetryFailed(IEnumerable<ImageFile> failedFiles)
    {
        var files = failedFiles.ToHashSet();
        _cache.RetryFailed(files);
        // Leases share file requests, so every failed consumer must observe the same retry.
        foreach (var scope in _scopes) scope.RetryFailed(files);
    }
    internal void Retire(TextureScope scope, Action release)
    {
        _scopes.Remove(scope);
        _refreshing.Remove(scope);
        if (_closed) release(); else _retired.Add((_frame + 2, release));
    }
    public override void _Process(double delta)
    {
        _frame++;
        for (int i = 0; i < _retired.Count;)
        {
            var item = _retired[i];
            if (item.Frame > _frame) { i++; continue; }
            _retired.RemoveAt(i); item.Release();
        }
        double previousUploads = _cache.UploadMilliseconds;
        _cache.Pump();
        _frameUploadMilliseconds = _cache.UploadMilliseconds - previousUploads;
        for (int i = _refreshing.Count - 1; i >= 0; i--)
        {
            var scope = _refreshing[i]; scope.Refresh();
            if (!scope.NeedsRefresh) _refreshing.RemoveAt(i);
        }
    }
    public string Statistics => $"GPU估算 {_cache.Bytes / 1048576.0:F1} MiB（固定 {_cache.PinnedBytes / 1048576.0:F1} / 闲置 {(_cache.Bytes - _cache.PinnedBytes) / 1048576.0:F1}）\n" +
        $"纹理 {_cache.Count} 命中 {_cache.Hits} 缺失 {_cache.Misses} 淘汰 {_cache.Evictions} 待上传 {_cache.PendingBytes / 1048576.0:F1} MiB\n" +
        $"解码 {_cache.DecodeMilliseconds:F1} ms 上传 {_cache.UploadMilliseconds:F1} ms 单次超时 {_cache.UploadOverruns + _generatedUploadOverruns}";
    public override void _ExitTree()
    {
        _closed = true;
        foreach (var scope in _scopes.ToArray()) scope.Dispose();
        foreach (var item in _retired) item.Release(); _retired.Clear();
        MinimapTerrain?.Dispose();
        foreach (var marker in _markers.Values) marker.Dispose();
        _markers.Clear();
        _strategySkin?.Dispose();
        _cache.Dispose(); _masks.Clear();
    }
}
