using Me71Tuner.Core.Checksums;
using Me71Tuner.Core.Rom;
using Me71Tuner.Core.Tuning;
using Me71Tuner.Core.Xdf;
using Xunit;

namespace Me71Tuner.Core.Tests;

public class ExpressionTests
{
    [Theory]
    [InlineData("0.75 * X", 20, 15)]
    [InlineData("0.75 * X+ -48", 100, 27)]
    [InlineData("-0.5 * X", 4, -2)]
    [InlineData("307432 / X", 4, 76858)]
    [InlineData("(X + 2) * 3", 1, 9)]
    [InlineData("X", 7, 7)]
    public void Evaluates(string equation, double x, double expected) =>
        Assert.Equal(expected, Expression.Parse(equation).Evaluate(x), 6);

    [Fact]
    public void RejectsOtherVariables() => Assert.False(Expression.TryParse("X * Y", out _));

    [Fact]
    public void ScalesTheInputForPatchedValues()
    {
        var halved = Expression.Parse("0.039063 * X + -16").WithInputScaled(2);
        Assert.Equal(0.039063 * 200 - 16, halved.Evaluate(100), 6);
        Assert.Equal(1000.0 / 50, Expression.Parse("1000 / x").WithInputScaled(0.5).Evaluate(100), 6);
    }
}

public class XdfAndRomTests
{
    [Fact]
    public void ParsesTablesConstantsAndCategories()
    {
        var def = TestRom.Definition();
        Assert.Equal("8D0907551M-0002", def.Title);
        var kfzw = def.FindAll("KFZW").Single();
        Assert.Equal(2, kfzw.Rows);
        Assert.Equal(3, kfzw.Columns);
        Assert.True(kfzw.Data.Signed);
        Assert.Equal(["Timing"], kfzw.Categories);
        Assert.True(def.FindAll("NMAX").Single().IsConstant);
        Assert.Equal(["5120 - Scalar changes"], def.FindAll("DSLGRAD").Single().Categories);
    }

    [Fact]
    public void ReadsAndWritesValuesInRealUnits()
    {
        var dir = TestRom.TempDir();
        var image = RomImage.Load(TestRom.WriteImage(dir));
        var def = TestRom.Definition();

        var kfzw = def.FindAll("KFZW").Single();
        var values = MapValues.Read(image, kfzw);
        Assert.Equal(15.0, values[0, 0]);
        Assert.Equal(18.75, values[1, 2]);
        Assert.Equal([30.0, 60.0, 90.0], MapValues.ReadAxis(image, kfzw.XAxis, 3));
        Assert.Equal([1000.0, 4000.0], MapValues.ReadAxis(image, kfzw.YAxis, 2));

        // Negative timing must round-trip through the signed byte.
        var stored = MapValues.WriteCell(image, kfzw, 0, 1, -3.0);
        Assert.Equal(-3.0, stored);
        Assert.Equal(-3.0, MapValues.ReadCell(image, kfzw, 0, 1));
        Assert.Equal(0xFC, image.Bytes[0x11001]);

        // Values round to the nearest storable step.
        var ldrxn = def.FindAll("LDRXN").Single();
        Assert.Equal([2000.0, 3000.0, 4000.0, 5000.0], MapValues.ReadAxis(image, ldrxn.XAxis, 4));
        var rounded = MapValues.WriteCell(image, ldrxn, 0, 2, 170.01);
        Assert.InRange(rounded, 170.01 - 0.0118, 170.01 + 0.0118); // within half a step (0.023438 / 2)
        Assert.Equal(7254, BitConverter.ToUInt16(image.Bytes.Slice(0x12004, 2)));
    }

    [Fact]
    public void HandlesBigEndianAndReciprocalEquations()
    {
        var image = RomImage.Load(TestRom.WriteImage(TestRom.TempDir()));
        var krkte = TestRom.Definition().FindAll("KRKTE").Single();
        Assert.Equal(307432.0 / 300, MapValues.ReadCell(image, krkte, 0, 0), 6);
        MapValues.WriteCell(image, krkte, 0, 0, 307432.0 / 400);
        Assert.Equal(0x01, image.Bytes[0x15000]);
        Assert.Equal(0x90, image.Bytes[0x15001]);
    }

