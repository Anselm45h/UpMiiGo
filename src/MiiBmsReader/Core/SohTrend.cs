namespace MiiBmsReader.Core;

/// <summary>
/// Lineare Regression (kleinste Quadrate) SOH über Kilometerstand für die Trendlinie im Vergleichsdiagramm.
/// Gilt nur zwischen <see cref="KmMin"/> und <see cref="KmMax"/>, darüber hinaus wird nicht extrapoliert.
/// </summary>
/// <param name="SlopePer10000Km">Steigung in %-Punkten je 10.000 km (negativ = SOH sinkt).</param>
/// <param name="SohAtZeroKm">Achsenabschnitt in %.</param>
/// <param name="R2">Bestimmtheitsmaß 0 … 1.</param>
public sealed record SohTrend(double SlopePer10000Km, double SohAtZeroKm, double R2, double KmMin, double KmMax, int Count)
{
    /// <summary>Darunter wäre die Linie nur Zufall.</summary>
    public const int MinPoints = 5;

    /// <summary>Mindestabstand zwischen kleinstem und größtem Kilometerstand.</summary>
    public const double MinKmSpan = 10_000;

    public double SohAt(double km) => SohAtZeroKm + SlopePer10000Km * km / 10_000;

    /// <summary>Null bei weniger als <see cref="MinPoints"/> Punkten oder zu kleiner km-Spanne.</summary>
    public static SohTrend? Compute(IEnumerable<SohComparePoint> points)
    {
        var p = points.ToList();
        if (p.Count < MinPoints) return null;
        double kmMin = p.Min(q => q.Km), kmMax = p.Max(q => q.Km);
        if (kmMax - kmMin < MinKmSpan) return null;

        double mx = p.Average(q => q.Km), my = p.Average(q => q.Soh);
        double sxx = p.Sum(q => (q.Km - mx) * (q.Km - mx));
        double sxy = p.Sum(q => (q.Km - mx) * (q.Soh - my));
        double syy = p.Sum(q => (q.Soh - my) * (q.Soh - my));
        double slope = sxy / sxx;
        double r2 = syy < 1e-9 ? 1 : Math.Clamp(sxy * sxy / (sxx * syy), 0, 1);
        return new SohTrend(slope * 10_000, my - slope * mx, r2, kmMin, kmMax, p.Count);
    }
}
