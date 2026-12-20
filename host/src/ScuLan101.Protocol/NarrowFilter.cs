namespace ScuLan101.Protocol;

/// <summary>
/// The low-pass filter for the narrow format, used before dropping to 12 kHz and again when
/// going back to 48 kHz. Flat to 5 kHz, and at least 75 dB down from 7 kHz, where anything
/// left would come back as a false signal below 5 kHz.
/// </summary>
internal static class NarrowFilter
{
    public const int Factor = 4;

    /// <summary>Samples at 48 kHz either side of the middle: 1.3 ms.</summary>
    public const int Half = 64;

    private const double CutoffHertz = 5950;
    private const double WindowShape = 7.9;

    /// <summary>The weights, from the middle outwards. The filter is symmetrical.</summary>
    public static readonly float[] Weights = Design();

    private static float[] Design()
    {
        double[] weights = new double[Half + 1];
        double cutoff = 2 * CutoffHertz / JitterBuffer.SampleRate;
        double sum = 0;
        for (int i = 0; i <= Half; i++)
        {
            double x = Math.PI * cutoff * i;
            double sinc = i == 0 ? 1 : Math.Sin(x) / x;
            double edge = (double)i / (Half + 1);
            weights[i] = cutoff * sinc * Bessel(WindowShape * Math.Sqrt(1 - (edge * edge))) / Bessel(WindowShape);
            sum += i == 0 ? weights[i] : 2 * weights[i];
        }

        return [.. weights.Select(weight => (float)(weight / sum))];
    }

    /// <summary>The modified Bessel function of order zero, for the Kaiser window.</summary>
    private static double Bessel(double x)
    {
        double term = 1;
        double total = 1;
        for (int i = 1; i < 40; i++)
        {
            term *= x / (2 * i) * (x / (2 * i));
            total += term;
        }

        return total;
    }
}
