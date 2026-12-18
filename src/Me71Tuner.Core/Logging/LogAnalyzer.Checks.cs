using Me71Tuner.Core.Tuning;

namespace Me71Tuner.Core.Logging;

/// <summary>Extra log checks: which limiter capped load, boost I-limit adaptations, MAF over-scaling, sensor
/// ceilings and torque intervention. Based on the S4wiki Tuning page and the 551M community project.</summary>
public static partial class LogAnalyzer
{
    private static readonly string[] LoadMaxCorrected = ["rlmxko_w", "rlmxko"];
    private static readonly string[] LoadMaxLdrxn = ["rlmax_w", "rlmx_w"];
    private static readonly string[] LoadLimitKfldhbn = ["ldrlts_w", "ldrlts"];
    private static readonly string[] KftarxFactor = ["fldrrx_w", "fldrrx"];
    private static readonly string[] ModelledPressure = ["ps_w", "ps"];
    private static readonly string[] IMax = ["ldimx_w", "BoostPID-I-Max"];
    private static readonly string[] WastegateDuty = ["ldtvm", "WastegateDutyCycle"];
    private static readonly string[] TorqueBase = ["mibas", "mibas_w"];
    private static readonly string[] TorqueLimit = ["miszul", "miszul_w"];
    private static readonly string[] TimingBase = ["zwbas", "zwbas_w", "zwgru"];
    private static readonly string[] TimingActual = ["zwout", "zwout_w", "IgnitionTimingAngleOverall"];

    /// <summary>Full-throttle stretches of at least five samples: (log view, first sample, last sample, label).</summary>
    private static List<(View View, int Start, int End, string Label)> WotPulls(List<View> views, LogAnalysisOptions o)
    {
        var pulls = new List<(View, int, int, string)>();
        foreach (var v in views)
        {
            var pedal = v.Index(Pedal);
            var rpm = v.Index(Rpm);
            if (pedal < 0 || rpm < 0)
            {
                continue;
            }
            var samples = v.Log.Samples;
            var n = 0;
            for (var i = 0; i < samples.Count; i++)
            {
                if (!(samples[i][pedal] >= o.WotPedalPercent))
                {
                    continue;
                }
                var start = i;
                while (i + 1 < samples.Count && samples[i + 1][pedal] >= o.WotPedalPercent)
                {
                    i++;
                }
                if (i - start + 1 >= 5)
                {
                    n++;
                    pulls.Add((v, start, i, $"{v.Log.Source} pull {n} ({samples[start][rpm]:0}-{samples[i][rpm]:0} rpm)"));
                }
            }
        }
        return pulls;
    }

    private static void AnalyzeLimiters(List<View> views, LogAnalysisOptions o, List<LogFinding> findings)
    {
        var pulls = WotPulls(views, o);
        if (pulls.Count == 0)
        {
            return;
        }
        if (views.All(v => v.Index(LoadMaxCorrected) < 0 && v.Index(LoadMaxLdrxn) < 0 && v.Index(LoadLimitKfldhbn) < 0))
        {
            findings.Add(new(LogSeverity.Info, "Limiter",
                "Log rlmxko_w (LDRXN load cap after KFTARX), ldrlts_w (KFLDHBN cap) and fldrrx_w (KFTARX factor) to see which limit capped requested load."));
            return;
        }
        foreach (var (v, start, end, label) in pulls)
        {
            var req = v.Index(LoadRequested);
            if (req < 0)
            {
                continue;
            }
            var ldrxn = v.Index(LoadMaxCorrected) is >= 0 and var c ? c : v.Index(LoadMaxLdrxn);
            var hbn = v.Index(LoadLimitKfldhbn);
            var tarx = v.Index(KftarxFactor);
            var counts = new Dictionary<string, int>();
            var total = 0;
            for (var i = start; i <= end; i++)
            {
                var s = v.Log.Samples[i];
                if (double.IsNaN(s[req]))
                {
                    continue;
                }
                var caps = new List<(string Name, double Value)>();
                if (ldrxn >= 0 && !double.IsNaN(s[ldrxn]))
                {
                    var iatPull = tarx >= 0 && s[tarx] < 0.99;
                    caps.Add((iatPull ? "LDRXN, lowered by KFTARX (intake temp)" : "LDRXN", s[ldrxn]));
                }
                if (hbn >= 0 && !double.IsNaN(s[hbn]))
                {
                    caps.Add(("KFLDHBN (pressure ratio)", s[hbn]));
                }
                if (caps.Count == 0)
                {
                    continue;
                }
                total++;
                var lowest = caps.MinBy(x => x.Value);
                var name = s[req] >= lowest.Value * 0.98 ? lowest.Name : "torque request (pedal/torque maps), below every load cap";
                counts[name] = counts.GetValueOrDefault(name) + 1;
            }
            if (total == 0)
            {
                continue;
            }
            findings.Add(new(LogSeverity.Info, "Limiter",
                $"{label}: requested load set by " +
                string.Join(", ", counts.OrderByDescending(c2 => c2.Value).Select(c2 => $"{c2.Key} {(double)c2.Value / total:P0}")) + "."));
        }
    }

