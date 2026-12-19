using Me71Tuner.Core.Logging;
using Me71Tuner.Core.Tuning;
using Me71Tuner.Core.Xdf;
using Xunit;

namespace Me71Tuner.Core.Tests;

public class LiveCellTests
{
    [Fact]
    public void PositionHoldsEndsAndSplitsBetweenBreakpoints()
    {
        Assert.Equal((0, 0, 0.0), LiveCell.Position([1000, 2000, 3000], 500));
        Assert.Equal((2, 2, 0.0), LiveCell.Position([1000, 2000, 3000], 9000));
        var (lo, hi, frac) = LiveCell.Position([1000, 2000, 3000], 2500);
        Assert.Equal((1, 2), (lo, hi));
        Assert.Equal(0.5, frac, 9);
    }

    [Fact]
    public void FindsTheLiveCellOnKfzw()
    {
        var bin = Environment.GetEnvironmentVariable("ME71_STOCK_BIN");
        var xdf = Environment.GetEnvironmentVariable("ME71_XDF");
        if (!File.Exists(bin) || !File.Exists(xdf))
        {
            return;
        }
        var session = TuneSession.Open(bin!, XdfParser.Load(xdf!));
        var rpm = session.YAxis("KFZW");
        var load = session.XAxis("KFZW");
        var log = LogFile.Parse(["time;nmot_w;rl_w", "s;1/min;%", $"0;1000;20", $"0.1;{rpm[10]};{load[7]}"]);
        var point = LiveCell.Locate(session, "KFZW", log, out var problem);
        Assert.Null(problem);
        Assert.Equal((10, 7), (point!.Row, point.Col));
        Assert.Equal(session.ReadWorking("KFZW")[10, 7], point.MapValue, 6);
        Assert.Equal(1, point.Weights.Sum(w => w.Weight), 6);

        var noLoad = LogFile.Parse(["time;nmot_w", "s;1/min", "0;3000"]);
        Assert.Null(LiveCell.Locate(session, "KFZW", noLoad, out problem));
        Assert.Contains("column axis", problem);
    }
}
