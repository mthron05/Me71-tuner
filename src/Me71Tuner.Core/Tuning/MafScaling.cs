using System.Globalization;
using Me71Tuner.Core.Rom;
using Me71Tuner.Core.Xdf;

namespace Me71Tuner.Core.Tuning;

/// <summary>Which kind of MAF sensor the curve is for. The only difference the ECU sees is MLOFS, the airflow
/// offset subtracted from the MLHFM output (S4wiki Tuning: 200 for Bosch, 0 for Hitachi), plus the curve itself.</summary>
public enum MafSensorType
{
    Hitachi,
    Bosch,
}

/// <summary>A MAF curve read from another file or typed in: voltage per point and airflow (kg/h) per point.</summary>
public sealed record MafCurve(IReadOnlyList<double> Volts, IReadOnlyList<double> Airflow, double? Offset, string Source);

public sealed record MafScaleResult(int Changed, int Clamped, IReadOnlyList<string> Notes);

/// <summary>
/// MLHFM tools that keep MLOFS in mind. The airflow the ECU uses is MLHFM(volts) − MLOFS, so when MLOFS isn't zero
/// a plain multiply of MLHFM is wrong: the offset is taken off, the rest scaled, and the offset put back.
/// </summary>
public static class MafScaling
{
    public const string Curve = "MLHFM";
    public const string OffsetMap = "MLOFS";

    /// <summary>S4wiki's MLOFS for each sensor type, in kg/h.</summary>
    public static double TypicalOffset(MafSensorType type) => type == MafSensorType.Bosch ? 200 : 0;

    public static string? Problem(TuneSession session) =>
        session.TryGetTable(Curve, out _) ? null : "MLHFM is not in your XDF.";

    /// <summary>MLOFS in the working file, or 0 if the XDF doesn't define it.</summary>
    public static double Offset(TuneSession session) =>
        session.TryGetTable(OffsetMap, out _) ? session.ReadWorking(OffsetMap)[0, 0] : 0;

    /// <summary>The sensor type the current MLOFS suggests (Bosch when it is near 200 kg/h).</summary>
    public static MafSensorType GuessType(TuneSession session) =>
        Offset(session) >= 100 ? MafSensorType.Bosch : MafSensorType.Hitachi;

    /// <summary>Airflow scale factor for a housing change: the ratio of the cross-section areas.</summary>
    public static double HousingFactor(double oldDiameterMm, double newDiameterMm)
    {
        if (oldDiameterMm <= 0 || newDiameterMm <= 0)
        {
            throw new ArgumentException("Both housing diameters must be above 0 mm.");
        }
        return newDiameterMm * newDiameterMm / (oldDiameterMm * oldDiameterMm);
    }

    /// <summary>The value one MLHFM point should take for an airflow scale factor, with MLOFS respected.</summary>
    public static double ScaledPoint(double value, double offset, double factor) => ((value - offset) * factor) + offset;

    /// <summary>Scales every MLHFM point's real airflow by <paramref name="factor"/> (offset taken off and put back).
    /// Points that would go below 0 are stored as 0, and the curve is kept rising.</summary>
    public static MafScaleResult Scale(TuneSession session, double factor)
    {
        if (Problem(session) is { } problem)
        {
            throw new InvalidOperationException(problem);
        }
        if (factor is <= 0 or > 10)
        {
            throw new ArgumentException("The scale factor must be above 0 and at most 10.");
        }
        var offset = Offset(session);
        var current = Points(session);
        var target = current.Select(v => ScaledPoint(v, offset, factor)).ToList();
        var result = WritePoints(session, target);
        var notes = new List<string> { $"MLHFM airflow scaled by {factor:0.####}" + (offset != 0 ? $" around MLOFS {offset:0.#} kg/h." : ".") };
        notes.AddRange(result.Notes);
        return result with { Notes = notes };
    }

    /// <summary>Changes MLOFS. With <paramref name="keepAirflow"/>, every MLHFM point moves by the same amount so
    /// the airflow the ECU calculates doesn't change.</summary>
    public static MafScaleResult SetOffset(TuneSession session, double newOffset, bool keepAirflow)
    {
        if (Problem(session) is { } problem)
        {
            throw new InvalidOperationException(problem);
        }
        if (!session.TryGetTable(OffsetMap, out _))
        {
            throw new InvalidOperationException("MLOFS is not in your XDF, so the offset can't be changed.");
        }
        var old = Offset(session);
        var stored = session.SetValue(OffsetMap, 0, 0, newOffset);
        var notes = new List<string> { $"MLOFS {old:0.#} → {stored:0.#} kg/h." };
        if (!keepAirflow || Math.Abs(stored - old) < 1e-9)
        {
            return new(0, 0, notes);
        }
        var result = WritePoints(session, Points(session).Select(v => v - old + stored).ToList());
        notes.Add("MLHFM moved by the same amount so the calculated airflow is unchanged.");
        notes.AddRange(result.Notes);
        return result with { Notes = notes };
    }

