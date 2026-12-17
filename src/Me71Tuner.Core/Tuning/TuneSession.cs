using Me71Tuner.Core.Rom;
using Me71Tuner.Core.Xdf;

namespace Me71Tuner.Core.Tuning;

/// <summary>
/// A stock image, a working copy being edited, and the definition that locates maps in both.
/// The stock image is never modified.
/// </summary>
public sealed class TuneSession
{
    private readonly Dictionary<string, ResolvedMap> _maps;

    private TuneSession(string stockPath, RomImage stock, XdfDefinition definition, string? identification)
    {
        StockPath = stockPath;
        Stock = stock;
        Working = stock.Clone();
        Definition = definition;
        Identification = identification;
        Maps = EssentialMaps.Resolve(definition);
        _maps = Maps.ToDictionary(m => m.Map.Name, StringComparer.Ordinal);
    }

    public string StockPath { get; }

    public RomImage Stock { get; }

    public RomImage Working { get; }

    public XdfDefinition Definition { get; }

    /// <summary>The ECU ID string found in the file, e.g. "8D0907551M  2.7l V6/5VT  0002".</summary>
    public string? Identification { get; }

    public IReadOnlyList<ResolvedMap> Maps { get; }

    /// <summary>
    /// Opens a stock file. Fails if the file isn't a 1 MB image, or if the definition was made for another file.
    /// Checksums are checked separately, see <see cref="Checksums.ChecksumGate"/>.
    /// </summary>
    public static TuneSession Open(string stockPath, XdfDefinition definition)
    {
        var image = RomImage.Load(stockPath);
        if (image.Length != RomImage.Me71FlashSize)
        {
            throw new InvalidDataException($"Expected a 1 MB (1,048,576 byte) ME7.1 image, but the file is {image.Length:N0} bytes.");
        }
        if (definition.ImageSize != 0 && definition.ImageSize != image.Length)
        {
            throw new InvalidDataException($"The definition describes a {definition.ImageSize:N0} byte image, but the file is {image.Length:N0} bytes.");
        }

        var id = image.FindIdentification();
        if (id is null || !id.StartsWith("8D0907551M", StringComparison.Ordinal))
        {
            throw new InvalidDataException($"This file doesn't identify as an 8D0907551M (found: {id ?? "no ID"}).");
        }

        var version = TrailingVersion(id);
        var defVersion = TrailingVersion(definition.Title);
        if (version is not null && defVersion is not null && version != defVersion)
        {
            throw new InvalidDataException(
                $"The file is software version {version} but the definition is for {defVersion}. Map addresses would be wrong.");
        }

        return new TuneSession(stockPath, image, definition, id);
    }

    public ResolvedMap Get(string name) =>
        _maps.TryGetValue(name, out var map) ? map : throw new KeyNotFoundException($"{name} is not an essential map");

    public bool TryGetTable(string name, out XdfTable table)
    {
        if (_maps.TryGetValue(name, out var map) && map.IsAvailable)
        {
            table = map.Table!;
            return true;
        }
        table = null!;
        return false;
    }

    public double[,] ReadStock(string name) => MapValues.Read(Stock, RequireTable(name));

    public double[,] ReadWorking(string name) => MapValues.Read(Working, RequireTable(name));

    public IReadOnlyList<double> XAxis(string name)
    {
        var table = RequireTable(name);
        return MapValues.ReadAxis(Working, table.XAxis, table.Columns);
    }

    public IReadOnlyList<double> YAxis(string name)
    {
        var table = RequireTable(name);
        return MapValues.ReadAxis(Working, table.YAxis, table.Rows);
    }

    /// <summary>Sets one cell in real units and returns the value actually stored after rounding.</summary>
    public double SetValue(string name, int row, int col, double value) =>
        MapValues.WriteCell(Working, RequireTable(name), row, col, value);

    public void RevertToStock(string name)
    {
        var table = RequireTable(name);
        for (var r = 0; r < table.Rows; r++)
        {
            for (var c = 0; c < table.Columns; c++)
            {
                Working.WriteRaw(table.Data, r, c, Stock.ReadRaw(table.Data, r, c));
            }
        }
    }

    public int ChangedCellCount(string name)
    {
        var table = RequireTable(name);
        var count = 0;
        for (var r = 0; r < table.Rows; r++)
        {
            for (var c = 0; c < table.Columns; c++)
            {
                if (Working.ReadRaw(table.Data, r, c) != Stock.ReadRaw(table.Data, r, c))
                {
                    count++;
                }
            }
        }
        return count;
    }

    /// <summary>Maps whose values differ from stock, with how many cells changed.</summary>
    public IReadOnlyList<(string Name, int ChangedCells)> Changes() =>
        Maps.Where(m => m.IsAvailable)
            .Select(m => (m.Map.Name, ChangedCellCount(m.Map.Name)))
            .Where(c => c.Item2 > 0)
            .ToList();

    /// <summary>
    /// True when bytes outside the essential maps differ from stock. The app only writes essential maps,
    /// so this should never happen; it guards against bugs.
    /// </summary>
    public bool HasChangesOutsideEssentialMaps()
    {
        var allowed = new bool[Stock.Length];
        foreach (var map in Maps.Where(m => m.IsAvailable))
        {
            var data = map.Table!.Data;
            for (var r = 0; r < data.Rows; r++)
            {
                for (var c = 0; c < data.Columns; c++)
                {
                    var offset = data.Address + data.OffsetOf(r, c);
                    for (var i = 0; i < data.ElementSizeBytes; i++)
                    {
                        allowed[offset + i] = true;
                    }
                }
            }
        }
        var stock = Stock.Bytes;
        var working = Working.Bytes;
        for (var i = 0; i < stock.Length; i++)
        {
            if (stock[i] != working[i] && !allowed[i])
            {
                return true;
            }
        }
        return false;
    }

    private XdfTable RequireTable(string name)
    {
        var map = Get(name);
        if (!map.IsAvailable)
        {
            throw new InvalidOperationException($"{name} can't be edited: {map.Problem}");
        }
        return map.Table!;
    }

    /// <summary>"... 0002" -> "0002"; "8D0907551M-0002" -> "0002".</summary>
    internal static string? TrailingVersion(string text)
    {
        var trimmed = text.TrimEnd();
        var i = trimmed.Length;
        while (i > 0 && char.IsDigit(trimmed[i - 1]))
        {
            i--;
        }
        var digits = trimmed[i..];
        return digits.Length == 4 ? digits : null;
    }
}
