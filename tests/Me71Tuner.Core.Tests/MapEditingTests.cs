using Me71Tuner.Core.Logging;
using Me71Tuner.Core.Tuning;
using Me71Tuner.Core.Xdf;
using Xunit;

namespace Me71Tuner.Core.Tests;

public class MapEditingTests
{
    private static TuneSession? Real()
    {
        var bin = Environment.GetEnvironmentVariable("ME71_STOCK_BIN");
        var xdf = Environment.GetEnvironmentVariable("ME71_XDF");
        return File.Exists(bin) && File.Exists(xdf) ? TuneSession.Open(bin!, XdfParser.Load(xdf!)) : null;
    }

    private static (int, int)[] Block(int r0, int r1, int c0, int c1) =>
        Enumerable.Range(r0, r1 - r0 + 1).SelectMany(r => Enumerable.Range(c0, c1 - c0 + 1).Select(c => (r, c))).ToArray();

    [Fact]
    public void SetsAddsScalesAndInterpolates()
    {
        if (Real() is not { } s)
        {
            return;
        }
        MapEditing.Set(s, "KFZW", Block(2, 2, 2, 5), 10);
        Assert.All(Enumerable.Range(2, 4), c => Assert.Equal(10, s.ReadWorking("KFZW")[2, c], 0));
        MapEditing.Add(s, "KFZW", Block(2, 2, 2, 2), 3);
        Assert.Equal(13, s.ReadWorking("KFZW")[2, 2], 0);
        var before = s.ReadWorking("LDRXN")[0, 3];
        MapEditing.Percent(s, "LDRXN", [(0, 3)], 10);
        Assert.Equal(before * 1.1, s.ReadWorking("LDRXN")[0, 3], 0);

        // Interpolate a row between two set ends: the middle follows the rpm/load axis.
        MapEditing.Set(s, "KFZW", [(4, 0)], 0);
        MapEditing.Set(s, "KFZW", [(4, 6)], 30);
        MapEditing.Interpolate(s, "KFZW", [(4, 0), (4, 6)], InterpolateDirection.Rows);
        var row = Enumerable.Range(0, 7).Select(c => s.ReadWorking("KFZW")[4, c]).ToList();
        Assert.True(row.Zip(row.Skip(1)).All(p => p.Second >= p.First), "interpolated row rises");
        Assert.Equal(0, row[0], 0);
        Assert.Equal(30, row[6], 0);
        Assert.Throws<ArgumentException>(() => MapEditing.Interpolate(s, "KFZW", [(4, 0)], InterpolateDirection.Rows));
    }

    [Fact]
    public void SmoothsTowardNeighbours()
    {
        if (Real() is not { } s)
        {
            return;
        }
        MapEditing.Set(s, "KFZW", [(5, 5)], 40);
        var spike = s.ReadWorking("KFZW")[5, 5];
        MapEditing.Smooth(s, "KFZW", [(5, 5)], 1);
        Assert.True(s.ReadWorking("KFZW")[5, 5] < spike - 5);
        Assert.Throws<ArgumentException>(() => MapEditing.Smooth(s, "KFZW", [(5, 5)], 2));
    }

    [Fact]
    public void CopiesAndPastesBlocks()
    {
        if (Real() is not { } s)
        {
            return;
        }
        var values = s.ReadWorking("KFZW");
        var tsv = MapEditing.ToTsv(values, Block(0, 1, 0, 2), 2);
        Assert.Equal(2, tsv.Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Length);
        var block = MapEditing.ParseBlock("1\t2\t\n3\t4\t5");
        Assert.Null(block[0, 2]);
        var (changes, skipped) = MapEditing.Paste(s, "KFZW", block, 3, 0);
        Assert.Equal(0, skipped);
        Assert.Equal(1, s.ReadWorking("KFZW")[3, 0], 0);
        Assert.Equal(5, s.ReadWorking("KFZW")[4, 2], 0);
        Assert.NotEmpty(changes);
        Assert.Throws<ArgumentException>(() => MapEditing.ParseBlock("a\tb"));
        Assert.Contains("KFZW", MapEditing.ToCsv(s, "KFZW"));
    }

    [Fact]
    public void UndoesAndRedoesAnyEdit()
    {
        if (Real() is not { } s)
        {
            return;
        }
        var history = new EditHistory(s.Working);
        var original = s.ReadWorking("KFZW")[1, 1];
        MapEditing.Add(s, "KFZW", [(1, 1)], 4);
        var step = history.Record(s, "Add 4");
        Assert.NotNull(step);
        Assert.Contains("KFZW", step!.Maps);
        Assert.Null(history.Record(s, "nothing"));
        history.Undo(s);
        Assert.Equal(original, s.ReadWorking("KFZW")[1, 1], 6);
        history.Redo(s);
        Assert.Equal(original + 4, s.ReadWorking("KFZW")[1, 1], 0);
        Assert.Contains("Add 4", EditHistory.LogLine(step));
    }

    [Fact]
    public void ComparesAnotherBinAndCopiesFromIt()
    {
        var other = Environment.GetEnvironmentVariable("ME71_STOCK_BIN")?.Replace("0002", "0001");
        if (Real() is not { } s || !File.Exists(other))
        {
            return;
        }
        var compare = CompareBin.Load(other!, s);
        var diffs = compare.Differences(s);
        Assert.NotEmpty(diffs);
        var (map, _) = diffs[0];
        var theirs = compare.Read(s, map);
        s.TryGetTable(map, out var t);
        var cells = Block(0, t.Rows - 1, 0, t.Columns - 1);
        compare.CopyCells(s, map, cells);
        Assert.DoesNotContain(compare.Differences(s), d => d.Map == map);
        Assert.Equal(theirs[0, 0], s.ReadWorking(map)[0, 0], 6);
    }

    [Fact]
    public void TracesLoggedSamplesOntoCells()
    {
        if (Real() is not { } s)
        {
            return;
        }
        var lines = new List<string> { "TimeStamp,nmot_w,rl_w,wkr_x0" };
        for (var i = 0; i < 50; i++)
        {
            lines.Add(FormattableString.Invariant($"{i * 0.1},{3000},{100},{(i % 2) * 1.5}"));
        }
        var log = LogFile.Parse(lines, "t");
        s.TryGetTable("KFZW", out var t);
        var x = LogTrace.GuessColumn(log, t.XAxis?.Units);
        var y = LogTrace.GuessColumn(log, t.YAxis?.Units);
        Assert.NotNull(x);
        Assert.NotNull(y);
        var trace = LogTrace.Build(s, "KFZW", [log], x, y, "wkr_x0");
        Assert.Equal(50, trace.Samples);
        Assert.Equal(50, trace.MaxHits);
        var cell = Enumerable.Range(0, t.Rows).SelectMany(r => Enumerable.Range(0, t.Columns).Select(c => (r, c))).Single(p => trace.Hits[p.r, p.c] > 0);
        Assert.Equal(0.75, trace.Average![cell.r, cell.c], 3);
    }
}
