namespace MiiBmsReader.Core;

/// <summary>Einstufung des Ladestands für die große SOC-Anzeige in Android Auto.</summary>
public enum SocLevel { Unknown, Ok, Low, Critical }

/// <summary>
/// Plattformunabhängige Logik der großen SOC-Anzeige im Auto (gezeichnet wird in Platform/CarSocGauge.cs).
/// Angezeigt wird der Ladestand wie im Kombiinstrument; fehlt er, der absolute Wert.
/// </summary>
public static class CarSoc
{
    /// <summary>Ab hier (einschließlich) gelb.</summary>
    public const double LowPercent = 30;
    /// <summary>Ab hier (einschließlich) rot.</summary>
    public const double CriticalPercent = 15;

    /// <summary>Wert für die große Anzeige: Anzeige-SOC, sonst absoluter SOC, sonst null.</summary>
    public static double? Value(BmsSnapshot s) => Clamp(s.SocDisplay ?? s.SocAbsolute);

    public static SocLevel Level(double? soc) => soc switch
    {
        null => SocLevel.Unknown,
        <= CriticalPercent => SocLevel.Critical,
        <= LowPercent => SocLevel.Low,
        _ => SocLevel.Ok,
    };

    /// <summary>Große Zahl ohne Nachkommastellen, wie im Kombiinstrument ("54"), ohne Wert "–".</summary>
    public static string BigText(double? soc) =>
        soc is double v ? Math.Round(v, MidpointRounding.AwayFromZero).ToString("0", Loc.Culture) : "–";

    /// <summary>Anteil des Rings (0…1).</summary>
    public static float Fraction(double? soc) => soc is double v ? (float)(v / 100.0) : 0f;

    /// <summary>
    /// Zeile unter dem Ring: Leistung und Akkutemperatur, z. B. "12,3 kW · 18 °C" oder "Laden 6,2 kW · 18 °C".
    /// Positiver Strom = Entladen (Fahren), negativer = Laden. Fehlende Werte fallen weg.
    /// </summary>
    public static string InfoLine(BmsSnapshot s)
    {
        var parts = new List<string>(2);
        if (s.PowerKw is double p)
        {
            string v = Math.Abs(p).ToString("0.0", Loc.Culture);
            parts.Add(p <= -0.3 ? Loc.Tf("Laden {0} kW", v) : p.ToString("0.0", Loc.Culture) + " kW");
        }
        if (s.PackTemp is double t) parts.Add(t.ToString("0", Loc.Culture) + " °C");
        return string.Join(" · ", parts);
    }

    private static double? Clamp(double? v) => v is double x ? Math.Clamp(x, 0, 100) : null;
}
