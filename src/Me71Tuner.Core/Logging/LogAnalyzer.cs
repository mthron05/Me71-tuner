using Me71Tuner.Core.Tuning;

namespace Me71Tuner.Core.Logging;

public enum LogSeverity
{
    Info,
    Warning,
}

public sealed record LogFinding(LogSeverity Severity, string Topic, string Text);

/// <summary>
/// One cell the logs point at. Nothing is written until you pick it and press apply.
/// <paramref name="Row"/>/<paramref name="Col"/> index the map as the session reads it.
/// </summary>
public sealed record SuggestedEdit(string Map, int Row, int Col, double Current, double Suggested, string Reason, int Samples)
{
    public double Change => Suggested - Current;
}

public sealed record LogReport(int SampleCount, IReadOnlyList<LogFinding> Findings, IReadOnlyList<SuggestedEdit> Edits, BoostReport? Boost = null);

/// <summary>Thresholds for the analysis. These decide what gets flagged, not what values go in the tune.</summary>
public sealed record LogAnalysisOptions
{
    /// <summary>Pedal (%) at or above which a sample counts as full throttle.</summary>
    public double WotPedalPercent { get; init; } = 90;

    /// <summary>Knock retard (°) on any cylinder that counts as a knock event.</summary>
    public double KnockRetardThreshold { get; init; } = 1.0;

    /// <summary>Knock events needed in one KFZW cell before a timing change is suggested there.</summary>
    public int MinKnockEventsPerCell { get; init; } = 2;

    /// <summary>Width (V) of the MAF voltage groups used for fuel corrections.</summary>
    public double MafBinVolts { get; init; } = 0.1;

    /// <summary>Samples needed in one MAF voltage group before a MLHFM change is suggested.</summary>
    public int MinSamplesPerMafBin { get; init; } = 20;

    /// <summary>Smallest average correction (fraction, 0.02 = 2%) worth suggesting a MLHFM change for.</summary>
    public double MinMafCorrection { get; init; } = 0.02;

    /// <summary>
    /// Name of a wideband lambda column in the log. Only then are full-throttle fuel corrections suggested,
    /// because the stock narrowband sensors can't measure rich mixtures.
    /// </summary>
    public string? WidebandColumn { get; init; }

    public double MaxInjectorDutyPercent { get; init; } = 85;

    public double BoostOvershootHpa { get; init; } = 100;

    /// <summary>Boost within this of the request counts as on target (also marks the end of spool-up).</summary>
    public double BoostOnTargetHpa { get; init; } = 50;

    /// <summary>MAF voltages below this (engine off or stalling) are ignored for MAF scaling.</summary>
    public double MafMinVolts { get; init; } = 0.5;

    public double BoostShortfallHpa { get; init; } = 150;

    public double LoadShortfallPercent { get; init; } = 10;

    public double HotIntakeC { get; init; } = 60;
}

