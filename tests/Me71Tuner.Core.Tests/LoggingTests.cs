using Me71Tuner.Core.Logging;
using Me71Tuner.Core.Tuning;
using Me71Tuner.Core.Xdf;
using Xunit;
using Xunit.Abstractions;

namespace Me71Tuner.Core.Tests;

public class LogFileTests
{
    [Fact]
    public void ReadsMe7LoggerStyleCsv()
    {
        string[] lines =
        [
            "Log started at: 17.12.2026 10:00:00",
            "",
            "TimeStamp, nmot_w, rl_w, wkr_x_0",
            "TimeStamp, EngineSpeed, EngineLoad, IgnitionRetardCyl1",
            "s, 1/min, %, grad KW",
            "0.000, 800, 20.5, 0.00",
            "0.050, 4000, 150.25, 2.25",
        ];
        var log = LogFile.Parse(lines);
        Assert.Equal(2, log.Samples.Count);
        Assert.Equal(1, log.IndexOf("nmot_w"));
        Assert.Equal(1, log.IndexOf("EngineSpeed"));
        Assert.Equal(150.25, log.Samples[1][log.IndexOf("rl_w")]);
        Assert.Equal([3], log.IndexesStartingWith("wkr_x"));
    }

    [Fact]
    public void ReadsPlainCsvWithUnitsRow()
    {
        var log = LogFile.Parse(["time;nmot_w;AFR_lambda", "s;1/min;-", "0;3000;0.82", "0.1;3100;0.81"]);
        Assert.Equal(2, log.Samples.Count);
        Assert.Equal(2, log.IndexOf("AFR_lambda"));
        Assert.Equal(0.81, log.Samples[1][2]);
    }

    [Fact]
    public void MatchesColumnNamesIgnoringSpacesAndCase()
    {
        var log = LogFile.Parse(["Time, Engine speed, Wastegate duty cycle", "0, 3000, 55.5"]);
        Assert.Equal(2, log.IndexOfAny("ldtvm", "WastegateDutyCycle"));
        Assert.Equal(1, log.IndexOf("EngineSpeed"));
    }

    [Fact]
    public void RejectsFilesWithoutNumbers() =>
        Assert.Throws<InvalidDataException>(() => LogFile.Parse(["hello", "world"]));

    [Fact]
    public void LoggerConfigTurnsOnWantedVariablesOnly()
    {
        string[] template =
        [
            "[Configuration]",
            "SamplesPerSecond   = 20",
            "[Log Variables]",
            ";nmot_w   {EngineSpeed}",
            ";wkr_x_0  {IgnitionRetardCyl1}",
            ";wkr_x_1  {IgnitionRetardCyl2}",
            ";tmot     {CoolantTemperature}",
        ];
        var result = LoggerConfig.EnableVariables(template, ["nmot_w", "wkr_x", "rl_w"], samplesPerSecond: 50);
        Assert.Equal("SamplesPerSecond = 50", result.Lines[1]);
        Assert.Equal("nmot_w   {EngineSpeed}", result.Lines[3]);
        Assert.StartsWith("wkr_x_1", result.Lines[5]);
        Assert.StartsWith(";tmot", result.Lines[6]);
        Assert.Equal(["rl_w"], result.NotInTemplate);
        Assert.Equal(3, result.Enabled.Count);
    }
}