    /// <summary>Writes another curve into MLHFM, resampled by voltage onto your file's voltage points, and sets
    /// MLOFS to <paramref name="offset"/> (the source's own MLOFS if you don't give one).</summary>
    public static MafScaleResult ApplyCurve(TuneSession session, MafCurve curve, double? offset, double factor = 1)
    {
        if (Problem(session) is { } problem)
        {
            throw new InvalidOperationException(problem);
        }
        if (curve.Volts.Count != curve.Airflow.Count || curve.Volts.Count < 2)
        {
            throw new ArgumentException("The curve needs at least two points with a voltage and an airflow each.");
        }
        for (var i = 1; i < curve.Volts.Count; i++)
        {
            if (curve.Volts[i] <= curve.Volts[i - 1])
            {
                throw new ArgumentException("The curve's voltages must rise from point to point.");
            }
        }
        var notes = new List<string>();
        var newOffset = offset ?? curve.Offset ?? Offset(session);
        if (session.TryGetTable(OffsetMap, out _))
        {
            var stored = session.SetValue(OffsetMap, 0, 0, newOffset);
            notes.Add($"MLOFS set to {stored:0.#} kg/h.");
            newOffset = stored;
        }
        else if (Math.Abs(newOffset) > 1e-9)
        {
            throw new InvalidOperationException("This curve needs an MLOFS offset, but MLOFS is not in your XDF.");
        }
        var volts = Volts(session);
        var target = volts.Select(v => ScaledPoint(Interpolate(curve.Volts, curve.Airflow, v), newOffset, factor)).ToList();
        var result = WritePoints(session, target);
        notes.Insert(0, $"MLHFM replaced with the curve from {curve.Source} ({curve.Volts.Count} points, resampled to {volts.Count})"
            + (Math.Abs(factor - 1) > 1e-9 ? $", airflow scaled by {factor:0.####}." : "."));
        notes.AddRange(result.Notes);
        return result with { Notes = notes };
    }

    /// <summary>Reads MLHFM and MLOFS from another ECU file using its XDF.</summary>
    public static MafCurve ReadCurve(string binPath, string xdfPath)
    {
        var definition = XdfParser.Load(xdfPath);
        var image = RomImage.Load(binPath);
        var table = definition.FindAll(Curve).FirstOrDefault() ?? throw new InvalidDataException("That XDF has no MLHFM.");
        var values = MapValues.Read(image, table);
        var horizontal = values.GetLength(0) == 1;
        var count = horizontal ? values.GetLength(1) : values.GetLength(0);
        var volts = MapValues.ReadAxis(image, horizontal ? table.XAxis : table.YAxis, count);
        var airflow = Enumerable.Range(0, count).Select(i => horizontal ? values[0, i] : values[i, 0]).ToList();
        double? offset = definition.FindAll(OffsetMap).FirstOrDefault() is { } ofs ? MapValues.Read(image, ofs)[0, 0] : null;
        return new MafCurve(volts, airflow, offset, Path.GetFileName(binPath));
    }

    /// <summary>Reads a typed or pasted curve: one "volts airflow" pair per line (commas, tabs or spaces).
    /// A list of plain airflow numbers with exactly as many entries as your MLHFM is also accepted.</summary>
    public static MafCurve ParseCurve(string text, TuneSession session, string source = "pasted values")
    {
        var lines = text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Split(new[] { ' ', ',', ';', '\t' }, StringSplitOptions.RemoveEmptyEntries))
            .Where(p => p.Length > 0)
            .ToList();
        static double Num(string s) => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)
            ? v
            : throw new ArgumentException($"\"{s}\" isn't a number.");
        if (lines.Count > 0 && lines.All(p => p.Length == 2))
        {
            return new MafCurve(lines.Select(p => Num(p[0])).ToList(), lines.Select(p => Num(p[1])).ToList(), null, source);
        }
        var flat = lines.SelectMany(p => p).Select(Num).ToList();
        var volts = Volts(session);
        if (flat.Count != volts.Count)
        {
            throw new ArgumentException($"Enter \"volts airflow\" pairs, one per line, or exactly {volts.Count} airflow values.");
        }
        return new MafCurve(volts, flat, null, source);
    }

    public static IReadOnlyList<double> Volts(TuneSession session)
    {
        session.TryGetTable(Curve, out var table);
        return table.Rows == 1 ? session.XAxis(Curve) : session.YAxis(Curve);
    }

    public static IReadOnlyList<double> Points(TuneSession session)
    {
        var values = session.ReadWorking(Curve);
        var horizontal = values.GetLength(0) == 1;
        var count = horizontal ? values.GetLength(1) : values.GetLength(0);
        return Enumerable.Range(0, count).Select(i => horizontal ? values[0, i] : values[i, 0]).ToList();
    }

    internal static double Interpolate(IReadOnlyList<double> xs, IReadOnlyList<double> ys, double x)
    {
        if (x <= xs[0])
        {
            return ys[0];
        }
        if (x >= xs[^1])
        {
            return ys[^1];
        }
        var i = 1;
        while (xs[i] < x)
        {
            i++;
        }
        var t = (x - xs[i - 1]) / (xs[i] - xs[i - 1]);
        return ys[i - 1] + (t * (ys[i] - ys[i - 1]));
    }

    private static MafScaleResult WritePoints(TuneSession session, IReadOnlyList<double> target)
    {
        session.TryGetTable(Curve, out var table);
        var horizontal = table.Rows == 1;
        var max = table.Math.Evaluate(table.Data.RawMax);
        var before = Points(session);
        var clamped = 0;
        var changed = 0;
        var last = double.MinValue;
        for (var i = 0; i < target.Count; i++)
        {
            var value = target[i];
            if (value < 0 || value > max)
            {
                clamped++;
                value = Math.Clamp(value, 0, max);
            }
            value = Math.Max(value, last); // the MAF curve must never go down
            var stored = session.SetValue(Curve, horizontal ? 0 : i, horizontal ? i : 0, value);
            last = stored;
            if (Math.Abs(stored - before[i]) > 1e-9)
            {
                changed++;
            }
        }
        var notes = new List<string>();
        if (clamped > 0)
        {
            notes.Add($"{clamped} points were outside 0–{max:0.#} kg/h and were stored at the limit.");
        }
        return new(changed, clamped, notes);
    }
}
