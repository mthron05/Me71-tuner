using System.Globalization;

namespace Me71Tuner.Core.Tuning;

/// <summary>The changes one target would make to one map, before anything is written.</summary>
public sealed record PlannedMap(string Map, IReadOnlyList<CellChange> Changes);

/// <summary>What a target would do: the cells it changes and notes (limits, skipped maps).</summary>
public sealed record TargetPlan(string Title, IReadOnlyList<PlannedMap> Maps, IReadOnlyList<string> Notes)
{
    public int CellCount => Maps.Sum(m => m.Changes.Count);
}

/// <summary>How timing targets are applied.</summary>
public enum TimingMode
{
    /// <summary>The entered numbers are the ignition advance in degrees.</summary>
    Absolute,

    /// <summary>The entered numbers are added to the map's current values (negative = retard).</summary>
    Offset,
}

/// <summary>Pressure units for boost targets (all gauge, above ambient).</summary>
public enum BoostUnit
{
    Psi,
    Bar,
    KPa,
}

/// <summary>
/// "Auto-tune": builds maps from targets the user types in (max load, boost ceiling, timing, WOT lambda, rev limit).
/// Every number written comes from the user's entries, interpolated onto the map's own axis breakpoints; cells
/// outside the range the user covered are left as they are. Nothing here chooses a target value.
/// </summary>
public static class TargetBuilder
{
    public const string MaxLoadMap = "LDRXN";
    public const string KnockLoadMap = "LDRXNZK";
    public const string BoostRatioMap = "KFLDHBN";
    public const string TorqueToLoadMap = "KFMIRL";
    public const string LambdaMap = "LAMFA";
    public const string RevLimitMap = "NMAX";
    public static readonly string[] TimingMaps = ["KFZW", "KFZW2"];

    /// <summary>Standard sea-level pressure, used only as the default for the user's ambient pressure box.</summary>
    public const double SeaLevelHpa = 1013.25;

    // ---------- Parsing ----------

    /// <summary>Parses "x value" pairs, one per line (spaces, tabs, commas, semicolons or '=' between; '#' starts a comment).</summary>
    public static IReadOnlyList<(double X, double Y)> ParseCurve(string text)
    {
        var points = new List<(double X, double Y)>();
        foreach (var (line, number) in Lines(text))
        {
            var parts = Split(line);
            if (parts.Length != 2)
            {
                throw new ArgumentException($"Line {number}: expected two numbers (for example \"3000 150\"), found \"{line}\".");
            }
            points.Add((Number(parts[0], number), Number(parts[1], number)));
        }
        if (points.Count == 0)
        {
            throw new ArgumentException("Enter at least one line.");
        }
        var sorted = points.OrderBy(p => p.X).ToList();
        for (var i = 1; i < sorted.Count; i++)
        {
            if (sorted[i].X == sorted[i - 1].X)
            {
                throw new ArgumentException($"{sorted[i].X} is entered twice.");
            }
        }
        return sorted;
    }

    /// <summary>
    /// Parses a grid pasted from a spreadsheet: the first line holds the column breakpoints (load %, an optional
    /// leading label such as "rpm" is ignored); each further line is an rpm followed by one value per column.
    /// </summary>
    public static (double[] Columns, IReadOnlyList<(double Rpm, double[] Values)> Rows) ParseGrid(string text)
    {
        var lines = Lines(text).ToList();
        if (lines.Count < 2)
        {
            throw new ArgumentException("Enter a header line of load points, then at least one rpm line.");
        }
        var header = Split(lines[0].Line);
        if (header.Length > 0 && !double.TryParse(header[0], NumberStyles.Float, CultureInfo.InvariantCulture, out _))
        {
            header = header[1..];
        }
        var columns = header.Select(h => Number(h, lines[0].Number)).ToArray();
        if (columns.Length == 0)
        {
            throw new ArgumentException("The first line needs at least one load point.");
        }
        if (columns.Zip(columns.Skip(1)).Any(p => p.Second <= p.First))
        {
            throw new ArgumentException("The load points in the first line must rise from left to right.");
        }
        var rows = new List<(double Rpm, double[] Values)>();
        foreach (var (line, number) in lines.Skip(1))
        {
            var parts = Split(line);
            if (parts.Length != columns.Length + 1)
            {
                throw new ArgumentException($"Line {number}: expected an rpm and {columns.Length} values, found {parts.Length} numbers.");
            }
            rows.Add((Number(parts[0], number), parts.Skip(1).Select(p => Number(p, number)).ToArray()));
        }
        rows.Sort((a, b) => a.Rpm.CompareTo(b.Rpm));
        if (rows.Zip(rows.Skip(1)).Any(p => p.Second.Rpm == p.First.Rpm))
        {
            throw new ArgumentException("An rpm is entered twice.");
        }
        return (columns, rows);
    }

