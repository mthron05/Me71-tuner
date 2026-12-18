using System.Globalization;
using System.Text.RegularExpressions;
using Me71Tuner.Core.Xdf;

namespace Me71Tuner.Core.Tuning;

/// <summary>The order the ECU goes through after the key is turned, which is also the order to tune them in.</summary>
public enum ColdStartPhase
{
    Cranking,
    RepeatStart,
    HotStart,
    AfterStart,
    WarmUp,
    Timing,
    IdleAndTorque,
    Injection,
}

/// <summary>One cold start map: the Bosch name, the phase it acts in, and what it does in plain words.</summary>
public sealed record ColdStartMap(string Name, ColdStartPhase Phase, string What, bool IsFuel, int? SheetPage = null);

/// <summary>A cold start map as found in the open definition: every copy of it (some XDFs carry _0_A and _1_A).</summary>
public sealed record ColdStartEntry(ColdStartMap Map, IReadOnlyList<string> Copies, bool CopiesMatch)
{
    public bool Found => Copies.Count > 0;
}

/// <summary>Which axis of a map is a temperature (°C) axis.</summary>
public enum TemperatureAxis
{
    None,
    Columns,
    Rows,
}

/// <summary>A multiplier at a coolant temperature; between points the multiplier is interpolated.</summary>
public sealed record TemperaturePoint(double TempC, double Factor);

public sealed record ColdStartScaleResult(int ChangedCells, int Clamped, IReadOnlyList<string> Notes);

/// <summary>
/// Cold start and warm-up tools. Per the Bosch ME7.1 function sheets (1.8T Funktionsrahmen %ESSTT p679, %ESNST p986,
/// %ESWL p993): start fuel is FKSTT by start temperature, weighted down by KFWKSTT as injections add up; after-start
/// enrichment is then reduced over the number of firings; warm-up enrichment KFFWL multiplies the fuel until the
/// engine is warm. All of them are pre-control factors on the base fuel, which KRKTE sets. Bosch's own note: start,
/// after-start and warm-up can't be tuned independently, so work from the rich side toward the target.
/// The app never chooses values: it shows the maps in order and scales them by the factors you enter.
/// </summary>
public static class ColdStart
{
    public static IReadOnlyList<ColdStartMap> Catalog { get; } =
    [
        new("FKSTT", ColdStartPhase.Cranking,
            "Start fuel factor by engine temperature at start (tmst). Multiplies the fuel while cranking. Bosch: set the first "
            + "injection per cylinder big enough to fire (watch for the rpm rise after each firing), then cut it back steeply.", true, 679),
        new("KFWKSTT", ColdStartPhase.Cranking,
            "Weights FKSTT down as the number of injections since cranking began rises (columns). Bosch: the first column (0 injections) "
            + "is normally 1.0, the map is not interpolated, and the steps should be whole multiples of the cylinder count (6 here).", true, 679),
        new("KFWKSTAB", ColdStartPhase.RepeatStart,
            "Cuts the start fuel on a repeat cold start, by temperature and the time since the last start, so a second try doesn't flood.", true, 679),
        new("KFWWNS", ColdStartPhase.RepeatStart,
            "Repeat start factor on the after-start enrichment, by start temperature and time since the last start.", true, 986),
        new("KFHSTT", ColdStartPhase.HotStart,
            "Hot start factor on the start fuel (hot engine, fuel vapour in the rail).", true, 679),
        new("FNSA", ColdStartPhase.AfterStart,
            "After-start enrichment as your XDF names it. The function sheets don't describe this exact entry, so check its axis "
            + "before changing it. Bosch's after-start enrichment (%ESNST) is reduced over the number of firings after start.", true, 986),
        new("TNSC", ColdStartPhase.AfterStart, "After-start monitoring time (s): how long the after-start torque allowances stay active.", false),
        new("KFFWL", ColdStartPhase.WarmUp,
            "Warm-up enrichment by engine temperature now (tmot) and at start (tmst). Multiplies the fuel until the engine is warm. "
            + "Bosch: tune it at the lowest load (idle) for lambda 1 first.", true, 993),
        new("KFLAFWL", ColdStartPhase.WarmUp, "Lambda target offset during warm-up, by temperature and load.", true, 728),
        new("ZKWLAFWL", ColdStartPhase.WarmUp, "Time constant for blending the warm-up lambda offset in and out.", true, 728),
        new("KFZWWLNM", ColdStartPhase.Timing, "Timing added or taken away during warm-up, by rpm and coolant temperature.", false, 638),
        new("KFZWMNST", ColdStartPhase.Timing, "Lowest timing allowed during start and after-start, by rpm and load.", false),
        new("KFNWWL", ColdStartPhase.Timing, "Cam timing switch map used during warm-up.", false),
        new("KFNLLNST", ColdStartPhase.IdleAndTorque, "Idle speed target right after start, by coolant temperature and time since start.", false),
        new("KFMIZUNS", ColdStartPhase.IdleAndTorque, "Extra torque allowed right after start (to hold idle while cold).", false),
        new("TMNSMN", ColdStartPhase.IdleAndTorque, "Coolant temperature below which the after-start torque increase is used.", false),
        new("KFWEEK", ColdStartPhase.Injection, "End of injection angle when cold (when in the cycle injection stops).", false, 1009),
    ];

