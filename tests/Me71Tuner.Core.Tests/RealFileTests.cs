using Me71Tuner.Core.Tuning;
using Me71Tuner.Core.Xdf;
using Xunit;
using Xunit.Abstractions;

namespace Me71Tuner.Core.Tests;

/// <summary>
/// Runs against a real stock file and definition when ME71_STOCK_BIN and ME71_XDF are set.
/// ECU files aren't committed to the repo, so these are skipped (pass trivially) otherwise.
/// </summary>
public class RealFileTests(ITestOutputHelper output)
{
    private static (string Bin, string Xdf)? Paths()
    {
        var bin = Environment.GetEnvironmentVariable("ME71_STOCK_BIN");
        var xdf = Environment.GetEnvironmentVariable("ME71_XDF");
        return File.Exists(bin) && File.Exists(xdf) ? (bin!, xdf!) : null;
    }

    [Fact]
    public void StockFileOpensAndEveryEssentialMapResolves()
    {
        if (Paths() is not { } paths)
        {
            output.WriteLine("ME71_STOCK_BIN / ME71_XDF not set; skipped.");
            return;
        }

        var session = TuneSession.Open(paths.Bin, XdfParser.Load(paths.Xdf));
        output.WriteLine($"ID: {session.Identification}");
        foreach (var map in session.Maps)
        {
            if (!map.IsAvailable)
            {
                output.WriteLine($"{map.Map.Name,-11} MISSING: {map.Problem}");
                continue;
            }
            var values = session.ReadStock(map.Map.Name);
            var flat = values.Cast<double>().ToList();
            output.WriteLine($"{map.Map.Name,-11} 0x{map.Table!.Data.Address:X5} {map.Table.Rows}x{map.Table.Columns,-3} {map.Table.Units,-8} min {flat.Min():0.###}  max {flat.Max():0.###}");
        }

        // Some definitions leave out a few maps (the 0001 one has no DSLGRAD); the core ones must be there.
        foreach (var name in new[] { "LDRXN", "KFLDHBN", "KFMIRL", "KFLDRL", "KRKTE", "TVUB", "MLHFM", "LAMFA", "KFZW", "KFZW2", "NMAX", "NMAXF" })
        {
            Assert.True(session.Get(name).IsAvailable, $"{name}: {session.Get(name).Problem}");
        }
        Assert.Empty(SafetyChecker.Check(session)); // an untouched stock file must raise nothing
        Assert.Empty(session.Changes());
    }

    [Fact]
    public void ThrottleRescaleKeepsTheModelConsistent()
    {
        if (Paths() is not { } paths)
        {
            return;
        }
        var session = TuneSession.Open(paths.Bin, XdfParser.Load(paths.Xdf));
        if (!ThrottleRescaler.Maps.All(m => session.Get(m).IsAvailable))
        {
            output.WriteLine("Throttle maps not in this definition; skipped.");
            return;
        }
        var stockUg = session.ReadStock("WDKUGDN");
        var result = ThrottleRescaler.Apply(session, 68, 80);
        output.WriteLine($"Area ratio {result.AreaRatio:0.###}; notes: {string.Join(" | ", result.Notes)}");

        var stock = session.ReadStock("KFMSNWDK");
        var now = session.ReadWorking("KFMSNWDK");
        Assert.InRange(now[5, 2], (stock[5, 2] * result.AreaRatio) - 0.051, (stock[5, 2] * result.AreaRatio) + 0.051); // 0.1 kg/h steps

        var mismatch = ThrottleRescaler.WorstInverseMismatch(session);
        output.WriteLine($"Worst KFWDKMSN mismatch: {mismatch:0.###}% throttle");
        Assert.NotNull(mismatch);
        Assert.True(mismatch < 0.5);

        var ug = session.ReadWorking("WDKUGDN");
        for (var n = 0; n < ug.GetLength(1); n++)
        {
            Assert.True(ug[0, n] <= stockUg[0, n] + 0.01, $"WDKUGDN point {n} should not open further with a bigger throttle");
        }
        output.WriteLine("WDKUGDN stock: " + string.Join(", ", Enumerable.Range(0, ug.GetLength(1)).Select(n => stockUg[0, n].ToString("0.#"))));
        output.WriteLine("WDKUGDN new:   " + string.Join(", ", Enumerable.Range(0, ug.GetLength(1)).Select(n => ug[0, n].ToString("0.#"))));

        Assert.DoesNotContain(SafetyChecker.Check(session), f => f.Severity == Severity.Error);
        Assert.False(session.Get("LaunchRPM").IsAvailable); // stock file has no launch patch

        // Applying twice must not compound.
        ThrottleRescaler.Apply(session, 68, 80);
        Assert.Equal(now[5, 2], session.ReadWorking("KFMSNWDK")[5, 2]);
    }

