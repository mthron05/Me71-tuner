using Me71Tuner.Core.Tuning;
using Me71Tuner.Core.Xdf;
using Xunit;

namespace Me71Tuner.Core.Tests;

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