    public static string PhaseName(ColdStartPhase phase) => phase switch
    {
        ColdStartPhase.Cranking => "1. Cranking (start fuel)",
        ColdStartPhase.RepeatStart => "2. Repeat starts",
        ColdStartPhase.HotStart => "3. Hot starts",
        ColdStartPhase.AfterStart => "4. After-start (first seconds running)",
        ColdStartPhase.WarmUp => "5. Warm-up fuel",
        ColdStartPhase.Timing => "6. Timing and cams while cold",
        ColdStartPhase.IdleAndTorque => "7. Idle and torque after start",
        _ => "8. Injection timing when cold",
    };

    /// <summary>Every catalog map with the copies the definition has: "NAME" itself, or "NAME_0_A", "NAME_1_A" and so on.</summary>
    public static IReadOnlyList<ColdStartEntry> Find(TuneSession session)
    {
        var titles = session.Definition.Tables.Select(t => t.Title).Distinct(StringComparer.Ordinal).ToList();
        var result = new List<ColdStartEntry>();
        foreach (var map in Catalog)
        {
            var pattern = new Regex("^" + Regex.Escape(map.Name) + @"(_\d+_A)?$", RegexOptions.CultureInvariant);
            var copies = titles.Where(t => pattern.IsMatch(t) && session.TryGetTable(t, out _)).OrderBy(t => t, StringComparer.Ordinal).ToList();
            result.Add(new ColdStartEntry(map, copies, CopiesMatch(session, copies)));
        }
        return result;
    }

    private static bool CopiesMatch(TuneSession session, IReadOnlyList<string> copies)
    {
        if (copies.Count < 2)
        {
            return true;
        }
        var first = session.ReadWorking(copies[0]);
        return copies.Skip(1).All(c =>
        {
            var other = session.ReadWorking(c);
            return other.GetLength(0) == first.GetLength(0) && other.GetLength(1) == first.GetLength(1)
                && Enumerable.Range(0, first.GetLength(0)).All(r => Enumerable.Range(0, first.GetLength(1)).All(col => Math.Abs(other[r, col] - first[r, col]) < 1e-9));
        });
    }

    public static bool IsTemperatureUnit(string? units)
    {
        if (string.IsNullOrWhiteSpace(units))
        {
            return false;
        }
        var u = units.Trim().ToLowerInvariant();
        return u.Contains("grad c") || u.Contains("°c") || u.Contains("degc") || u.Contains("deg c") || u == "c";
    }

    /// <summary>The temperature axes of a map. When both are temperatures (KFFWL), both are returned.</summary>
    public static IReadOnlyList<TemperatureAxis> TemperatureAxes(XdfTable table)
    {
        var axes = new List<TemperatureAxis>();
        if (table.Columns > 1 && IsTemperatureUnit(table.XAxis?.Units))
        {
            axes.Add(TemperatureAxis.Columns);
        }
        if (table.Rows > 1 && IsTemperatureUnit(table.YAxis?.Units))
        {
            axes.Add(TemperatureAxis.Rows);
        }
        return axes;
    }

    /// <summary>Multiplier at a temperature: linear between points, held flat past the ends.</summary>
    public static double FactorAt(IReadOnlyList<TemperaturePoint> points, double tempC)
    {
        if (points.Count == 0)
        {
            return 1;
        }
        var sorted = points.OrderBy(p => p.TempC).ToList();
        if (tempC <= sorted[0].TempC)
        {
            return sorted[0].Factor;
        }
        if (tempC >= sorted[^1].TempC)
        {
            return sorted[^1].Factor;
        }
        for (var i = 1; i < sorted.Count; i++)
        {
            if (tempC <= sorted[i].TempC)
            {
                var a = sorted[i - 1];
                var b = sorted[i];
                return b.TempC == a.TempC ? b.Factor : a.Factor + ((b.Factor - a.Factor) * (tempC - a.TempC) / (b.TempC - a.TempC));
            }
        }
        return sorted[^1].Factor;
    }

