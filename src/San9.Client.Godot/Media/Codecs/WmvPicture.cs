// SPDX-License-Identifier: LGPL-2.1-or-later
namespace San9.Client.Godot.Media;

// Progressive WMV3 Main pictures for the sequence accepted by AviMovie.
internal sealed partial class WmvPicture
{
    private static readonly Codebook Pattern = new(Tables.Pattern[0]);
    private static readonly Codebook[] Dc = Tables.Dc.Select(t => new Codebook(t)).ToArray();
    private static readonly Codebook[] Ac = Tables.Ac.Select(t => new Codebook(t)).ToArray();
    private static readonly int[] FirstLast = [119, 99, 85, 81, 67, 58, 126, 109];
    private static readonly int[] Quant = [0,1,2,3,4,5,6,7,8,6,7,8,9,10,11,12,13,14,15,16,17,18,19,20,21,22,23,24,25,27,29,31];
    private static readonly int[] DcScale = [0,2,4,8,8,8,9,9,10,10,11,11,12,12,13,13,14,14,15,15,16,16,17,17,18,18,19,19,20,20,21,21];
    private readonly Bits bits;
    private readonly int quant, dcScale, acScale, dcSet, lumaSet, chromaSet;
    private readonly bool uniform;
    private int escapeRun, escapeLevel;

    public static bool IsIntra(ReadOnlyMemory<byte> frame) => !frame.IsEmpty && (frame.Span[0] & 0x20) == 0;

    public WmvPicture(ReadOnlyMemory<byte> packet, int mbWidth, int mbHeight)
    {
        bits = new Bits(packet);
        bits.Read(2); // frame counter
        predicted = bits.Read(1) != 0;
        if (!predicted) bits.Read(7); // buffer fullness
        int index = bits.Read(5);
        if (index == 0) throw new InvalidDataException("Zero quantizer.");
        uniform = index <= 8;
        quant = Quant[index];
        acScale = 2 * quant + (uniform ? bits.Read(1) : 0);
        dcScale = DcScale[quant];
        if (predicted) ReadPredictionHeader(mbWidth, mbHeight);
        chromaSet = TableSet(bits.Read012()) + 1;
        lumaSet = predicted ? chromaSet - 1 : TableSet(bits.Read012());
        dcSet = bits.Read(1) * 2;
    }

    private int TableSet(int mode) => mode switch { 0 => uniform ? 6 : 2, 1 => 0, _ => 4 };

    public void DecodeIntra(Plane[] planes, int width, int height, byte[] result)
    {
        int borderDc = quant >= 9 ? 0 : (1024 + dcScale / 2) / dcScale;
        foreach (var plane in planes) plane.Reset(borderDc);
        for (int my = 0; my < height / 16; my++)
            for (int mx = 0; mx < width / 16; mx++)
            {
                int pattern = Pattern.Read(bits);
                bool predict = bits.Read(1) != 0;
                for (int k = 0; k < 6; k++)
                {
                    bool luma = k < 4;
                    Plane plane = planes[luma ? 0 : k - 3];
                    int bx = luma ? mx * 2 + k % 2 : mx;
                    int by = luma ? my * 2 + k / 2 : my;
                    DecodeBlock(plane, bx, by, (pattern >> (5 - k)) & 1, predict, luma);
                }
            }
        int offset = 0;
        foreach (Plane p in planes)
        {
            if (quant >= 9) p.FilterOverlap();
            foreach (int sample in p.Samples)
                result[offset++] = (byte)Math.Clamp(sample + (quant >= 9 ? 128 : 0), 0, 255);
        }
    }