/// <summary>
/// Reads logs against the open tune and points out problems, with cell-by-cell suggestions you can review.
/// The suggestions are arithmetic on what the car logged (knock retard, fuel trims, wideband vs target),
/// never a target picked by the app.
/// </summary>
public static partial class LogAnalyzer
{
    // ME7.1 variable names as ME7Info writes them, with common aliases as fallbacks.
    private static readonly string[] Rpm = ["nmot_w", "nmot", "EngineSpeed"];
    private static readonly string[] Load = ["rl_w", "rl", "EngineLoad"];
    private static readonly string[] LoadRequested = ["rlsol_w", "rlsol", "EngineLoadRequested", "EngineLoadSpecified"];
    private static readonly string[] Boost = ["pvdks_w", "pvdks", "BoostPressureActual"];
    private static readonly string[] BoostRequested = ["pssol_w", "pssol", "BoostPressureDesired", "BoostPressureSpecified"];
    private static readonly string[] Pedal = ["wped_w", "wped", "AccelPedalPosition"];
    private static readonly string[] KnockAverage = ["wkrm", "IgnitionRetardAvg"];
    private static readonly string[] LambdaActual = ["lamsoni_w", "lamsoni", "LambdaActual"];
    private static readonly string[] LambdaRequested = ["lamsbg_w", "lamsbg", "lambts", "LambdaSpecified", "LambdaRequested"];
    private static readonly string[] TrimShort = ["fr_w", "fr", "FuelTrimShortTerm"];
    private static readonly string[] TrimLong = ["fra_w", "fra", "FuelTrimLongTerm"];
    private static readonly string[] ClosedLoop = ["B_lr", "LambdaControlActive"];
    private static readonly string[] MafVolts = ["uhfm_w", "uhfm", "MassAirFlowVoltage"];
    private static readonly string[] InjectorMs = ["ti_b1", "ti_w", "te_w", "FuelInjectorOnTime"];
    private static readonly string[] IntakeTemp = ["tans", "IntakeAirTemperature"];
    private static readonly string[] CamBlend = ["fnwue", "fnwue_w"];
    private static readonly string[] CamAngle = ["wnwi_w", "wnwi1_w", "wnw_w", "CamshaftAngleIntake"];
    private static readonly string[] CamActive = ["B_nw", "B_nwkw"];

    /// <summary>The variables the analysis uses, for setting up the logger.</summary>
    public static IReadOnlyList<string> WantedVariables { get; } =
        new[]
        {
            "nmot_w", "rl_w", "rlsol_w", "pvdks_w", "pssol_w", "wped_w", "wkr_x", "zwout", "lamsoni_w", "lamsbg_w",
            "fr_w", "fra_w", "B_lr", "uhfm_w", "mshfm_w", "ti_b1", "tans", "tmot", "vfzg",
            "fnwue", "ps_w", "rlmxko_w", "ldrlts_w", "fldrrx_w", "rlmax_w", "ldimxa_0", "ldimxa_1", "ldimxa_2", "ldimxa_3", "ldimxa_4",
            "mibas", "miszul", "zwbas",
        }.Concat(BoostAnalyzer.WantedVariables).Distinct().ToList();

    public static LogReport Analyze(TuneSession session, IEnumerable<LogFile> logs, LogAnalysisOptions? options = null)
    {
        options ??= new LogAnalysisOptions();
        var findings = new List<LogFinding>();
        var edits = new List<SuggestedEdit>();
        var logList = logs.ToList();
        var samples = logList.Sum(l => l.Samples.Count);
        if (samples == 0)
        {
            findings.Add(new(LogSeverity.Warning, "Logs", "No samples found."));
            return new LogReport(0, findings, edits);
        }

        var views = logList.Select(l => new View(l)).ToList();
        if (views.All(v => v.Index(Rpm) < 0))
        {
            findings.Add(new(LogSeverity.Warning, "Logs", "No engine speed column (nmot_w) found, so nothing can be placed on a map."));
            return new LogReport(samples, findings, edits);
        }

        AnalyzeKnock(session, views, options, findings, edits);
        AnalyzeFuel(session, views, options, findings, edits);
        var doubled = views.Where(v => v.Log.PressuresDoubled).Select(v => v.Log.Source).ToList();
        if (doubled.Count > 0)
        {
            findings.Add(new(LogSeverity.Info, "Pressures",
                $"{string.Join(", ", doubled)}: ambient pressure was logged at about half its real value, which happens when a " +
                "5120-patched ECU is logged with a logger definition for an unpatched file. All pressures were doubled before analysis. " +
                "Use a 5120-scaled logger definition to log real values."));
        }
        AnalyzeBoostAndLoad(views, options, findings);
        var boost = BoostAnalyzer.Analyze(logList, options.WotPedalPercent, onTargetHpa: 50);
        AddBoostControlFindings(boost, options, findings);
        AnalyzeInjectorsAndIntake(views, options, findings);
        AnalyzeLimiters(views, options, findings);
        AnalyzeAdaptations(views, options, findings);
        AnalyzeMafScale(views, options, findings);
        AnalyzeSensorCeilings(session, views, options, findings);
        AnalyzeTorqueIntervention(views, options, findings);
        return new LogReport(samples, findings, edits, boost);
    }

