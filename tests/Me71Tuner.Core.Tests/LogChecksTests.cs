using Me71Tuner.Core.Logging;
using Me71Tuner.Core.Tuning;
using Me71Tuner.Core.Xdf;
using Xunit;
using Xunit.Abstractions;

namespace Me71Tuner.Core.Tests;

public class LogChecksTests(ITestOutputHelper output)
{
    private static TuneSession? Open()
    {
        var bin = Environment.GetEnvironmentVariable("ME71_STOCK_BIN");
        var xdf = Environment.GetEnvironmentVariable("ME71_XDF");
        return File.Exists(bin) && File.Exists(xdf) ? TuneSession.Open(bin!, XdfParser.Load(xdf!)) : null;
    }

    private LogReport Run(TuneSession session, List<string> lines)
    {
        var report = LogAnalyzer.Analyze(session, [LogFile.Parse(lines)]);
        foreach (var f in report.Findings)
        {
            output.WriteLine($"{f.Severity} {f.Topic}: {f.Text}");
        }
        return report;
    }

    [Fact]
    public void KnockGoesOnTheTimingMapTheCamStateSays()
    {
        if (Open() is not { } session)
        {
            return;
        }
        var rpm = session.YAxis("KFZW")[10];
        var load = session.XAxis("KFZW")[^1];
        var lines = new List<string> { "TimeStamp, nmot_w, rl_w, wped_w, wkr_x_0, fnwue" };
        for (var i = 0; i < 8; i++)
        {
            // Cam adjusted (fnwue 1): only KFZW2 was in use.
            lines.Add(FormattableString.Invariant($"{i * 0.05:0.00}, {rpm}, {load}, 100, {(i % 2 == 0 ? 3 : 0)}, 1"));
        }
        var report = Run(session, lines);
        Assert.Contains(report.Edits, e => e.Map == "KFZW2");
        Assert.DoesNotContain(report.Edits, e => e.Map == "KFZW");

        // A single held event is not enough for a suggestion.
        var once = new List<string> { "TimeStamp, nmot_w, rl_w, wped_w, wkr_x_0, fnwue" };
        for (var i = 0; i < 8; i++)
        {
            once.Add(FormattableString.Invariant($"{i * 0.05:0.00}, {rpm}, {load}, 100, 3, 0"));
        }
        var single = Run(session, once);
        Assert.Empty(single.Edits);
        Assert.Contains(single.Findings, f => f.Topic == "Knock" && f.Text.Contains("separate knock events"));
    }

    [Fact]
    public void FlagsLimitersAdaptationsMafOverScaleCeilingsAndTorque()
    {
        if (Open() is not { } session)
        {
            return;
        }
        var lines = new List<string>
        {
            "TimeStamp, nmot_w, wped_w, rlsol_w, rlmxko_w, ldrlts_w, fldrrx_w, pvdks_w, pssol_w, ps_w, ldimx_w, ldtvm, ldimxa_0, ldimxa_1, mibas, miszul, zwbas, zwout, uhfm_w, ti_b1",
        };
        for (var i = 0; i < 20; i++)
        {
            var rpm = 3000 + (i * 150);
            // LDRXN (lowered by KFTARX) caps load, ps_w reads 80 hPa over real boost, boost near the stock sensor
            // ceiling, torque monitoring trips and timing is pulled 4° without knock.
            lines.Add(FormattableString.Invariant(
                $"{i * 0.05:0.00}, {rpm}, 100, 150, 150, 190, 0.95, 2550, 2560, 2630, 70, 50, 3.2, 0, 160, 150, 20, 16, 4.95, {80.0 * 1200 / rpm / 100 * 0.96:0.00}"));
        }
        var report = Run(session, lines);
        Assert.Contains(report.Findings, f => f.Topic == "Limiter" && f.Text.Contains("KFTARX"));
        Assert.Contains(report.Findings, f => f.Topic == "Boost PID" && f.Text.Contains("ldimxa_0"));
        Assert.Contains(report.Findings, f => f.Topic == "Boost PID" && f.Text.Contains("I-max") && f.Severity == LogSeverity.Warning);
        Assert.Contains(report.Findings, f => f.Topic == "MAF scale" && f.Severity == LogSeverity.Warning);
        Assert.Contains(report.Findings, f => f.Topic == "Sensor limit" && f.Text.Contains("MAF voltage"));
        Assert.Contains(report.Findings, f => f.Topic == "Sensor limit" && f.Text.Contains("hPa"));
        Assert.Contains(report.Findings, f => f.Topic == "Torque" && f.Severity == LogSeverity.Warning);
        Assert.Contains(report.Findings, f => f.Topic == "Timing" && f.Text.Contains("beyond knock"));
        Assert.Contains(report.Findings, f => f.Topic == "Injectors" && f.Text.Contains("by rpm"));
    }

    [Fact]
    public void MafScalingRespectsMlofsAndSensorSwitch()
    {
        if (Open() is not { } session)
        {
            return;
        }
        var stock = session.Working.Bytes.ToArray();
        var before = MafScaling.Points(session);
        Assert.Equal(0, MafScaling.Offset(session));
        Assert.Equal(MafSensorType.Hitachi, MafScaling.GuessType(session));

        // Switch to the Bosch offset keeping airflow: every point moves up by 200 kg/h.
        MafScaling.SetOffset(session, MafScaling.TypicalOffset(MafSensorType.Bosch), keepAirflow: true);
        Assert.Equal(200, MafScaling.Offset(session), 1);
        var moved = MafScaling.Points(session);
        Assert.Equal(before[300] + 200, moved[300], 1);

        // Scaling now scales only the airflow part (MLHFM - MLOFS).
        var factor = MafScaling.HousingFactor(100, 114);
        MafScaling.Scale(session, factor);
        var scaled = MafScaling.Points(session);
        Assert.Equal(((moved[300] - 200) * factor) + 200, scaled[300], 0);
        Assert.Equal(MafScaling.Points(session).OrderBy(x => x), MafScaling.Points(session));

        // Importing a curve resamples it by voltage.
        var curve = MafScaling.ParseCurve("0 0\n5 5000", session);
        MafScaling.ApplyCurve(session, curve, offset: 0);
        var volts = MafScaling.Volts(session);
        Assert.Equal(volts[256] * 1000, MafScaling.Points(session)[256], 0);

        session.RevertToStock("MLHFM");
        session.RevertToStock("MLOFS");
        Assert.Equal(stock, session.Working.Bytes.ToArray());
    }
}
