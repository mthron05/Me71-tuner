using System.Text;
using Me71Tuner.Core.Rom;
using Me71Tuner.Core.Tuning;
using Me71Tuner.Core.Xdf;
using Xunit;

namespace Me71Tuner.Core.Tests;

/// <summary>Corrections to known mistakes in the community XDFs, and the patches that depend on them.</summary>
public class DefinitionCorrectionTests
{
    private static TuneSession? RealSession()
    {
        var bin = Environment.GetEnvironmentVariable("ME71_STOCK_BIN");
        var xdf = Environment.GetEnvironmentVariable("ME71_XDF");
        return File.Exists(bin) && File.Exists(xdf) ? TuneSession.Open(bin!, XdfParser.Load(xdf!)) : null;
    }

    private static XdfAxis Axis(int address, int bits, int count, string math = "X", string units = "U/min") =>
        new(units, count, new EmbeddedData(address, bits, false, bits == 16, false, 1, count), Expression.Parse(math), []);

    private static XdfTable Table(string title, int address, int bits, int rows, int cols, XdfAxis? x, XdfAxis? y, string math = "X", string units = "") =>
        new(title, "", [], IsConstant: rows * cols == 1, x, y, new EmbeddedData(address, bits, false, bits == 16, false, rows, cols),
            Expression.Parse(math), units, 2, null);

    /// <summary>A blank image with the point counts ME7 stores in front of the axes used below.</summary>
    private static RomImage Image(Action<byte[]>? edit = null)
    {
        var bytes = new byte[RomImage.Me71FlashSize];
        bytes[0x12AB4] = 8;
        bytes[0x18302] = 6;
        bytes[0x1BD0A] = 6;
        edit?.Invoke(bytes);
        var path = Path.Combine(TestRom.TempDir(), "image.bin");
        File.WriteAllBytes(path, bytes);
        return RomImage.Load(path);
    }

    private static XdfTable Corrected(XdfTable table, RomImage image, out IReadOnlyList<string> notes)
    {
        (var definition, notes) = DefinitionCorrections.Apply(new XdfDefinition("test", 0, 0, [table]), image);
        return definition.Tables.Single();
    }

    [Fact]
    public void MovesKftarxOffTheReversePedalMapsAxis()
    {
        var kftarx = Table("KFTARX", 0x1DBD2, 16, 8, 8, Axis(0x1010C, 8, 8), Axis(0x15FD8, 16, 8));
        var table = Corrected(kftarx, Image(), out var notes);
        Assert.Equal(0x12AB6, table.YAxis!.Data!.Address);
        Assert.Equal(0x1010C, table.XAxis!.Data!.Address);
        Assert.Single(notes);

        // Not when the file has something else where the axis should be, or for a map stored elsewhere.
        Assert.Same(kftarx, Corrected(kftarx, Image(b => b[0x12AB4] = 0xFF), out notes));
        Assert.Empty(notes);
        var pedal = Table("KFPEDR_0_A", 0x16000, 16, 8, 8, null, Axis(0x15FD8, 16, 8));
        Assert.Same(pedal, Corrected(pedal, Image(), out _));
    }

    [Fact]
    public void FixesTheAfterStartIdleMap()
    {
        var fromOwnerStyleXdf = Table("KFNLLNST", 0x19A1B, 8, 6, 6, Axis(0x1830A, 8, 6, "0.75*X-48", "Grad C"), Axis(0x18341, 8, 6, "X", "s"));
        var fromS4wiki = Table("KFNLLNST", 0x19A21, 8, 6, 6, Axis(0x18303, 8, 6, "X", "s"), Axis(0x18341, 8, 6, "0.75*X-48", "Grad C"));
        foreach (var source in new[] { fromOwnerStyleXdf, fromS4wiki })
        {
            var table = Corrected(source, Image(), out _);
            Assert.Equal(0x19A21, table.Data.Address);
            Assert.Equal((0x18303, "Grad C", -48.0), (table.XAxis!.Data!.Address, table.XAxis.Units, table.XAxis.Math.Evaluate(0)));
            Assert.Equal((0x18341, "s", 7.0), (table.YAxis!.Data!.Address, table.YAxis.Units, table.YAxis.Math.Evaluate(7)));
        }
    }

    [Fact]
    public void GivesKfprgAllSixRows()
    {
        var table = Corrected(Table("KFPRG", 0x1BD2E, 16, 3, 10, Axis(0x1BD1A, 16, 10), Axis(0x1BD0E, 16, 3)), Image(), out _);
        Assert.Equal((6, 10), (table.Rows, table.Columns));
        Assert.Equal((6, 6), (table.YAxis!.Count, table.YAxis.Data!.Columns));
    }

