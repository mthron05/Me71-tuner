namespace Me71Tuner.Core.Tuning;

/// <summary>A map that was changed automatically because a map it depends on changed.</summary>
public sealed record LinkedUpdate(string Map, string Reason);

/// <summary>
/// Fixed relationships between maps, applied after an edit. These are definitions, not tuning choices:
/// inverse map pairs, the NMAXF margin above NMAX, and (optionally) keeping two cam-state maps in step.
/// </summary>
public static class LinkedMaps
{
    /// <summary>Pairs where each map is the inverse of the other, both with rpm on the same side.</summary>
    private static readonly (string A, string B, bool RpmOnRows)[] InversePairs =
    [
        ("KFMIRL", "KFMIOP", true),     // torque -> load, load -> torque (rows = rpm)
        ("KFMSNWDK", "KFWDKMSN", false), // angle -> airflow, airflow -> angle (columns = rpm)
    ];

    /// <summary>Maps that share axes and are usually edited together (the two cam states).</summary>
    public static readonly (string A, string B)[] MirrorPairs =
    [
        ("KFZW", "KFZW2"),
        ("KFZWOP", "KFZWOP2"),
    ];

    public const double OverRevMarginRpm = 300;

    /// <summary>
    /// Call after <paramref name="editedMap"/> changed. <paramref name="cellDeltas"/> are (row, col, change in
    /// real units) for mirroring; pass none when the whole map was replaced.
    /// </summary>
    public static IReadOnlyList<LinkedUpdate> Apply(
        TuneSession session,
        string editedMap,
        IReadOnlyList<(int Row, int Col, double Delta)> cellDeltas,
        bool mirrorCamStates)
    {
        var updates = new List<LinkedUpdate>();

        foreach (var (a, b, rpmOnRows) in InversePairs)
        {
            var (source, target) = editedMap == a ? (a, b) : editedMap == b ? (b, a) : (null, null);
            if (source is null || target is null || !session.TryGetTable(source, out _) || !session.TryGetTable(target, out _))
            {
                continue;
            }
            if (RebuildInverse(session, source, target, rpmOnRows))
            {
                updates.Add(new(target, $"rebuilt as the inverse of {source}"));
            }
            else
            {
                updates.Add(new(target, $"not updated: {source} must rise steadily along each rpm line to be inverted"));
            }
        }

        if (editedMap == "NMAX" && session.TryGetTable("NMAX", out _) && session.TryGetTable("NMAXF", out _))
        {
            var nmax = session.ReadWorking("NMAX")[0, 0];
            var nmaxf = session.ReadWorking("NMAXF")[0, 0];
            if (nmaxf < nmax + OverRevMarginRpm)
            {
                var stored = session.SetValue("NMAXF", 0, 0, nmax + OverRevMarginRpm);
                updates.Add(new("NMAXF", $"raised to {stored:0} rpm, {OverRevMarginRpm:0} above the rev limit"));
            }
        }

        if (mirrorCamStates && cellDeltas.Count > 0)
        {
            foreach (var (a, b) in MirrorPairs)
            {
                var other = editedMap == a ? b : editedMap == b ? a : null;
                if (other is null || !session.TryGetTable(other, out var otherTable) || !session.TryGetTable(editedMap, out var table))
                {
                    continue;
                }
                if (table.Rows != otherTable.Rows || table.Columns != otherTable.Columns
                    || !session.XAxis(editedMap).SequenceEqual(session.XAxis(other))
                    || !session.YAxis(editedMap).SequenceEqual(session.YAxis(other)))
                {
                    updates.Add(new(other, $"not mirrored: its axes differ from {editedMap}"));
                    continue;
                }
                var current = session.ReadWorking(other);
                var skipped = 0;
                foreach (var (r, c, delta) in cellDeltas)
                {
                    try
                    {
                        session.SetValue(other, r, c, current[r, c] + delta);
                    }
                    catch (ArgumentOutOfRangeException)
                    {
                        skipped++;
                    }
                }
                updates.Add(new(other, skipped == 0
                    ? $"same change applied as {editedMap}"
                    : $"same change applied as {editedMap}, except {skipped} cells that would go out of range"));
            }
        }

        return updates;
    }

    /// <summary>
    /// Inverse lookup that ignores a flat (saturated) tail. Past the last rising point, it continues the last
    /// rising segment instead of jumping to the end of the axis, clamped to the source's input axis.
    /// </summary>
    internal static double InverseWithExtrapolation(IReadOnlyList<double> xs, IReadOnlyList<double> ys, double y)
    {
        var last = ys.Count - 1;
        while (last > 0 && ys[last] - ys[last - 1] < 1e-9)
        {
            last--;
        }
        if (last == 0 || y <= ys[last])
        {
            return ThrottleRescaler.InverseInterpolate(xs, ys, y);
        }
        var slope = (xs[last] - xs[last - 1]) / (ys[last] - ys[last - 1]);
        return Math.Clamp(xs[last] + ((y - ys[last]) * slope), xs[0], xs[^1]);
    }

    /// <summary>
    /// Rewrites <paramref name="target"/> as the inverse of <paramref name="source"/>, keeping the target's own axes.
    /// Returns false (and changes nothing) if the source can't be inverted.
    /// </summary>
    public static bool RebuildInverse(TuneSession session, string source, string target, bool rpmOnRows)
    {
        var values = session.ReadWorking(source);
        // Input axis of the source (what the target outputs) and its rpm axis.
        var sourceInput = rpmOnRows ? session.XAxis(source) : session.YAxis(source);
        var sourceRpm = rpmOnRows ? session.YAxis(source) : session.XAxis(source);
        var targetInput = rpmOnRows ? session.XAxis(target) : session.YAxis(target);
        var targetRpm = rpmOnRows ? session.YAxis(target) : session.XAxis(target);

        // Curves of output by input, one per source rpm line.
        var curves = Enumerable.Range(0, sourceRpm.Count)
            .Select(i => rpmOnRows
                ? Enumerable.Range(0, sourceInput.Count).Select(j => values[i, j]).ToArray()
                : Enumerable.Range(0, sourceInput.Count).Select(j => values[j, i]).ToArray())
            .ToList();
        if (!ThrottleRescaler.IsNonDecreasing(sourceRpm) || curves.Any(c => !ThrottleRescaler.IsNonDecreasing(c)))
        {
            return false;
        }

        var results = new double[targetRpm.Count, targetInput.Count];
        for (var n = 0; n < targetRpm.Count; n++)
        {
            // The source curve at this rpm, interpolated between its rpm lines.
            var curve = Enumerable.Range(0, sourceInput.Count)
                .Select(j => ThrottleRescaler.Interpolate(sourceRpm, curves.Select(c => c[j]).ToArray(), targetRpm[n]))
                .ToArray();
            for (var k = 0; k < targetInput.Count; k++)
            {
                results[n, k] = InverseWithExtrapolation(sourceInput, curve, targetInput[k]);
            }
        }

        for (var n = 0; n < targetRpm.Count; n++)
        {
            for (var k = 0; k < targetInput.Count; k++)
            {
                if (rpmOnRows)
                {
                    session.SetValue(target, n, k, results[n, k]);
                }
                else
                {
                    session.SetValue(target, k, n, results[n, k]);
                }
            }
        }
        return true;
    }
}
