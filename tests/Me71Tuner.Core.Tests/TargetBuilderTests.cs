using Me71Tuner.Core.Tuning;
using Me71Tuner.Core.Xdf;
using Xunit;

namespace Me71Tuner.Core.Tests;

public class TargetBuilderTests
{
    private static TuneSession? RealSession()
    {
        var bin = Environment.GetEnvironmentVariable("ME71_STOCK_BIN");
        var xdf = Environment.GetEnvironmentVariable("ME71_XDF");
        return File.Exists(bin) && File.Exists(xdf) ? TuneSession.Open(bin!, XdfParser.Load(xdf!)) : null;
    }

    [Fact]
    public void ParsesCurvesAndGrids()
    {
        var curve = TargetBuilder.ParseCurve("4000 150\n2000, 120 # comment\n3000=140");
        Assert.Equal([2000, 3000, 4000], curve.Select(p => p.X));
        Assert.Equal(130, TargetBuilder.Interpolate(curve, 2500)!.Value, 9);
        Assert.Null(TargetBuilder.Interpolate(curve, 1500));
        Assert.Null(TargetBuilder.Interpolate(curve, 4500));
        Assert.Throws<ArgumentException>(() => TargetBuilder.ParseCurve("3000 1\n3000 2"));
        Assert.Throws<ArgumentException>(() => TargetBuilder.ParseCurve("3000"));

        var (cols, rows) = TargetBuilder.ParseGrid("rpm\t100\t150\n4000\t20\t10\n2000\t24\t14");
        Assert.Equal([100, 150], cols);
        Assert.Equal(2000, rows[0].Rpm);
        Assert.Throws<ArgumentException>(() => TargetBuilder.ParseGrid("rpm 150 100\n2000 1 2"));
    }

    [Fact]
    public void BuildsOnlyInsideTheEnteredRange()
    {
        if (RealSession() is not { } session)
        {
            return;
        }
        var stock = session.ReadWorking("LDRXN");
        var plan = TargetBuilder.PlanMaxLoad(session, TargetBuilder.ParseCurve("2000 150\n5000 180"), alsoKnockLimit: false);
        TargetBuilder.Apply(session, plan);
        var x = session.XAxis("LDRXN");
        var after = session.ReadWorking("LDRXN");
        for (var c = 0; c < x.Count; c++)
        {
            if (x[c] < 2000 || x[c] > 5000)
            {
                Assert.Equal(stock[0, c], after[0, c], 6);
            }
            else
            {
                Assert.InRange(after[0, c] - (150 + (30 * (x[c] - 2000) / 3000)), -0.6, 0.6);
            }
        }
        var high = TargetBuilder.PlanMaxLoad(session, TargetBuilder.ParseCurve("3000 200"), alsoKnockLimit: true);
        Assert.Contains(high.Notes, n => n.Contains("KFMIRL"));
        Assert.Contains(high.Notes, n => n.Contains("16-bit"));
        Assert.Equal(2, high.Maps.Count);

        var reach = TargetBuilder.PlanKfmirlReach(session, TargetBuilder.ParseCurve("2000 200\n5000 230"), 60);
        TargetBuilder.Apply(session, reach);
        var kfmirl = session.ReadWorking("KFMIRL");
        var rpm = session.YAxis("KFMIRL");
        var row = Enumerable.Range(0, rpm.Count).First(r => rpm[r] >= 3000);
        Assert.InRange(kfmirl[row, kfmirl.GetLength(1) - 1] - (200 + (30 * (rpm[row] - 2000) / 3000)), -0.6, 0.6);
        for (var c = 1; c < kfmirl.GetLength(1); c++)
        {
            Assert.True(kfmirl[row, c] >= kfmirl[row, c - 1]);
        }

        var boost = TargetBuilder.PlanBoostCeiling(session, TargetBuilder.ParseCurve("3000 25\n6000 25"), BoostUnit.Psi, 1000);
        var ratio = boost.Maps[0].Changes.First().New;
        Assert.Equal((25 * 68.9476 + 1000) / 1000, ratio, 2);
        Assert.Contains(boost.Notes, n => n.Contains("MAP sensor"));

        var (cols, grid) = TargetBuilder.ParseGrid("load 100 150\n3000 20 10\n5000 22 12");
        var timing = TargetBuilder.PlanTiming(session, cols, grid, ["KFZW"], TimingMode.Absolute, neverAdvancePastCurrent: true);
        Assert.All(timing.Maps[0].Changes, c => Assert.True(c.New <= c.Old + 1e-9));

        var lambda = TargetBuilder.PlanLambda(session, TargetBuilder.ParseCurve("3000 0.8\n6000 0.78"), 1.0);
        Assert.All(lambda.Maps[0].Changes, c => Assert.Equal(session.XAxis("LAMFA").Count - 1, c.Col));
        Assert.NotEmpty(lambda.Maps[0].Changes);
    }
}

public class MapSensorScalingTests
{
    [Fact]
    public void FillsOwnerValuesForThreeAndFourBar()
    {
        Assert.Equal((658.82, -63.53), MapSensorScaling.For(MapSensor.ThreeBar));
        Assert.Equal((875.0, 62.5), MapSensorScaling.For(MapSensor.FourBar));
        Assert.Null(MapSensorScaling.For(MapSensor.Stock));

        var bin = Environment.GetEnvironmentVariable("ME71_STOCK_BIN");
        var xdf = Environment.GetEnvironmentVariable("ME71_XDF");
        if (!File.Exists(bin) || !File.Exists(xdf))
        {
            return;
        }
        var session = TuneSession.Open(bin!, XdfParser.Load(xdf!));
        session.SetMapSensor(MapSensor.FourBar);
        Assert.NotNull(MapSensorScaling.Write(session, MapSensor.FourBar));
        Assert.InRange(session.ReadWorking("DSLGRAD")[0, 0], 874.5, 875.5);
        Assert.InRange(session.ReadWorking("DSLOFS")[0, 0], 62, 63);
        Assert.DoesNotContain(SafetyChecker.Check(session), f => f.Map == "DSLGRAD" && f.Severity == Severity.Error);
    }
}

public class MapSensorRangeTests
{
    [Fact]
    public void FaultVoltagesCoverTheNewSensors()
    {
        var bin = Environment.GetEnvironmentVariable("ME71_STOCK_BIN");
        var xdf = Environment.GetEnvironmentVariable("ME71_XDF");
        if (!File.Exists(bin) || !File.Exists(xdf))
        {
            return;
        }
        foreach (var sensor in new[] { MapSensor.ThreeBar, MapSensor.FourBar })
        {
            var session = TuneSession.Open(bin!, XdfParser.Load(xdf!));
            session.SetMapSensor(sensor);
            MapSensorScaling.Write(session, sensor);
            var range = MapSensorScaling.FaultRange(session)!.Value;
            Assert.True(range.MinHpa < 250, $"{sensor}: {range.MinHpa}");
            Assert.True(range.MaxHpa >= MapSensorScaling.SensorMaxHpa(sensor)!.Value, $"{sensor}: {range.MaxHpa}");
            Assert.DoesNotContain(SafetyChecker.Check(session), f => f.Map is "UADPLMN" or "UADPLMX");
        }
    }
}
