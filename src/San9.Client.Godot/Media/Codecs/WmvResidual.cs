// SPDX-License-Identifier: LGPL-2.1-or-later
namespace San9.Client.Godot.Media;

internal sealed partial class WmvPicture
{
    private static readonly int[] FrameTransforms = [0, 3, 6, 7];
    private static readonly int[][] TransformMap = [[3,6,0,7,2,1,4,5],[0,4,5,7,3,6,1,2],[0,6,7,1,4,5,3,2]];
    private static readonly int[] Scan44 = [0,8,16,1,9,24,17,2,10,18,25,3,11,26,19,27];
    private static readonly int[,] Basis4 = {
        {17,22,17,10}, {17,10,-17,-22}, {17,-10,-17,22}, {17,-22,17,-10}
    };

    private void Residual(byte[] output, int pos, int stride, int mbTransform, bool first)
    {
        int type = mbTransform < 0 ? TransformMap[transformSet][PredictionTables.BlockTransform[transformSet].Read(bits)]
            : mbTransform & 7;
        int skip = 0;
        if (type == 7) skip = ~(PredictionTables.SubPattern[transformSet].Read(bits) + 1);
        else if (type != 0 && (frameTransform >= 0 || (mbTransform >= 8 && !first)))
        {
            skip = bits.Read012();
            if (skip != 0) skip ^= 3;
            type = type < 4 ? 3 : 6;
        }
        else if (type is 1 or 2 or 4 or 5)
        {
            skip = type is 2 or 5 ? 1 : 2;
            type = type < 4 ? 3 : 6;
        }
        int w = type is 6 or 7 ? 4 : 8;
        int h = type is 3 or 7 ? 4 : 8;
        int[] scan = type switch { 0 => Tables.Scan[0], 3 => PredictionTables.Scan84, 6 => PredictionTables.Scan48, _ => Scan44 };
        int count = 64 / (w * h);
        Span<int> block = stackalloc int[64];
        for (int sub = 0; sub < count; sub++)
        {
            if ((skip & (1 << (count - sub - 1))) != 0) continue;
            block.Clear();
            int i = -1;
            bool last;
            do
            {
                var ac = ReadAc(chromaSet);
                i += ac.Run + 1;
                if (i >= scan.Length) throw new InvalidDataException("Residual run exceeds transform.");
                block[scan[i]] = ac.Level * acScale + (uniform ? 0 : Math.Sign(ac.Level) * quant);
                last = ac.Last;
            } while (!last);
            int offset = pos + sub % (8 / w) * w + sub / (8 / w) * h * stride;
            AddTransform(output, offset, stride, block, w, h, i == 0);
        }
    }

    private static void AddTransform(byte[] output, int offset, int stride, Span<int> block, int w, int h, bool dcOnly)
    {
        int[,] horizontal = w == 4 ? Basis4 : Plane.Basis;
        int[,] vertical = h == 4 ? Basis4 : Plane.Basis;
        Span<int> temp = stackalloc int[64];
        if (dcOnly)
        {
            int dc = (horizontal[0, 0] * block[0] + 4) >> 3;
            dc = (vertical[0, 0] * dc + 64) >> 7;
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int i = offset + y * stride + x;
                    output[i] = (byte)Math.Clamp(output[i] + dc, 0, 255);
                }
            return;
        }
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int sum = 4;
                for (int k = 0; k < w; k++) sum += horizontal[x,k] * block[y * 8 + k];
                temp[y * 8 + x] = (short)(sum >> 3);
            }
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int sum = y >= 4 ? 65 : 64;
                for (int k = 0; k < h; k++) sum += vertical[y,k] * temp[k * 8 + x];
                int i = offset + y * stride + x;
                output[i] = (byte)Math.Clamp(output[i] + (sum >> 7), 0, 255);
            }
    }
}
