using Me71Tuner.Core.Xdf;

namespace Me71Tuner.Core.Rom;

/// <summary>Converts between raw ROM values and real units for one XDF table.</summary>
public static class MapValues
{
    public static double[,] Read(RomImage image, XdfTable table)
    {
        EnsureSupported(table);
        var values = new double[table.Rows, table.Columns];
        for (var r = 0; r < table.Rows; r++)
        {
            for (var c = 0; c < table.Columns; c++)
            {
                values[r, c] = table.Math.Evaluate(image.ReadRaw(table.Data, r, c));
            }
        }
        return values;
    }

    public static double ReadCell(RomImage image, XdfTable table, int row, int col)
    {
        EnsureSupported(table);
        return table.Math.Evaluate(image.ReadRaw(table.Data, row, col));
    }

    /// <summary>
    /// Writes a value in real units. The value is rounded to the nearest value the ECU can store,
    /// and that stored value is returned.
    /// </summary>
    public static double WriteCell(RomImage image, XdfTable table, int row, int col, double value)
    {
        EnsureSupported(table);
        var raw = ToRaw(table.Math, table.Data, value);
        image.WriteRaw(table.Data, row, col, raw);
        return table.Math.Evaluate(raw);
    }

    public static IReadOnlyList<double> ReadAxis(RomImage image, XdfAxis? axis, int expectedCount)
    {
        if (axis is null)
        {
            return Enumerable.Range(0, expectedCount).Select(i => (double)i).ToList();
        }
        if (axis.Data is not null)
        {
            return Enumerable.Range(0, axis.Data.Columns)
                .Select(i => axis.Math.Evaluate(image.ReadRaw(axis.Data, 0, i)))
                .ToList();
        }
        if (axis.Labels.Count > 0)
        {
            return axis.Labels.Select(l => axis.Math.Evaluate(l)).ToList();
        }
        return Enumerable.Range(0, expectedCount).Select(i => (double)i).ToList();
    }

    /// <summary>Finds the raw value whose converted value is closest to <paramref name="value"/>.</summary>
    public static long ToRaw(Expression math, EmbeddedData data, double value)
    {
        if (double.IsNaN(value) || double.IsInfinity(value))
        {
            throw new ArgumentException("Value must be a number", nameof(value));
        }

        // Fast path for the usual linear equations: f(x) = a*x + b.
        var f0 = math.Evaluate(0);
        var f1 = math.Evaluate(1);
        var f2 = math.Evaluate(2);
        if (double.IsFinite(f0) && double.IsFinite(f1) && Math.Abs((f2 - f1) - (f1 - f0)) <= 1e-12 * Math.Max(1, Math.Abs(f1 - f0)) && f1 != f0)
        {
            var raw = (long)Math.Round((value - f0) / (f1 - f0));
            if (raw < data.RawMin || raw > data.RawMax)
            {
                throw new ArgumentOutOfRangeException(nameof(value), value,
                    $"{value} is outside what this map can store ({math.Evaluate(data.RawMin):G6} to {math.Evaluate(data.RawMax):G6})");
            }
            return raw;
        }

        // Non-linear (e.g. "307432 / X"): search every raw value for 8/16-bit, bisection for 32-bit.
        if (data.ElementSizeBits <= 16)
        {
            long best = 0;
            var bestError = double.MaxValue;
            for (var raw = data.RawMin; raw <= data.RawMax; raw++)
            {
                var v = math.Evaluate(raw);
                if (!double.IsFinite(v))
                {
                    continue;
                }
                var error = Math.Abs(v - value);
                if (error < bestError)
                {
                    bestError = error;
                    best = raw;
                }
            }
            if (bestError == double.MaxValue)
            {
                throw new InvalidOperationException($"Equation \"{math.Text}\" gives no usable values");
            }
            return best;
        }

        long lo = Math.Max(1, data.RawMin), hi = data.RawMax;
        var increasing = math.Evaluate(hi) > math.Evaluate(lo);
        while (hi - lo > 1)
        {
            var mid = lo + ((hi - lo) / 2);
            var v = math.Evaluate(mid);
            if ((v < value) == increasing)
            {
                lo = mid;
            }
            else
            {
                hi = mid;
            }
        }
        return Math.Abs(math.Evaluate(lo) - value) <= Math.Abs(math.Evaluate(hi) - value) ? lo : hi;
    }

    private static void EnsureSupported(XdfTable table)
    {
        if (!table.IsSupported)
        {
            throw new NotSupportedException($"{table.Title}: {table.UnsupportedReason}");
        }
    }
}