    [Fact]
    public void ReadsTtegaAndTwddtvFromTheirOwnAddress()
    {
        foreach (var (title, wrong, right) in new[] { ("TTEGA", 0x1C732, 0x1C33E), ("TWDDTV", 0x1B590, 0x1B64A) })
        {
            Assert.Equal(right, Corrected(Table(title, wrong, 16, 1, 1, null, null, "0.1*X", "s"), Image(), out var notes).Data.Address);
            Assert.Single(notes);

            // The setting that really is at the old address, and a definition that is already right, stay as they are.
            var other = Table("OTHER", wrong, 16, 1, 1, null, null);
            Assert.Same(other, Corrected(other, Image(), out _));
            var good = Table(title, right, 16, 1, 1, null, null);
            Assert.Same(good, Corrected(good, Image(), out _));
        }
    }

    [Fact]
    public void GivesFksttAndKfdyesTheirOwnAxes()
    {
        var image = Image(b => { b[0x14F9A] = 12; b[0x14FC0] = 12; b[0x18266] = 16; });
        Assert.Equal(0x14F9B, Corrected(Table("FKSTT_1_A", 0x14FA8, 16, 1, 12, Axis(0x14FC1, 8, 12), null), image, out _).XAxis!.Data!.Address);
        Assert.Equal(0x14FC1, Corrected(Table("FKSTT_0_A", 0x14FCE, 16, 1, 12, Axis(0x14F9B, 8, 12), null), image, out _).XAxis!.Data!.Address);
        var kfdyes = Corrected(Table("KFDYES", 0x1CB3E, 16, 16, 6, Axis(0x18299, 8, 6), Axis(0x18278, 8, 16)), image, out _);
        Assert.Equal((0x18299, 0x18267), (kfdyes.XAxis!.Data!.Address, kfdyes.YAxis!.Data!.Address));
    }

    [Fact]
    public void DropsTheYAxisOfCurvesThatHaveNone()
    {
        foreach (var (title, data, x, y, n) in new[] { ("FWFTBRTA", 0x1886A, 0x1885C, 0x18859, 14), ("RLLRTMO", 0x19F98, 0x19F90, 0x19F8D, 8) })
        {
            var table = Corrected(Table(title, data, 8, 1, n, Axis(x, 8, n), Axis(y, 8, 1)), Image(), out var notes);
            Assert.Null(table.YAxis!.Data);
            Assert.Equal(x, table.XAxis!.Data!.Address);
            Assert.Single(notes);
        }
    }

    [Fact]
    public void BaseOffsetIsReadInBothForms()
    {
        static int KrkteAddress(string baseOffset) =>
            XdfParser.Parse(new MemoryStream(Encoding.UTF8.GetBytes(TestRom.Xdf.Replace("<baseoffset>0</baseoffset>", baseOffset))))
                .FindAll("KRKTE").Single().Data.Address;
        Assert.Equal(0x15000, KrkteAddress("<BASEOFFSET offset=\"0\" subtract=\"0\" />"));
        Assert.Equal(0x15000 + 256, KrkteAddress("<baseoffset>256</baseoffset>"));
        Assert.Equal(0x15000 + 256, KrkteAddress("<BASEOFFSET offset=\"256\" subtract=\"0\" />"));
        Assert.Equal(0x15000 - 256, KrkteAddress("<BASEOFFSET offset=\"256\" subtract=\"1\" />"));
    }

    [Fact]
    public void FallingMafCurveIsAnErrorInEitherOrientation()
    {
        foreach (var size in new[] { "mmedrowcount=\"1\" mmedcolcount=\"4\"", "mmedrowcount=\"4\" mmedcolcount=\"1\"" })
        {
            const string original = "mmedaddress=\"0x14000\" mmedelementsizebits=\"16\" mmedrowcount=\"1\" mmedcolcount=\"4\"";
            Assert.Contains(original, TestRom.Xdf);
            var xdf = TestRom.Xdf.Replace(original, "mmedaddress=\"0x14000\" mmedelementsizebits=\"16\" " + size);
            var session = TuneSession.Open(TestRom.WriteImage(TestRom.TempDir()), XdfParser.Parse(new MemoryStream(Encoding.UTF8.GetBytes(xdf))));
            Assert.DoesNotContain(SafetyChecker.Check(session), f => f.Map == "MLHFM");
            var tall = session.Get("MLHFM").Table!.Rows > 1;
            session.SetValue("MLHFM", tall ? 2 : 0, tall ? 0 : 2, 1);
            Assert.Contains(SafetyChecker.Check(session), f => f.Map == "MLHFM" && f.Severity == Severity.Error);
        }
    }

