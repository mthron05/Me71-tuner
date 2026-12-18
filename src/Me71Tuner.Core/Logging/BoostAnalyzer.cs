namespace Me71Tuner.Core.Logging;

/// <summary>One full-throttle pull found in a log.</summary>
public sealed record BoostPull(
    string Log,
    int FirstSample,
    int LastSample,
    double StartTime,
    double EndTime,
    double StartRpm,
    double EndRpm,
    double? SpoolRpm,
    double MaxOvershootHpa,
    double MaxOvershootRpm,
    double MaxShortfallHpa,
    int Oscillations,
    double MaxDutyPercent,
    double DutyMaxedShare,
    double ITermAtLimitShare)
{
    public string Label => $"{Log}: {StartRpm:0}-{EndRpm:0} rpm ({EndTime - StartTime:0.0} s)";
}

/// <summary>Averages for one 250 rpm band at full throttle.</summary>
public sealed record BoostBand(
    double Rpm,
    int Samples,
    double ErrorHpa,
    double DutyPercent,
    double? PTerm,
    double? ITerm,
    double? DTerm,
    double? ITermLimit);

/// <summary>Wastegate duty the car actually used to hold a boost level, by rpm and requested boost above ambient.</summary>
public sealed record DutyCell(double Rpm, double BoostHpa, double DutyPercent, int Samples);

public sealed record BoostReport(
    IReadOnlyList<BoostPull> Pulls,
    IReadOnlyList<BoostBand> Bands,
    IReadOnlyList<DutyCell> HoldingDuty,
    IReadOnlyList<string> MissingVariables);

/// <summary>
/// Boost control from the logs: N75 duty (ldtvm), requested vs actual boost, and the PID terms ME7 logs.
/// It measures what happened; it doesn't pick gains or duty values.
/// </summary>
public static class BoostAnalyzer
{
    internal static readonly string[] Time = ["TimeStamp", "time"];
    internal static readonly string[] Rpm = ["nmot_w", "nmot", "EngineSpeed"];
    internal static readonly string[] Pedal = ["wped_w", "wped", "AccelPedalPosition"];
    internal static readonly string[] Boost = ["pvdks_w", "pvdks", "BoostPressureActual"];
    internal static readonly string[] BoostRequested = ["pssol_w", "pssol", "BoostPressureDesired", "BoostPressureSpecified"];
    internal static readonly string[] Ambient = ["pus_w", "pus", "BaroPressure", "AmbientPressure"];
    internal static readonly string[] Duty = ["ldtvm", "ldtvm_w", "WastegateDutyCycle", "BoostDutyCycle"];
    internal static readonly string[] DutyBeforeLin = ["ldtvr_w", "WastegateDutyCycleBeforeLin"];
    internal static readonly string[] DutyAfterLin = ["ldtv", "WastegateDutyCycleAfterLin"];
    internal static readonly string[] PTerm = ["ldptv", "ldptv_w", "BoostPID-P-Result"];
    internal static readonly string[] ITerm = ["lditv_w", "lditv", "BoostPID-I-Result"];
    internal static readonly string[] DTerm = ["ldrdtv", "ldrdtv_w", "BoostPID-D-Result"];
    internal static readonly string[] ILimit = ["ldimx_w", "ldimx", "BoostPID-I-Max", "ldimxr", "ldimxr_w"];

    /// <summary>
    /// Variables this analysis reads, for the logger config. Names and aliases as ME7Info writes them for the
    /// 2.7T (e.g. "lditv_w {BoostPID-I-Result}", "ldimx_w {BoostPID-I-Max}", "ldtvm {WastegateDutyCycle}").
    /// </summary>
    public static IReadOnlyList<string> WantedVariables { get; } =
        ["ldtvm", "ldtvr_w", "ldtv", "ldptv", "lditv_w", "ldrdtv", "ldimx_w", "lde", "pus_w", "pssol_w", "pvdks_w", "wdkba"];

