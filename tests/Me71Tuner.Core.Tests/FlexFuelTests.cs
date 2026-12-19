using Me71Tuner.Core.Tuning;
using Me71Tuner.Core.Xdf;
using Xunit;
using Xunit.Abstractions;

namespace Me71Tuner.Core.Tests;

public class FlexFuelTests(ITestOutputHelper output)
{
    [Fact]
    public void CodeEndsWithRetsAndStartsWithTheReplacedInstruction()
    {
        Assert.Equal(FlexFuelPatch.StockHook, FlexFuelPatch.Code[..4]);
        Assert.Equal(new byte[] { 0xDB, 0x00 }, FlexFuelPatch.Code[^2..]);
        Assert.True(FlexFuelPatch.Code.Length < FlexFuelPatch.CodeSpace);
        // calls 88:EC00 -> file 0x8EC00
        Assert.Equal(FlexFuelPatch.CodeAddress, ((FlexFuelPatch.HookCall[1] - 0x80) << 16) | (FlexFuelPatch.HookCall[3] << 8) | FlexFuelPatch.HookCall[2]);
    }

    [Fact]
    public void PushesAndPopsMatch()
    {
        var code = FlexFuelPatch.Code;
        // push r4, r5, r6, MDH, MDL, MDC right after the replaced instruction; pops in reverse before rets.
        Assert.Equal(Convert.FromHexString("ECF4ECF5ECF6EC06EC07EC87"), code[4..16]);
        Assert.Equal(Convert.FromHexString("FC87FC07FC06FCF6FCF5FCF4DB00"), code[^14..]);
    }

    [Fact]
    public void DefaultSettingsDescribeA50To150HzSensor()
    {
        var s = FlexFuelPatch.DefaultSettings();
        Assert.Equal(FlexFuelPatch.SettingsLength, s.Length);
        int Word(int at) => s[at] | (s[at + 1] << 8);
        Assert.Equal(80_000_000u, ((uint)Word(0) << 16) | (uint)Word(2));
        Assert.Equal(50.0, Word(8) / 256.0);
        Assert.Equal(150.0, Word(10) / 256.0);
        Assert.Equal(0, Word(16)); // bank 1
        Assert.Equal(50, FlexFuelPatch.EthanolPercentFor(100));
    }

    [Fact]
    public void SettingTablesAreAddedOnceAndReadBackDefaults()
    {
        var definition = new XdfDefinition("test", 0, 0x100000, []);
        var withTables = FlexFuelPatch.WithSettingTables(definition);
        Assert.Equal(FlexFuelPatch.SettingNames.Count, withTables.Tables.Count);
        Assert.Same(withTables, FlexFuelPatch.WithSettingTables(withTables));

        var image = new Rom.RomImage(new byte[0x100000]);
        image.WriteBytes(FlexFuelPatch.SettingsAddress, FlexFuelPatch.DefaultSettings());
        double Read(string name)
        {
            var t = withTables.FindAll(name).Single();
            return t.Math.Evaluate(image.ReadRaw(t.Data, 0, 0));
        }
        Assert.Equal(50, Read(FlexFuelPatch.E0FrequencyName));
        Assert.Equal(150, Read(FlexFuelPatch.E100FrequencyName));
        Assert.Equal(40, Read(FlexFuelPatch.MinFrequencyName));
        Assert.Equal(160, Read(FlexFuelPatch.MaxFrequencyName));
        Assert.Equal(1, Read(FlexFuelPatch.InputBankName));
        Assert.Equal(0, Read(FlexFuelPatch.FallbackName));
    }

    [Fact]
    public void LoggerLinesGoIntoMeasurementsOnce()
    {
        string[] ecu =
        [
            "[Version]", "Version = 1.1", "[Measurements]",
            "nmot            , {EngineSpeed}                     , 0x00F89C,  1,  0x0000, {rpm}     , 0, 0,           40,      0, {Motordrehzahl}",
            "[Other]",
        ];
        var (lines, added) = FlexFuelPatch.AddLoggerLines(ecu);
        Assert.Equal(FlexFuelPatch.LoggerLines.Count, added);
        Assert.Equal("[Other]", lines[^1]);
        var again = FlexFuelPatch.AddLoggerLines(lines);
        Assert.Equal(0, again.Added);
        Assert.Throws<InvalidDataException>(() => FlexFuelPatch.AddLoggerLines(["[Version]"]));
    }

    [Fact]
    public void InstallsOnlyIntoItsOwnBytesOnARealFile()
    {
        var bin = Environment.GetEnvironmentVariable("ME71_STOCK_BIN");
        var xdf = Environment.GetEnvironmentVariable("ME71_XDF");
        if (!File.Exists(bin) || !File.Exists(xdf))
        {
            output.WriteLine("ME71_STOCK_BIN / ME71_XDF not set; skipped.");
            return;
        }
        var session = TuneSession.Open(bin!, XdfParser.Load(xdf!));
        Assert.Equal(FlexFuelPatch.NotInstalled, session.Get(FlexFuelPatch.E0FrequencyName).Problem);
        Assert.Null(session.FlexFuelInstallProblem);
        session.InstallFlexFuel();
        Assert.True(session.FlexFuelInstalled);
        Assert.True(session.FlexFuelAddedThisSession);
        Assert.NotNull(session.FlexFuelInstallProblem);
        Assert.Null(session.Get(FlexFuelPatch.E0FrequencyName).Problem);
        Assert.Equal(50, session.ReadWorking(FlexFuelPatch.E0FrequencyName)[0, 0]);
        Assert.Equal(0, session.ReadWorking("CDATS")[0, 0]);
        Assert.False(session.HasChangesOutsideEssentialMaps());

        session.SetValue(FlexFuelPatch.InputBankName, 0, 0, 2);
        Assert.Equal(2, session.ReadWorking(FlexFuelPatch.InputBankName)[0, 0]);
        Assert.Contains(session.Changes(), c => c.Name == FlexFuelPatch.InputBankName);

        var features = InstalledFeatures.Scan(session);
        Assert.Contains(features, f => f.Name.StartsWith("Flex fuel", StringComparison.Ordinal) && f.State == FeatureState.AddedNow);

        session.RemoveFlexFuel();
        Assert.True(session.Stock.Bytes.SequenceEqual(session.Working.Bytes));
    }
}
