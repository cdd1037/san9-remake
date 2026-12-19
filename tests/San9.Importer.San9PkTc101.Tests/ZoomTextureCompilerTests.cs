using System.Buffers.Binary;

namespace San9.Importer.San9PkTc101.Tests;

public sealed class ZoomTextureCompilerTests
{
    [Fact]
    public void FeatheredBackgroundAndInterfacePreservePaletteCoverageWithoutFadingBodiesOrEffects()
    {
        byte[] exe = new byte[0x264000];
        for (int t = 0; t < 23; t++)
            for (int v = 0; v < 6; v++)
                BinaryPrimitives.WriteInt32LittleEndian(exe.AsSpan(0x2635bc + t * 52 + v * 8), -1);

        TexturePaletteFixture.AssertCoverage(exe, "g_zoomin", "ZoomIn", imageCount: 145, paletteCount: 102,
            expectedVariants: 83, usesPaletteAlpha: index => index is >= 0 and <= 57 or 141 or 142);
    }
}
