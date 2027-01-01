using System.Security.Cryptography;

namespace San9.Importer.San9PkTc101;

public sealed record SourceDetectionResult(
    bool IsMatch,
    long Size,
    string Sha256,
    string Reason);

public static class San9PkTc101Detector
{
    public const long ExpectedSize = 2_636_800;
    public const string ExpectedSha256 = "D20794AEFF67301EC2BF8C3BECB1E9944C68C6C0588FBFD4BF04E8597F0E5028";
    public const long SteamSize = 3_073_840;
    public const string SteamSha256 = "AF9E0BCEA4A4CFCBF25BD70A34AE8C556FF33A16AC7AD2023C597C71078874B0";

    // Map and texture packages share a compatibility ID. Texture source stamps identify the actual inputs.
    public const string SourceBuildId = "san9pk-tc-1.0.1.0-d20794ae";

    public static async Task<SourceDetectionResult> DetectAsync(
        string path,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        FileInfo file = new(path);
        if (!file.Exists)
        {
            return new(false, 0, string.Empty, "Source file does not exist.");
        }

        if (file.Length is not (ExpectedSize or SteamSize))
        {
            return new(false, file.Length, string.Empty, "Source file size does not match the registered build.");
        }

        await using FileStream stream = file.OpenRead();
        return await DetectAsync(stream, file.Length, cancellationToken).ConfigureAwait(false);
    }

    public static async Task<SourceDetectionResult> DetectAsync(
        Stream stream,
        long size,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (!stream.CanRead)
        {
            throw new ArgumentException("Source stream must be readable.", nameof(stream));
        }

        if (size is not (ExpectedSize or SteamSize))
        {
            return new(false, size, string.Empty, "Source file size does not match the registered build.");
        }

        byte[] hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        string sha256 = Convert.ToHexString(hash);
        string reference = size == SteamSize ? SteamSha256 : ExpectedSha256;
        bool matchesReference = string.Equals(sha256, reference, StringComparison.Ordinal);
        return new(
            true,
            size,
            sha256,
            matchesReference ? "Source file matches the reference build." : "Source file size matched. SHA-256 differs from the reference build.");
    }
}
