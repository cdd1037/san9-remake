using San9.Content.Images;

namespace San9.Content.Interface;

public sealed record MediaRow(string Role, string Title, StartMenuSprite Button, StartMenuSprite? Preview = null);

public sealed record MediaPage(string Title, string Prompt, string Hint, StartMenuSprite[] Background,
    StartMenuSprite[] Foreground, MediaRow[] Rows)
{
    public IEnumerable<StartMenuSprite> Sprites() => Background.Concat(Foreground).Concat(Rows.Select(r => r.Button));
}

public sealed record StartMenuMedia(MediaPage Music, MediaPage Gallery, StartMenuSprite Marker,
    StartMenuSprite EmptyTrack, string GalleryHeading, StartMenuSprite[] Tabs, string LockedHint)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public int RowsPerPage => Gallery.Rows.Length / Tabs.Length;

    internal void Validate(IReadOnlyDictionary<string, ImageAsset> images)
    {
        bool Invalid(StartMenuSprite sprite, int columns) => sprite.Columns != columns ||
            !images.TryGetValue(sprite.Asset, out var image) || image.Width % columns != 0;
        bool InvalidPage(MediaPage page) =>
            string.IsNullOrWhiteSpace(page.Title) || string.IsNullOrWhiteSpace(page.Prompt) ||
            string.IsNullOrWhiteSpace(page.Hint) || page.Rows.Length == 0 ||
            page.Rows.Select(r => r.Role).Distinct().Count() != page.Rows.Length ||
            page.Rows.Any(r => string.IsNullOrWhiteSpace(r.Role) || string.IsNullOrWhiteSpace(r.Title) || Invalid(r.Button, 4)) ||
            page.Background.Concat(page.Foreground).Any(s => Invalid(s, 1));

        if (InvalidPage(Music) || InvalidPage(Gallery) || string.IsNullOrWhiteSpace(GalleryHeading) ||
            string.IsNullOrWhiteSpace(LockedHint) ||
            Tabs.Length == 0 || Gallery.Rows.Length % Tabs.Length != 0 || Tabs.Any(s => Invalid(s, 4)) ||
            Invalid(Marker, 4) || Invalid(EmptyTrack, 4) || Music.Rows.Any(r => r.Preview is not null) ||
            Gallery.Rows.Any(r => r.Preview is null || Invalid(r.Preview, 1)))
            throw new InvalidDataException("Invalid opening media presentation.");
    }
}
