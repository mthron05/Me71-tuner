using Me71Tuner.Core.Rom;
using Me71Tuner.Core.Xdf;

namespace Me71Tuner.Core.Tuning;

/// <summary>
/// Fixes known mistakes in the community 8D0907551M definitions when a file is opened. Your .xdf file isn't changed.
///
/// Each fix was found by following the ECU code to the address it really reads: ME7 looks an axis up once, stores
/// the position, and every map that uses that position shares the axis. Some definitions point a map at a
/// different axis (usually one with similar numbers), so the map showed the wrong rpm or temperature points, and
/// editing or re-interpolating that axis changed some other map's data instead. For example 8D0907551M-20190711
/// gives KFTARX the axis of KFPEDR, the reverse gear pedal map.
///
/// The FKSTT, KFDYES, TTEGA, TWDDTV, FWFTBRTA and RLLRTMO fixes come from Bosch's own definition of software 0002.
///
/// A fix only applies when the map's data address and the wrong address both match exactly, and the image has
/// the right number of points stored in front of the right axis. Anything else is left as the definition has it.
/// </summary>
public static class DefinitionCorrections
{
    /// <summary>An axis the definition takes from the wrong place.</summary>
    /// <param name="Data">File offset of the map's values.</param>
    /// <param name="IsX">Whether it's the map's x axis (else y).</param>
    /// <param name="Wrong">File offset of the axis in the definition.</param>
    /// <param name="Right">File offset of the axis the ECU code uses.</param>
    private sealed record AxisFix(int Data, bool IsX, int Wrong, int Right);

    private const int IdleTemperatureAxis = 0x18303;
    private const int WrongIdleTemperatureAxis = 0x1830A;
    private const int KfnllnstData = 0x19A21;
    private const int WrongKfnllnstData = 0x19A1B;

    private static readonly AxisFix[] AxisFixes =
    [
        // Read with the 16-bit rpm axis at 0x12AB6. 0x15FD8 is KFPEDR's, 0x12AE2 is the boost PID maps'.
        new(0x1DBD2, false, 0x15FD8, 0x12AB6), // KFTARX
        new(0x1DC52, false, 0x15FD8, 0x12AB6), // KFTARXZK
        new(0x1DA52, false, 0x15FD8, 0x12AB6), // KFFLLDE
        new(0x1DAD2, false, 0x15FD8, 0x12AB6), // KFFSLDE
        new(0x19749, false, 0x12AE2, 0x12AB6), // KFWPLGTA

        // Read with the 8-bit rpm axis at 0x10085. 0x197B6 belongs to KFLDRXO only (same numbers in a stock file).
        new(0x19816, false, 0x197B6, 0x10085), // KFLDHBN and its psi / mbar views
        new(0x19856, true, 0x197B6, 0x10085), // LDORXN
        new(0x1985E, true, 0x197B6, 0x10085), // LDPBN
        new(0x197E2, true, 0x197B6, 0x10085), // TABLDOBN
        new(0x197EA, true, 0x197B6, 0x10085), // TLDOBAN
        new(0x19866, true, 0x197B6, 0x10085), // RLKRLDA

        new(0x19A7C, true, WrongIdleTemperatureAxis, IdleTemperatureAxis), // NLLM
        new(0x19A58, true, WrongIdleTemperatureAxis, IdleTemperatureAxis), // NFSM
        new(0x19A5F, true, WrongIdleTemperatureAxis, IdleTemperatureAxis), // NLL2M_0_A
        new(0x19A65, true, WrongIdleTemperatureAxis, IdleTemperatureAxis), // NLL2M_1_A
        new(KfnllnstData, true, WrongIdleTemperatureAxis, IdleTemperatureAxis), // KFNLLNST

        new(0x18CEF, true, 0x10165, 0x10158), // KFFWL_0_A
        new(0x18D7F, true, 0x10165, 0x10158), // KFFWL_1_A
        new(0x11F8D, true, 0x11F34, 0x11F40), // WPEDKO
        new(0x14129, true, 0x1407E, 0x14075), // KFMDZOF_UM

        // The two FKSTT curves each have their own temperature axis right in front of them; the definitions swap them.
        new(0x14FA8, true, 0x14FC1, 0x14F9B), // first curve (Bosch FKSTT_0_A, the community XDFs call it FKSTT_1_A)
        new(0x14FCE, true, 0x14F9B, 0x14FC1), // second curve (Bosch FKSTT_1_A, the community XDFs call it FKSTT_0_A)

        new(0x1CB3E, false, 0x18278, 0x18267), // KFDYES. 0x18278 is the axis of AZKELDYN, DRLKRAN and others
    ];

