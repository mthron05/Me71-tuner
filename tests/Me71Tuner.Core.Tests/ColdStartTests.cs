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
