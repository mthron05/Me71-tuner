using Me71Tuner.Core.Tuning;

namespace Me71Tuner.Core.Logging;

/// <summary>Fuelling measured in one coolant temperature band during warm-up.</summary>
/// <param name="FuelError">Logged fuel correction for the band: trim × (lambda measured ÷ lambda wanted).
/// Above 1 means the engine wanted more fuel than the maps gave it. Null when nothing in the log measures it.</param>
public sealed record ColdStartBand(double FromC, double ToC, int Samples, double? LambdaMeasured, double? LambdaWanted, double? Trim, double? FuelError);

public sealed record ColdStartReport(
    IReadOnlyList<LogFinding> Findings,
    IReadOnlyList<ColdStartBand> Bands,
    double? StartTempC,
    double? CrankSeconds,
    double? FlareRpm);

/// <summary>
/// Reads a log that begins with the key turned on a cold engine. It reports how long it cranked, the rpm flare, dips
/// or stalls, and the fuel error by coolant temperature during warm-up. It never picks values: the per-band fuel error
/// is arithmetic on what was logged, and you decide whether to use it as multipliers in the cold start tool.
/// </summary>
public static class ColdStartAnalyzer
{
    private static readonly string[] Time = ["TimeStamp", "time"];
    private static readonly string[] Rpm = ["nmot_w", "nmot", "EngineSpeed"];
    private static readonly string[] Coolant = ["tmot", "tmot_w", "CoolantTemperature", "EngineTemperature"];
    private static readonly string[] LambdaActual = ["lamsoni_w", "lamsoni", "LambdaActual"];
    private static readonly string[] LambdaWanted = ["lamsbg_w", "lamsbg", "lambts", "LambdaSpecified", "LambdaRequested"];
    private static readonly string[] Trim = ["fr_w", "fr", "FuelTrimShortTerm"];

    /// <summary>The variables this check uses, for the logger config.</summary>
    public static IReadOnlyList<string> WantedVariables { get; } = ["nmot_w", "tmot", "tans", "lamsoni_w", "lamsbg_w", "fr_w", "B_lr", "zwout", "ti_b1", "rl_w"];