    /// <summary>The definition with the known mistakes fixed, and one line per map that was changed.</summary>
    public static (XdfDefinition Definition, IReadOnlyList<string> Notes) Apply(XdfDefinition definition, RomImage image)
    {
        if (image.Length != RomImage.Me71FlashSize)
        {
            return (definition, []);
        }
        var notes = new List<string>();
        var tables = new List<XdfTable>(definition.Tables.Count);
        foreach (var original in definition.Tables)
        {
            var (table, what) = original.IsSupported ? Fix(original, image) : (original, []);
            tables.Add(table);
            if (what.Count > 0)
            {
                var note = $"{original.Title}: {string.Join("; ", what)}";
                if (!notes.Contains(note))
                {
                    notes.Add(note);
                }
            }
        }
        return notes.Count == 0 ? (definition, notes) : (definition with { Tables = tables }, notes);
    }

    private static (XdfTable Table, List<string> What) Fix(XdfTable table, RomImage image)
    {
        var what = new List<string>();

        if (table is { Title: "KFNLLNST", Rows: 6, Columns: 6, Data: { Address: WrongKfnllnstData, ElementSizeBits: 8 } })
        {
            table = table with { Data = table.Data with { Address = KfnllnstData } };
            what.Add($"values are at 0x{KfnllnstData:X}, not 0x{WrongKfnllnstData:X}");
        }

        foreach (var fix in AxisFixes.Where(f => f.Data == table.Data.Address))
        {
            var axis = fix.IsX ? table.XAxis : table.YAxis;
            if (axis?.Data is not { } data || data.Address != fix.Wrong || StoredPointCount(image, fix.Right, data) != data.Columns)
            {
                continue;
            }
            var moved = axis with { Data = data with { Address = fix.Right } };
            table = fix.IsX ? table with { XAxis = moved } : table with { YAxis = moved };
            what.Add($"{(fix.IsX ? "x" : "y")} axis is at 0x{fix.Right:X}, not 0x{fix.Wrong:X}");
        }

        switch (table.Data.Address)
        {
            // The ECU looks up coolant temperature along x and time since start along y.
            case KfnllnstData when table.XAxis is { Data.Address: IdleTemperatureAxis } x && table.YAxis is { Data: not null } y
                && !ColdStart.IsTemperatureUnit(x.Units) && ColdStart.IsTemperatureUnit(y.Units):
                table = table with
                {
                    XAxis = x with { Units = y.Units, Math = y.Math },
                    YAxis = y with { Units = x.Units, Math = x.Math },
                };
                what.Add("x is temperature and y is time, not the other way round");
                break;

            // KFWWNS: temperature along x, time along y.
            case 0x1C01C when table.XAxis is { Data: { Address: 0x1C004, Columns: 8 } } time && table.YAxis is { Data: { Address: 0x1C014, Columns: 8 } } temperature:
                table = table with { XAxis = temperature, YAxis = time };
                what.Add("x is temperature and y is time, not the other way round");
                break;

            // KFMLDMX: an rpm axis with a temperature's -48 offset.
            case 0x1BA86 when table.XAxis is { Data.Address: 0x1BA76 } rpm && Math.Abs(rpm.Math.Evaluate(0) + 48) < 0.001:
                table = table with { XAxis = rpm with { Math = Expression.Parse("0.25 * X") } };
                what.Add("rpm axis read 48 rpm low");
                break;

            // KFPRG: the ECU has 6 rows (its header says 6 x 10); some definitions only list 3.
            case 0x1BD2E when table is { Rows: 3, Columns: 10, YAxis.Data: { Address: 0x1BD0E, ElementSizeBits: 16 } angle }
                && image.Bytes[0x1BD0A] == 6 && image.Bytes[0x1BD0B] == 0:
                table = table with
                {
                    Data = table.Data with { Rows = 6 },
                    YAxis = table.YAxis! with { Count = 6, Data = angle with { Columns = 6 } },
                };
                what.Add("has 6 rows, not 3");
                break;

            // The warm-up lambda blend uses the byte at 0x18F6A; 0x1C3EE is a different filter further on.
            case 0x1C3EE when table is { Title: "ZKWLAFWL", IsConstant: true }:
                table = table with
                {
                    Data = new EmbeddedData(0x18F6A, 8, Signed: false, LsbFirst: false, ColumnMajor: false, 1, 1),
                    Math = Expression.Parse("25.6 / X"),
                    Units = "s",
                };
                what.Add("value is at 0x18F6A, not 0x1C3EE");
                break;

            // Two times read from an unrelated setting that holds the same number in a stock file.
            case 0x1C732 when table is { Title: "TTEGA", IsConstant: true }:
                table = table with { Data = table.Data with { Address = 0x1C33E } };
                what.Add("value is at 0x1C33E, not 0x1C732 (TABSTKHX)");
                break;
            case 0x1B590 when table is { Title: "TWDDTV", IsConstant: true }:
                table = table with { Data = table.Data with { Address = 0x1B64A } };
                what.Add("value is at 0x1B64A, not 0x1B590 (MLOSTEST)");
                break;

            // Curves with one row: the one-point y axis is a byte of another setting (FDVANS, DTMR).
            case 0x1886A when table is { Rows: 1, YAxis: { Count: 1, Data.Address: 0x18859 } }:
            case 0x19F98 when table is { Rows: 1, YAxis: { Count: 1, Data.Address: 0x19F8D } }:
                table = table with { YAxis = table.YAxis! with { Data = null, Labels = [] } };
                what.Add("is a curve and has no y axis");
                break;

            // 16-bit values listed as 8-bit: anything above 255 couldn't be entered.
            case 0x156AA or 0x15468 when table is { IsConstant: true, Data.ElementSizeBits: 8 }:
                table = table with { Data = table.Data with { ElementSizeBits = 16, LsbFirst = true } };
                what.Add("is a 16-bit value, not 8-bit");
                break;

            // Times stored as a rate per step, so a bigger number is a shorter time.
            case 0x1631E or 0x16324 when table.Math.Text.Trim() == "X" && table.Units == "s":
                table = table with { Math = Expression.Parse("655.36 / X"), DecimalPlaces = Math.Max(table.DecimalPlaces, 2) };
                what.Add("time is 655.36 / stored value");
                break;
            case 0x197E2 when table.Math.Text.Trim() == "X" && table.Units == "s":
                table = table with { Math = Expression.Parse("12.8 / X"), DecimalPlaces = Math.Max(table.DecimalPlaces, 2) };
                what.Add("time is 12.8 / stored value");
                break;
        }
        return (table, what);
    }

    /// <summary>ME7 stores the number of points right before each axis: one byte for 8-bit axes, one word for 16-bit ones.</summary>
    private static int StoredPointCount(RomImage image, int axisAddress, EmbeddedData axis) => axis.ElementSizeBits switch
    {
        8 => image.Bytes[axisAddress - 1],
        16 => image.Bytes[axisAddress - 2] | (image.Bytes[axisAddress - 1] << 8),
        _ => -1,
    };
}
