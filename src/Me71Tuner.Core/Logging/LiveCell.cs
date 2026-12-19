namespace Me71Tuner.Core.Logging;

using Me71Tuner.Core.Tuning;

/// <summary>
/// Where the engine is on a map right now: the cells around the live operating point and how much each counts
/// (ME7 interpolates between the four surrounding breakpoints), plus the value the ECU reads there.
/// </summary>
/// <param name="Row">Nearest row (the cell that counts most).</param>
/// <param name="Col">Nearest column.</param>
/// <param name="Weights">Each surrounding cell and its share of the result (they add up to 1).</param>
/// <param name="XValue">Live value of the column axis, if the map has columns.</param>
/// <param name="YValue">Live value of the row axis, if the map has rows.</param>
/// <param name="MapValue">The value the ECU reads from this map at this point (before other corrections).</param>
public sealed record LivePoint(
    int Row,
    int Col,
    IReadOnlyList<(int Row, int Col, double Weight)> Weights,
    double? XValue,
    double? YValue,
    double MapValue,
    string? XColumn,
    string? YColumn);

public static class LiveCell
{
    /// <summary>
    /// Locates the newest sample of <paramref name="log"/> on <paramref name="map"/>. Returns null (with a reason)
    /// when an axis has no matching logged variable or the sample is incomplete.
    /// </summary>
    public static LivePoint? Locate(TuneSession session, string map, LogFile log, out string? problem)
    {
        problem = null;
        if (!session.TryGetTable(map, out var table))
        {
            problem = "This map isn't in your XDF.";
            return null;
        }
        if (log.Samples.Count == 0)
        {
            problem = "No samples yet.";
            return null;
        }
        if (table.Rows * table.Columns <= 1)
        {
            problem = "A single value has no cells to follow.";
            return null;
        }
        var sample = log.Samples[^1];
        string? xColumn = null, yColumn = null;
        double? xValue = null, yValue = null;
        var x = session.XAxis(map);
        var y = session.YAxis(map);

        (int Lo, int Hi, double Frac) colPos = (0, 0, 0), rowPos = (0, 0, 0);
        if (table.Columns > 1)
        {
            xColumn = LogTrace.GuessColumn(log, table.XAxis?.Units);
            if (xColumn is null || double.IsNaN(sample[log.IndexOf(xColumn)]))
            {
                problem = $"No logged variable matches this map's column axis ({Units(table.XAxis?.Units)}). Add it to your logger config.";
                return null;
            }
            xValue = sample[log.IndexOf(xColumn)];
            colPos = Position(x, xValue.Value);
        }
        if (table.Rows > 1)
        {
            yColumn = LogTrace.GuessColumn(log, table.YAxis?.Units);
            if (yColumn is null || double.IsNaN(sample[log.IndexOf(yColumn)]))
            {
                problem = $"No logged variable matches this map's row axis ({Units(table.YAxis?.Units)}). Add it to your logger config.";
                return null;
            }
            yValue = sample[log.IndexOf(yColumn)];
            rowPos = Position(y, yValue.Value);
        }

        var values = session.ReadWorking(map);
        var weights = new Dictionary<(int, int), double>();
        void Add(int r, int c, double w)
        {
            if (w > 1e-9)
            {
                weights[(r, c)] = weights.GetValueOrDefault((r, c)) + w;
            }
        }
        Add(rowPos.Lo, colPos.Lo, (1 - rowPos.Frac) * (1 - colPos.Frac));
        Add(rowPos.Lo, colPos.Hi, (1 - rowPos.Frac) * colPos.Frac);
        Add(rowPos.Hi, colPos.Lo, rowPos.Frac * (1 - colPos.Frac));
        Add(rowPos.Hi, colPos.Hi, rowPos.Frac * colPos.Frac);
        var list = weights.Select(kv => (kv.Key.Item1, kv.Key.Item2, kv.Value)).ToList();
        var value = list.Sum(w => values[w.Item1, w.Item2] * w.Value);
        var nearest = list.MaxBy(w => w.Value);
        return new LivePoint(nearest.Item1, nearest.Item2, list, xValue, yValue, value, xColumn, yColumn);
    }

    /// <summary>The breakpoints either side of <paramref name="v"/> and how far between them it is (held at the ends).</summary>
    public static (int Lo, int Hi, double Frac) Position(IReadOnlyList<double> axis, double v)
    {
        if (axis.Count == 0 || double.IsNaN(axis[0]))
        {
            return (0, 0, 0);
        }
        if (v <= axis[0])
        {
            return (0, 0, 0);
        }
        for (var i = 1; i < axis.Count; i++)
        {
            if (v <= axis[i])
            {
                var span = axis[i] - axis[i - 1];
                return span <= 0 ? (i, i, 0) : (i - 1, i, (v - axis[i - 1]) / span);
            }
        }
        return (axis.Count - 1, axis.Count - 1, 0);
    }

    private static string Units(string? units) => string.IsNullOrWhiteSpace(units) ? "no units in the XDF" : units.Trim();
}
