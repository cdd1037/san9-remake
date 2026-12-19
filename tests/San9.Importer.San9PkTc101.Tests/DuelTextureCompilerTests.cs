using System.Buffers.Binary;

namespace San9.Importer.San9PkTc101.Tests;

public sealed class DuelTextureCompilerTests
{
    [Fact]
    public void FeatheredBackgroundAndInterfacePreservePaletteCoverageWithoutFadingBodiesOrParticles()
    {
        byte[] exe = new byte[0x264000];
        for (int i = 9; i < 60; i++)
            BinaryPrimitives.WriteInt32LittleEndian(exe.AsSpan(0x263d90 + (i - 3) * 8 + 4), 107 + 9);

        TexturePaletteFixture.AssertCoverage(exe, "g_ikki", "Ikki", imageCount: 80, paletteCount: 19,
            expectedVariants: 80, usesPaletteAlpha: index => index is >= 0 and <= 8 or >= 11 and <= 18);
    }
}