    [Fact]
    public void LaunchPatchInstallsOnlyIntoItsOwnBytes()
    {
        if (Paths() is not { } paths)
        {
            return;
        }
        var session = TuneSession.Open(paths.Bin, XdfParser.Load(paths.Xdf));
        if (!session.Get("LaunchRPM").Map.RequiresAlNlsPatch || session.Definition.FindAll("LaunchRPM").Count == 0)
        {
            output.WriteLine("Definition has no launch settings; skipped.");
            return;
        }
        Assert.Null(session.AlNlsInstallProblem);
        session.InstallAlNls();
        Assert.True(session.AlNlsInstalled);
        Assert.True(session.AlNlsAddedThisSession);
        Assert.NotNull(session.AlNlsInstallProblem); // can't install twice

        // The guide's defaults read back through the definition.
        Assert.Equal(4500, session.ReadWorking("LaunchRPM")[0, 0]);
        Assert.Equal(5500, session.ReadWorking("RPMThreshold")[0, 0]);
        Assert.Equal(200, session.ReadWorking("IgnitionCutDuration")[0, 0]);
        Assert.InRange(session.ReadWorking("SpeedThreshold")[0, 0], 3.29, 3.30);
        Assert.InRange(session.ReadWorking("AccPedalThreshold")[0, 0], 90.1, 90.3);

        // Hook matches the definition's JumpToALNLS value (0xE80088DA, LSB first).
        var jump = session.Definition.FindAll("JumpToALNLS").Single();
        Assert.Equal(0xE80088DAL, session.Working.ReadRaw(jump.Data, 0, 0));

        // Exactly the patch bytes and FTOMN changed.
        var changedBytes = 0;
        for (var i = 0; i < session.Stock.Length; i++)
        {
            if (session.Stock.Bytes[i] != session.Working.Bytes[i])
            {
                changedBytes++;
            }
        }
        output.WriteLine($"{changedBytes} bytes changed");
        Assert.InRange(changedBytes, 140, 156);
        Assert.False(session.HasChangesOutsideEssentialMaps());

        var findings = SafetyChecker.Check(session);
        Assert.Contains(findings, f => f.Map == "Launch" && f.Severity == Severity.Warning);
        Assert.DoesNotContain(findings, f => f.Severity == Severity.Error);

        session.SetValue("LaunchRPM", 0, 0, 7500);
        Assert.Contains(SafetyChecker.Check(session), f => f.Map == "LaunchRPM" && f.Severity == Severity.Error);

        session.RemoveAlNls();
        Assert.True(session.Stock.Bytes.SequenceEqual(session.Working.Bytes));
    }

