using Me71Tuner.Core.Rom;
using Me71Tuner.Core.Xdf;

namespace Me71Tuner.Core.Tuning;

public enum AxisKind
{
    Rpm,
    Load,
}

/// <summary>One breakpoint axis stored in the file, with every map that reads it.</summary>
public sealed record StoredAxis(
    EmbeddedData Data,
    Expression Math,
    string Units,
    IReadOnlyList<double> Values,
    IReadOnlyList<AxisUser> Users,
    AxisKind Kind,
    double MaxStorable)
{
    public string Label => $"0x{Data.Address:X}: {Values.Count} points, {Values[0]:0.#} to {Values[^1]:0.#} {Units} - "
        + string.Join(", ", Users.Select(u => u.Map).Distinct());
}

/// <summary>What stretching one axis would do.</summary>
public sealed record AxisStretch(StoredAxis Axis, IReadOnlyList<double> NewValues, string? Problem);

/// <summary>
/// Changes every rpm or load axis in the file at once. ME7 stores many separate rpm and load axes (each shared by a
/// few maps), so "raise the rpm range" means editing each of them. Breakpoints above the "from" value are spread
/// out so the top one lands on the new maximum; the ones below stay where they are. Each axis goes through
/// <see cref="AxisEditor"/>, so every map that reads it is re-interpolated and keeps its values inside the old
/// range. Above the old top the maps hold their last value (as the ECU does) until you tune those cells.
/// </summary>
public static class AxisBulk
{
    /// <summary>Every stored rpm or load axis that available maps read.</summary>
    public static IReadOnlyList<StoredAxis> All(TuneSession session)
    {
        var seen = new Dictionary<int, StoredAxis>();
        foreach (var map in session.Maps.Where(m => m.IsAvailable))
        {
            var t = map.Table!;
            foreach (var (axis, count) in new[] { (t.XAxis, t.Columns), (t.YAxis, t.Rows) })
            {
                if (axis?.Data is not { } data || count < 2 || seen.ContainsKey(data.Address))
                {
                    continue;
                }
                var values = MapValues.ReadAxis(session.Working, axis, count);
                if (Classify(axis.Units, values) is not { } kind)
                {
                    continue;
                }
                var a = axis.Math.Evaluate(data.RawMin);
                var b = axis.Math.Evaluate(data.RawMax);
                seen[data.Address] = new StoredAxis(data, axis.Math, axis.Units, values, AxisEditor.Users(session, data), kind, Math.Max(a, b));
            }
        }
        return seen.Values.OrderBy(a => a.Kind).ThenByDescending(a => a.Users.Count).ThenBy(a => a.Data.Address).ToList();
    }

    /// <summary>
    /// Rpm: units say rpm (or 1/min), or the values look like engine speed. Load: % units with a top above 150
    /// (relative load runs to about 191%; torque, pedal and throttle axes stop at 100%).
    /// </summary>
    public static AxisKind? Classify(string units, IReadOnlyList<double> values)
    {
        if (values.Count < 2 || values.Any(double.IsNaN))
        {
            return null;
        }
        for (var i = 1; i < values.Count; i++)
        {
            if (!(values[i] > values[i - 1]))
            {
                return null;
            }
        }
        var u = units.Trim().ToLowerInvariant();
        if (values[^1] >= 2000 && (u.Contains("rpm") || u.Contains("1/min") || u.Contains("u/min") || u.Contains("upm") || (u.Length == 0 && values[0] >= 300 && values[^1] >= 4000 && values[^1] <= 9000)))
        {
            return AxisKind.Rpm;
        }
        if (u.Contains('%') && values[^1] > 150)
        {
            return AxisKind.Load;
        }
        return null;
    }

    /// <summary>Breakpoints at or below <paramref name="from"/> stay; the rest are spread to end at <paramref name="newTop"/>.</summary>
    public static IReadOnlyList<double> Stretch(IReadOnlyList<double> values, double from, double newTop)
    {
        var oldTop = values[^1];
        if (oldTop <= from)
        {
            return values;
        }
        return values.Select(v => v <= from ? v : from + ((v - from) * (newTop - from) / (oldTop - from))).ToList();
    }

    /// <summary>What stretching each axis would give, after rounding to what the ECU can store.</summary>
    public static IReadOnlyList<AxisStretch> Plan(IReadOnlyList<StoredAxis> axes, double from, double newTop)
    {
        var plans = new List<AxisStretch>();
        foreach (var axis in axes)
        {
            if (axis.Values[^1] <= from)
            {
                plans.Add(new(axis, axis.Values, $"its top point ({axis.Values[^1]:0.#}) is not above {from:0.#}, so there is nothing to spread"));
                continue;
            }
            if (newTop > axis.MaxStorable + 1e-6)
            {
                plans.Add(new(axis, axis.Values,
                    $"it can store at most {axis.MaxStorable:0.##} {axis.Units}" + (axis.Kind == AxisKind.Load && axis.MaxStorable < 200
                        ? " (an 8-bit load axis; only KFZW, KFZW2 and KFZWMS have the 16-bit load axis patch)"
                        : "")));
                continue;
            }
            var wanted = Stretch(axis.Values, from, newTop);
            var stored = wanted.Select(v => axis.Math.Evaluate(MapValues.ToRaw(axis.Math, axis.Data, v))).ToList();
            var rising = stored.Zip(stored.Skip(1)).All(p => p.Second > p.First);
            plans.Add(rising
                ? new(axis, stored, null)
                : new(axis, axis.Values, "after rounding to the ECU's step size two points would be equal; use a smaller change or a lower \"from\" value"));
        }
        return plans;
    }

    /// <summary>Applies the plans that have no problem. Returns one line per axis changed or skipped.</summary>
    public static IReadOnlyList<string> Apply(TuneSession session, IEnumerable<AxisStretch> plans, bool reinterpolate)
    {
        var lines = new List<string>();
        foreach (var plan in plans)
        {
            if (plan.Problem is not null)
            {
                lines.Add($"Skipped {plan.Axis.Label}: {plan.Problem}.");
                continue;
            }
            var result = AxisEditor.SetStored(session, plan.Axis.Data, plan.Axis.Math, plan.NewValues, reinterpolate);
            lines.Add($"0x{plan.Axis.Data.Address:X} now {plan.NewValues[0]:0.#} to {plan.NewValues[^1]:0.#} {plan.Axis.Units}; maps moved: "
                + string.Join(", ", result.Users.Select(u => u.Map).Distinct())
                + (result.Notes.Count > 0 ? " (" + string.Join(" ", result.Notes) + ")" : ""));
        }
        return lines;
    }
}