    public static BoostReport Analyze(IEnumerable<LogFile> logs, double wotPedal = 90, double dutyMaxedAt = 95, double onTargetHpa = 50)
    {
        var pulls = new List<BoostPull>();
        var bands = new Dictionary<int, Acc>();
        var holding = new Dictionary<(int Rpm, int Boost), (double Sum, int Count)>();
        var missing = new HashSet<string>();
        foreach (var log in logs)
        {
            int Col(string[] names)
            {
                var i = log.IndexOfAny(names);
                if (i < 0)
                {
                    missing.Add(names[0]);
                }
                return i;
            }
            var time = log.IndexOfAny(Time);
            var rpm = Col(Rpm);
            var pedal = Col(Pedal);
            var act = Col(Boost);
            var req = Col(BoostRequested);
            var duty = Col(Duty);
            var p = Col(PTerm);
            var it = Col(ITerm);
            var d = Col(DTerm);
            var lim = Col(ILimit);
            var amb = Col(Ambient);
            if (rpm < 0 || pedal < 0 || act < 0 || req < 0)
            {
                continue;
            }
            var s = log.Samples;
            double T(int k) => time >= 0 && !double.IsNaN(s[k][time]) ? s[k][time] : k * 0.05;
            double V(int k, int c) => c >= 0 ? s[k][c] : double.NaN;

            // Full-throttle stretches of at least one second.
            var k0 = 0;
            while (k0 < s.Count)
            {
                if (!(s[k0][pedal] >= wotPedal))
                {
                    k0++;
                    continue;
                }
                var k1 = k0;
                while (k1 + 1 < s.Count && s[k1 + 1][pedal] >= wotPedal)
                {
                    k1++;
                }
                if (T(k1) - T(k0) >= 1.0)
                {
                    pulls.Add(SummarizePull(log.Source, k0, k1, T, V, rpm, act, req, duty, it, lim, dutyMaxedAt, onTargetHpa));
                }
                k0 = k1 + 1;
            }

            for (var k = 0; k < s.Count; k++)
            {
                if (!(s[k][pedal] >= wotPedal) || double.IsNaN(s[k][rpm]) || double.IsNaN(V(k, act)) || double.IsNaN(V(k, req)))
                {
                    continue;
                }
                var key = (int)(Math.Round(s[k][rpm] / 250) * 250);
                var acc = bands.TryGetValue(key, out var a) ? a : bands[key] = new Acc();
                acc.Add(V(k, req) - V(k, act), V(k, duty), V(k, p), V(k, it), V(k, d), V(k, lim));

                // Duty that held boost on target, by rpm and requested boost above ambient.
                var error = V(k, req) - V(k, act);
                var dk = V(k, duty);
                if (Math.Abs(error) <= onTargetHpa && !double.IsNaN(dk))
                {
                    var ambient = amb >= 0 && !double.IsNaN(V(k, amb)) ? V(k, amb) : 1013.25;
                    var boostKey = (int)(Math.Round((V(k, req) - ambient) / 100) * 100);
                    var hk = ((int)(Math.Round(s[k][rpm] / 500) * 500), boostKey);
                    var prev = holding.GetValueOrDefault(hk);
                    holding[hk] = (prev.Sum + dk, prev.Count + 1);
                }
            }
        }

        return new BoostReport(
            pulls,
            bands.OrderBy(b => b.Key).Select(b => b.Value.ToBand(b.Key)).ToList(),
            holding.Where(h => h.Value.Count >= 3).OrderBy(h => h.Key.Rpm).ThenBy(h => h.Key.Boost)
                .Select(h => new DutyCell(h.Key.Rpm, h.Key.Boost, h.Value.Sum / h.Value.Count, h.Value.Count)).ToList(),
            missing.OrderBy(m => m).ToList());
    }

    private static BoostPull SummarizePull(
        string source, int k0, int k1, Func<int, double> t, Func<int, int, double> v,
        int rpm, int act, int req, int duty, int iterm, int ilimit, double dutyMaxedAt, double onTargetHpa)
    {
        double? spool = null;
        var maxOver = double.MinValue;
        var maxOverRpm = 0.0;
        var maxShort = 0.0;
        var oscillations = 0;
        var lastSign = 0;
        var maxDuty = double.NaN;
        var maxed = 0;
        var atLimit = 0;
        var withI = 0;
        var n = 0;
        var lastReq = double.NaN;
        for (var k = k0; k <= k1; k++)
        {
            var a = v(k, act);
            var r = v(k, req);
            if (double.IsNaN(a) || double.IsNaN(r))
            {
                continue;
            }
            n++;
            var over = a - r;
            // A request that just collapsed (gear change, limiter, lift) isn't an overshoot.
            var requestDropped = !double.IsNaN(lastReq) && lastReq - r > 200;
            lastReq = r;
            if (spool is null && over >= -onTargetHpa)
            {
                spool = v(k, rpm);
            }
            if (spool is not null && !requestDropped)
            {
                if (over > maxOver)
                {
                    maxOver = over;
                    maxOverRpm = v(k, rpm);
                }
                maxShort = Math.Max(maxShort, -over);
                // Count swings across the target bigger than the on-target band.
                var sign = over > onTargetHpa ? 1 : over < -onTargetHpa ? -1 : 0;
                if (sign != 0)
                {
                    if (lastSign != 0 && sign != lastSign)
                    {
                        oscillations++;
                    }
                    lastSign = sign;
                }
            }
            var dt = v(k, duty);
            if (!double.IsNaN(dt))
            {
                maxDuty = double.IsNaN(maxDuty) ? dt : Math.Max(maxDuty, dt);
                if (dt >= dutyMaxedAt)
                {
                    maxed++;
                }
            }
            var i = v(k, iterm);
            var l = v(k, ilimit);
            if (!double.IsNaN(i) && !double.IsNaN(l))
            {
                withI++;
                if (i >= l - 0.5)
                {
                    atLimit++;
                }
            }
        }
        return new BoostPull(source, k0, k1, t(k0), t(k1), v(k0, rpm), v(k1, rpm), spool,
            maxOver == double.MinValue ? 0 : maxOver, maxOverRpm, maxShort, oscillations,
            maxDuty, n > 0 ? (double)maxed / n : 0, withI > 0 ? (double)atLimit / withI : 0);
    }

    private sealed class Acc
    {
        private int _n;
        private double _err, _duty;
        private int _dutyN;
        private double _p, _i, _d, _l;
        private int _pN, _iN, _dN, _lN;

        public void Add(double err, double duty, double p, double i, double d, double l)
        {
            _n++;
            _err += err;
            Sum(ref _duty, ref _dutyN, duty);
            Sum(ref _p, ref _pN, p);
            Sum(ref _i, ref _iN, i);
            Sum(ref _d, ref _dN, d);
            Sum(ref _l, ref _lN, l);
        }

        private static void Sum(ref double total, ref int count, double value)
        {
            if (!double.IsNaN(value))
            {
                total += value;
                count++;
            }
        }

        private static double? Mean(double total, int count) => count > 0 ? total / count : null;

        public BoostBand ToBand(double rpm) =>
            new(rpm, _n, _err / _n, Mean(_duty, _dutyN) ?? double.NaN, Mean(_p, _pN), Mean(_i, _iN), Mean(_d, _dN), Mean(_l, _lN));
    }
}