    private static void AnalyzeAdaptations(List<View> views, LogAnalysisOptions o, List<LogFinding> findings)
    {
        var anyLogged = false;
        foreach (var v in views)
        {
            var columns = v.Log.IndexesStartingWith("ldimxa");
            anyLogged |= columns.Count > 0;
            var drifted = new List<string>();
            foreach (var c in columns)
            {
                var last = v.Log.Samples.Select(s => s[c]).LastOrDefault(x => !double.IsNaN(x), double.NaN);
                if (!double.IsNaN(last) && Math.Abs(last) >= 0.5)
                {
                    drifted.Add($"{v.Log.Columns[c]} {last:+0.#;-0.#}%");
                }
            }
            if (drifted.Count > 0)
            {
                findings.Add(new(LogSeverity.Warning, "Boost PID",
                    $"{v.Log.Source}: boost I-limit adaptations aren't zero ({string.Join(", ", drifted)}). The ECU is correcting KFLDIMX: revisit KFLDIMX and LDIATA. Large values mean something is wrong with the tune or the hardware (boost leak, N75, wastegate)."));
            }
        }
        if (!anyLogged)
        {
            findings.Add(new(LogSeverity.Info, "Boost PID", "Log ldimxa_0 to ldimxa_4 (boost I-limit adaptations) to see if the ECU is learning around KFLDIMX."));
        }

        // I-max next to the duty actually used while boost was held on target.
        foreach (var (v, start, end, label) in WotPulls(views, o))
        {
            var imax = v.Index(IMax);
            var duty = v.Index(WastegateDuty);
            var act = v.Index(Boost);
            var req = v.Index(BoostRequested);
            if (imax < 0 || duty < 0 || act < 0 || req < 0)
            {
                continue;
            }
            var held = Enumerable.Range(start, end - start + 1).Select(i => v.Log.Samples[i])
                .Where(s => Math.Abs(s[act] - s[req]) <= o.BoostOnTargetHpa && !double.IsNaN(s[imax]) && !double.IsNaN(s[duty]))
                .ToList();
            if (held.Count < 3)
            {
                continue;
            }
            var i = held.Average(s => s[imax]);
            var d = held.Average(s => s[duty]);
            var gap = i - d;
            findings.Add(new(Math.Abs(gap) > 10 ? LogSeverity.Warning : LogSeverity.Info, "Boost PID",
                $"{label}: while holding {held.Average(s => s[req]):0} hPa requested, I-max (ldimx_w) averaged {i:0}% and duty (ldtvm) {d:0}%"
                + (Math.Abs(gap) > 10 ? $". KFLDIMX should be close to the duty needed to hold boost; it is {Math.Abs(gap):0}% {(gap > 0 ? "above" : "below")} it here." : ".")));
        }
    }

