using Me71Tuner.Core.Logging;
using Me71Tuner.Core.Tuning;
using Me71Tuner.Core.Xdf;
using Xunit;

namespace Me71Tuner.Core.Tests;

public class ColdStartTests
{
    private static TuneSession? RealSession()
    {
        var bin = Environment.GetEnvironmentVariable("ME71_STOCK_BIN");
        var xdf = Environment.GetEnvironmentVariable("ME71_XDF");
        return File.Exists(bin) && File.Exists(xdf) ? TuneSession.Open(bin!, XdfParser.Load(xdf!)) : null;
    }

    [Fact]
    public void InterpolatesFactorsAndHoldsTheEnds()
    {
        var points = ColdStart.ParsePoints("-20 1.4\n0, 1.2\n# comment\n40=1.0");
        Assert.Equal(1.4, ColdStart.FactorAt(points, -40), 9);
        Assert.Equal(1.3, ColdStart.FactorAt(points, -10), 9);
        Assert.Equal(1.1, ColdStart.FactorAt(points, 20), 9);
        Assert.Equal(1.0, ColdStart.FactorAt(points, 90), 9);
        Assert.Throws<ArgumentException>(() => ColdStart.ParsePoints("cold 1.2"));
        Assert.Throws<ArgumentException>(() => ColdStart.ParsePoints("-10 0"));
        Assert.Throws<ArgumentException>(() => ColdStart.ParsePoints(""));
    }

    [Fact]
    public void ScalesEveryCopyByTemperature()
    {
        if (RealSession() is not { } session)
        {
            return;
        }
        var entries = ColdStart.Find(session);
        var fkstt = entries.Single(e => e.Map.Name == "FKSTT");
        Assert.True(fkstt.Found);
        session.TryGetTable(fkstt.Copies[0], out var table);
        var axes = ColdStart.TemperatureAxes(table);
        Assert.Contains(TemperatureAxis.Columns, axes);

        var before = session.ReadWorking(fkstt.Copies[0]);
        var temps = session.XAxis(fkstt.Copies[0]);
        var points = new[] { new TemperaturePoint(-30, 1.5), new TemperaturePoint(20, 1.0) };
        var result = ColdStart.Scale(session, fkstt.Copies, TemperatureAxis.Columns, points, aboveOneOnly: false);
        Assert.True(result.ChangedCells > 0);
        foreach (var copy in fkstt.Copies)
        {
            var after = session.ReadWorking(copy);
            for (var c = 0; c < temps.Count; c++)
            {
                Assert.Equal(before[0, c] * ColdStart.FactorAt(points, temps[c]), after[0, c], 1);
            }
        }
        Assert.True(ColdStart.Find(session).Single(e => e.Map.Name == "FKSTT").CopiesMatch);

        // KFFWL has two temperature axes.
        var kffwl = entries.Single(e => e.Map.Name == "KFFWL");
        if (kffwl.Found)
        {
            session.TryGetTable(kffwl.Copies[0], out var warm);
            Assert.Equal(2, ColdStart.TemperatureAxes(warm).Count);
        }
    }

    [Fact]
    public void ScalingOnlyAboveOneLeavesNeutralCellsAlone()
    {
        if (RealSession() is not { } session || !session.TryGetTable("KFWKSTT", out _))
        {
            return;
        }
        var before = session.ReadWorking("KFWKSTT");
        ColdStart.Scale(session, ["KFWKSTT"], TemperatureAxis.Rows, [new TemperaturePoint(0, 2)], aboveOneOnly: true);
        var after = session.ReadWorking("KFWKSTT");
        for (var r = 0; r < before.GetLength(0); r++)
        {
            for (var c = 0; c < before.GetLength(1); c++)
            {
                if (before[r, c] <= 1)
                {
                    Assert.Equal(before[r, c], after[r, c], 9);
                }
            }
        }
    }

