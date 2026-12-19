using Me71Tuner.Core.Tuning;

namespace Me71Tuner.Core.Logging;

/// <summary>Where on one map the logged engine ran: samples per cell, and optionally the average of another logged value.</summary>
public sealed record MapTrace(string Map, string? XColumn, string? YColumn, int[,] Hits, double[,]? Average, string? AverageColumn, int Samples)
{
    public int MaxHits => Hits.Cast<int>().DefaultIfEmpty(0).Max();
}

/// <summary>
/// Puts logged samples on a map's breakpoints, like TunerPro RT's trace but from saved logs: each sample counts for the
/// nearest cell. Which logged variable belongs to which axis is guessed from the axis units, and can be chosen.
/// </summary>
public static class LogTrace
{
    private static readonly (string[] Units, string[] Columns)[] Guesses =
    [
        (["upm", "rpm", "1/min", "u/min"], ["nmot_w", "nmot", "EngineSpeed"]),
        (["grad c", "°c", "degc", "deg c"], ["tmot", "tans", "CoolantTemperature"]),
        (["hpa", "mbar"], ["pvdks_w", "pssol_w", "BoostPressureActual"]),
        (["kg/h"], ["mshfm_w", "MassAirFlow"]),
        (["% ped", "%ped", "pedal"], ["wped_w", "wped", "AccelPedalPosition"]),
        (["%", "load"], ["rl_w", "rl", "EngineLoad"]),
        (["v"], ["uhfm_w", "uhfm", "MassAirFlowVoltage"]),
        (["km/h"], ["vfzg", "VehicleSpeed"]),
        (["grad kw", "° kw", "grad"], ["zwout", "IgnitionTimingAngleOverall"]),
    ];

    /// <summary>The logged column that most likely matches an axis with these units, or null.</summary>
    public static string? GuessColumn(LogFile log, string? units)
    {
        if (string.IsNullOrWhiteSpace(units))
        {
            return null;
        }
        var u = units.Trim().ToLowerInvariant();
        foreach (var (unitNames, columns) in Guesses)
        {
            if (unitNames.Any(n => u == n || (n.Length > 1 && u.Contains(n))))
            {
                foreach (var column in columns)
                {
                    var i = log.IndexOf(column);
                    if (i >= 0)
                    {
                        return log.Columns[i];
                    }
                }
            }
        }
        return null;
    }

    public static MapTrace Build(TuneSession session, string map, IEnumerable<LogFile> logs, string? xColumn, string? yColumn, string? averageColumn = null)
    {
        session.TryGetTable(map, out var table);
        var x = session.XAxis(map);
        var y = session.YAxis(map);
        var hits = new int[table.Rows, table.Columns];
        var sums = averageColumn is null ? null : new double[table.Rows, table.Columns];
        var samples = 0;
        foreach (var log in logs)
        {
            var xi = xColumn is null ? -1 : log.IndexOf(xColumn);
            var yi = yColumn is null ? -1 : log.IndexOf(yColumn);
            var ai = averageColumn is null ? -1 : log.IndexOf(averageColumn);
            if ((table.Columns > 1 && xi < 0) || (table.Rows > 1 && yi < 0))
            {
                continue;
            }
            foreach (var row in log.Samples)
            {
                var c = table.Columns > 1 ? Nearest(x, row[xi]) : 0;
                var r = table.Rows > 1 ? Nearest(y, row[yi]) : 0;
                if (c < 0 || r < 0)
                {
                    continue;
                }
                if (sums is not null && (ai < 0 || double.IsNaN(row[ai])))
                {
                    continue;
                }
                hits[r, c]++;
                samples++;
                if (sums is not null)
                {
                    sums[r, c] += row[ai];
                }
            }
        }
        double[,]? average = null;
        if (sums is not null)
        {
            average = new double[table.Rows, table.Columns];
            for (var r = 0; r < table.Rows; r++)
            {
                for (var c = 0; c < table.Columns; c++)
                {
                    average[r, c] = hits[r, c] > 0 ? sums[r, c] / hits[r, c] : double.NaN;
                }
            }
        }
        return new MapTrace(map, xColumn, yColumn, hits, average, averageColumn, samples);
    }

    /// <summary>Index of the breakpoint nearest to <paramref name="value"/>, or -1 for a missing value.</summary>
    private static int Nearest(IReadOnlyList<double> axis, double value)
    {
        if (double.IsNaN(value) || axis.Count == 0)
        {
            return -1;
        }
        var best = 0;
        var bestDistance = double.MaxValue;
        for (var i = 0; i < axis.Count; i++)
        {
            var d = Math.Abs(axis[i] - value);
            if (d < bestDistance)
            {
                bestDistance = d;
                best = i;
            }
        }
        return best;
    }
}
