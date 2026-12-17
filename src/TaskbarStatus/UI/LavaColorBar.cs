using Color = Windows.UI.Color;

namespace TaskbarStatus.UI;

/// <summary>Which reading the color bar follows. Temperatures are °C, everything else is percent.</summary>
public enum ColorSource { MaxTemp, CpuTemp, GpuTemp, CpuUsage, GpuUsage, RamUsage, Volume }

/// <param name="Position">0 = left end of the bar, 1 = right end.</param>
public sealed record ColorStop(double Position, Color Color);

/// <summary>
/// Gradient bar as in slide editors: <paramref name="Min"/> and <paramref name="Max"/> are the readings at its ends.
/// Two stops at the same position make a hard color change. Stops must be sorted by position.
/// </summary>
public sealed record LavaColorBar(ColorSource Source, double Min, double Max, IReadOnlyList<ColorStop> Stops)
{
    public static LavaColorBar Default { get; } = new(ColorSource.MaxTemp, 35, 90,
    [
        new(0, Color.FromArgb(255, 0x7F, 0xD4, 0xFF)),
        new(1, Color.FromArgb(255, 0xFF, 0x5A, 0x2A)),
    ]);

    public double PositionOf(double reading) => Math.Clamp((reading - Min) / Math.Max(Max - Min, 0.001), 0, 1);

    public Color At(double position)
    {
        if (position <= Stops[0].Position) return Stops[0].Color;
        for (int i = 1; i < Stops.Count; i++)
        {
            ColorStop a = Stops[i - 1], b = Stops[i];
            if (position > b.Position) continue;
            double f = b.Position == a.Position ? 1 : (position - a.Position) / (b.Position - a.Position);
            return Color.FromArgb(255, Mix(a.Color.R, b.Color.R, f), Mix(a.Color.G, b.Color.G, f), Mix(a.Color.B, b.Color.B, f));
        }
        return Stops[^1].Color;
    }

    private static byte Mix(byte a, byte b, double f) => (byte)(a + (b - a) * f);
}

/// <summary>
/// Keeps the blobs from all turning one color.
/// <paramref name="SizeSpread"/> (0..1): big blobs sit further right on the bar, small ones further left.
/// Each blob's color change takes a random time from a generalized normal distribution
/// (mean seconds, width alpha, shape beta: 2 = bell curve, lower = longer tail).
/// </summary>
public sealed record LavaColorVariation(double SizeSpread = 0.15, double MeanSeconds = 0.5, double Alpha = 1.25, double Beta = 1.5)
{
    private const double Shortest = 0.2;

    public double DrawSeconds(Random random)
    {
        for (int attempt = 0; attempt < 32; attempt++) // redraw instead of clamping, so there is no pile-up
        {
            double offset = Alpha * Math.Pow(Gamma(random, 1 / Beta), 1 / Beta);
            double seconds = MeanSeconds + (random.Next(2) == 0 ? -offset : offset);
            if (seconds >= Shortest) return seconds;
        }
        return Shortest;
    }

    // Marsaglia-Tsang
    private static double Gamma(Random random, double k)
    {
        if (k < 1) return Gamma(random, k + 1) * Math.Pow(random.NextDouble(), 1 / k);
        double d = k - 1.0 / 3, c = 1 / Math.Sqrt(9 * d);
        while (true)
        {
            double x = Math.Sqrt(-2 * Math.Log(1 - random.NextDouble())) * Math.Cos(2 * Math.PI * random.NextDouble());
            double v = Math.Pow(1 + c * x, 3);
            if (v > 0 && Math.Log(1 - random.NextDouble()) < 0.5 * x * x + d - d * v + d * Math.Log(v)) return d * v;
        }
    }
}