    [Fact]
    public void RefusesValuesThatDoNotFit()
    {
        var image = RomImage.Load(TestRom.WriteImage(TestRom.TempDir()));
        var kfzw = TestRom.Definition().FindAll("KFZW").Single();
        Assert.Throws<ArgumentOutOfRangeException>(() => MapValues.WriteCell(image, kfzw, 0, 0, 200));
    }
}

public class SessionAndSafetyTests
{
    [Fact]
    public void ResolvesEssentialMapsAndSkipsPatchEntries()
    {
        var session = TuneSession.Open(TestRom.WriteImage(TestRom.TempDir()), TestRom.Definition());
        Assert.True(session.Get("KFZW").IsAvailable);
        Assert.False(session.Get("DSLGRAD").IsAvailable); // only defined under a patch category
        Assert.False(session.Get("LAMFA").IsAvailable);   // not in the test definition
        Assert.Equal(TestRom.Id, session.Identification);
    }

    [Fact]
    public void WarnsAboutMismatchedSoftwareVersion()
    {
        var dir = TestRom.TempDir();
        var path = TestRom.WriteImage(dir, b => System.Text.Encoding.ASCII.GetBytes("0001").CopyTo(b, 0x1000 + TestRom.Id.Length - 4));
        var session = TuneSession.Open(path, TestRom.Definition());
        Assert.Contains(session.OpenWarnings, w => w.Contains("0001"));
    }

    [Fact]
    public void OpensFilesWithAnotherOrNoIdWithAWarning()
    {
        var dir = TestRom.TempDir();
        var other = TestRom.WriteImage(dir, b => System.Text.Encoding.ASCII.GetBytes("8D0907551L").CopyTo(b, 0x1000));
        Assert.Contains(TuneSession.Open(other, TestRom.Definition()).OpenWarnings, w => w.Contains("8D0907551L"));
        var none = TestRom.WriteImage(TestRom.TempDir(), b => System.Text.Encoding.ASCII.GetBytes("XXXXXXXXXX").CopyTo(b, 0x1000));
        Assert.Contains(TuneSession.Open(none, TestRom.Definition()).OpenWarnings, w => w.Contains("No 8D0907551"));
    }

    [Fact]
    public void TracksChangesAndReverts()
    {
        var session = TuneSession.Open(TestRom.WriteImage(TestRom.TempDir()), TestRom.Definition());
        session.SetValue("LDRXN", 0, 3, 160);
        Assert.Equal([("LDRXN", 1)], session.Changes());
        Assert.False(session.HasChangesOutsideEssentialMaps());
        session.RevertToStock("LDRXN");
        Assert.Empty(session.Changes());
    }

    [Fact]
    public void StockFileHasNoFindings()
    {
        var session = TuneSession.Open(TestRom.WriteImage(TestRom.TempDir()), TestRom.Definition());
        Assert.Empty(SafetyChecker.Check(session));
    }

    [Fact]
    public void WarnsOnTimingLoadAndRevs()
    {
        var session = TuneSession.Open(TestRom.WriteImage(TestRom.TempDir()), TestRom.Definition());
        session.SetValue("KFZW", 1, 1, 30);     // +12 degrees
        session.SetValue("LDRXN", 0, 3, 200);   // past 191%
        session.SetValue("NMAX", 0, 0, 7500);   // +700 rpm, and now above NMAXF

        var findings = SafetyChecker.Check(session);
        Assert.Contains(findings, f => f.Map == "KFZW" && f.Severity == Severity.Warning);
        Assert.Contains(findings, f => f.Map == "LDRXN" && f.Severity == Severity.Warning);
        Assert.Contains(findings, f => f.Map == "NMAX" && f.Severity == Severity.Warning);
        Assert.Contains(findings, f => f.Map == "NMAXF" && f.Severity == Severity.Error);
        Assert.False(SafetyChecker.CanSave(findings, warningsAcknowledged: true));
    }

