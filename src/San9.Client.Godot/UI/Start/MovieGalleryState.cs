using San9.Application.Profiles;
using San9.Client.Godot.Profiles;
using San9.Content.Interface;

namespace San9.Client.Godot;

internal sealed class MovieGalleryState
{
    private readonly StartMenuMedia _media;
    private readonly HashSet<string> _unlocked;
    public int Page { get; private set; }
    public MediaRow? Selected { get; private set; }
    public bool Available => _unlocked.Count > 0;
    public bool Unlocked(MediaRow row) => _unlocked.Contains(row.Role);
    public IEnumerable<MediaRow> Rows => _media.Gallery.Rows.Skip(Page * _media.RowsPerPage).Take(_media.RowsPerPage);

    public MovieGalleryState(StartMenuMedia media, PlayerProfile profile)
    {
        _media = media;
        _unlocked = media.Gallery.Rows.Where(row => PlayerProfileSession.HasMovie(profile, row.Role))
            .Select(row => row.Role).ToHashSet();
        SelectPage(0);
    }

    public void SelectPage(int page)
    {
        if (page < 0 || page >= _media.Tabs.Length) throw new ArgumentOutOfRangeException(nameof(page));
        Page = page;
        Selected = Rows.FirstOrDefault(Unlocked);
    }

    public void Select(MediaRow row)
    {
        if (Unlocked(row) && Rows.Contains(row)) Selected = row;
    }
}
