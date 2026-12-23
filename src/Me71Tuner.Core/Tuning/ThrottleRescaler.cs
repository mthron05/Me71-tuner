namespace Me71Tuner.Core.Tuning;

public sealed record ThrottleRescaleResult(double AreaRatio, IReadOnlyList<string> ChangedMaps, IReadOnlyList<string> Notes);

/// <summary>
/// Rescales the ME7 throttle airflow model for a throttle body of a different bore.
///
/// ME7 predicts airflow through the throttle from its angle (KFMSNWDK), and picks the angle needed for a
/// desired airflow from the inverse map (KFWDKMSN). A bigger bore flows more at the same angle, so without
/// changes the ECU opens the throttle too far at part throttle, and torque and idle control go off.
///
/// This applies the usual first approximation: flow at each angle scales with bore area, (new / stock)^2.
/// KFWDKMSN is then rebuilt as the exact inverse of the new KFMSNWDK, and WDKUGDN (the angle past which the
/// throttle stops restricting flow) is moved to the angle that now passes the same flow as stock did.
/// It is a starting point: confirm with logs (idle, part-throttle trims, mshfm against msdk) before keeping it.
/// </summary>
public static class ThrottleRescaler
{
    public static readonly string[] Maps = ["KFMSNWDK", "KFWDKMSN", "WDKUGDN"];

    /// <summary>
    /// Stock B5 S4 2.7T throttle bore (the same unit as the Porsche Boxster 2.7: 70 mm plate on a 65 x 65 mm flange),
    /// as owners report it on Audizine. Not a Bosch or Audi figure, and some owners report 65 mm on some years,
    /// so the app only uses it as a starting value the user can change.
    /// </summary>
    public const double TypicalStockBoreMm = 70;

    public static ThrottleRescaleResult Apply(TuneSession session, double stockBoreMm, double newBoreMm)
    {
        if (!(stockBoreMm is > 30 and < 120) || !(newBoreMm is > 30 and < 120))
        {
            throw new ArgumentOutOfRangeException(nameof(newBoreMm), "Throttle bores must be between 30 and 120 mm.");
        }
        foreach (var name in Maps)
        {
            if (!session.Get(name).IsAvailable)
            {
                throw new InvalidOperationException($"{name} isn't available in this definition: {session.Get(name).Problem}");
            }
        }

        var ratio = Math.Pow(newBoreMm / stockBoreMm, 2);
        var notes = new List<string>();

        // Always start from stock so applying twice doesn't compound.
        foreach (var name in Maps)
        {
            session.RevertToStock(name);
        }

        // KFMSNWDK: rows = throttle angle (%), columns = rpm, values = airflow (kg/h).
        var rpm = session.XAxis("KFMSNWDK");
        var angle = session.YAxis("KFMSNWDK");
        RequireIncreasing(rpm, "KFMSNWDK rpm axis");
        RequireIncreasing(angle, "KFMSNWDK throttle angle axis");
        if (angle[^1] > 100.5 || rpm[^1] < 1000)
        {
            throw new InvalidOperationException("KFMSNWDK's axes aren't laid out as expected (rows = angle, columns = rpm). Edit it by hand instead.");
        }

        var stockFlow = session.ReadStock("KFMSNWDK");
        var clipped = 0;
        for (var a = 0; a < angle.Count; a++)
        {
            for (var n = 0; n < rpm.Count; n++)
            {
                var target = stockFlow[a, n] * ratio;
                try
                {
                    session.SetValue("KFMSNWDK", a, n, target);
                }
                catch (ArgumentOutOfRangeException)
                {
                    clipped++;
                    session.SetValue("KFMSNWDK", a, n, MaxStorable(session, "KFMSNWDK", a, n, target));
                }
            }
        }
        if (clipped > 0)
        {
            notes.Add($"{clipped} KFMSNWDK cells hit the largest value the map can store and were capped.");
        }
        var newFlow = session.ReadWorking("KFMSNWDK");
        for (var n = 0; n < rpm.Count; n++)
        {
            RequireIncreasing(Column(newFlow, n), $"KFMSNWDK at {rpm[n]:0} rpm");
        }

        // KFWDKMSN: rows = airflow (kg/h), columns = rpm, values = throttle angle (%). Rebuild as the inverse.
        var invRpm = session.XAxis("KFWDKMSN");
        var invFlow = session.YAxis("KFWDKMSN");
        for (var n = 0; n < invRpm.Count; n++)
        {
            var curve = FlowCurveAt(newFlow, rpm, invRpm[n]);
            for (var f = 0; f < invFlow.Count; f++)
            {
                session.SetValue("KFWDKMSN", f, n, InverseInterpolate(angle, curve, invFlow[f]));
            }
        }

        // WDKUGDN: one row, columns = rpm, values = the angle past which the throttle no longer restricts flow.
        var ugRpm = session.XAxis("WDKUGDN");
        var ugStock = session.ReadStock("WDKUGDN");
        for (var n = 0; n < ugRpm.Count; n++)
        {
            var stockCurve = FlowCurveAt(stockFlow, rpm, ugRpm[n]);
            var flowAtStockAngle = Interpolate(angle, stockCurve, ugStock[0, n]);
            var newCurve = FlowCurveAt(newFlow, rpm, ugRpm[n]);
            session.SetValue("WDKUGDN", 0, n, InverseInterpolate(angle, newCurve, flowAtStockAngle));
        }

        notes.Add("KFWDKSMX, KFWDKPP and WDKPMXN are left at stock. Check them if the throttle behaves oddly or sets EPC faults.");
        notes.Add("This is a first approximation. Log idle, part-throttle fuel trims and airflow before relying on it.");
        return new ThrottleRescaleResult(ratio, Maps, notes);
    }