public class LogAnalyzerRealFileTests(ITestOutputHelper output)
{
    [Fact]
    public void SuggestsTimingAndMafChangesFromSyntheticLog()
    {
        var bin = Environment.GetEnvironmentVariable("ME71_STOCK_BIN");
        var xdf = Environment.GetEnvironmentVariable("ME71_XDF");
        if (!File.Exists(bin) || !File.Exists(xdf))
        {
            return;
        }
        var session = TuneSession.Open(bin!, XdfParser.Load(xdf!));
        var rpmAxis = session.YAxis("KFZW");
        var loadAxis = session.XAxis("KFZW");
        var mlhfmVolts = session.XAxis("MLHFM").Count > 1 ? session.XAxis("MLHFM") : session.YAxis("MLHFM");
        output.WriteLine($"KFZW rpm {rpmAxis[0]}..{rpmAxis[^1]}, load {loadAxis[0]}..{loadAxis[^1]}; MLHFM {mlhfmVolts.Count} points {mlhfmVolts[0]:0.###}..{mlhfmVolts[^1]:0.###} V");

        var lines = new List<string> { "TimeStamp, nmot_w, rl_w, wped_w, wkr_x_0, wkr_x_1, uhfm_w, fr_w, fra_w, B_lr, ti_b1, pvdks_w, pssol_w" };
        var t = 0.0;
        // Part throttle, closed loop, trims adding 6% between 2.00 and 2.10 V.
        for (var i = 0; i < 40; i++, t += 0.05)
        {
            lines.Add(FormattableString.Invariant($"{t:0.000}, 2500, 60, 30, 0, 0, {2.0 + (i % 10) * 0.009:0.000}, 1.04, 1.02, 1, 3.0, 1100, 1100"));
        }
        // A pull with knock near 4000 rpm and the highest load point.
        var knockRpm = rpmAxis.OrderBy(r => Math.Abs(r - 4000)).First();
        for (var i = 0; i < 5; i++, t += 0.05)
        {
            // Knock comes and goes, so these are separate events rather than one held correction.
            var k = i % 2 == 0 ? 2.25 : 0;
            lines.Add(FormattableString.Invariant($"{t:0.000}, {knockRpm}, {loadAxis[^1]}, 100, {k}, 0.75, 4.2, 1.0, 1.0, 0, 18.0, 2350, 2200"));
        }
        var report = LogAnalyzer.Analyze(session, [LogFile.Parse(lines)]);
        foreach (var f in report.Findings)
        {
            output.WriteLine($"{f.Severity} {f.Topic}: {f.Text}");
        }

        var row = rpmAxis.ToList().IndexOf(knockRpm);
        var col = loadAxis.Count - 1;
        var kfzw = report.Edits.Single(e => e.Map == "KFZW");
        Assert.Equal((row, col), (kfzw.Row, kfzw.Col));
        Assert.Equal(-2.25, kfzw.Change, 3);
        Assert.Contains(report.Edits, e => e.Map == "KFZW2");

        var maf = report.Edits.Where(e => e.Map == "MLHFM").ToList();
        Assert.NotEmpty(maf);
        Assert.All(maf.Where(e => e.Samples > 0), e => Assert.InRange(e.Suggested / e.Current, 1.06, 1.065));
        Assert.All(maf.Where(e => e.Samples == 0), e => Assert.InRange(e.Suggested / e.Current, 1.0, 1.06));
        Assert.Contains(report.Findings, f => f.Topic == "Boost" && f.Severity == LogSeverity.Warning);
        Assert.Contains(report.Findings, f => f.Topic == "Injectors");

        // Applying the suggestions gives a file the safety checks still accept (apart from warnings).
        foreach (var e in report.Edits)
        {
            session.SetValue(e.Map, e.Row, e.Col, e.Suggested);
        }
        Assert.DoesNotContain(SafetyChecker.Check(session), f => f.Severity == Severity.Error);
    }
}