    private static void AnalyzeKnock(TuneSession session, List<View> views, LogAnalysisOptions o, List<LogFinding> findings, List<SuggestedEdit> edits)
    {
        if (!views.Any(v => v.KnockColumns.Count > 0))
        {
            findings.Add(new(LogSeverity.Info, "Knock", "No knock retard columns (wkr_x...) logged, so timing wasn't checked."));
            return;
        }
        if (!session.TryGetTable("KFZW", out _) || views.All(v => v.Index(Load) < 0))
        {
            findings.Add(new(LogSeverity.Info, "Knock", "Knock was logged but load (rl_w) or KFZW is missing, so it can't be placed on the timing map."));
            return;
        }
        var maps = new[] { "KFZW", "KFZW2" }.Where(m => session.TryGetTable(m, out _)).ToList();
        var axes = maps.ToDictionary(m => m, m => (Rpm: session.YAxis(m), Load: session.XAxis(m)));
        // Per map and cell: worst retard, knock events (a new event starts when retard rises), samples.
        var cells = new Dictionary<(string Map, int Row, int Col), (double Max, int Events, int Samples)>();
        var worst = 0.0;
        var samples = 0;
        var events = 0;
        var camKnown = false;
        var camMissing = false;
        foreach (var v in views)
        {
            var rpm = v.Index(Rpm);
            var load = v.Index(Load);
            if (load < 0 || v.KnockColumns.Count == 0)
            {
                continue;
            }
            var blend = v.Index(CamBlend);
            var camAngle = v.Index(CamAngle);
            var camBit = v.Index(CamActive);
            var hasCam = blend >= 0 || camAngle >= 0 || camBit >= 0;
            camKnown |= hasCam;
            camMissing |= !hasCam;
            var previous = 0.0;
            foreach (var s in v.Log.Samples)
            {
                var retard = v.KnockColumns.Select(c => Math.Abs(s[c])).Where(x => !double.IsNaN(x)).DefaultIfEmpty(0).Max();
                worst = Math.Max(worst, retard);
                var isNewEvent = retard >= o.KnockRetardThreshold && retard - previous >= o.KnockRetardThreshold;
                previous = retard;
                if (retard < o.KnockRetardThreshold || double.IsNaN(s[rpm]) || double.IsNaN(s[load]))
                {
                    continue;
                }
                samples++;
                if (isNewEvent)
                {
                    events++;
                }
                // Which timing map was in use: KFZW with the cam at rest, KFZW2 with the cam adjusted, both while
                // switching (fnwue is the blend between them).
                var share2 = CamShare(s, blend, camAngle, camBit);
                foreach (var map in maps)
                {
                    var inUse = share2 is not { } f || (map == "KFZW" ? f < 0.9 : f > 0.1);
                    if (!inUse)
                    {
                        continue;
                    }
                    var key = (map, Nearest(axes[map].Rpm, s[rpm]), Nearest(axes[map].Load, s[load]));
                    var prev = cells.GetValueOrDefault(key);
                    cells[key] = (Math.Max(prev.Max, retard), prev.Events + (isNewEvent ? 1 : 0), prev.Samples + 1);
                }
            }
        }
        if (samples == 0)
        {
            findings.Add(new(LogSeverity.Info, "Knock", $"No knock retard at or above {o.KnockRetardThreshold:0.##}° (most seen: {worst:0.##}°)."));
            return;
        }
        var perMap = maps.Select(m => (Map: m, Cells: cells.Count(c => c.Key.Map == m))).Where(m => m.Cells > 0).ToList();
        findings.Add(new(LogSeverity.Warning, "Knock",
            $"{events} knock events ({samples} samples) with {o.KnockRetardThreshold:0.##}° or more retard, worst {worst:0.##}°, in "
            + string.Join(" and ", perMap.Select(m => $"{m.Cells} {m.Map} cells")) + "."
            + (camKnown ? " Each event is placed on the timing map that was in use, from the logged cam state." : "")));
        if (camMissing)
        {
            findings.Add(new(LogSeverity.Info, "Knock",
                "Cam state (fnwue, or the intake cam angle) wasn't logged" + (camKnown ? " in every log" : "") +
                ", so knock there is put on both KFZW (cam at rest) and KFZW2 (cam adjusted). Log fnwue to split it."));
        }

        var single = cells.Count(c => c.Value.Events < o.MinKnockEventsPerCell);
        foreach (var map in maps)
        {
            session.TryGetTable(map, out var table);
            var values = session.ReadWorking(map);
            var step = Math.Abs(table.Math.Evaluate(1) - table.Math.Evaluate(0));
            foreach (var ((_, row, col), (max, count, _)) in cells.Where(c => c.Key.Map == map && c.Value.Events >= o.MinKnockEventsPerCell).OrderBy(c => c.Key))
            {
                // Take out the retard the ECU already pulled, rounded up to whole stored steps.
                var pull = step > 0 ? Math.Ceiling(max / step) * step : max;
                edits.Add(new SuggestedEdit(map, row, col, values[row, col], values[row, col] - pull,
                    $"{count} knock events, retard up to {max:0.##}° at {axes[map].Rpm[row]:0} rpm / {axes[map].Load[col]:0.#}% load", count));
            }
        }
        if (single > 0)
        {
            findings.Add(new(LogSeverity.Info, "Knock",
                $"{single} cells had fewer than {o.MinKnockEventsPerCell} separate knock events, so no pull is suggested there. "
                + "One event gives about 3° of retard but usually just means that cell is at the limit."));
        }
    }