    [Fact]
    public void InversePairsStayInverses()
    {
        if (Paths() is not { } paths)
        {
            return;
        }
        var session = TuneSession.Open(paths.Bin, XdfParser.Load(paths.Xdf));

        // Raise requested load at 4000 rpm, 70% torque by 10%.
        var y = session.YAxis("KFMIRL");
        var x = session.XAxis("KFMIRL");
        var row = Enumerable.Range(0, y.Count).First(i => y[i] >= 4000);
        var col = Enumerable.Range(0, x.Count).First(i => x[i] >= 40);
        var before = session.ReadWorking("KFMIRL")[row, col];
        session.SetValue("KFMIRL", row, col, before + 10);
        var updates = LinkedMaps.Apply(session, "KFMIRL", [(row, col, 10)], mirrorCamStates: true);
        foreach (var u in updates)
        {
            output.WriteLine($"{u.Map}: {u.Reason}");
        }
        Assert.Contains(updates, u => u.Map == "KFMIOP" && u.Reason.StartsWith("rebuilt", StringComparison.Ordinal));

        // At every KFMIOP grid point, feeding its torque back through KFMIRL must give that grid point's load.
        // (Between grid points both maps interpolate linearly on different axes, so small differences remain.)
        var kfmirl = session.ReadWorking("KFMIRL");
        var kfmiop = session.ReadWorking("KFMIOP");
        var loadAxis = session.XAxis("KFMIOP");
        var rpmIop = session.YAxis("KFMIOP");
        var worst = 0.0;
        for (var n = 0; n < rpmIop.Count; n++)
        {
            var loadCurve = Enumerable.Range(0, x.Count)
                .Select(j => ThrottleRescaler.Interpolate(y, Enumerable.Range(0, y.Count).Select(i => kfmirl[i, j]).ToArray(), rpmIop[n])).ToArray();
            for (var k = 0; k < loadAxis.Count; k++)
            {
                if (loadAxis[k] <= loadCurve[0] || loadAxis[k] >= loadCurve.Max() - 0.05)
                {
                    continue; // outside what KFMIRL reaches at this rpm
                }
                var load = ThrottleRescaler.Interpolate(x, loadCurve, kfmiop[n, k]);
                worst = Math.Max(worst, Math.Abs(load - loadAxis[k]));
            }
        }
        output.WriteLine($"Worst KFMIOP grid-point error: {worst:0.###}% load");
        Assert.True(worst < 0.5, "KFMIOP must invert KFMIRL at its own grid points");

        // NMAXF follows NMAX.
        session.SetValue("NMAX", 0, 0, 7100);
        Assert.Contains(LinkedMaps.Apply(session, "NMAX", [], false), u => u.Map == "NMAXF");
        Assert.Equal(7400, session.ReadWorking("NMAXF")[0, 0]);

        // KFZW2 mirrors KFZW.
        var zw2 = session.ReadWorking("KFZW2")[3, 3];
        session.SetValue("KFZW", 3, 3, session.ReadWorking("KFZW")[3, 3] + 1.5);
        LinkedMaps.Apply(session, "KFZW", [(3, 3, 1.5)], mirrorCamStates: true);
        Assert.Equal(zw2 + 1.5, session.ReadWorking("KFZW2")[3, 3], 3);
    }
    private static int ChangedBytes(TuneSession session)
    {
        var count = 0;
        for (var i = 0; i < session.Stock.Length; i++)
        {
            if (session.Stock.Bytes[i] != session.Working.Bytes[i])
            {
                count++;
            }
        }
        return count;
    }

    [Fact]
    public void EveryOtherXdfEntryIsAnEditableExtraMap()
    {
        if (Paths() is not { } paths)
        {
            output.WriteLine("ME71_STOCK_BIN / ME71_XDF not set; skipped.");
            return;
        }

        var session = TuneSession.Open(paths.Bin, XdfParser.Load(paths.Xdf));
        var extras = session.Maps.Where(m => m.Map.IsExtra).ToList();
        output.WriteLine($"{extras.Count} extra maps, {extras.Count(m => !m.IsAvailable)} unavailable");
        Assert.True(extras.Count > 100);
        Assert.Equal(session.Maps.Count, session.Maps.Select(m => m.Map.Name).Distinct().Count());

        // No extra shares its data with a core map, so each set of bytes has one place to edit.
        var coreAddresses = session.Maps.Where(m => !m.Map.IsExtra && m.Table is not null).Select(m => m.Table!.Data.Address).ToHashSet();
        Assert.DoesNotContain(extras, m => coreAddresses.Contains(m.Table!.Data.Address));

        var extra = extras.First(m => m.IsAvailable && !m.Table!.IsConstant && m.Table.Data.ElementSizeBits == 8);
        var name = extra.Map.Name;
        var before = session.ReadWorking(name)[0, 0];
        var step = extra.Table!.Math.Evaluate(1) - extra.Table.Math.Evaluate(0);
        session.SetValue(name, 0, 0, before + (Math.Abs(step) > 0 ? step : 1));
        Assert.Equal(1, session.ChangedCellCount(name));
        Assert.False(session.HasChangesOutsideEssentialMaps());
        Assert.Contains(SafetyChecker.Check(session), f => f.Map == "(other maps)" && f.Message.Contains(name));

        session.RevertToStock(name);
        Assert.Equal(0, session.ChangedCellCount(name));
    }