    [Fact]
    public void BlocksDecreasingMafCurve()
    {
        var session = TuneSession.Open(TestRom.WriteImage(TestRom.TempDir()), TestRom.Definition());
        session.SetValue("MLHFM", 0, 2, 50);
        var findings = SafetyChecker.Check(session);
        Assert.Contains(findings, f => f.Map == "MLHFM" && f.Severity == Severity.Error);
    }

    [Fact]
    public void WarningsNeedAcknowledgement()
    {
        var warning = new[] { new SafetyFinding(Severity.Warning, "KFZW", "x") };
        Assert.False(SafetyChecker.CanSave(warning, false));
        Assert.True(SafetyChecker.CanSave(warning, true));
        Assert.True(SafetyChecker.CanSave([], false));
    }
}

public class ChecksumGateTests
{
    private sealed class FakeTool(bool correctOk, bool verifyOk) : IChecksumTool
    {
        public Task<ChecksumResult> CheckAsync(string path, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ChecksumResult(verifyOk, verifyOk ? 0 : 1, "check"));

        public Task<ChecksumResult> CorrectAsync(string input, string output, CancellationToken cancellationToken = default)
        {
            if (correctOk)
            {
                File.Copy(input, output);
            }
            return Task.FromResult(new ChecksumResult(correctOk, 0, "correct"));
        }
    }

    [Fact]
    public async Task SavesOnlyWhenCorrectionAndVerificationPass()
    {
        var dir = TestRom.TempDir();
        var stock = TestRom.WriteImage(dir);
        var image = RomImage.Load(stock);

        var ok = await ChecksumGate.SaveAsync(new FakeTool(true, true), image, stock, Path.Combine(dir, "tuned.bin"));
        Assert.True(ok.Saved);
        Assert.True(File.Exists(Path.Combine(dir, "tuned.bin")));

        var badVerify = await ChecksumGate.SaveAsync(new FakeTool(true, false), image, stock, Path.Combine(dir, "tuned2.bin"));
        Assert.False(badVerify.Saved);
        Assert.False(File.Exists(Path.Combine(dir, "tuned2.bin")));

        var badCorrect = await ChecksumGate.SaveAsync(new FakeTool(false, true), image, stock, Path.Combine(dir, "tuned3.bin"));
        Assert.False(badCorrect.Saved);
        Assert.False(File.Exists(Path.Combine(dir, "tuned3.bin")));
    }

    [Fact]
    public async Task NeverOverwritesStockOrExistingFiles()
    {
        var dir = TestRom.TempDir();
        var stock = TestRom.WriteImage(dir);
        var image = RomImage.Load(stock);
        Assert.False((await ChecksumGate.SaveAsync(new FakeTool(true, true), image, stock, stock)).Saved);
        File.WriteAllText(Path.Combine(dir, "exists.bin"), "x");
        Assert.False((await ChecksumGate.SaveAsync(new FakeTool(true, true), image, stock, Path.Combine(dir, "exists.bin"))).Saved);
    }

    [Theory]
    [InlineData(0, "\n*** DONE! 0 error(s) in stock.bin! ***\n", true)]
    [InlineData(1, "\n*** DONE! 2 error(s) in stock.bin! ***\n", false)]
    [InlineData(0, "\n*** DONE! 3/3 error(s) in a.bin corrected in b.bin! ***\n", true)]
    [InlineData(1, "\n*** WARNING! 1/3 uncorrected error(s) in a.bin! ***\n", false)]
    [InlineData(1, "\n*** ABORTING! 1 uncorrectable error(s) in a.bin! ***\n", false)]
    [InlineData(0, "\n*** No errors were found and so no \"b.bin\" was generated.\n", true)]
    [InlineData(0, "something unexpected", false)]
    public void InterpretsMe7SumOutput(int exitCode, string output, bool ok) =>
        Assert.Equal(ok, Me7SumTool.Interpret(exitCode, output).Ok);
}