    public static ColdStartReport Analyze(LogFile log, string? widebandColumn = null, double bandWidthC = 10, int minSamplesPerBand = 10)
    {
        var findings = new List<LogFinding>();
        var bands = new List<ColdStartBand>();
        var t = log.IndexOfAny(Time);
        var n = log.IndexOfAny(Rpm);
        var tm = log.IndexOfAny(Coolant);
        if (n < 0 || tm < 0)
        {
            findings.Add(new(LogSeverity.Warning, "Cold start", "The log needs engine speed (nmot_w) and coolant temperature (tmot)."));
            return new ColdStartReport(findings, bands, null, null, null);
        }
        var wb = widebandColumn is null ? -1 : log.IndexOf(widebandColumn);
        var la = wb >= 0 ? wb : log.IndexOfAny(LambdaActual);
        var lw = log.IndexOfAny(LambdaWanted);
        var fr = log.IndexOfAny(Trim);
        var rows = log.Samples;
        double TimeAt(int i) => t >= 0 && !double.IsNaN(rows[i][t]) ? rows[i][t] : i * 0.1;

        // Cranking: first sample turning (> 30 rpm) to the first sample clearly running (> 500 rpm).
        var crankStart = Enumerable.Range(0, rows.Count).FirstOrDefault(i => rows[i][n] > 30, -1);
        var running = crankStart < 0 ? -1 : Enumerable.Range(crankStart, rows.Count - crankStart).FirstOrDefault(i => rows[i][n] > 500, -1);
        double? startTemp = crankStart >= 0 ? rows[crankStart][tm] : rows.Count > 0 ? rows[0][tm] : null;
        double? crank = null;
        double? flare = null;
        if (crankStart < 0)
        {
            findings.Add(new(LogSeverity.Info, "Cold start", "The engine never turned in this log."));
        }
        else if (crankStart > 0 && rows[0][n] > 500)
        {
            findings.Add(new(LogSeverity.Info, "Cold start", "The log starts with the engine already running, so cranking can't be measured. Start logging with the key on, engine off."));
        }
        else if (running < 0)
        {
            findings.Add(new(LogSeverity.Warning, "Cold start", "The engine cranked but never ran above 500 rpm in this log (no start)."));
        }
        else
        {
            crank = TimeAt(running) - TimeAt(crankStart);
            var flareEnd = Enumerable.Range(running, rows.Count - running).TakeWhile(i => TimeAt(i) - TimeAt(running) <= 5).ToList();
            flare = flareEnd.Max(i => rows[i][n]);
            findings.Add(new(LogSeverity.Info, "Cold start",
                $"Started at {startTemp:0} °C coolant: cranked {crank:0.0} s, flare peak {flare:0} rpm in the first 5 s."));

            // Stall or dip after it ran.
            var settled = Enumerable.Range(running, rows.Count - running).Where(i => TimeAt(i) - TimeAt(running) is > 5 and <= 60).Select(i => rows[i][n]).ToList();
            var stalled = Enumerable.Range(running, rows.Count - running).FirstOrDefault(i => rows[i][n] < 300, -1);
            if (stalled >= 0)
            {
                findings.Add(new(LogSeverity.Warning, "Cold start", $"Stalled (below 300 rpm) {TimeAt(stalled) - TimeAt(running):0.0} s after it started, at {rows[stalled][tm]:0} °C."));
            }
            else if (settled.Count > 5)
            {
                var sorted = settled.OrderBy(x => x).ToList();
                var median = sorted[sorted.Count / 2];
                var low = sorted[0];
                if (low < median * 0.75)
                {
                    findings.Add(new(LogSeverity.Warning, "Cold start", $"Idle dipped to {low:0} rpm in the first minute (typical {median:0} rpm)."));
                }
            }
        }

        // Fuel error by coolant band while warming up (from the moment it runs).
        var from = Math.Max(0, running);
        if (la < 0 && fr < 0)
        {
            findings.Add(new(LogSeverity.Info, "Warm-up fuel", "Log lambda (lamsoni_w and lamsbg_w, or a wideband) or fuel trim (fr_w) to see warm-up fuelling by temperature."));
        }
        else
        {
            if (wb < 0 && la >= 0)
            {
                findings.Add(new(LogSeverity.Info, "Warm-up fuel",
                    "Lambda comes from the stock narrowband sensor, which only reads accurately close to lambda 1 and only once it is hot. A wideband column gives real numbers."));
            }
            var groups = Enumerable.Range(from, rows.Count - from)
                .Where(i => !double.IsNaN(rows[i][tm]) && rows[i][n] > 400)
                .GroupBy(i => Math.Floor(rows[i][tm] / bandWidthC) * bandWidthC)
                .OrderBy(g => g.Key);
            foreach (var g in groups)
            {
                var idx = g.ToList();
                if (idx.Count < minSamplesPerBand)
                {
                    continue;
                }
                double? Mean(int col)
                {
                    if (col < 0)
                    {
                        return null;
                    }
                    var values = idx.Select(i => rows[i][col]).Where(v => !double.IsNaN(v) && v > 0).ToList();
                    return values.Count == 0 ? null : values.Average();
                }
                var lamA = Mean(la);
                var lamW = Mean(lw);
                var trim = Mean(fr);
                double? error = null;
                if (lamA is { } a && lamW is { } w && w > 0)
                {
                    error = (trim ?? 1) * (a / w);
                }
                else if (trim is { } tr)
                {
                    error = tr;
                }
                bands.Add(new ColdStartBand(g.Key, g.Key + bandWidthC, idx.Count, lamA, lamW, trim, error));
            }
            foreach (var band in bands.Where(b => b.FuelError is { } e && Math.Abs(e - 1) >= 0.05))
            {
                findings.Add(new(LogSeverity.Warning, "Warm-up fuel",
                    $"{band.FromC:0} to {band.ToC:0} °C: logged fuel error ×{band.FuelError:0.00} ({(band.FuelError > 1 ? "leaner" : "richer")} than wanted, {band.Samples} samples)."));
            }
        }
        return new ColdStartReport(findings, bands, startTemp, crank, flare);
    }

    /// <summary>Band centres and their logged fuel error, ready to review as cold start tool multipliers.</summary>
    public static IReadOnlyList<TemperaturePoint> AsPoints(ColdStartReport report) =>
        report.Bands.Where(b => b.FuelError is not null).Select(b => new TemperaturePoint((b.FromC + b.ToC) / 2, Math.Round(b.FuelError!.Value, 3))).ToList();
}