    [Fact]
    public void FindsCrankTimeStallsAndFuelErrorByBand()
    {
        var lines = new List<string> { "TimeStamp,nmot_w,tmot,lamsoni_w,lamsbg_w,fr_w" };
        var time = 0.0;
        void Add(double rpm, double temp, double lam, double trim)
        {
            lines.Add(FormattableString.Invariant($"{time:0.0},{rpm},{temp},{lam},1.0,{trim}"));
            time += 0.1;
        }
        for (var i = 0; i < 5; i++) { Add(0, -5, 0, 1); }
        for (var i = 0; i < 12; i++) { Add(200, -5, 0, 1); }
        for (var i = 0; i < 30; i++) { Add(1500, -5, 1.1, 1.0); }
        for (var i = 0; i < 40; i++) { Add(1100, -2, 1.1, 1.0); }
        for (var i = 0; i < 40; i++) { Add(900, 12, 1.0, 0.95); }
        var log = LogFile.Parse(lines, "cold");
        var report = ColdStartAnalyzer.Analyze(log);
        Assert.Equal(-5, report.StartTempC);
        Assert.Equal(1.2, report.CrankSeconds!.Value, 1);
        Assert.Equal(1500, report.FlareRpm);
        var cold = report.Bands.First();
        Assert.Equal(-10, cold.FromC);
        Assert.Equal(1.1, cold.FuelError!.Value, 3);
        var warm = report.Bands.Single(b => b.FromC == 10);
        Assert.Equal(0.95, warm.FuelError!.Value, 3);
        Assert.Contains(report.Findings, f => f.Text.Contains("leaner"));
        var points = ColdStartAnalyzer.AsPoints(report);
        Assert.Equal(-5, points[0].TempC);
    }

    [Fact]
    public void ReportsAStall()
    {
        var lines = new List<string> { "TimeStamp,nmot_w,tmot" };
        var rpm = new[] { 0, 200, 200, 900, 1200, 1000, 600, 250, 0 };
        for (var i = 0; i < rpm.Length; i++)
        {
            lines.Add(FormattableString.Invariant($"{i * 0.5:0.0},{rpm[i]},0"));
        }
        var report = ColdStartAnalyzer.Analyze(LogFile.Parse(lines, "stall"));
        Assert.Contains(report.Findings, f => f.Text.StartsWith("Stalled"));
    }

    [Fact]
    public void ProjectRoundTripsEditsAndSettings()
    {
        var dir = Directory.CreateTempSubdirectory().FullName;
        var bin = TestRom.WriteImage(dir);
        var xdfPath = Path.Combine(dir, "test.xdf");
        File.WriteAllText(xdfPath, TestRom.Xdf);
        var session = TuneSession.Open(bin, XdfParser.Load(xdfPath));
        session.SetValue("KFZW", 0, 0, session.ReadWorking("KFZW")[0, 0] + 1.5);

        var project = new TuneProject { Name = "My car: E85?", BasePath = bin, XdfPath = xdfPath, SelectedMap = "KFZW", EthanolPercent = 70, ColdStartPoints = "-10 1.3" };
        project.LogPaths.Add(Path.Combine(dir, "a.csv"));
        project.CarSetup = new CarSetup { Name = "test", E85 = true, MapSensor = MapSensor.ThreeBar };
        project.CaptureFrom(session);
        var path = Path.Combine(dir, TuneProject.FileNameFor(project.Name));
        Assert.DoesNotContain(':', Path.GetFileName(path));
        project.Save(path);

        var loaded = TuneProject.Load(path);
        Assert.Equal("KFZW", loaded.SelectedMap);
        Assert.Equal(70, loaded.EthanolPercent);
        Assert.Single(loaded.LogPaths);
        Assert.Equal(MapSensor.ThreeBar, loaded.CarSetup!.MapSensor);
        var reopened = TuneSession.Open(loaded.BasePath, XdfParser.Load(loaded.XdfPath));
        Assert.Empty(loaded.RestoreTo(reopened));
        Assert.Equal(session.ReadWorking("KFZW")[0, 0], reopened.ReadWorking("KFZW")[0, 0], 6);
    }
}

public class InstalledFeaturesTests
{
    [Fact]
    public void StockFileShowsNoPatchesAndDetectsAddedOnes()
    {
        var bin = Environment.GetEnvironmentVariable("ME71_STOCK_BIN");
        var xdf = Environment.GetEnvironmentVariable("ME71_XDF");
        if (!File.Exists(bin) || !File.Exists(xdf))
        {
            return;
        }
        var session = TuneSession.Open(bin!, XdfParser.Load(xdf!));
        var before = InstalledFeatures.Scan(session);
        Assert.All(before.Take(3), f => Assert.Equal(FeatureState.Off, f.State));

        HardwareDeletes.Set(session, HardwareDelete.EgtSensors, true);
        var after = InstalledFeatures.Scan(session);
        Assert.Equal(FeatureState.AddedNow, after.Single(f => f.Name == HardwareDeletes.DisplayName(HardwareDelete.EgtSensors)).State);
        Assert.Contains("EGT", InstalledFeatures.Summary(after));
    }
}