    /// <summary>Reads "temp factor" pairs, one per line (also "temp, factor" or "temp=factor").</summary>
    public static IReadOnlyList<TemperaturePoint> ParsePoints(string text)
    {
        var points = new List<TemperaturePoint>();
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }
            var parts = line.Split(new[] { ' ', '\t', ',', ';', '=' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 2
                || !double.TryParse(parts[0].TrimEnd('°', 'C', 'c'), NumberStyles.Float, CultureInfo.InvariantCulture, out var temp)
                || !double.TryParse(parts[1].TrimStart('x', '×'), NumberStyles.Float, CultureInfo.InvariantCulture, out var factor))
            {
                throw new ArgumentException($"Can't read \"{line}\". Use one \"temperature factor\" pair per line, for example \"-10 1.3\".");
            }
            if (factor is <= 0 or > 10)
            {
                throw new ArgumentException($"The factor {factor} at {temp} °C must be above 0 and at most 10.");
            }
            points.Add(new TemperaturePoint(temp, factor));
        }
        if (points.Count == 0)
        {
            throw new ArgumentException("Enter at least one \"temperature factor\" pair.");
        }
        return points;
    }

    /// <summary>
    /// Multiplies every cell of <paramref name="mapName"/> by the factor at that cell's temperature on <paramref name="axis"/>.
    /// With <paramref name="aboveOneOnly"/>, only the part above 1.0 is scaled (for factors where 1.0 means "no extra fuel").
    /// Every copy in <paramref name="copies"/> gets the same change.
    /// </summary>
    public static ColdStartScaleResult Scale(
        TuneSession session,
        IReadOnlyList<string> copies,
        TemperatureAxis axis,
        IReadOnlyList<TemperaturePoint> points,
        bool aboveOneOnly)
    {
        if (copies.Count == 0)
        {
            throw new InvalidOperationException("That map isn't in your XDF.");
        }
        var changed = 0;
        var clamped = 0;
        var notes = new List<string>();
        foreach (var name in copies)
        {
            session.TryGetTable(name, out var table);
            if (axis == TemperatureAxis.None || !TemperatureAxes(table).Contains(axis))
            {
                throw new InvalidOperationException($"{name} has no temperature axis there.");
            }
            var temps = axis == TemperatureAxis.Columns ? session.XAxis(name) : session.YAxis(name);
            var values = session.ReadWorking(name);
            for (var r = 0; r < table.Rows; r++)
            {
                for (var c = 0; c < table.Columns; c++)
                {
                    var factor = FactorAt(points, temps[axis == TemperatureAxis.Columns ? c : r]);
                    var value = values[r, c];
                    var target = aboveOneOnly ? (value > 1 ? 1 + ((value - 1) * factor) : value) : value * factor;
                    if (Math.Abs(target - value) < 1e-12)
                    {
                        continue;
                    }
                    var written = session.SetValue(name, r, c, target);
                    changed++;
                    if (Math.Abs(written - target) > Math.Max(1e-6, Math.Abs(target) * 0.02))
                    {
                        clamped++;
                    }
                }
            }
        }
        notes.Add($"{string.Join(" and ", copies)}: {changed} cell(s) scaled by temperature"
            + (aboveOneOnly ? " (only the part above 1.0)." : ".")
            + (clamped > 0 ? $" {clamped} hit the map's limit and were stored at the nearest value it can hold." : ""));
        return new ColdStartScaleResult(changed, clamped, notes);
    }

    /// <summary>Makes every copy equal to the first one (for XDFs with _0_A and _1_A copies that have drifted apart).</summary>
    public static int SyncCopies(TuneSession session, IReadOnlyList<string> copies)
    {
        if (copies.Count < 2)
        {
            return 0;
        }
        var source = session.ReadWorking(copies[0]);
        var changed = 0;
        foreach (var name in copies.Skip(1))
        {
            session.TryGetTable(name, out var table);
            if (table.Rows != source.GetLength(0) || table.Columns != source.GetLength(1))
            {
                continue;
            }
            var values = session.ReadWorking(name);
            for (var r = 0; r < table.Rows; r++)
            {
                for (var c = 0; c < table.Columns; c++)
                {
                    if (Math.Abs(values[r, c] - source[r, c]) > 1e-9)
                    {
                        session.SetValue(name, r, c, source[r, c]);
                        changed++;
                    }
                }
            }
        }
        return changed;
    }

    /// <summary>
    /// How the ethanol content relates to KRKTE. Start, after-start and warm-up factors multiply the base fuel, so a KRKTE
    /// already raised for ethanol raises cold start fuel by the same amount. What ethanol needs beyond that when cold
    /// (it evaporates poorly at low temperatures) is what the cold start maps are for.
    /// </summary>
    public static string FuelStatus(TuneSession session, double? ethanolPercent)
    {
        var lines = new List<string>();
        if (session.TryGetTable("KRKTE", out _))
        {
            var stock = session.ReadStock("KRKTE")[0, 0];
            var now = session.ReadWorking("KRKTE")[0, 0];
            var ratio = stock != 0 ? now / stock : 1;
            lines.Add($"KRKTE now gives ×{ratio:0.###} the fuel of the base file's KRKTE (per injector-ms).");
        }
        if (ethanolPercent is { } pct)
        {
            if (pct is < 0 or > 100)
            {
                throw new ArgumentException("Ethanol content must be 0 to 100%.");
            }
            var stoich = InjectorMath.BlendStoich(pct);
            var factor = InjectorMath.FuelFactor(stoich);
            lines.Add($"E{pct:0}: stoich {stoich:0.##}:1, so it needs ×{factor:0.###} the fuel of gasoline for the same lambda. "
                + "If KRKTE already includes that, every cold start factor below already gets it too; what you add here is only the "
                + "extra a cold engine needs on this fuel.");
        }
        lines.Add("Bosch: start, after-start and warm-up can't be tuned independently, so work from the rich side toward your target.");
        return string.Join("\n", lines);
    }
}