    [Fact]
    public void ChangingASharedAxisReinterpolatesEveryMapUsingIt()
    {
        if (Paths() is not { } paths)
        {
            output.WriteLine("ME71_STOCK_BIN / ME71_XDF not set; skipped.");
            return;
        }

        var session = TuneSession.Open(paths.Bin, XdfParser.Load(paths.Xdf));
        var axis = AxisEditor.Axis(session, "KFZW", xAxis: false)!;
        var users = AxisEditor.Users(session, axis.Data!).Select(u => u.Map).ToList();
        Assert.Contains("KFZW", users);
        Assert.Contains("KFZW2", users);

        var y = session.YAxis("KFZW").ToArray();
        var before = session.ReadWorking("KFZW");
        var moved = y.ToArray();
        moved[5] = y[4] + ((y[5] - y[4]) / 3);
        var result = AxisEditor.SetMapAxis(session, "KFZW", xAxis: false, moved, reinterpolate: true);

        Assert.Contains("KFZW", result.Reinterpolated);
        Assert.Contains("KFZW2", result.Reinterpolated);
        Assert.Equal(result.Values, session.YAxis("KFZW2"));
        Assert.False(session.HasChangesOutsideEssentialMaps());
        Assert.Single(session.ChangedAxes());

        // Row 5 now sits a third of the way from row 4 to the old row 5, so its values do too (within one storage step).
        var after = session.ReadWorking("KFZW");
        var at = session.YAxis("KFZW")[5];
        var f = (at - y[4]) / (y[5] - y[4]);
        for (var c = 0; c < after.GetLength(1); c++)
        {
            Assert.InRange(after[5, c], before[4, c] + ((before[5, c] - before[4, c]) * f) - 0.76, before[4, c] + ((before[5, c] - before[4, c]) * f) + 0.76);
        }

        // Rows other than the moved one keep their values.
        Assert.Equal(before[3, 3], after[3, 3]);

        // An axis must keep rising.
        moved[6] = moved[5] - 1;
        Assert.Throws<ArgumentException>(() => AxisEditor.SetMapAxis(session, "KFZW", xAxis: false, moved, reinterpolate: true));

        // Profiles carry axis changes.
        var profile = TuneProfile.Capture(session, "axis test");
        Assert.Single(profile.Axes);
    }

    [Fact]
    public void HardwareDeletesChangeOnlyTheirOwnBytesAndTurnBackOff()
    {
        if (Paths() is not { } paths)
        {
            output.WriteLine("ME71_STOCK_BIN / ME71_XDF not set; skipped.");
            return;
        }

        var session = TuneSession.Open(paths.Bin, XdfParser.Load(paths.Xdf));
        var stock = session.Working.Bytes.ToArray();

        foreach (var delete in Enum.GetValues<HardwareDelete>())
        {
            Assert.Null(HardwareDeletes.Problem(session, delete));
            Assert.False(HardwareDeletes.IsOn(session, delete));
        }

        HardwareDeletes.Set(session, HardwareDelete.N249, true);
        var eskonf = session.Get("ESKONF").Table!.Data.Address;
        var after = session.Working.Bytes.ToArray();
        var changed = Enumerable.Range(0, stock.Length).Where(i => stock[i] != after[i]).ToList();
        Assert.Equal([eskonf + HardwareDeletes.N249Byte], changed);
        Assert.Equal(stock[eskonf + 5] | 0x30, after[eskonf + 5]);

        HardwareDeletes.Set(session, HardwareDelete.EgtSensors, true);
        Assert.True(HardwareDeletes.IsOn(session, HardwareDelete.EgtSensors));
        Assert.Equal(["CATR", "CDATR", "CDATS", "ESKONF"], session.Changes().Select(c => c.Name).Order().ToArray());
        Assert.False(session.HasChangesOutsideEssentialMaps());

        HardwareDeletes.Set(session, HardwareDelete.N249, false);
        HardwareDeletes.Set(session, HardwareDelete.EgtSensors, false);
        Assert.Equal(stock, session.Working.Bytes.ToArray());
    }