    /// <summary>Checks that KFWDKMSN still matches the inverse of KFMSNWDK, within a tolerance in throttle %.</summary>
    public static double? WorstInverseMismatch(TuneSession session)
    {
        if (!Maps.All(m => session.Get(m).IsAvailable))
        {
            return null;
        }
        var rpm = session.XAxis("KFMSNWDK");
        var angle = session.YAxis("KFMSNWDK");
        var flow = session.ReadWorking("KFMSNWDK");
        var invRpm = session.XAxis("KFWDKMSN");
        var invFlow = session.YAxis("KFWDKMSN");
        var inv = session.ReadWorking("KFWDKMSN");
        var worst = 0.0;
        for (var n = 0; n < invRpm.Count; n++)
        {
            var curve = FlowCurveAt(flow, rpm, invRpm[n]);
            if (!IsNonDecreasing(curve))
            {
                return null; // reported separately
            }
            for (var f = 0; f < invFlow.Count; f++)
            {
                // Only compare where the flow is inside what KFMSNWDK covers.
                if (invFlow[f] > curve[^1])
                {
                    continue;
                }
                worst = Math.Max(worst, Math.Abs(inv[f, n] - InverseInterpolate(angle, curve, invFlow[f])));
            }
        }
        return worst;
    }

    internal static double[] Column(double[,] values, int col) =>
        Enumerable.Range(0, values.GetLength(0)).Select(r => values[r, col]).ToArray();

    /// <summary>The airflow-by-angle curve at any rpm, interpolated between KFMSNWDK's rpm columns.</summary>
    internal static double[] FlowCurveAt(double[,] flow, IReadOnlyList<double> rpm, double at)
    {
        var rows = flow.GetLength(0);
        var curve = new double[rows];
        for (var r = 0; r < rows; r++)
        {
            curve[r] = Interpolate(rpm, RowOf(flow, r), at);
        }
        return curve;
    }

    private static double[] RowOf(double[,] values, int row) =>
        Enumerable.Range(0, values.GetLength(1)).Select(c => values[row, c]).ToArray();

    /// <summary>Linear interpolation of ys over increasing xs, clamped at the ends.</summary>
    internal static double Interpolate(IReadOnlyList<double> xs, IReadOnlyList<double> ys, double x)
    {
        if (x <= xs[0])
        {
            return ys[0];
        }
        for (var i = 1; i < xs.Count; i++)
        {
            if (x <= xs[i])
            {
                var t = (x - xs[i - 1]) / (xs[i] - xs[i - 1]);
                return ys[i - 1] + (t * (ys[i] - ys[i - 1]));
            }
        }
        return ys[^1];
    }

    /// <summary>Finds x where the non-decreasing curve ys(x) reaches y, clamped at the ends.</summary>
    internal static double InverseInterpolate(IReadOnlyList<double> xs, IReadOnlyList<double> ys, double y)
    {
        if (y <= ys[0])
        {
            return xs[0];
        }
        for (var i = 1; i < ys.Count; i++)
        {
            if (y <= ys[i])
            {
                var span = ys[i] - ys[i - 1];
                return span <= 0 ? xs[i - 1] : xs[i - 1] + ((y - ys[i - 1]) / span * (xs[i] - xs[i - 1]));
            }
        }
        return xs[^1];
    }

    internal static bool IsNonDecreasing(IReadOnlyList<double> values)
    {
        for (var i = 1; i < values.Count; i++)
        {
            if (values[i] < values[i - 1])
            {
                return false;
            }
        }
        return true;
    }

    private static void RequireIncreasing(IReadOnlyList<double> values, string what)
    {
        if (!IsNonDecreasing(values))
        {
            throw new InvalidOperationException($"{what} isn't increasing, so it can't be rescaled automatically.");
        }
    }

    private static double MaxStorable(TuneSession session, string name, int row, int col, double target)
    {
        session.TryGetTable(name, out var table);
        var max = Math.Max(table.Math.Evaluate(table.Data.RawMax), table.Math.Evaluate(table.Data.RawMin));
        return Math.Min(target, max);
    }
}