public class ThrottleMathTests
{
    [Fact]
    public void InterpolatesAndInvertsWithClamping()
    {
        double[] xs = [0, 10, 20];
        double[] ys = [0, 100, 300];
        Assert.Equal(50, ThrottleRescaler.Interpolate(xs, ys, 5), 6);
        Assert.Equal(300, ThrottleRescaler.Interpolate(xs, ys, 99), 6);
        Assert.Equal(15, ThrottleRescaler.InverseInterpolate(xs, ys, 200), 6);
        Assert.Equal(0, ThrottleRescaler.InverseInterpolate(xs, ys, -5), 6);
        Assert.Equal(20, ThrottleRescaler.InverseInterpolate(xs, ys, 1000), 6);
    }

    [Fact]
    public void LaunchSettingsAreLockedWithoutThePatch()
    {
        var session = TuneSession.Open(TestRom.WriteImage(TestRom.TempDir()), TestRom.Definition());
        Assert.False(session.AlNlsInstalled);
        Assert.False(session.Get("LaunchRPM").IsAvailable);
    }
}

public class ProfileAndInjectorTests
{
    [Fact]
    public void KrkteMatchesS4WikiExamples()
    {
        // S4wiki: stock S4 injectors (349 cc/min at 4 bar) give 0.0944; RS4 (480 cc/min at 4 bar) give 0.0686.
        Assert.Equal(0.0944, InjectorMath.Krkte(349, 4, 4), 3);
        Assert.Equal(0.0686, InjectorMath.Krkte(480, 4, 4), 3);
        // Rated at 3 bar, run at 4 bar: flow scales with sqrt(4/3).
        Assert.Equal(1065 * Math.Sqrt(4.0 / 3.0), InjectorMath.FlowAtPressure(1065, 3, 4), 6);
        Assert.Equal(2 * InjectorMath.Krkte(1065, 3, 4), InjectorMath.Krkte(1065, 3, 4, 2.0), 9);
        Assert.Throws<ArgumentOutOfRangeException>(() => InjectorMath.Krkte(0, 3, 4));
    }

    [Fact]
    public void ProfilesSaveLoadAndCompare()
    {
        var dir = TestRom.TempDir();
        var stock = TestRom.WriteImage(dir);
        var session = TuneSession.Open(stock, TestRom.Definition());
        session.SetValue("LDRXN", 0, 1, 160);
        session.SetValue("KFZW", 1, 0, 20.25);

        var path = Path.Combine(dir, "e85.json");
        TuneProfile.Capture(session, "E85", "test").Save(path);
        var loaded = TuneProfile.Load(path);
        Assert.Equal("E85", loaded.Name);
        Assert.Equal(2, loaded.Maps.Count);

        var fresh = TuneSession.Open(stock, TestRom.Definition());
        Assert.Equal(2, loaded.CompareWith(fresh).Count);
        Assert.Empty(loaded.ApplyTo(fresh));
        Assert.Equal(160, fresh.ReadWorking("LDRXN")[0, 1], 1);
        Assert.Equal(20.25, fresh.ReadWorking("KFZW")[1, 0]);
        Assert.Empty(loaded.CompareWith(fresh));

        // Loading resets edits that aren't in the profile.
        fresh.SetValue("NMAX", 0, 0, 6900);
        loaded.ApplyTo(fresh);
        Assert.Equal(6800, fresh.ReadWorking("NMAX")[0, 0]);
    }

    [Fact]
    public void ProfilesRefuseOtherSoftware()
    {
        var dir = TestRom.TempDir();
        var session = TuneSession.Open(TestRom.WriteImage(dir), TestRom.Definition());
        var profile = TuneProfile.Capture(session, "x");
        profile.Definition = "8D0907551M-0001";
        Assert.Throws<InvalidOperationException>(() => profile.ApplyTo(session));
    }
}