    private static void AnalyzeMafScale(List<View> views, LogAnalysisOptions o, List<LogFinding> findings)
    {
        var diffs = new List<double>();
        var logged = false;
        foreach (var v in views)
        {
            var ps = v.Index(ModelledPressure);
            var act = v.Index(Boost);
            var pedal = v.Index(Pedal);
            var rpm = v.Index(Rpm);
            if (ps < 0 || act < 0 || pedal < 0)
            {
                continue;
            }
            logged = true;
            foreach (var s in v.Log.Samples)
            {
                if (s[pedal] >= o.WotPedalPercent && (rpm < 0 || s[rpm] >= 2500) && !double.IsNaN(s[ps]) && !double.IsNaN(s[act]))
                {
                    diffs.Add(s[ps] - s[act]);
                }
            }
        }
        if (!logged)
        {
            findings.Add(new(LogSeverity.Info, "MAF scale", "Log ps_w (modelled manifold pressure) with pvdks_w to check the MAF scaling at full throttle."));
            return;
        }
        if (diffs.Count < 10)
        {
            return;
        }
        diffs.Sort();
        var median = diffs[diffs.Count / 2];
        var above = diffs.Count(d => d > 20) / (double)diffs.Count;
        findings.Add(above >= 0.3
            ? new(LogSeverity.Warning, "MAF scale",
                $"At full throttle, modelled pressure ps_w read above real boost in {above:P0} of samples (median {median:+0;-0} hPa). ps_w should sit slightly below real boost; above it usually means MLHFM is over-scaled.")
            : new(LogSeverity.Info, "MAF scale", $"At full throttle, ps_w sits {median:+0;-0} hPa from real boost (median). Slightly below is what S4wiki expects."));
    }

    private static void AnalyzeSensorCeilings(TuneSession session, List<View> views, LogAnalysisOptions o, List<LogFinding> findings)
    {
        var maxMaf = double.MinValue;
        var maxMafRpm = 0.0;
        var maxBoost = double.MinValue;
        var maxReq = double.MinValue;
        foreach (var v in views)
        {
            var maf = v.Index(MafVolts);
            var act = v.Index(Boost);
            var req = v.Index(BoostRequested);
            var rpm = v.Index(Rpm);
            foreach (var s in v.Log.Samples)
            {
                if (maf >= 0 && s[maf] > maxMaf)
                {
                    maxMaf = s[maf];
                    maxMafRpm = rpm >= 0 ? s[rpm] : 0;
                }
                if (act >= 0 && !double.IsNaN(s[act]))
                {
                    maxBoost = Math.Max(maxBoost, s[act]);
                }
                if (req >= 0 && !double.IsNaN(s[req]))
                {
                    maxReq = Math.Max(maxReq, s[req]);
                }
            }
        }
        if (maxMaf > double.MinValue && MafScaling.Problem(session) is null)
        {
            var lastVolt = MafScaling.Volts(session)[^1];
            var limit = Math.Min(4.9, lastVolt - 0.02);
            if (maxMaf >= limit)
            {
                findings.Add(new(LogSeverity.Warning, "Sensor limit",
                    $"MAF voltage reached {maxMaf:0.00} V at {maxMafRpm:0} rpm, at the end of its range (MLHFM ends at {lastVolt:0.00} V). Airflow above that can't be measured: a bigger MAF housing (and rescaled MLHFM) is needed."));
            }
            else if (maxMaf >= limit - 0.3)
            {
                findings.Add(new(LogSeverity.Info, "Sensor limit", $"MAF voltage peaked at {maxMaf:0.00} V, close to the top of its range ({lastVolt:0.00} V)."));
            }
        }
        var carHas5120 = views.Any(v => v.Log.PressuresDoubled);
        if (carHas5120 && !session.Pressure5120Installed && (maxBoost > double.MinValue || maxReq > double.MinValue))
        {
            findings.Add(new(LogSeverity.Info, "Sensor limit",
                "This log's pressures read at half value, which looks like a 5120-patched ECU, but the open file isn't patched. The MAP sensor range wasn't checked: open the file that was on the car when this log was taken."));
        }
        else if ((maxBoost > double.MinValue || maxReq > double.MinValue)
            && session.TryGetTable("DSLGRAD", out _) && session.TryGetTable("DSLOFS", out _))
        {
            var sensorMax = (session.ReadWorking("DSLGRAD")[0, 0] * 5) + session.ReadWorking("DSLOFS")[0, 0];
            var internalMax = session.Pressure5120Installed ? 5119.92 : 2559.96;
            var ceiling = Math.Min(sensorMax, internalMax);
            var peak = Math.Max(maxBoost, maxReq);
            if (peak >= ceiling * 0.95)
            {
                findings.Add(new(LogSeverity.Warning, "Sensor limit",
                    $"Boost (requested {Fmt(maxReq)}, actual {Fmt(maxBoost)} hPa) is within 5% of the most the ECU can read ({ceiling:0} hPa: "
                    + (sensorMax <= internalMax ? "the MAP sensor's range from DSLGRAD/DSLOFS" : "ME7's internal pressure limit") + "). "
                    + "Near the ceiling the boost PID winds up. A bigger sensor (with DSLGRAD/DSLOFS) or the 5120 patch raises it."));
            }
        }
    }