    /// <summary>Share of KFZW2 in use for one sample (0 = KFZW, 1 = KFZW2), or null when the cam state isn't logged.</summary>
    private static double? CamShare(double[] s, int blend, int camAngle, int camBit)
    {
        if (blend >= 0 && !double.IsNaN(s[blend]))
        {
            return Math.Clamp(s[blend], 0, 1);
        }
        if (camAngle >= 0 && !double.IsNaN(s[camAngle]))
        {
            // About 22° adjusted vs 0° at rest; treat the middle as switching.
            return Math.Clamp((s[camAngle] - 5) / 12, 0, 1);
        }
        if (camBit >= 0 && !double.IsNaN(s[camBit]))
        {
            return s[camBit] >= 0.5 ? 1 : 0;
        }
        return null;
    }

    private static void AnalyzeFuel(TuneSession session, List<View> views, LogAnalysisOptions o, List<LogFinding> findings, List<SuggestedEdit> edits)
    {
        if (!session.TryGetTable("MLHFM", out var mlhfm))
        {
            return;
        }
        if (views.All(v => v.Index(MafVolts) < 0))
        {
            findings.Add(new(LogSeverity.Info, "Fuel", "No MAF voltage (uhfm_w) logged, so the MAF curve wasn't checked."));
            return;
        }
        var curve = session.ReadWorking("MLHFM");
        var horizontal = curve.GetLength(0) == 1;
        var volts = horizontal ? session.XAxis("MLHFM") : session.YAxis("MLHFM");
        var points = volts.Count;

        // Correction factor per MAF voltage group, from part-throttle trims and (if a wideband is named) full throttle.
        var trimBins = new Dictionary<int, (double Sum, int Count)>();
        var wotBins = new Dictionary<int, (double Sum, int Count)>();
        var hadTrims = false;
        var hadWideband = false;
        foreach (var v in views)
        {
            var uhfm = v.Index(MafVolts);
            if (uhfm < 0)
            {
                continue;
            }
            var fr = v.Index(TrimShort);
            var fra = v.Index(TrimLong);
            var lr = v.Index(ClosedLoop);
            var pedal = v.Index(Pedal);
            var wide = o.WidebandColumn is { Length: > 0 } name ? v.Log.IndexOf(name) : -1;
            var target = v.Index(LambdaRequested);
            hadTrims |= fr >= 0;
            hadWideband |= wide >= 0 && target >= 0;
            var rpmCol = v.Index(Rpm);
            foreach (var s in v.Log.Samples)
            {
                var bin = (int)Math.Floor(s[uhfm] / o.MafBinVolts);
                // Engine off or barely turning: the MAF reads nothing useful and trims are stale.
                if (double.IsNaN(s[uhfm]) || s[uhfm] < o.MafMinVolts || (rpmCol >= 0 && !(s[rpmCol] >= 400)))
                {
                    continue;
                }
                var wot = pedal >= 0 && s[pedal] >= o.WotPedalPercent;
                if (fr >= 0 && !wot && (lr < 0 || s[lr] >= 0.5) && !double.IsNaN(s[fr]))
                {
                    var factor = s[fr] * (fra >= 0 && !double.IsNaN(s[fra]) ? s[fra] : 1.0);
                    // Ignore samples where the trims are pinned or nonsense.
                    if (factor is > 0.5 and < 1.5)
                    {
                        var prev = trimBins.GetValueOrDefault(bin);
                        trimBins[bin] = (prev.Sum + factor, prev.Count + 1);
                    }
                }
                if (wide >= 0 && target >= 0 && wot && s[target] > 0.5 && s[wide] > 0.5)
                {
                    // Leaner than asked (ratio > 1) means more air than the MAF curve says.
                    var ratio = s[wide] / s[target];
                    if (ratio is > 0.7 and < 1.3)
                    {
                        var prev = wotBins.GetValueOrDefault(bin);
                        wotBins[bin] = (prev.Sum + ratio, prev.Count + 1);
                    }
                }
            }
        }
        if (!hadTrims)
        {
            findings.Add(new(LogSeverity.Info, "Fuel", "No fuel trims (fr_w, fra_w) logged, so part-throttle MAF scaling wasn't checked."));
        }
        if (!hadWideband)
        {
            findings.Add(new(LogSeverity.Info, "Fuel",
                o.WidebandColumn is null
                    ? "No wideband column chosen, so full-throttle fueling wasn't checked. The stock narrowband sensors can't read rich mixtures."
                    : $"The wideband column \"{o.WidebandColumn}\" or the lambda target (lamsbg_w) wasn't found, so full-throttle fueling wasn't checked."));
        }

        // Combine: per group, use whichever source has more samples.
        var groups = trimBins.Keys.Union(wotBins.Keys)
            .Select(bin =>
            {
                var t = trimBins.GetValueOrDefault(bin);
                var w = wotBins.GetValueOrDefault(bin);
                var useWot = w.Count > t.Count;
                var (sum, count) = useWot ? w : t;
                return (Bin: bin, Factor: count > 0 ? sum / count : 1.0, Count: count, Source: useWot ? "full-throttle wideband vs target" : "fuel trims");
            })
            .Where(g => g.Count >= o.MinSamplesPerMafBin && Math.Abs(g.Factor - 1) >= o.MinMafCorrection)
            .OrderBy(g => g.Bin)
            .ToList();
        if (groups.Count == 0)
        {
            if (hadTrims || hadWideband)
            {
                findings.Add(new(LogSeverity.Info, "Fuel",
                    $"No MAF voltage range was off by {o.MinMafCorrection:P0} or more with at least {o.MinSamplesPerMafBin} samples."));
            }
            return;
        }

        var proposed = new double[points];
        for (var i = 0; i < points; i++)
        {
            proposed[i] = horizontal ? curve[0, i] : curve[i, 0];
        }
        var mlofs = MafScaling.Offset(session);
        var reasons = new Dictionary<int, (string Reason, int Count)>();
        foreach (var g in groups)
        {
            var lo = g.Bin * o.MafBinVolts;
            var hi = lo + o.MafBinVolts;
            for (var i = 0; i < points; i++)
            {
                if (volts[i] >= lo && volts[i] < hi)
                {
                    // Scale the real airflow (MLHFM - MLOFS), not the raw curve (S4wiki MAF scaling).
                    proposed[i] = MafScaling.ScaledPoint(proposed[i], mlofs, g.Factor);
                    reasons[i] = ($"{g.Source} average {(g.Factor - 1):+0.0%;-0.0%} at {lo:0.00}-{hi:0.00} V", g.Count);
                }
            }
        }

        // The MAF curve must never go down. Where a raised range ends above the stock points after it, lift
        // those points just enough to keep the curve rising, and say so.
        var lifted = 0;
        for (var i = 1; i < points; i++)
        {
            if (proposed[i] < proposed[i - 1])
            {
                proposed[i] = proposed[i - 1];
                if (!reasons.ContainsKey(i))
                {
                    reasons[i] = ("raised to keep the MAF curve rising after the change below it", 0);
                    lifted++;
                }
            }
        }
        foreach (var (i, (reason, count)) in reasons.OrderBy(r => r.Key))
        {
            var current = horizontal ? curve[0, i] : curve[i, 0];
            edits.Add(new SuggestedEdit("MLHFM", horizontal ? 0 : i, horizontal ? i : 0, current, proposed[i], reason, count));
        }
        findings.Add(new(LogSeverity.Warning, "Fuel",
            $"MAF curve looks off in {groups.Count} voltage ranges: " +
            string.Join(", ", groups.Select(g => $"{g.Bin * o.MafBinVolts:0.0} V {(g.Factor - 1):+0.0%;-0.0%}")) +
            (lifted > 0 ? $". {lifted} points above them are lifted so the curve keeps rising." : ".")));
    }

