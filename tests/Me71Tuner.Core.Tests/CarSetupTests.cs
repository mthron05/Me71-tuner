using Me71Tuner.Core.Tuning;
using Me71Tuner.Core.Xdf;
using Xunit;

namespace Me71Tuner.Core.Tests;

public class CarSetupTests
{
    [Fact]
    public void E85ScalesKrkteByTheStoichRatio()
    {
        Assert.Equal(1.5, InjectorMath.FuelFactor(InjectorMath.E85Stoich), 6);
        Assert.Equal(InjectorMath.Krkte(1000, 3, 4) * 1.5, InjectorMath.Krkte(1000, 3, 4, 1, InjectorMath.FuelFactor(9.8)), 9);
        Assert.Throws<ArgumentOutOfRangeException>(() => InjectorMath.FuelFactor(20));
        Assert.NotEmpty(new CarSetup { E85 = true, EthanolPercent = 120 }.Validate());
        Assert.Equal(9.8, InjectorMath.BlendStoich(85), 1);
        Assert.Equal(14.7, InjectorMath.BlendStoich(0), 6);
        Assert.Equal(9.0, InjectorMath.BlendStoich(100), 6);
        Assert.InRange(InjectorMath.BlendStoich(10), 14.0, 14.2);
    }

    [Fact]
    public void ValidatesHalfFilledSections()
    {
        Assert.Empty(new CarSetup().Validate());
        Assert.NotEmpty(new CarSetup { InjectorFlowCcMin = 1000 }.Validate());
        Assert.NotEmpty(new CarSetup { MafNewDiameterMm = 90 }.Validate());
        Assert.Empty(new CarSetup { MapSensor = MapSensor.ThreeBar }.Validate());
        Assert.NotEmpty(new CarSetup { MapSensor = MapSensor.ThreeBar, Dslgrad = 650 }.Validate());
        Assert.NotEmpty(new CarSetup { LaunchLimiterRpm = 4000 }.Validate());
    }

    [Fact]
    public void AppliesTheSameWayTwiceAndRoundTripsAsJson()
    {
        var bin = Environment.GetEnvironmentVariable("ME71_STOCK_BIN");
        var xdf = Environment.GetEnvironmentVariable("ME71_XDF");
        if (!File.Exists(bin) || !File.Exists(xdf))
        {
            return;
        }
        var setup = new CarSetup
        {
            Name = "test car",
            InjectorFlowCcMin = 500, InjectorRatedBar = 3, FuelPressureBar = 4,
            MafSensor = MafSensorType.Bosch, MafOldDiameterMm = 80, MafNewDiameterMm = 90,
            ThrottleStockMm = 60, ThrottleNewMm = 65,
            EgtSensorsRemoved = true, ArmdOff = true,
        };
        var path = Path.Combine(Path.GetTempPath(), "carsetup-test.json");
        setup.Save(path);
        var loaded = CarSetup.Load(path);
        Assert.Equal(MafSensorType.Bosch, loaded.MafSensor);

        var session = TuneSession.Open(bin!, XdfParser.Load(xdf!));
        CarSetupApplier.Apply(session, loaded);
        var once = session.Working.Bytes.ToArray();
        CarSetupApplier.Apply(session, loaded);
        Assert.Equal(once, session.Working.Bytes.ToArray());
        Assert.Equal(200, MafScaling.Offset(session), 1);
        Assert.True(HardwareDeletes.IsOn(session, HardwareDelete.EgtSensors));
        Assert.Equal(InjectorMath.Krkte(500, 3, 4), session.ReadWorking("KRKTE")[0, 0], 4);
    }

    [Fact]
    public void RefusesBeforeWritingWhenAPatchCannotInstall()
    {
        var bin = Environment.GetEnvironmentVariable("ME71_STOCK_BIN");
        var xdf = Environment.GetEnvironmentVariable("ME71_TUNER_XDF");
        if (!File.Exists(bin) || !File.Exists(xdf))
        {
            return;
        }
        var session = TuneSession.Open(bin!, XdfParser.Load(xdf!));
        if (session.Pressure5120InstallProblem is null)
        {
            return;
        }
        var before = session.Working.Bytes.ToArray();
        var setup = new CarSetup { LoadAxis16Bit = true, MapSensor = MapSensor.ThreeBar, InjectorFlowCcMin = 500, InjectorRatedBar = 3, FuelPressureBar = 4 };
        Assert.Throws<InvalidOperationException>(() => CarSetupApplier.Apply(session, setup));
        Assert.Equal(before, session.Working.Bytes.ToArray());
    }
}
