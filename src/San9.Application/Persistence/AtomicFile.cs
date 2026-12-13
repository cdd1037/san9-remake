namespace San9.Application.Persistence;

public static class AtomicFile
{
    public static void Write(string path, ReadOnlySpan<byte> bytes) => Write(path, bytes, null);

    public static void WriteLines(string path, IEnumerable<byte[]> lines)
    {
        using var file = new Pending(path);
        foreach (var line in lines)
        {
            file.Stream.Write(line);
            file.Stream.WriteByte((byte)'\n');
        }
        file.Commit();
    }

    internal static void Write(string path, ReadOnlySpan<byte> bytes, Action? beforeReplace)
    {
        using var file = new Pending(path);
        file.Stream.Write(bytes);
        file.Commit(beforeReplace);
    }

    /// <summary>Stages a file beside its target. Only Commit publishes the staged bytes.</summary>
    public sealed class Pending : IDisposable
    {
        private readonly string _target;
        private readonly string _temporary;
        private bool _committed;
        public FileStream Stream { get; }

        public Pending(string path)
        {
            _target = Path.GetFullPath(path);
            string directory = Path.GetDirectoryName(_target)!;
            Directory.CreateDirectory(directory);
            _temporary = Path.Combine(directory, $".{Path.GetFileName(_target)}.{Guid.NewGuid():N}.tmp");
            Stream = new FileStream(_temporary, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 65536);
        }

        public void Commit() => Commit(null);

        internal void Commit(Action? beforeReplace)
        {
            Stream.Flush(flushToDisk: true);
            Stream.Dispose();
            beforeReplace?.Invoke();
            File.Move(_temporary, _target, overwrite: true);
            _committed = true;
        }

        public void Dispose()
        {
            try { Stream.Dispose(); }
            finally { if (!_committed) File.Delete(_temporary); }
        }
    }
}