    /// <summary>Linear interpolation between the points. Returns null outside the points' range.</summary>
    public static double? Interpolate(IReadOnlyList<(double X, double Y)> points, double x)
    {
        if (points.Count == 0 || x < points[0].X - 1e-9 || x > points[^1].X + 1e-9)
        {
            return null;
        }
        if (points.Count == 1)
        {
            return points[0].Y;
        }
        for (var i = 1; i < points.Count; i++)
        {
            if (x <= points[i].X + 1e-9)
            {
                var (x0, y0) = points[i - 1];
                var (x1, y1) = points[i];
                return y0 + ((y1 - y0) * Math.Clamp((x - x0) / (x1 - x0), 0, 1));
            }
        }
        return points[^1].Y;
    }

    // ---------- Plans ----------

    /// <summary>Max load (rlmax, %) by rpm into LDRXN, and LDRXNZK too if asked.</summary>
    public static TargetPlan PlanMaxLoad(TuneSession session, IReadOnlyList<(double X, double Y)> targets, bool alsoKnockLimit)
    {
        var maps = new List<PlannedMap>();
        var notes = new List<string>();
        foreach (var name in alsoKnockLimit ? new[] { MaxLoadMap, KnockLoadMap } : [MaxLoadMap])
        {
            if (!session.TryGetTable(name, out _))
            {
                notes.Add($"{name} is not in your XDF; skipped.");
                continue;
            }
            maps.Add(PlanByRpm(session, name, targets, rpmOnColumns: true, (_, _, v) => v));
        }
        var max = targets.Max(t => t.Y);
        if (session.LoadAxisInstalled is false && max > 191)
        {
            notes.Add($"Your highest target is {max:0.#}% load. The stock ignition load axis stops at 191%; the 16-bit load axis patch lets KFZW/KFZW2 go higher.");
        }
        if (session.TryGetTable(TorqueToLoadMap, out _))
        {
            var kfmirlMax = Max(session.ReadWorking(TorqueToLoadMap));
            if (max > kfmirlMax + 0.5)
            {
                notes.Add($"KFMIRL tops out at {kfmirlMax:0.#}% load, below your {max:0.#}% target, so the torque model can't request it. Use \"Let KFMIRL reach the targets\" below.");
            }
        }
        return new("Max load (LDRXN)", maps, notes);
    }

    /// <summary>
    /// Boost ceiling by rpm into KFLDHBN (max compressor pressure ratio), for every intake-temperature column.
    /// Ratio = (target gauge pressure + ambient) / ambient, with the ambient pressure the user enters.
    /// </summary>
    public static TargetPlan PlanBoostCeiling(TuneSession session, IReadOnlyList<(double X, double Y)> targets, BoostUnit unit, double ambientHpa)
    {
        var notes = new List<string>();
        if (!session.TryGetTable(BoostRatioMap, out _))
        {
            return new("Boost ceiling (KFLDHBN)", [], [$"{BoostRatioMap} is not in your XDF."]);
        }
        if (ambientHpa < 500 || ambientHpa > 1100)
        {
            throw new ArgumentException("Ambient pressure must be between 500 and 1100 hPa (mbar).");
        }
        var rpmOnColumns = AxisLooksLikeRpm(session.XAxis(BoostRatioMap));
        var plan = PlanByRpm(session, BoostRatioMap, targets, rpmOnColumns, (_, _, boost) => (ToHpa(boost, unit) + ambientHpa) / ambientHpa);
        var maxAbsolute = targets.Max(t => ToHpa(t.Y, unit)) + ambientHpa;
        var sensor = session.Pressure5120Installed ? Pressure5120Patch.MaxPressureHpa : new SafetyLimits().StockMapSensorLimitHpa;
        if (MapSensorScaling.SensorMaxHpa(session.MapSensor) is { } sensorMax)
        {
            sensor = Math.Min(sensor, sensorMax);
        }
        if (maxAbsolute > sensor)
        {
            notes.Add($"Your highest target is {maxAbsolute:0} hPa absolute, above what the selected MAP sensor and the ECU's pressure scaling can read ({sensor:0} hPa).");
        }
        notes.Add("KFLDHBN is a ceiling only. The boost you actually get still follows LDRXN, KFMIRL and the boost controller.");
        return new("Boost ceiling (KFLDHBN)", [plan], notes);
    }

