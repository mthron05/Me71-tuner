using Me71Tuner.Core.Rom;
using Me71Tuner.Core.Xdf;

namespace Me71Tuner.Core.Tuning;

/// <summary>Another ECU file read with the open file's XDF, to compare against (like TunerPro's compare bins).</summary>
public sealed class CompareBin
{
    public const int MaxBins = 4;

    private CompareBin(string path, RomImage image)
    {
        Path = path;
        Image = image;
    }

    public string Path { get; }

    public string Name => System.IO.Path.GetFileName(Path);

    public RomImage Image { get; }

    public static CompareBin Load(string path, TuneSession session)
    {
        var image = RomImage.Load(path);
        if (image.Length != session.Working.Length)
        {
            throw new InvalidDataException($"{System.IO.Path.GetFileName(path)} is {image.Length:N0} bytes, but the open file is {session.Working.Length:N0}. Only same-size files can be compared.");
        }
        return new CompareBin(path, image);
    }

    /// <summary>The map's values in this file, read with the open file's definition.</summary>
    public double[,] Read(TuneSession session, string map)
    {
        session.TryGetTable(map, out var table);
        return MapValues.Read(Image, table);
    }

    /// <summary>Every available map whose values differ from the working file, with the number of different cells.</summary>
    public IReadOnlyList<(string Map, int Cells)> Differences(TuneSession session)
    {
        var result = new List<(string, int)>();
        foreach (var map in session.Maps.Where(m => m.IsAvailable))
        {
            var name = map.Map.Name;
            var mine = session.ReadWorking(name);
            var theirs = Read(session, name);
            var n = 0;
            for (var r = 0; r < mine.GetLength(0); r++)
            {
                for (var c = 0; c < mine.GetLength(1); c++)
                {
                    if (Math.Abs(mine[r, c] - theirs[r, c]) > 1e-9 && !(double.IsNaN(mine[r, c]) && double.IsNaN(theirs[r, c])))
                    {
                        n++;
                    }
                }
            }
            if (n > 0)
            {
                result.Add((name, n));
            }
        }
        return result;
    }

    /// <summary>Copies cells from this file into the working file.</summary>
    public IReadOnlyList<CellChange> CopyCells(TuneSession session, string map, IEnumerable<(int Row, int Col)> cells)
    {
        var theirs = Read(session, map);
        var changes = new List<CellChange>();
        var mine = session.ReadWorking(map);
        foreach (var (r, c) in cells.Distinct())
        {
            if (r >= theirs.GetLength(0) || c >= theirs.GetLength(1))
            {
                continue;
            }
            var stored = session.SetValue(map, r, c, theirs[r, c]);
            if (Math.Abs(stored - mine[r, c]) > 1e-12)
            {
                changes.Add(new CellChange(r, c, mine[r, c], stored));
            }
        }
        return changes;
    }
}