    private void DecodeBlock(Plane plane, int x, int y, int coded, bool predict, bool luma)
    {
        int slot = (y + 1) * plane.Stride + x + 1;
        int left = slot - 1, top = slot - plane.Stride, diagonal = top - 1;
        if (luma && !predicted)
        {
            coded ^= plane.Coded[diagonal] == plane.Coded[top] ? plane.Coded[left] : plane.Coded[top];
            plane.Coded[slot] = (byte)coded;
        }
        int delta = Dc[dcSet + (luma ? 0 : 1)].Read(bits);
        if (delta != 0)
        {
            int extra = Math.Max(0, 3 - quant);
            if (delta == 119) delta = bits.Read(8 + extra);
            else if (extra != 0) delta = ((delta - 1) << extra) + 1 + bits.Read(extra);
            if (bits.Read(1) == 1) delta = -delta;
        }
        bool fromLeft = Math.Abs(plane.Dc[top] - plane.Dc[diagonal]) <= Math.Abs(plane.Dc[diagonal] - plane.Dc[left]);
        bool hasNeighbor = true;
        if (predicted)
        {
            bool hasLeft = plane.Intra[left], hasTop = plane.Intra[top];
            hasNeighbor = hasLeft || hasTop;
            fromLeft = hasLeft && (!hasTop || fromLeft);
            predict &= hasNeighbor;
            plane.Intra[slot] = true;
        }
        plane.Dc[slot] = delta + (hasNeighbor ? plane.Dc[fromLeft ? left : top] : 0);
        Span<int> block = stackalloc int[64];
        block.Clear();
        block[0] = plane.Dc[slot] * dcScale;
        if (coded != 0)
        {
            int[] scan = Tables.Scan[predicted ? 0 : predict ? (fromLeft ? 3 : 2) : 1];
            int pos = 0;
            bool last;
            do
            {
                var ac = ReadAc(luma ? lumaSet : chromaSet);
                pos += ac.Run + 1;
                if (pos >= 64) throw new InvalidDataException("AC run exceeds block.");
                block[scan[pos]] = ac.Level;
                last = ac.Last;
            } while (!last);
        }

        for (int i = 1; i < 8; i++)
        {
            if (predict && fromLeft) block[i * 8] += plane.Edges[left * 16 + i];
            if (predict && !fromLeft) block[i] += plane.Edges[top * 16 + 8 + i];
            plane.Edges[slot * 16 + i] = block[i * 8];
            plane.Edges[slot * 16 + 8 + i] = block[i];
        }
        bool dcOnly = true;
        for (int i = 1; i < 64; i++)
            if (block[i] != 0)
            {
                dcOnly = false;
                block[i] = block[i] * acScale + (uniform ? 0 : Math.Sign(block[i]) * quant);
            }
        plane.Put(x * 8, y * 8, block, dcOnly);
    }

    private (int Run, int Level, bool Last) ReadAc(int set)
    {
        int symbol = Ac[set].Read(bits);
        int escape = -1;
        int sentinel = Tables.RunLevel[set].Length / 2;
        if (symbol == sentinel)
        {
            escape = bits.Read(1) == 1 ? 0 : bits.Read(1) == 1 ? 1 : 2;
            if (escape == 2)
            {
                bool lastExplicit = bits.Read(1) != 0;
                if (escapeLevel == 0)
                {
                    if (quant < 8)
                    {
                        escapeLevel = bits.Read(3);
                        if (escapeLevel == 0) escapeLevel = bits.Read(2) + 8;
                    }
                    else
                    {
                        escapeLevel = 2;
                        while (escapeLevel < 8 && bits.Read(1) == 0) escapeLevel++;
                    }
                    escapeRun = 3 + bits.Read(2);
                }
                int runExplicit = bits.Read(escapeRun);
                int sign = bits.Read(1);
                int magnitude = bits.Read(escapeLevel);
                return (runExplicit, sign == 0 ? magnitude : -magnitude, lastExplicit);
            }
            symbol = Ac[set].Read(bits);
            if (symbol == sentinel) throw new InvalidDataException("Nested AC escape.");
        }
        bool last = symbol >= FirstLast[set];
        int run = Tables.RunLevel[set][symbol * 2];
        int level = Tables.RunLevel[set][symbol * 2 + 1];
        if (escape == 0) level += (last ? Tables.LastLevelDelta : Tables.LevelDelta)[set][run];
        if (escape == 1) run += 1 + (last ? Tables.LastRunDelta : Tables.RunDelta)[set][level];
        return (run, bits.Read(1) == 0 ? level : -level, last);
    }
}