    /// <summary>
    /// Lets KFMIRL request the load targets: in each rpm row, cells from the chosen torque % up to the last column are
    /// scaled by a factor that rises linearly from 1 at that column to (target / current last cell) at the last one.
    /// Rows outside the targets' rpm range, and rows that already reach the target, are left alone.
    /// </summary>
    public static TargetPlan PlanKfmirlReach(TuneSession session, IReadOnlyList<(double X, double Y)> targets, double fromTorquePercent)
    {
        if (!session.TryGetTable(TorqueToLoadMap, out _))
        {
            return new("KFMIRL reach", [], [$"{TorqueToLoadMap} is not in your XDF."]);
        }
        var values = session.ReadWorking(TorqueToLoadMap);
        var torque = session.XAxis(TorqueToLoadMap);
        var rpm = session.YAxis(TorqueToLoadMap);
        var rows = values.GetLength(0);
        var cols = values.GetLength(1);
        var start = Enumerable.Range(0, cols).FirstOrDefault(c => c < torque.Count && torque[c] >= fromTorquePercent - 1e-9, cols - 1);
        if (start >= cols - 1)
        {
            throw new ArgumentException($"The starting torque % must be below the last KFMIRL column ({torque[^1]:0.#}%).");
        }
        var changes = new List<CellChange>();
        for (var r = 0; r < rows && r < rpm.Count; r++)
        {
            var target = Interpolate(targets, rpm[r]);
            var last = values[r, cols - 1];
            if (target is null || last <= 0 || target.Value <= last + 1e-6)
            {
                continue;
            }
            var endFactor = target.Value / last;
            for (var c = start; c < cols; c++)
            {
                var t = (double)(c - start) / (cols - 1 - start);
                Add(changes, r, c, values[r, c], values[r, c] * (1 + ((endFactor - 1) * t)));
            }
        }
        return new("Let KFMIRL reach the load targets", [new(TorqueToLoadMap, changes)],
            ["Only rows below your target are raised; nothing is lowered. KFMIOP is rebuilt as its inverse when \"Update linked maps\" is on."]);
    }

    /// <summary>
    /// Timing grid (rpm x load) onto KFZW and/or KFZW2, interpolated in both directions. Cells outside the entered
    /// rpm and load ranges are untouched. Optionally never advances past the map's current value.
    /// </summary>
    public static TargetPlan PlanTiming(TuneSession session, double[] loadPoints, IReadOnlyList<(double Rpm, double[] Values)> grid,
        IReadOnlyList<string> maps, TimingMode mode, bool neverAdvancePastCurrent)
    {
        var plans = new List<PlannedMap>();
        var notes = new List<string>();
        foreach (var name in maps)
        {
            if (!session.TryGetTable(name, out _))
            {
                notes.Add($"{name} is not in your XDF; skipped.");
                continue;
            }
            var values = session.ReadWorking(name);
            var load = session.XAxis(name);
            var rpm = session.YAxis(name);
            var changes = new List<CellChange>();
            for (var r = 0; r < values.GetLength(0) && r < rpm.Count; r++)
            {
                // Interpolate the grid along rpm for each load point, then along load.
                var atRpm = new List<(double X, double Y)>();
                for (var c = 0; c < loadPoints.Length; c++)
                {
                    var v = Interpolate(grid.Select(g => (g.Rpm, g.Values[c])).ToList(), rpm[r]);
                    if (v is null)
                    {
                        atRpm.Clear();
                        break;
                    }
                    atRpm.Add((loadPoints[c], v.Value));
                }
                if (atRpm.Count == 0)
                {
                    continue;
                }
                for (var c = 0; c < values.GetLength(1) && c < load.Count; c++)
                {
                    if (Interpolate(atRpm, load[c]) is not { } entered)
                    {
                        continue;
                    }
                    var current = values[r, c];
                    var wanted = mode == TimingMode.Offset ? current + entered : entered;
                    if (neverAdvancePastCurrent)
                    {
                        wanted = Math.Min(wanted, current);
                    }
                    Add(changes, r, c, current, wanted);
                }
            }
            plans.Add(new(name, changes));
        }
        if (session.LoadAxisInstalled is false && loadPoints[^1] > 191.3)
        {
            notes.Add("Load points above 191% only reach the last KFZW column unless the 16-bit load axis is installed.");
        }
        return new("Timing (" + string.Join(", ", maps) + ")", plans, notes);
    }

    /// <summary>Lambda target by rpm into LAMFA, for every column at or above the chosen torque request fraction.</summary>
    public static TargetPlan PlanLambda(TuneSession session, IReadOnlyList<(double X, double Y)> targets, double fromColumnValue)
    {
        if (!session.TryGetTable(LambdaMap, out _))
        {
            return new("WOT lambda (LAMFA)", [], [$"{LambdaMap} is not in your XDF."]);
        }
        if (targets.Any(t => t.Y < 0.6 || t.Y > 1.1))
        {
            throw new ArgumentException("Lambda targets must be between 0.60 and 1.10.");
        }
        var x = session.XAxis(LambdaMap);
        var rpmOnColumns = AxisLooksLikeRpm(x);
        var other = rpmOnColumns ? session.YAxis(LambdaMap) : x;
        var plan = PlanByRpm(session, LambdaMap, targets, rpmOnColumns, (otherIndex, _, v) =>
            otherIndex < other.Count && other[otherIndex] >= fromColumnValue - 1e-9 ? v : null);
        return new("WOT lambda (LAMFA)", [plan],
        [
            "LAMFA is the driver's lambda request. Component protection (LAMBTS) can still ask for richer, and the closed-loop " +
            "fueling only reaches these targets if KRKTE and the MAF scaling are right.",
        ]);
    }