    [Fact]
    public void SettingSwitchesChangeOnlyTheirOwnMapsAndTurnBackOff()
    {
        if (Paths() is not { } paths)
        {
            output.WriteLine("ME71_STOCK_BIN / ME71_XDF not set; skipped.");
            return;
        }

        var session = TuneSession.Open(paths.Bin, XdfParser.Load(paths.Xdf));
        var stock = session.Working.Bytes.ToArray();
        foreach (var s in Enum.GetValues<SettingSwitch>())
        {
            Assert.Null(SettingSwitches.Problem(session, s));
            Assert.False(SettingSwitches.IsOn(session, s));
        }

        SettingSwitches.Set(session, SettingSwitch.MsrOff, true);
        SettingSwitches.Set(session, SettingSwitch.AsrOff, true);
        SettingSwitches.Set(session, SettingSwitch.ArmdOff, true);
        Assert.Equal(3, session.ReadWorking("CWMSRCAN")[0, 0]);
        Assert.All(Enumerable.Range(0, 4), c => Assert.Equal(255 * 40, session.ReadWorking("NASNOTKL")[0, c]));
        var armd = session.ReadWorking("KFDMDARO");
        var stockArmd = session.ReadStock("KFDMDARO");
        for (var r = 0; r < armd.GetLength(0); r++)
        {
            Assert.True(armd[r, armd.GetLength(1) - 1] > 99.9);
            Assert.Equal(stockArmd[r, 0], armd[r, 0]);
        }
        Assert.Equal(["CWMSRCAN", "KFDMDARO", "NASNOTKL"], session.Changes().Select(c => c.Name).Order().ToArray());

        var result = SettingSwitches.SetSoftLaunchLimiter(session, 4000, 7200);
        Assert.True(SettingSwitches.IsOn(session, SettingSwitch.SoftLaunchLimiter));
        Assert.Equal(4000, session.ReadWorking("NMAX")[0, 0]);
        Assert.Equal(7200, session.ReadWorking("NMAXOG")[0, 0]);
        Assert.Equal(1.25, session.ReadWorking("VNMX")[0, 0]);
        Assert.Equal(-48, session.ReadWorking("TMOTNMX")[0, 0]);
        Assert.Equal(7500, session.ReadWorking("NMAXF")[0, 0]);
        Assert.Equal(7200, SettingSwitches.EffectiveRevLimit(session));
        Assert.Contains(result.Notes, n => n.Contains("NMAXF"));
        Assert.DoesNotContain(SafetyChecker.Check(session), f => f.Severity == Severity.Error && f.Map is "NMAXF" or "LaunchRPM");

        SettingSwitches.Set(session, SettingSwitch.SoftLaunchLimiter, false);
        Assert.Equal(7200, session.ReadWorking("NMAX")[0, 0]);
        Assert.False(SettingSwitches.IsOn(session, SettingSwitch.SoftLaunchLimiter));
        session.RevertToStock("NMAX");
        session.RevertToStock("NMAXOG");
        session.RevertToStock("NMAXF");
        foreach (var s in new[] { SettingSwitch.MsrOff, SettingSwitch.AsrOff, SettingSwitch.ArmdOff })
        {
            SettingSwitches.Set(session, s, false);
        }
        Assert.Equal(stock, session.Working.Bytes.ToArray());
    }

    [Fact]
    public void LoadAxisPatchKeepsTimingAndAllowsLoadAbove191()
    {
        if (Paths() is not { } paths)
        {
            return;
        }
        var session = TuneSession.Open(paths.Bin, XdfParser.Load(paths.Xdf));
        var kfzw8 = session.ReadWorking("KFZW");
        var axis8 = session.XAxis("KFZW");
        Assert.False(session.Get(LoadAxisPatch.AxisMapName).IsAvailable);

        Assert.Null(session.LoadAxisInstallProblem);
        session.InstallLoadAxis();
        Assert.True(session.LoadAxisAddedThisSession);
        Assert.Equal(31, ChangedBytes(session)); // 12 patch bytes (7 differ from stock) and the 26-byte axis
        Assert.False(session.HasChangesOutsideEssentialMaps());
        Assert.Empty(session.Changes());

        // KFZW now reads its load from the 16-bit axis, which starts as a copy of the stock one.
        var axis16 = session.XAxis("KFZW");
        Assert.Equal(axis8.Count, axis16.Count);
        for (var i = 0; i < axis8.Count; i++)
        {
            Assert.InRange(axis16[i] - axis8[i], -0.03, 0.01);
        }
        Assert.Equal(kfzw8, session.ReadWorking("KFZW"));
        Assert.All(session.XAxis("KFZW").Zip(session.XAxis("KFZW2")), p => Assert.InRange(p.First - p.Second, -0.01, 0.01));
        var axisMap = session.ReadWorking(LoadAxisPatch.AxisMapName);
        Assert.InRange(axisMap.Cast<double>().Max(), 191.1, 191.3);
        output.WriteLine("16-bit axis: " + string.Join(", ", axisMap.Cast<double>().Select(v => v.ToString("0.##"))));

        // Push the last point to 250% and request 230% load: no 191% warning, and the edit shows as a change.
        session.SetValue(LoadAxisPatch.AxisMapName, 0, 11, 250);
        Assert.InRange(session.XAxis("KFZW")[11], 249.9, 250.1);
        var ldrxn = session.ReadWorking("LDRXN");
        session.SetValue("LDRXN", 0, ldrxn.GetLength(1) - 1, 230);
        var findings = SafetyChecker.Check(session);
        Assert.DoesNotContain(findings, f => f.Map == "LDRXN");
        Assert.DoesNotContain(findings, f => f.Severity == Severity.Error);
        Assert.False(session.HasChangesOutsideEssentialMaps());

        session.SetValue(LoadAxisPatch.AxisMapName, 0, 10, 260);
        Assert.Contains(SafetyChecker.Check(session), f => f.Map == LoadAxisPatch.AxisMapName && f.Severity == Severity.Error);

        session.RevertToStock("LDRXN");
        session.RemoveLoadAxis();
        Assert.True(session.Stock.Bytes.SequenceEqual(session.Working.Bytes));
    }

