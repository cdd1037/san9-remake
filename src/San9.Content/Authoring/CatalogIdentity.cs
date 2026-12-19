namespace San9.Content.Authoring;

/// <summary>Only short local identities advance an editor's allocation history.</summary>
public static class CatalogIdentity
{
    public const int ModIdStart = 1_000_000;

    public static int LocalMaximum(IEnumerable<int> ids) =>
        ids.Where(id => id < ModIdStart).DefaultIfEmpty(-1).Max();
}