    private static void AnalyzeBoostAndLoad(List<View> views, LogAnalysisOptions o, List<LogFinding> findings)
    {
        var boost = new Dictionary<int, (double Sum, double Max, int Count)>();
        var load = new Dictionary<int, (double Sum, int Count)>();
        var hasPedal = views.Any(v => v.Index(Pedal) >= 0);
        if (!hasPedal)
        {
            findings.Add(new(LogSeverity.Info, "Boost", "No pedal position (wped_w) logged, so full-throttle pulls couldn't be picked out."));
            return;
        }
        foreach (var v in views)
        {
            var rpm = v.Index(Rpm);
            var pedal = v.Index(Pedal);
            var act = v.Index(Boost);
            var req = v.Index(BoostRequested);
            var rl = v.Index(Load);
            var rlsol = v.Index(LoadRequested);
            if (pedal < 0)
            {
                continue;
            }
            var hasBoost = act >= 0 && req >= 0;
            // Within each full-throttle stretch, boost below the request before it first reaches it is turbo spool,
            // not a fault; only count shortfalls (boost and load) after that point.
            var spooled = false;
            var lastReq = double.NaN;
            foreach (var s in v.Log.Samples)
            {
                if (s[pedal] < o.WotPedalPercent || double.IsNaN(s[rpm]))
                {
                    spooled = false;
                    lastReq = double.NaN;
                    continue;
                }
                var bin = (int)Math.Round(s[rpm] / 500) * 500;
                var onTarget = true;
                if (hasBoost && !double.IsNaN(s[act]) && !double.IsNaN(s[req]))
                {
                    var d = s[act] - s[req];
                    spooled |= d >= -o.BoostOnTargetHpa;
                    // A request that just collapsed (gear change, limiter, lift) isn't an overshoot.
                    var requestDropped = !double.IsNaN(lastReq) && lastReq - s[req] > 200;
                    lastReq = s[req];
                    if (spooled && !requestDropped)
                    {
                        var p = boost.GetValueOrDefault(bin, (0, double.MinValue, 0));
                        boost[bin] = (p.Sum + d, Math.Max(p.Max, d), p.Count + 1);
                    }
                    onTarget = spooled && Math.Abs(d) <= o.BoostOnTargetHpa * 2;
                }
                if (onTarget && rl >= 0 && rlsol >= 0 && !double.IsNaN(s[rl]) && !double.IsNaN(s[rlsol]))
                {
                    var p = load.GetValueOrDefault(bin);
                    load[bin] = (p.Sum + (s[rl] - s[rlsol]), p.Count + 1);
                }
            }
        }
        if (boost.Count == 0)
        {
            findings.Add(new(LogSeverity.Info, "Boost", "No full-throttle samples with actual and requested boost (pvdks_w, pssol_w) after the turbos spooled."));
        }
        else
        {
            var over = boost.Where(b => b.Value.Max > o.BoostOvershootHpa).OrderBy(b => b.Key).ToList();
            var under = boost.Where(b => b.Value.Count >= 3 && b.Value.Sum / b.Value.Count < -o.BoostShortfallHpa).OrderBy(b => b.Key).ToList();
            if (over.Count > 0)
            {
                findings.Add(new(LogSeverity.Warning, "Boost",
                    "Boost overshoots the request by more than " + $"{o.BoostOvershootHpa:0} hPa at " +
                    string.Join(", ", over.Select(b => $"{b.Key} rpm (+{b.Value.Max:0} hPa)")) + ". Look at KFLDRL, KFLDIMX and the PID maps."));
            }
            if (under.Count > 0)
            {
                findings.Add(new(LogSeverity.Warning, "Boost",
                    "After spool-up, boost falls short of the request at " +
                    string.Join(", ", under.Select(b => $"{b.Key} rpm ({b.Value.Sum / b.Value.Count:0} hPa)")) + ". Check for boost leaks, wastegate duty (ldtvm) and KFLDRL."));
            }
            if (over.Count == 0 && under.Count == 0)
            {
                findings.Add(new(LogSeverity.Info, "Boost", "Full-throttle boost tracks the request within the set limits."));
            }
        }
        var shortLoad = load.Where(b => b.Value.Count >= 3 && b.Value.Sum / b.Value.Count < -o.LoadShortfallPercent).OrderBy(b => b.Key).ToList();
        if (shortLoad.Count > 0)
        {
            findings.Add(new(LogSeverity.Warning, "Load",
                "With boost on target, actual load is well under requested load at " +
                string.Join(", ", shortLoad.Select(b => $"{b.Key} rpm ({b.Value.Sum / b.Value.Count:0.#}%)")) + "."));
        }
    }

