using Me71Tuner.Core.Xdf;

namespace Me71Tuner.Core.Tuning;

/// <summary>Removed hardware the ECU can be told about, so it stops driving and diagnosing it.</summary>
public enum HardwareDelete
{
    /// <summary>Exhaust gas temperature sensors: CDATS = 0, CDATR = 0 and CATR = 0 (EGT closed-loop regulation off).
    /// The modelled exhaust temperature and its component-protection enrichment stay as they are.</summary>
    EgtSensors,

    /// <summary>N249 diverter (recirculation) valve: its ESKONF bit pair set to 11, "diagnosis not active"
    /// (Bosch function sheet, DEKON 40.10: 00 = diagnosis with OBD fault storage ... 11 = diagnosis not active;
    /// the first name listed for a byte is bits 7-6).</summary>
    N249,
}

/// <summary>
/// Turns the supported hardware deletes on and off in a session's working copy. Each delete only changes
/// essential maps (CDATS, CDATR, CATR, ESKONF), so the edits show in the map list, count as changes, are saved in
/// profiles and can be reverted like any other edit. Turning a delete off puts back the stock (baseline) values.
/// </summary>
public static class HardwareDeletes
{
    /// <summary>ESKONF byte that holds N249 (description: "Byte5 HSH2 N249 EV2 N75", first name in the top bits).</summary>
    public const int N249Byte = 5;

    /// <summary>N249's two bits in <see cref="N249Byte"/>; both set means "diagnosis not active".</summary>
    public const long N249Mask = 0x30;

    private static readonly string[] EgtMaps = ["CDATS", "CDATR", "CATR"];

    public static string DisplayName(HardwareDelete delete) => delete switch
    {
        HardwareDelete.EgtSensors => "EGT sensors removed",
        HardwareDelete.N249 => "N249 diverter valve removed",
        _ => delete.ToString(),
    };

    /// <summary>Why this delete can't be used with the session's definition, or null if it can.</summary>
    public static string? Problem(TuneSession session, HardwareDelete delete)
    {
        foreach (var name in MapsFor(delete))
        {
            var map = session.Get(name);
            if (!map.IsAvailable)
            {
                return $"{name}: {map.Problem}";
            }
        }
        if (delete == HardwareDelete.N249)
        {
            var data = session.Get("ESKONF").Table!.Data;
            if (data.ElementSizeBits != 8 || data.Count < N249Byte + 1)
            {
                return "ESKONF in this definition isn't the expected list of bytes.";
            }
        }
        return null;
    }

    public static IReadOnlyList<string> MapsFor(HardwareDelete delete) =>
        delete == HardwareDelete.EgtSensors ? EgtMaps : ["ESKONF"];

    public static bool IsOn(TuneSession session, HardwareDelete delete)
    {
        if (Problem(session, delete) is not null)
        {
            return false;
        }
        return delete switch
        {
            HardwareDelete.EgtSensors => EgtMaps.All(n => Raw(session, n, 0) == 0),
            HardwareDelete.N249 => (EskonfByte(session) & N249Mask) == N249Mask,
            _ => false,
        };
    }

    public static void Set(TuneSession session, HardwareDelete delete, bool on)
    {
        if (Problem(session, delete) is { } problem)
        {
            throw new InvalidOperationException(problem);
        }
        switch (delete)
        {
            case HardwareDelete.EgtSensors:
                foreach (var name in EgtMaps)
                {
                    var data = Data(session, name);
                    session.Working.WriteRaw(data, 0, 0, on ? 0 : session.Baseline.ReadRaw(data, 0, 0));
                }
                break;
            case HardwareDelete.N249:
            {
                var current = EskonfByte(session);
                var baseline = Index(session, out var row, out var col) is var data
                    ? session.Baseline.ReadRaw(data, row, col)
                    : 0;
                var value = on ? current | N249Mask : (current & ~N249Mask) | (baseline & N249Mask);
                session.Working.WriteRaw(data, row, col, value);
                break;
            }
        }
    }

    private static EmbeddedData Data(TuneSession session, string name) => session.Get(name).Table!.Data;

    private static long Raw(TuneSession session, string name, int index) => session.Working.ReadRaw(Data(session, name), index, 0);

    private static EmbeddedData Index(TuneSession session, out int row, out int col)
    {
        var data = Data(session, "ESKONF");
        // ESKONF is a single column (or single row) of bytes; byte N is element N either way.
        (row, col) = data.Rows >= data.Columns ? (N249Byte, 0) : (0, N249Byte);
        return data;
    }

    private static long EskonfByte(TuneSession session)
    {
        var data = Index(session, out var row, out var col);
        return session.Working.ReadRaw(data, row, col);
    }
}