    [Fact]
    public void Pressure5120KeepsRealValuesAndNeedsSensorValues()
    {
        if (Paths() is not { } paths)
        {
            return;
        }
        var session = TuneSession.Open(paths.Bin, XdfParser.Load(paths.Xdf));
        var before = new[] { "DSLGRAD", "DSLOFS", "KFDLULS", "KFLDIMX", "KFLDHBN", "LDRXN" }
            .ToDictionary(n => n, n => (Values: session.ReadWorking(n), X: session.XAxis(n)));

        Assert.Null(session.Pressure5120InstallProblem);
        session.SetMapSensor(MapSensor.ThreeBar);
        Assert.True(session.Pressure5120AddedThisSession);
        Assert.False(session.HasChangesOutsideEssentialMaps());
        Assert.Empty(session.Changes());
        output.WriteLine($"{ChangedBytes(session)} bytes changed by the 5120 patch");

        // Every essential map still reads the same real values (within one stored step).
        foreach (var (name, old) in before)
        {
            var now = session.ReadWorking(name);
            var table = session.Get(name).Table!;
            var step = Math.Abs(table.Math.Evaluate(2) - table.Math.Evaluate(1));
            for (var r = 0; r < now.GetLength(0); r++)
            {
                for (var c = 0; c < now.GetLength(1); c++)
                {
                    Assert.InRange(now[r, c] - old.Values[r, c], -step, step);
                }
            }
            var x = session.XAxis(name);
            for (var i = 0; i < x.Count; i++)
            {
                Assert.InRange(x[i] - old.X[i], -Math.Abs(old.X[i]) * 0.01 - 0.1, Math.Abs(old.X[i]) * 0.01 + 0.1);
            }
        }

        // The stock sensor's slope and offset are still in place, so saving is blocked until you enter yours.
        Assert.Contains(SafetyChecker.Check(session), f => f.Map == "DSLGRAD" && f.Severity == Severity.Error);
        session.SetValue("DSLGRAD", 0, 0, 1000);
        session.SetValue("DSLOFS", 0, 0, 100);
        Assert.InRange(session.ReadWorking("DSLGRAD")[0, 0], 999.9, 1000.1);
        var findings = SafetyChecker.Check(session);
        Assert.DoesNotContain(findings, f => f.Severity == Severity.Error);
        Assert.Contains(findings, f => f.Map == "5120");

        // Boost past 2560 hPa no longer trips the sensor-range warning.
        var hbn = session.ReadWorking("KFLDHBN");
        session.SetValue("KFLDHBN", 0, 0, 3.0 > hbn[0, 0] ? 3.0 : hbn[0, 0]);
        Assert.DoesNotContain(SafetyChecker.Check(session), f => f.Map == "KFLDHBN");

        // Profiles carry the sensor choice.
        var profile = TuneProfile.Capture(session, "3 bar");
        Assert.Equal(MapSensor.ThreeBar, profile.MapSensor);
        var other = TuneSession.Open(paths.Bin, XdfParser.Load(paths.Xdf));
        profile.ApplyTo(other);
        Assert.True(other.Working.Bytes.SequenceEqual(session.Working.Bytes));

        // Back to the stock sensor: unedited values go back to stock bytes, edited ones keep their real value.
        session.RevertToStock("KFLDHBN");
        session.RevertToStock("DSLOFS");
        session.SetMapSensor(MapSensor.Stock);
        Assert.False(session.Pressure5120Installed);
        Assert.InRange(session.ReadWorking("DSLGRAD")[0, 0], 999.9, 1000.1);
        session.RevertToStock("DSLGRAD");
        Assert.True(session.Stock.Bytes.SequenceEqual(session.Working.Bytes));
    }
}