    private static string Fmt(double v) => v > double.MinValue ? v.ToString("0") : "not logged";

    private static void AnalyzeTorqueIntervention(List<View> views, LogAnalysisOptions o, List<LogFinding> findings)
    {
        var torqueLogged = false;
        var timingLogged = false;
        var over = 0;
        var wot = 0;
        var overRpm = new List<double>();
        var pulled = new List<(double Rpm, double Deg)>();
        foreach (var v in views)
        {
            var mibas = v.Index(TorqueBase);
            var miszul = v.Index(TorqueLimit);
            var zwbas = v.Index(TimingBase);
            var zwout = v.Index(TimingActual);
            var pedal = v.Index(Pedal);
            var rpm = v.Index(Rpm);
            torqueLogged |= mibas >= 0 && miszul >= 0;
            timingLogged |= zwbas >= 0 && zwout >= 0;
            if (pedal < 0)
            {
                continue;
            }
            foreach (var s in v.Log.Samples)
            {
                if (!(s[pedal] >= o.WotPedalPercent))
                {
                    continue;
                }
                if (mibas >= 0 && miszul >= 0 && !double.IsNaN(s[mibas]) && !double.IsNaN(s[miszul]))
                {
                    wot++;
                    if (s[mibas] > s[miszul])
                    {
                        over++;
                        overRpm.Add(rpm >= 0 ? s[rpm] : 0);
                    }
                }
                if (zwbas >= 0 && zwout >= 0 && !double.IsNaN(s[zwbas]) && !double.IsNaN(s[zwout]))
                {
                    var knock = v.KnockColumns.Select(c => Math.Abs(s[c])).Where(x => !double.IsNaN(x)).DefaultIfEmpty(0).Max();
                    var other = s[zwbas] - s[zwout] - knock;
                    if (other >= 2)
                    {
                        pulled.Add((rpm >= 0 ? s[rpm] : 0, other));
                    }
                }
            }
        }
        if (!torqueLogged && !timingLogged)
        {
            findings.Add(new(LogSeverity.Info, "Torque", "Log mibas and miszul (torque monitoring), and zwbas with zwout, to catch torque intervention and timing pulled for reasons other than knock."));
            return;
        }
        if (over > 0)
        {
            findings.Add(new(LogSeverity.Warning, "Torque",
                $"Torque monitoring: mibas was above miszul in {over} full-throttle samples ({(double)over / Math.Max(wot, 1):P0}, {overRpm.Min():0}-{overRpm.Max():0} rpm). "
                + "That triggers torque intervention by timing cut. Check KFMIRL/KFMIOP and the load axis; raising KFMIZUFIL alone moves it to level 2, which can cut fuel."));
        }
        else if (torqueLogged && wot > 0)
        {
            findings.Add(new(LogSeverity.Info, "Torque", "Torque monitoring: mibas stayed under miszul at full throttle."));
        }
        if (pulled.Count >= 3)
        {
            findings.Add(new(LogSeverity.Warning, "Timing",
                $"Timing was pulled {pulled.Max(p => p.Deg):0.#}° beyond knock retard in {pulled.Count} full-throttle samples ({pulled.Min(p => p.Rpm):0}-{pulled.Max(p => p.Rpm):0} rpm), "
                + "so something other than knock is retarding it (torque intervention, intake temperature or warm-up corrections)."));
        }
    }
}