    [Fact]
    public void RealDefinitionReadsTheAxesTheEcuUses()
    {
        if (RealSession() is not { } session || !session.TryGetTable("KFFSLDE", out _))
        {
            return; // no real files, or a cut-down definition
        }
        double[] rpm = [1000, 1500, 2000, 2500, 3000, 4000, 5000, 6000];
        Assert.Equal(0x10085, session.Get("KFLDHBN").Table!.YAxis!.Data!.Address);
        foreach (var name in new[] { "KFTARX", "KFTARXZK", "KFFLLDE", "KFFSLDE", "KFWPLGTA" })
        {
            Assert.Equal(rpm, session.YAxis(name).Select(v => Math.Round(v)));
        }
        foreach (var name in new[] { "LDORXN", "LDPBN", "TLDOBAN", "TABLDOBN", "RLKRLDA" })
        {
            Assert.Equal(0x10085, session.Get(name).Table!.XAxis!.Data!.Address);
        }
        Assert.Equal([-30, 0, 20.25, 33.75, 60, 90], session.XAxis("NLLM"));
        Assert.Equal((0x19A21, 0x18303), (session.Get("KFNLLNST").Table!.Data.Address, session.Get("KFNLLNST").Table!.XAxis!.Data!.Address));
        Assert.True(ColdStart.IsTemperatureUnit(session.Get("KFWWNS").Table!.XAxis!.Units));
        Assert.Equal(6, session.Get("KFPRG").Table!.Rows);
        Assert.InRange(session.ReadWorking("ZKWLAFWL")[0, 0], 1.9, 2.0);

        Assert.Equal((0x1C33E, 0x1B64A), (session.Get("TTEGA").Table!.Data.Address, session.Get("TWDDTV").Table!.Data.Address));
        Assert.Equal(0x18267, session.Get("KFDYES").Table!.YAxis!.Data!.Address);
        foreach (var name in new[] { "FKSTT_0_A", "FKSTT_1_A" })
        {
            var curve = session.Get(name).Table!;
            Assert.Equal(curve.Data.Address, curve.XAxis!.Data!.Address + 13); // the 12 axis bytes, then an even address
        }
        foreach (var name in new[] { "FWFTBRTA", "RLLRTMO" })
        {
            Assert.Null(session.Get(name).Table!.YAxis?.Data);
        }

        // Stretching every rpm axis no longer reaches the reverse pedal map through KFTARX.
        var pedalAxis = new EmbeddedData(0x15FD8, 16, false, true, false, 1, 8);
        Assert.All(AxisEditor.Users(session, pedalAxis), u => Assert.StartsWith("KFPEDR", u.Map));
    }

    [Fact]
    public void PressurePatchRescalesEveryLimitThatIsComparedWithPressure()
    {
        if (RealSession() is not { Pressure5120InstallProblem: null } session)
        {
            return;
        }
        session.SetMapSensor(MapSensor.ThreeBar);
        for (var i = 0; i < 8; i++)
        {
            // LDPBN is now stored in 20 hPa steps and still shows the stock pressure.
            var stockHpa = session.Stock.Bytes[0x1985E + i] * 10;
            Assert.InRange(session.ReadWorking("LDPBN")[0, i], stockHpa - 0.1, stockHpa + 10.1);
            Assert.Equal(session.ReadWorking("LDPBN")[0, i], session.Working.Bytes[0x1985E + i] * 20, 1);
        }
        Assert.Equal(5760, BitConverter.ToUInt16(session.Working.Bytes.Slice(0x168E0, 2))); // PUSMIN
        Assert.InRange(session.ReadWorking("PUSMIN")[0, 0], 449, 451);
        Assert.Equal(2688, BitConverter.ToUInt16(session.Working.Bytes.Slice(0x1BE88, 2)));
        Assert.Equal(15, session.Working.Bytes[0x10D95]); // DPUPS
        Assert.Empty(Pressure5120Patch.UnscaledLimits(session.Working));
        Assert.Empty(session.Changes());

        // A file patched by an older build kept the stock numbers; opening it says so.
        foreach (var rule in Pressure5120Patch.Rules.Where(r => r.At is not null))
        {
            for (var i = 0; i < rule.At!.Columns; i++)
            {
                Assert.Equal(rule.Stock![i], session.Stock.ReadRaw(rule.At, 0, i));
                session.Working.WriteRaw(rule.At, 0, i, rule.Stock[i]);
            }
        }
        var old = Path.Combine(TestRom.TempDir(), "old.bin");
        File.WriteAllBytes(old, session.Working.Bytes.ToArray());
        var reopened = TuneSession.Open(old, XdfParser.Load(Environment.GetEnvironmentVariable("ME71_XDF")!));
        Assert.Contains(reopened.OpenWarnings, w => w.Contains("LDPBN") && w.Contains("PUSMIN"));
        Assert.DoesNotContain(session.OpenWarnings, w => w.Contains("LDPBN"));
    }

    [Fact]
    public void LatestTimingMapFollowsTheSixteenBitLoadAxis()
    {
        if (RealSession() is not { LoadAxisInstallProblem: null } session)
        {
            return;
        }
        Assert.Equal(LoadAxisPatch.StockAxisDataAddress, session.Get("KFZWMS").Table!.XAxis!.Data!.Address);
        session.InstallLoadAxis();
        foreach (var name in new[] { "KFZW", "KFZW2", "KFZWMS" })
        {
            Assert.Equal(LoadAxisPatch.AxisDataAddress, session.Get(name).Table!.XAxis!.Data!.Address);
        }
        var axis = session.XAxis("KFZW").ToArray();
        axis[^1] = 250;
        var result = AxisEditor.SetMapAxis(session, "KFZW", true, axis, reinterpolate: true);
        Assert.Contains(result.Users, u => u.Map == "KFZWMS");
    }
}
