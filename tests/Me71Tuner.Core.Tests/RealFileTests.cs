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
}