    private static void AddBoostControlFindings(BoostReport boost, LogAnalysisOptions o, List<LogFinding> findings)
    {
        if (boost.Pulls.Count == 0)
        {
            return;
        }
        var pidMissing = boost.MissingVariables.Intersect(["ldtvm", "ldptv", "lditv_w", "ldrdtv", "ldimx_w"]).ToList();
        if (pidMissing.Count > 0)
        {
            findings.Add(new(LogSeverity.Info, "Boost PID", $"Not logged: {string.Join(", ", pidMissing)}. Log them to see N75 duty and the P, I and D terms."));
        }
        foreach (var pull in boost.Pulls)
        {
            var notes = new List<string>();
            if (pull.SpoolRpm is { } spool)
            {
                notes.Add($"on target from {spool:0} rpm");
            }
            else
            {
                notes.Add("never reached the requested boost");
            }
            if (pull.MaxOvershootHpa > o.BoostOvershootHpa)
            {
                notes.Add($"overshoot {pull.MaxOvershootHpa:0} hPa at {pull.MaxOvershootRpm:0} rpm");
            }
            if (pull.Oscillations >= 2)
            {
                notes.Add($"{pull.Oscillations} swings across target (oscillation)");
            }
            if (!double.IsNaN(pull.MaxDutyPercent))
            {
                notes.Add($"N75 duty up to {pull.MaxDutyPercent:0}%");
            }
            if (pull.DutyMaxedShare >= 0.1)
            {
                notes.Add($"duty at 95%+ for {pull.DutyMaxedShare:P0} of the pull (wastegate fully shut: turbo limit, boost leak or KFLDRL)");
            }
            if (pull.ITermAtLimitShare >= 0.3)
            {
                notes.Add($"I term at its limit for {pull.ITermAtLimitShare:P0} of the pull (KFLDIMX caps it)");
            }
            var problem = pull.SpoolRpm is null || pull.MaxOvershootHpa > o.BoostOvershootHpa || pull.Oscillations >= 2
                || pull.DutyMaxedShare >= 0.1 || pull.ITermAtLimitShare >= 0.3;
            findings.Add(new(problem ? LogSeverity.Warning : LogSeverity.Info, "Boost pull", $"{pull.Label}: {string.Join("; ", notes)}."));
        }
    }