public class MapHelpTests
{
    [Fact]
    public void CategoryNamesAreCleanedAndTranslated()
    {
        Assert.Equal("PROKON: Project configuration (which hardware the ECU expects)", MapHelp.CategoryDisplayName("PROKON: 4.20      Projektkonfiguration"));
        Assert.Equal("Boost PID", MapHelp.CategoryDisplayName("Boost PID"));
    }

    [Fact]
    public void OnlyGermanDescriptionsGetARoughTranslation()
    {
        Assert.Null(MapHelp.RoughTranslation("Maximum specified load"));
        Assert.Null(MapHelp.RoughTranslation("Motor temperature threshold for compressor cutoff"));
        Assert.Equal("debounce time for permanent ASR/MSR-switch-off at message (CAN) error",
            MapHelp.RoughTranslation("Entprellzeit für irreversible ASR/MSR-Abschaltung bei Botschaftsfehler"));
    }
}


public class FunctionSheetTests
{
    [Fact]
    public void LooksUpLabelsIncludingXdfSuffixes()
    {
        Assert.True(FunctionSheet.LabelCount > 2000);
        var kfzw = FunctionSheet.Find("KFZW");
        Assert.NotNull(kfzw);
        Assert.Equal("ZWGRU", kfzw!.Function);
        Assert.Equal("configuration of power stage (actuators)", FunctionSheet.Find("ESKONF")!.Description);
        Assert.Equal("KUMSRL", FunctionSheet.Find("KUMSRL (2)")!.Label);
        Assert.Null(FunctionSheet.Find("NOT_A_LABEL_XYZ"));
    }

    [Fact]
    public void BoostMapsComeFromTheTurboSheetInEnglish()
    {
        var imx = FunctionSheet.Find("KFLDIMX")!;
        Assert.Equal(SheetSource.Audi18T, imx.Sheet);
        Assert.Equal("LDRPID", imx.Function);
        Assert.Equal("Boost PID I-term limit map", imx.Description);
        Assert.Contains("1.8T", imx.PageText);
        Assert.Equal("LDRLMX", FunctionSheet.Find("LDRXN_1_A")!.Function);
        // Labels both sheets know keep the English Alfa description.
        Assert.Equal(SheetSource.Alfa, FunctionSheet.Find("KFZW")!.Sheet);
    }
}

public class AxisInterpolationTests
{
    [Fact]
    public void BilinearLookupHoldsEdgesAndInterpolatesInside()
    {
        var grid = new double[,] { { 0, 10 }, { 20, 30 } };
        double[] x = [0, 10];
        double[] y = [100, 200];
        Assert.Equal(15, AxisEditor.Interpolate(grid, x, y, 150, 5), 6);
        Assert.Equal(0, AxisEditor.Interpolate(grid, x, y, 50, -5), 6);
        Assert.Equal(30, AxisEditor.Interpolate(grid, x, y, 999, 99), 6);
    }
}

public class ChangeImpactTests
{
    [Fact]
    public void KfzwFeedsTheBasicIgnitionAngle()
    {
        var impacts = ChangeImpact.For("KFZW");
        Assert.Contains(impacts, i => i.Function.Code == "ZWGRU" && i.Outputs.Any(o => o.LoggerName == "zwgru"));
        Assert.Contains("ZWGRU", ChangeImpact.Describe("KFZW"));
        Assert.Empty(ChangeImpact.For("NOT_A_LABEL_XYZ"));
    }

    [Fact]
    public void KfldimxFeedsTheWastegateDuty()
    {
        var impacts = ChangeImpact.For("KFLDIMX");
        Assert.Contains(impacts, i => i.Function.Code == "LDRPID" && i.Function.Sheet == SheetSource.Audi18T
            && i.Outputs.Any(o => o.LoggerName == "ldtv" && o.UsedBy.Any(f => f.Code == "LDTVMA")));
    }
}
