using System.Numerics;

namespace San9.Client.Godot.Media;

// DCT-IV through a zero-padded, positive-sign radix-2 FFT.
internal sealed class Imdct
{
    private readonly int size;
    private readonly Complex[] rotations, post, roots, work;
    private readonly int[] reverse;
    private readonly double[] dct;
    public double[] Window { get; }

    public Imdct(int n)
    {
        size = n;
        rotations = new Complex[n];
        post = new Complex[n];
        roots = new Complex[n];
        work = new Complex[2 * n];
        dct = new double[n];
        reverse = new int[2 * n];
        Window = new double[n];
        for (int i = 0; i < n; i++)
        {
            rotations[i] = Complex.FromPolarCoordinates(1, Math.PI * i / (2 * n));
            post[i] = Complex.FromPolarCoordinates(1, Math.PI * (i + 0.5) / (2 * n));
            roots[i] = Complex.FromPolarCoordinates(1, Math.PI * i / n);
            Window[i] = post[i].Imaginary;
        }
        for (int i = 1; i < reverse.Length; i++)
            reverse[i] = (reverse[i / 2] / 2) + ((i & 1) * n);
    }

    public void Inverse(double[] coefficients, double[] output)
    {
        int n = size;
        Array.Clear(work);
        for (int i = 0; i < n; i++) work[reverse[i]] = rotations[i] * coefficients[i];
        for (int step = 1; step < 2 * n; step *= 2)
            for (int start = 0; start < 2 * n; start += 2 * step)
                for (int j = 0; j < step; j++)
                {
                    int a = start + j, b = a + step;
                    var even = work[a];
                    var odd = work[b] * roots[j * (n / step)];
                    work[a] = even + odd;
                    work[b] = even - odd;
                }
        for (int i = 0; i < n; i++) dct[i] = (work[i] * post[i]).Real;
        for (int i = 0; i < 2 * n; i++)
        {
            int k = i + n / 2;
            output[i] = k < n ? -dct[k] : k < 2 * n ? dct[2 * n - 1 - k] : dct[k - 2 * n];
        }
    }
}