    /// <summary>Rev limit into NMAX. NMAXF follows when "Update linked maps" is on.</summary>
    public static TargetPlan PlanRevLimit(TuneSession session, double rpm)
    {
        if (!session.TryGetTable(RevLimitMap, out _))
        {
            return new("Rev limit (NMAX)", [], [$"{RevLimitMap} is not in your XDF."]);
        }
        if (rpm < 3000 || rpm > 9000)
        {
            throw new ArgumentException("Enter a rev limit between 3000 and 9000 rpm.");
        }
        var current = session.ReadWorking(RevLimitMap)[0, 0];
        var changes = new List<CellChange>();
        Add(changes, 0, 0, current, rpm);
        return new("Rev limit (NMAX)", [new(RevLimitMap, changes)], ["NMAXF (the over-rev cut) is kept 300 rpm above when \"Update linked maps\" is on."]);
    }

    /// <summary>
    /// Writes a plan into the working copy. Returns the maps that changed and how many cells couldn't hold the
    /// wanted value (the map's storage range cut it off).
    /// </summary>
    public static (IReadOnlyList<string> Maps, int Clipped) Apply(TuneSession session, TargetPlan plan)
    {
        var changed = new List<string>();
        var clipped = 0;
        foreach (var map in plan.Maps.Where(m => m.Changes.Count > 0))
        {
            foreach (var c in map.Changes)
            {
                var stored = session.SetValue(map.Map, c.Row, c.Col, c.New);
                if (Math.Abs(stored - c.New) > 0.02 * Math.Max(1, Math.Abs(c.New)))
                {
                    clipped++;
                }
            }
            changed.Add(map.Map);
        }
        return (changed, clipped);
    }

    // ---------- Helpers ----------

    /// <summary>
    /// Writes an rpm-indexed target across a map: every cell whose rpm is inside the targets' range gets
    /// value(otherIndex, rpmIndex, target), or is skipped when that returns null.
    /// </summary>
    private static PlannedMap PlanByRpm(TuneSession session, string name, IReadOnlyList<(double X, double Y)> targets, bool rpmOnColumns,
        Func<int, int, double, double?> value)
    {
        var values = session.ReadWorking(name);
        var rpmAxis = rpmOnColumns ? session.XAxis(name) : session.YAxis(name);
        var changes = new List<CellChange>();
        for (var r = 0; r < values.GetLength(0); r++)
        {
            for (var c = 0; c < values.GetLength(1); c++)
            {
                var rpmIndex = rpmOnColumns ? c : r;
                var otherIndex = rpmOnColumns ? r : c;
                if (rpmIndex >= rpmAxis.Count || Interpolate(targets, rpmAxis[rpmIndex]) is not { } target)
                {
                    continue;
                }
                if (value(otherIndex, rpmIndex, target) is { } v)
                {
                    Add(changes, r, c, values[r, c], v);
                }
            }
        }
        return new(name, changes);
    }

    private static void Add(List<CellChange> changes, int row, int col, double old, double value)
    {
        if (Math.Abs(old - value) > 1e-6)
        {
            changes.Add(new(row, col, old, value));
        }
    }

    private static bool AxisLooksLikeRpm(IReadOnlyList<double> axis) => axis.Count > 1 && axis.Max() >= 2500;

    private static double Max(double[,] values)
    {
        var max = double.MinValue;
        foreach (var v in values)
        {
            max = Math.Max(max, v);
        }
        return max;
    }

    public static double ToHpa(double gauge, BoostUnit unit) => unit switch
    {
        BoostUnit.Psi => gauge * 68.9476,
        BoostUnit.Bar => gauge * 1000,
        _ => gauge * 10,
    };

    private static IEnumerable<(string Line, int Number)> Lines(string text)
    {
        var number = 0;
        foreach (var raw in text.Split('\n'))
        {
            number++;
            var line = raw;
            var hash = line.IndexOf('#');
            if (hash >= 0)
            {
                line = line[..hash];
            }
            line = line.Trim();
            if (line.Length > 0)
            {
                yield return (line, number);
            }
        }
    }

    private static string[] Split(string line) =>
        line.Split(new[] { ' ', '\t', ',', ';', '=' }, StringSplitOptions.RemoveEmptyEntries);

    private static double Number(string s, int line) =>
        double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)
            ? v
            : throw new ArgumentException($"Line {line}: \"{s}\" is not a number.");
}