public class BoostAnalyzerTests
{
    [Fact]
    public void FindsPullsOvershootOscillationAndMaxedDuty()
    {
        var lines = new List<string> { "TimeStamp, nmot_w, wped_w, pvdks_w, pssol_w, pus_w, ldtvm, ldptv, lditv_w, ldrdtv, ldimx_w" };
        // Idle, then a 3 second pull: spools at sample 10, overshoots 180 hPa, swings around, duty pinned at 98%.
        for (var i = 0; i < 5; i++)
        {
            lines.Add(FormattableString.Invariant($"{i * 0.05:0.00}, 900, 0, 1000, 1000, 1000, 0, 0, 0, 0, 50"));
        }
        for (var i = 0; i < 60; i++)
        {
            var t = 0.25 + (i * 0.05);
            var rpm = 3000 + (i * 50);
            var req = 2200.0;
            var act = i < 10 ? 1200 + (i * 100) : i < 14 ? 2380 : i < 18 ? 2050 : i < 22 ? 2300 : 2210;
            var duty = i < 30 ? 98 : 70;
            var iterm = i < 30 ? 50 : 30;
            lines.Add(FormattableString.Invariant($"{t:0.00}, {rpm}, 100, {act}, {req}, 1000, {duty}, 5, {iterm}, 1, 50"));
        }
        lines.Add("3.30, 6000, 0, 1500, 1000, 1000, 0, 0, 0, 0, 50");

        var report = BoostAnalyzer.Analyze([LogFile.Parse(lines, "pull.csv")]);
        var pull = Assert.Single(report.Pulls);
        Assert.Equal(3500, pull.SpoolRpm);
        Assert.Equal(180, pull.MaxOvershootHpa, 3);
        Assert.True(pull.Oscillations >= 2);
        Assert.Equal(98, pull.MaxDutyPercent);
        Assert.InRange(pull.DutyMaxedShare, 0.45, 0.55);
        Assert.InRange(pull.ITermAtLimitShare, 0.45, 0.55);
        Assert.Empty(report.MissingVariables);
        Assert.NotEmpty(report.Bands);
        Assert.Contains(report.HoldingDuty, c => c.BoostHpa == 1200 && c.DutyPercent is >= 70 and <= 98);
    }

    [Fact]
    public void ReadsMe7InfoAliasesForPidTerms()
    {
        var log = LogFile.Parse(["Time, EngineSpeed, AccelPedalPosition, BoostPressureActual, BoostPressureDesired, WastegateDutyCycle, BoostPID-I-Result, BoostPID-I-Max",
            "0, 3000, 100, 2000, 2000, 60, 40, 40", "1.5, 4000, 100, 2000, 2000, 62, 40, 40"]);
        var report = BoostAnalyzer.Analyze([log]);
        var pull = Assert.Single(report.Pulls);
        Assert.Equal(62, pull.MaxDutyPercent);
        Assert.Equal(1.0, pull.ITermAtLimitShare);
    }

    [Fact]
    public void ReportsMissingPidVariables()
    {
        var log = LogFile.Parse(["TimeStamp, nmot_w, wped_w, pvdks_w, pssol_w", "0, 3000, 100, 2000, 2000", "1.5, 4000, 100, 2000, 2000"]);
        var report = BoostAnalyzer.Analyze([log]);
        Assert.Single(report.Pulls);
        Assert.Contains("ldtvm", report.MissingVariables);
        Assert.Contains("ldimx_w", report.MissingVariables);
        Assert.True(double.IsNaN(report.Pulls[0].MaxDutyPercent));
    }
}

public class EcuFlashTests
{
    [Fact]
    public void BuildsEcuflashCommandLines()
    {
        var c = new Me71Tuner.Core.Flashing.FlashConnection(SlowInit: true, UsbIndex: 1);
        Assert.Equal(["--slow", "--usb", "1", "kwp", "info"], Me71Tuner.Core.Flashing.EcuFlash.InfoArgs(c));
        Assert.Equal(["-f", "kwp", "write", "diff", "--layout", "29F800BB", "t.bin"],
            Me71Tuner.Core.Flashing.EcuFlash.WriteArgs(new(), "t.bin", diff: true));
        Assert.Equal(["-f", "kwp", "read", "full", "--layout", "29F800BB", "b.bin"],
            Me71Tuner.Core.Flashing.EcuFlash.ReadFullArgs(new(), "b.bin"));
    }

