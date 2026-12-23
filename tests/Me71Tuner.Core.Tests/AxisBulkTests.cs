using Me71Tuner.Core.Tuning;
using Me71Tuner.Core.Xdf;
using Xunit;

namespace Me71Tuner.Core.Tests;

public class AxisBulkTests
{
    [Fact]
    public void StretchKeepsLowPointsAndHitsTheNewTop()
    {
        var s = AxisBulk.Stretch([1000, 3000, 5000, 6000, 6700], 5000, 7500);
        Assert.Equal([1000, 3000, 5000], s.Take(3));
        Assert.Equal(7500, s[^1], 6);
        Assert.Equal(5000 + (1000 * 2500 / 1700.0), s[3], 6);
    }

    [Theory]
    [InlineData("rpm")]
    [InlineData("1/min")]
    [InlineData("U/min")]
    [InlineData("Upm")]
    public void RecognisesEnglishAndGermanRpmUnits(string units) =>
        Assert.Equal(AxisKind.Rpm, AxisBulk.Classify(units, [1000, 3000, 6000]));

    [Theory]
    [InlineData("Variable cam timing (NWS)", MapGroup.Cams)]
    [InlineData("Timing", MapGroup.Timing)]
    public void CamTimingCategoryIsNotIgnitionTiming(string category, MapGroup expected) =>
        Assert.Equal(expected, EssentialMaps.GroupFor(category, null, "X"));

    [Fact]
    public void RaisesEveryRpmAxisAndKeepsMapValues()
    {
        var bin = Environment.GetEnvironmentVariable("ME71_STOCK_BIN");
        var xdf = Environment.GetEnvironmentVariable("ME71_XDF");
        if (!File.Exists(bin) || !File.Exists(xdf))
        {
            return;
        }
        var session = TuneSession.Open(bin!, XdfParser.Load(xdf!));
        var axes = AxisBulk.All(session);
        Assert.Contains(axes, a => a.Kind == AxisKind.Rpm && a.Users.Any(u => u.Map == "KFZW"));
        Assert.DoesNotContain(axes, a => a.Users.Any(u => u.Map == "FQTEFR"));
        Assert.Contains(axes, a => a.Kind == AxisKind.Load && a.Users.Any(u => u.Map == "KFZW"));

        var ldrxnAt5000 = session.ReadWorking("LDRXN")[0, session.XAxis("LDRXN").ToList().IndexOf(5000)];
        var kfzwTop = session.ReadWorking("KFZW")[15, 11];
        var plans = AxisBulk.Plan(axes.Where(a => a.Kind == AxisKind.Rpm).ToList(), 5000, 7500);
        var lines = AxisBulk.Apply(session, plans, reinterpolate: true);
        Assert.NotEmpty(lines);
        Assert.Equal(7500, session.XAxis("LDRXN")[^1], 0);
        Assert.InRange(session.YAxis("KFZW")[^1], 7480, 7520);
        Assert.Equal(ldrxnAt5000, session.ReadWorking("LDRXN")[0, session.XAxis("LDRXN").ToList().IndexOf(5000)], 1);
        Assert.Equal(kfzwTop, session.ReadWorking("KFZW")[15, 11], 1);

        // 8-bit load axes refuse values above 191.25%.
        var loadPlans = AxisBulk.Plan(AxisBulk.All(session).Where(a => a.Kind == AxisKind.Load).ToList(), 120, 250);
        Assert.Contains(loadPlans, p => p.Problem is not null && p.Problem.Contains("191"));
    }
}
