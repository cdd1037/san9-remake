using System.Buffers.Binary;
using System.Reflection.PortableExecutable;
using System.Text;

namespace San9.Importer.San9PkTc101;

/// <summary>Static table locations use TC101 coordinates. Pointers stored in a table already belong to the selected PE.</summary>
internal sealed class ExecutableTables(byte[] image) : IDisposable
{
    private readonly bool _steam = image.Length == San9PkTc101Detector.SteamSize;
    internal PEReader Pe { get; } = new(new MemoryStream(image, writable: false));

    internal static int ReadFileInt32(byte[] executable, int offset)
    {
        if (executable.Length == San9PkTc101Detector.SteamSize)
        {
            // TC101 .rdata and .data have distinct file biases. Both Steam sections have file offset == RVA.
            int rva = offset + (offset < 0x249800 ? 0xe00 : 0x1800);
            offset = SteamRva(rva);
        }
        return BinaryPrimitives.ReadInt32LittleEndian(executable.AsSpan(offset, 4));
    }

    internal byte[] ReadRva(int rva, int length) =>
        Pe.GetSectionData(_steam ? SteamRva(rva) : rva).GetContent(0, length).ToArray();

    internal int ReadRvaInt32(int rva) =>
        BinaryPrimitives.ReadInt32LittleEndian(Pe.GetSectionData(_steam ? SteamRva(rva) : rva).GetContent(0, 4).AsSpan());

    internal int ReadAddressInt32(int address) => ReadRvaInt32(checked(address - 0x400000));

    private int NativeRva(int pointer) => checked(pointer - (int)Pe.PEHeaders.PEHeader!.ImageBase);

    internal int ReadPointerInt32(int pointer) =>
        BinaryPrimitives.ReadInt32LittleEndian(Pe.GetSectionData(NativeRva(pointer)).GetContent(0, 4).AsSpan());

    internal byte[] ReadPointerString(int pointer)
    {
        var bytes = Pe.GetSectionData(NativeRva(pointer)).GetContent(0, 64);
        int end = bytes.AsSpan().IndexOf((byte)0);
        if (end < 0) throw new InvalidDataException($"Unterminated executable string at 0x{pointer:X}.");
        return bytes.AsSpan()[..end].ToArray();
    }

    internal string SoundPath(int index) =>
        Encoding.ASCII.GetString(ReadPointerString(ReadAddressInt32(0x64e9a8 + index * 4))).Replace('\\', '/');

    // Only ranges used by the importers are mapped. The linker moved some adjacent tables independently.
    internal static int SteamRva(int rva) => rva switch
    {
        >= 0x210728 and <= 0x2109f4 => rva + 0xfcc8,  // tactic links
        >= 0x210c20 and <= 0x2110dc => rva + 0x10228, // terrain masks
        >= 0x211480 and <= 0x215da0 => rva + 0x10038, // buildings, unit anchors and action sounds
        >= 0x216078 and <= 0x2160c8 => rva + 0x10238, // formation effects
        >= 0x216da0 and <= 0x21725c => rva + 0x10038, // arrow origins
        >= 0x217c30 and <= 0x218b60 => rva + 0xffe8,  // duel and unit animation
        >= 0x21b3cc and <= 0x21b78c => rva + 0xffa8,  // command labels
        >= 0x21b810 and <= 0x21b950 => rva + 0xff54,
        >= 0x21b9c8 and <= 0x21c9d8 => rva + 0xffa8,
        >= 0x21d31c and <= 0x21d814 => rva + 0xffac,
        >= 0x21d948 and <= 0x21db00 => rva + 0xffa4,
        >= 0x222d68 and <= 0x222dd4 => rva + 0xff00,  // formation diagrams
        >= 0x24bb58 and <= 0x24ec38 => rva + 0xffe0,  // flags, surnames and sound pointers
        >= 0x250290 and <= 0x2571a4 => rva + 0xffa0,  // interface, titles, troop thresholds and gifts
        >= 0x25e7d0 and <= 0x26093c => rva + 0xfef8,  // terrain palettes
        >= 0x2609d0 and <= 0x260ea4 => rva + 0xffa0,  // formations and naval flags
        >= 0x2619d0 and <= 0x26d844 => rva + 0x10018, // battle, palettes, facility labels and opening maps
        _ => throw new InvalidDataException($"Unmapped TC101 table RVA for Steam: 0x{rva:X}.")
    };

    public void Dispose() => Pe.Dispose();
}
