using System.Globalization;
using Me71Tuner.Core.Logging;

namespace Me71Tuner.Core.Tuning;

/// <summary>
/// Fills a scratch copy of a boost map from simpler inputs (a few rpm points, or the duty the car logged),
/// so the numbers land in the right cells for the map's own axes. Values come from what you type or what was
/// logged; the helper only places and interpolates them.
/// </summary>
public static class PidHelper
{
    /// <summary>The boost-control maps the helper offers.</summary>
    public static IReadOnlyList<string> Maps { get; } = ["KFLDIMX", "KFLDRL", "LDRQ0DY", "LDRQ1DY", "LDRQ1ST", "KFLDRQ2"];

    /// <summary>Parses "3000=20, 4500=15" (rpm = value). Throws FormatException on anything else.</summary>
    public static IReadOnlyList<(double At, double Value)> ParseAnchors(string text)
    {
        var anchors = new List<(double, double)>();
        foreach (var part in text.Split(new[] { ',', ';', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var pieces = part.Split('=', StringSplitOptions.TrimEntries);
            if (pieces.Length != 2
                || !double.TryParse(pieces[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var at)
                || !double.TryParse(pieces[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
            {
                throw new FormatException($"\"{part}\" isn't in the form rpm=value.");
            }
            anchors.Add((at, value));
        }
        if (anchors.Count == 0)
        {
            throw new FormatException("Enter at least one rpm=value point.");
        }
        return anchors.OrderBy(a => a.Item1).ToList();
    }

    /// <summary>
    /// Linear interpolation between the anchors at each axis point; points before the first or after the last
    /// anchor take that anchor's value.
    /// </summary>
    public static double Interpolate(IReadOnlyList<(double At, double Value)> anchors, double x)
    {
        if (x <= anchors[0].At)
        {
            return anchors[0].Value;
        }
        if (x >= anchors[^1].At)
        {
            return anchors[^1].Value;
        }
        for (var i = 1; i < anchors.Count; i++)
        {
            if (x <= anchors[i].At)
            {
                var (x0, y0) = anchors[i - 1];
                var (x1, y1) = anchors[i];
                return x1 == x0 ? y1 : y0 + ((y1 - y0) * (x - x0) / (x1 - x0));
            }
        }
        return anchors[^1].Value;
    }

    /// <summary>
    /// Writes interpolated anchor values into <paramref name="grid"/> along the rpm axis. <paramref name="rpmOnRows"/>
    /// says which way rpm runs; <paramref name="otherIndex"/> limits it to one row/column of the other axis (null = all).
    /// </summary>
    public static void FillAlongRpm(double[,] grid, IReadOnlyList<double> rpmAxis, bool rpmOnRows,
        IReadOnlyList<(double At, double Value)> anchors, int? otherIndex = null)
    {
        var rpmCount = rpmOnRows ? grid.GetLength(0) : grid.GetLength(1);
        var otherCount = rpmOnRows ? grid.GetLength(1) : grid.GetLength(0);
        for (var i = 0; i < rpmCount && i < rpmAxis.Count; i++)
        {
            var value = Interpolate(anchors, rpmAxis[i]);
            for (var j = 0; j < otherCount; j++)
            {
                if (otherIndex is { } only && j != only)
                {
                    continue;
                }
                if (rpmOnRows)
                {
                    grid[i, j] = value;
                }
                else
                {
                    grid[j, i] = value;
                }
            }
        }
    }

    /// <summary>
    /// Fills cells of a map laid out by rpm and requested boost above ambient (like KFLDIMX) with the duty the
    /// car logged holding that boost, plus <paramref name="marginPercent"/> duty points. Each cell uses the logged
    /// points within one logging step (500 rpm, 100 hPa), weighted by closeness. Returns which cells got a value.
    /// </summary>
    public static bool[,] FillFromHoldingDuty(double[,] grid, IReadOnlyList<double> rpmAxis, IReadOnlyList<double> boostAxis,
        bool rpmOnRows, IReadOnlyList<DutyCell> logged, double marginPercent)
    {
        var filled = new bool[grid.GetLength(0), grid.GetLength(1)];
        for (var r = 0; r < rpmAxis.Count; r++)
        {
            for (var b = 0; b < boostAxis.Count; b++)
            {
                double weight = 0, sum = 0;
                foreach (var cell in logged)
                {
                    var dr = Math.Abs(cell.Rpm - rpmAxis[r]) / 500;
                    var db = Math.Abs(cell.BoostHpa - boostAxis[b]) / 100;
                    if (dr > 1 || db > 1)
                    {
                        continue;
                    }
                    var w = cell.Samples / (1 + (dr * dr) + (db * db));
                    weight += w;
                    sum += w * cell.DutyPercent;
                }
                if (weight <= 0)
                {
                    continue;
                }
                var (row, col) = rpmOnRows ? (r, b) : (b, r);
                if (row < grid.GetLength(0) && col < grid.GetLength(1))
                {
                    grid[row, col] = (sum / weight) + marginPercent;
                    filled[row, col] = true;
                }
            }
        }
        return filled;
    }

    /// <summary>True when the axis units look like engine speed.</summary>
    public static bool IsRpmAxis(string units) =>
        units.Contains("min", StringComparison.OrdinalIgnoreCase)
        || units.Contains("rpm", StringComparison.OrdinalIgnoreCase)
        || units.Contains("upm", StringComparison.OrdinalIgnoreCase);
}
