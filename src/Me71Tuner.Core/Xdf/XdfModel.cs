namespace Me71Tuner.Core.Xdf;

/// <summary>How one run of values is stored in the ROM image (TunerPro EMBEDDEDDATA).</summary>
public sealed record EmbeddedData(
    int Address,
    int ElementSizeBits,
    bool Signed,
    bool LsbFirst,
    bool ColumnMajor,
    int Rows,
    int Columns)
{
    public int ElementSizeBytes => ElementSizeBits / 8;

    public int Count => Rows * Columns;

    public long RawMin => Signed ? -(1L << (ElementSizeBits - 1)) : 0;

    public long RawMax => Signed ? (1L << (ElementSizeBits - 1)) - 1 : (1L << ElementSizeBits) - 1;

    /// <summary>Byte offset of cell (row, col) relative to <see cref="Address"/>.</summary>
    public int OffsetOf(int row, int col)
    {
        var index = ColumnMajor ? (col * Rows) + row : (row * Columns) + col;
        return index * ElementSizeBytes;
    }
}

/// <summary>An axis: either read from the ROM, or a fixed list of labels.</summary>
public sealed record XdfAxis(string Units, int Count, EmbeddedData? Data, Expression Math, IReadOnlyList<double> Labels);

/// <summary>
/// A map (table) or a single value (constant) from an XDF definition.
/// Constants are represented as 1 x 1 tables with no axes.
/// </summary>
public sealed record XdfTable(
    string Title,
    string Description,
    IReadOnlyList<string> Categories,
    bool IsConstant,
    XdfAxis? XAxis,
    XdfAxis? YAxis,
    EmbeddedData Data,
    Expression Math,
    string Units,
    int DecimalPlaces,
    string? UnsupportedReason)
{
    public int Rows => Data.Rows;

    public int Columns => Data.Columns;

    public bool IsSupported => UnsupportedReason is null;
}

public sealed record XdfDefinition(string Title, int BaseOffset, int ImageSize, IReadOnlyList<XdfTable> Tables)
{
    /// <summary>
    /// Other titles some definitions use for the same Bosch map. Older community XDFs (e.g. 8D0907551M-20190711)
    /// call LDRXN "LDRXN_1_A". An alias is only used when the definition has no entry with the main title.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string[]> TitleAliases = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        ["LDRXN"] = ["LDRXN_1_A"],
    };

    /// <summary>All entries with this exact title (or, if there are none, a known alias of it), in file order.</summary>
    public IReadOnlyList<XdfTable> FindAll(string title)
    {
        var found = Tables.Where(t => string.Equals(t.Title, title, StringComparison.Ordinal)).ToList();
        if (found.Count == 0 && TitleAliases.TryGetValue(title, out var aliases))
        {
            foreach (var alias in aliases)
            {
                found = Tables.Where(t => string.Equals(t.Title, alias, StringComparison.Ordinal)).ToList();
                if (found.Count > 0)
                {
                    break;
                }
            }
        }
        return found;
    }
}
