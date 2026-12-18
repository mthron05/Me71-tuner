using System.Globalization;

namespace Me71Tuner.Core.Logging;

/// <summary>
/// A data log read from a CSV file: ME7Logger's own output, or any CSV whose header row names the columns
/// (for example a wideband logger merged in). ME7Logger writes some header text, then a row of variable names
/// starting with "TimeStamp", then rows of aliases and units, then the samples.
/// </summary>
public sealed class LogFile
{
    private readonly Dictionary<string, int> _columnIndex;

    private LogFile(string source, IReadOnlyList<string> names, IReadOnlyList<IReadOnlyList<string>> extraHeaders, List<double[]> rows)
    {
        Source = source;
        Columns = names;
        Samples = rows;
        _columnIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < names.Count; i++)
        {
            _columnIndex.TryAdd(names[i], i);
        }
        // Aliases (and anything else in header rows) also find a column, but never shadow a variable name.
        foreach (var header in extraHeaders)
        {
            for (var i = 0; i < header.Count && i < names.Count; i++)
            {
                if (header[i].Length > 0)
                {
                    _columnIndex.TryAdd(header[i], i);
                }
            }
        }
    }

    public string Source { get; }

    /// <summary>Full path of the file the log was read from, when it came from a file.</summary>
    public string? FilePath { get; private init; }

    /// <summary>
    /// True when the log's pressures were doubled on load. A car running the 5120 patch, logged with a logger
    /// definition made for an unpatched file, logs every pressure at half its real value (ambient reads ~490 mbar).
    /// </summary>
    public bool PressuresDoubled { get; private set; }

    /// <summary>Pressure variables that the 5120 patch halves.</summary>
    internal static readonly string[] PressureColumns =
    [
        "pu", "pu_w", "pus", "pus_w", "plsol", "plsol_w", "pvdkds", "pvdkds_w", "pvdks", "pvdks_w", "pvdk", "pvdk_w",
        "ps", "ps_w", "pssol", "pssol_w", "psrlmx_w", "BaroPressure", "BoostPressureDesired", "BoostPressureActual",
    ];

    private static readonly string[] AmbientColumns = ["pus_w", "pus", "pu_w", "pu", "BaroPressure", "AmbientPressure"];

    /// <summary>Variable names from the header row, in column order.</summary>
    public IReadOnlyList<string> Columns { get; }

    /// <summary>Numeric samples; a cell that couldn't be read is NaN.</summary>
    public IReadOnlyList<double[]> Samples { get; }

    /// <summary>Column index for a variable name or alias (case-insensitive), or -1.</summary>
    public int IndexOf(string name)
    {
        if (_columnIndex.TryGetValue(name, out var i))
        {
            return i;
        }
        // "Wastegate duty cycle", "WastegateDutyCycle" and "wastegate_duty_cycle" are the same column.
        var wanted = Normalize(name);
        foreach (var (key, index) in _columnIndex)
        {
            if (Normalize(key) == wanted)
            {
                return index;
            }
        }
        return -1;
    }

    private static string Normalize(string name) =>
        new(name.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    /// <summary>The first of <paramref name="names"/> present in the log, or -1.</summary>
    public int IndexOfAny(params string[] names)
    {
        foreach (var name in names)
        {
            var i = IndexOf(name);
            if (i >= 0)
            {
                return i;
            }
        }
        return -1;
    }

    /// <summary>All columns whose name starts with <paramref name="prefix"/> (e.g. one knock-retard column per cylinder).</summary>
    public IReadOnlyList<int> IndexesStartingWith(string prefix) =>
        Columns.Select((n, i) => (n, i)).Where(c => c.n.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).Select(c => c.i).ToList();

    public static LogFile Load(string path)
    {
        var log = Parse(File.ReadAllLines(path), Path.GetFileName(path));
        return new LogFile(log, Path.GetFullPath(path));
    }

    private LogFile(LogFile other, string filePath)
    {
        Source = other.Source;
        Columns = other.Columns;
        Samples = other.Samples;
        _columnIndex = other._columnIndex;
        FilePath = filePath;
        PressuresDoubled = other.PressuresDoubled;
    }

    /// <summary>
    /// Ambient pressure can't really be 300-700 mbar (that's above 3,000 m altitude), so such a log came from a
    /// 5120-patched ECU with an unpatched logger definition: double every pressure column.
    /// </summary>
    private void FixHalvedPressures()
    {
        var ambient = IndexOfAny(AmbientColumns);
        if (ambient < 0)
        {
            return;
        }
        var values = Samples.Select(r => r[ambient]).Where(v => !double.IsNaN(v) && v > 0).OrderBy(v => v).ToList();
        if (values.Count == 0)
        {
            return;
        }
        var median = values[values.Count / 2];
        if (median is < 300 or > 700)
        {
            return;
        }
        var columns = PressureColumns.Select(IndexOf).Where(i => i >= 0).Distinct().ToList();
        foreach (var row in Samples)
        {
            foreach (var c in columns)
            {
                row[c] *= 2;
            }
        }
        PressuresDoubled = true;
    }

    public static LogFile Parse(IReadOnlyList<string> lines, string source = "log")
    {
        var delimiter = DetectDelimiter(lines);
        var split = lines.Select(l => Split(l, delimiter)).ToList();

        // Header row: ME7Logger's "TimeStamp, ..." row, or else the last non-numeric row with several
        // fields before the first numeric row.
        var firstData = split.FindIndex(f => f.Count >= 2 && f.All(IsNumberOrEmpty) && f.Any(x => x.Length > 0));
        if (firstData < 0)
        {
            throw new InvalidDataException($"{source}: no rows of numbers found. Is this a CSV log?");
        }
        var header = split.FindIndex(f => f.Count >= 2 && f[0].Equals("TimeStamp", StringComparison.OrdinalIgnoreCase));
        if (header < 0 || header > firstData)
        {
            header = Enumerable.Range(0, firstData).Reverse().FirstOrDefault(i => split[i].Count >= 2, -1);
            // Skip back over a units row to the names row when both are present (names, then units).
            while (header > 0 && split[header - 1].Count == split[header].Count && LooksLikeUnits(split[header]))
            {
                header--;
            }
        }
        if (header < 0)
        {
            throw new InvalidDataException($"{source}: no header row with column names found.");
        }

        var names = split[header];
        var extra = split.Skip(header + 1).Take(firstData - header - 1).Where(f => f.Count > 1).ToList();
        var rows = new List<double[]>();
        for (var i = firstData; i < split.Count; i++)
        {
            var fields = split[i];
            if (fields.Count < 2 || !fields.All(IsNumberOrEmpty))
            {
                continue;
            }
            var row = new double[names.Count];
            for (var c = 0; c < names.Count; c++)
            {
                row[c] = c < fields.Count && TryNumber(fields[c], out var v) ? v : double.NaN;
            }
            rows.Add(row);
        }
        var log = new LogFile(source, names, extra, rows);
        log.FixHalvedPressures();
        return log;
    }

    private static char DetectDelimiter(IReadOnlyList<string> lines)
    {
        var sample = lines.Take(200).ToList();
        int Count(char c) => sample.Sum(l => l.Count(ch => ch == c));
        return Count(';') > Count(',') ? ';' : Count('\t') > Count(',') ? '\t' : ',';
    }

    private static List<string> Split(string line, char delimiter) =>
        line.Split(delimiter).Select(f => f.Trim().Trim('"').Trim()).ToList();

    private static bool LooksLikeUnits(IReadOnlyList<string> fields) =>
        fields.Count(f => f is "" or "s" or "%" or "1/min" or "rpm" or "hPa" or "mbar" or "kg/h" or "V" or "ms" or "°C" or "C" or "-" or "°KW" or "km/h" or "grad KW")
        >= Math.Max(2, fields.Count / 2);

    private static bool IsNumberOrEmpty(string s) => s.Length == 0 || TryNumber(s, out _);

    private static bool TryNumber(string s, out double value) =>
        double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
}