    private static void AnalyzeInjectorsAndIntake(List<View> views, LogAnalysisOptions o, List<LogFinding> findings)
    {
        var maxDuty = 0.0;
        var dutyRpm = 0.0;
        var dutyByRpm = new SortedDictionary<int, double>();
        var maxIat = double.MinValue;
        foreach (var v in views)
        {
            var rpm = v.Index(Rpm);
            var ti = v.Index(InjectorMs);
            var iat = v.Index(IntakeTemp);
            foreach (var s in v.Log.Samples)
            {
                if (ti >= 0 && !double.IsNaN(s[ti]) && !double.IsNaN(s[rpm]))
                {
                    // One injection per two revolutions: duty = ms x rpm / 1200.
                    var duty = s[ti] * s[rpm] / 1200;
                    var band = (int)(s[rpm] / 500) * 500;
                    dutyByRpm[band] = Math.Max(dutyByRpm.GetValueOrDefault(band), duty);
                    if (duty > maxDuty)
                    {
                        maxDuty = duty;
                        dutyRpm = s[rpm];
                    }
                }
                if (iat >= 0 && !double.IsNaN(s[iat]))
                {
                    maxIat = Math.Max(maxIat, s[iat]);
                }
            }
        }
        if (maxDuty > 0)
        {
            findings.Add(new(maxDuty > o.MaxInjectorDutyPercent ? LogSeverity.Warning : LogSeverity.Info, "Injectors",
                $"Highest injector duty {maxDuty:0}% at {dutyRpm:0} rpm"
                + (maxDuty > 95 ? ", over 95%: the injectors are close to staying open and can't add more fuel."
                    : maxDuty > o.MaxInjectorDutyPercent ? $", over {o.MaxInjectorDutyPercent:0}%." : ".")
                + " Peak duty by rpm: " + string.Join(", ", dutyByRpm.Where(b => b.Value >= 5).Select(b => $"{b.Key}: {b.Value:0}%")) + "."));
        }
        if (maxIat > double.MinValue)
        {
            findings.Add(new(maxIat > o.HotIntakeC ? LogSeverity.Warning : LogSeverity.Info, "Intake temp",
                $"Highest intake air temperature {maxIat:0} °C" + (maxIat > o.HotIntakeC ? " (hot: timing gets pulled, check the intercoolers)." : ".")));
        }
    }

    private static int Nearest(IReadOnlyList<double> axis, double value)
    {
        var best = 0;
        for (var i = 1; i < axis.Count; i++)
        {
            if (Math.Abs(axis[i] - value) < Math.Abs(axis[best] - value))
            {
                best = i;
            }
        }
        return best;
    }

    /// <summary>Column lookups for one log.</summary>
    private sealed class View(LogFile log)
    {
        public LogFile Log { get; } = log;

        public IReadOnlyList<int> KnockColumns { get; } =
            log.IndexesStartingWith("wkr_x") is { Count: > 0 } perCylinder ? perCylinder
            : log.IndexOfAny(KnockAverage) is >= 0 and var avg ? [avg] : [];

        public int Index(string[] names) => Log.IndexOfAny(names);
    }
}