    [Fact]
    public void ParsesProgressAndPartNumber()
    {
        Assert.Equal(42, Me71Tuner.Core.Flashing.EcuFlash.ParsePercent(" 42% "));
        Assert.Null(Me71Tuner.Core.Flashing.EcuFlash.ParsePercent("Connecting..."));
        Assert.Equal("8D0907551M", Me71Tuner.Core.Flashing.EcuFlash.FindPartNumber("VAG number: 8D0907551M  \nSW 0002"));
        Assert.Equal("0002", Me71Tuner.Core.Flashing.EcuFlash.FindSoftwareVersion("ID: 8D0907551M  2.7l V6/5VT         0002\n", "8D0907551M"));
        Assert.Null(Me71Tuner.Core.Flashing.EcuFlash.FindSoftwareVersion("8D0907551M", "8D0907551M"));
    }
}

public class LogFilePathTests
{
    [Fact]
    public void LoadKeepsTheFullPath()
    {
        var path = Path.Combine(Path.GetTempPath(), $"me71-{Guid.NewGuid():N}.csv");
        File.WriteAllLines(path, ["TimeStamp, nmot_w", "0, 800"]);
        try
        {
            var log = LogFile.Load(path);
            Assert.Equal(Path.GetFullPath(path), log.FilePath);
            Assert.Equal(0, log.IndexOf("TimeStamp"));
            Assert.Single(log.Samples);
        }
        finally
        {
            File.Delete(path);
        }
    }
}

public class PidHelperTests
{
    [Fact]
    public void InterpolatesRpmPointsAcrossTheAxis()
    {
        var anchors = PidHelper.ParseAnchors("2000=20, 4000=10");
        var grid = new double[3, 2];
        PidHelper.FillAlongRpm(grid, [1000, 3000, 5000], rpmOnRows: true, anchors);
        Assert.Equal([20, 20, 15, 15, 10, 10], grid.Cast<double>());

        var oneRow = new double[1, 3];
        PidHelper.FillAlongRpm(oneRow, [1000, 3000, 5000], rpmOnRows: false, anchors);
        Assert.Equal([20, 15, 10], oneRow.Cast<double>());

        var onlyFirstColumn = new double[3, 2];
        PidHelper.FillAlongRpm(onlyFirstColumn, [1000, 3000, 5000], true, anchors, otherIndex: 0);
        Assert.Equal([20, 0, 15, 0, 10, 0], onlyFirstColumn.Cast<double>());

        Assert.Throws<FormatException>(() => PidHelper.ParseAnchors("3000:20"));
    }

    [Fact]
    public void FillsKfldimxCellsFromLoggedDutyPlusMargin()
    {
        var grid = new double[2, 2];
        DutyCell[] logged = [new(3000, 500, 60, 10), new(5000, 800, 70, 10)];
        var filled = PidHelper.FillFromHoldingDuty(grid, [3000, 6000], [500, 1000], rpmOnRows: true, logged, marginPercent: 5);
        Assert.True(filled[0, 0]);
        Assert.Equal(65, grid[0, 0], 6);
        Assert.False(filled[1, 1]); // 6000 rpm / 1000 hPa has no logged point within one step
        Assert.False(filled[0, 1]);
    }
}

public class HalvedPressureTests
{
    [Fact]
    public void LogsFromA5120EcuWithAStockDefinitionAreDoubled()
    {
        var lines = new[]
        {
            "TimeStamp, nmot, pu, plsol, pvdkds_w, wped_w",
            "0.00, 3000, 485, 1000, 990, 100",
            "0.05, 3100, 486, 1100, 1095, 100",
        };
        var log = LogFile.Parse(lines);
        Assert.True(log.PressuresDoubled);
        Assert.Equal(970, log.Samples[0][log.IndexOf("pu")]);
        Assert.Equal(2000, log.Samples[0][log.IndexOf("plsol")]);
        Assert.Equal(3000, log.Samples[0][log.IndexOf("nmot")]);
    }

    [Fact]
    public void NormalLogsAreLeftAlone()
    {
        var log = LogFile.Parse(["TimeStamp, nmot, pu", "0.00, 3000, 985"]);
        Assert.False(log.PressuresDoubled);
        Assert.Equal(985, log.Samples[0][log.IndexOf("pu")]);
    }
}
