using Me71Tuner.Core.Rom;
using Me71Tuner.Core.Xdf;

namespace Me71Tuner.Core.Tuning;

/// <summary>
/// The "5120 hack": lets ME7.1 handle manifold pressures above 2560 hPa, which a 3 bar or 4 bar MAP sensor needs.
///
/// Stock ME7 stores pressure in 16 bits at 0.039 hPa per step, so nothing above about 2560 hPa can be
/// represented. The hack doubles that step (0.078 hPa), which halves every stored pressure: the code constants
/// that divide by 1013 hPa are changed, and every pressure-based value is halved (or, for values stored per
/// hPa, doubled) so it means the same thing as before. <see cref="Rules"/> starts with what the S4wiki 0002
/// definition marks in its "5120" categories. That list misses some limits, so the ones at the end were added by
/// following every place the stock code compares a fixed value with a pressure. Entries the definition marks
/// "unchanged" or "leave alone?" that no pressure comparison uses are listed in <see cref="LeftAlone"/>.
/// </summary>
public static class Pressure5120Patch
{
    public enum Op
    {
        /// <summary>Stored value halved (a pressure).</summary>
        Half,

        /// <summary>Stored value doubled (something per hPa).</summary>
        Double,
    }

    /// <summary>One value, map or axis the patch rescales. <see cref="Axis"/> is "x" when the target is the map's x axis.</summary>
    /// <param name="At">Where the value is, for limits the definition's 5120 list doesn't have (else it's looked up there).</param>
    /// <param name="Stock">The stock numbers at <paramref name="At"/>, to spot files where they were never rescaled.</param>
    public sealed record Rule(string Title, Op Op, string? Axis = null, EmbeddedData? At = null, long[]? Stock = null);

    public sealed record CodeConstant(string Title, int Address, byte[] Stock, byte[] New);

    public sealed record ResolvedRule(Rule Rule, EmbeddedData Data);

    public const string Category = "5120";

    /// <summary>Highest manifold pressure the ECU can represent after the patch.</summary>
    public const double MaxPressureHpa = 5119.92;

    public static IReadOnlyList<CodeConstant> CodeConstants { get; } =
    [
        // 25933 -> 12966
        new("pvdk_w 1013 division #1", 0x50BF4, [0x4D, 0x65], [0xA6, 0x32]),
        new("pvdk_w 1013 division #2", 0x51286, [0x4D, 0x65], [0xA6, 0x32]),
        new("frhodkr_w 1013 division", 0x52AE2, [0x4D, 0x65], [0xA6, 0x32]),
        // 647 -> 1294
        new("pus_w 1013 division #1", 0x5193E, [0x87, 0x02], [0x0E, 0x05]),
        new("pus_w 1013 division #2", 0x51978, [0x87, 0x02], [0x0E, 0x05]),
        new("fvpdkds 1013 division #1", 0x519F6, [0x87, 0x02], [0x0E, 0x05]),
        new("fvpdkds 1013 division #2", 0x51AF2, [0x87, 0x02], [0x0E, 0x05]),
        new("fho_w 1013 division", 0x51FE0, [0x87, 0x02], [0x0E, 0x05]),
        // SDLDSUA axis: "ashr 4" becomes "ashr 3" so the halved pressure still lands on the same axis point.
        new("SDLDSUA axis calculation", 0x6EDF4, [0xBC, 0x4F], [0xBC, 0x3F]),
    ];

    public static IReadOnlyList<Rule> Rules { get; } =
    [
        new("DSLGRAD", Op.Half),
        new("DSLOFS", Op.Half),
        new("KFDLULS", Op.Half),
        new("KFDLULS", Op.Half, "x"),
        new("LDEIAO", Op.Half),
        new("LDEIAP", Op.Half),
        new("LDEIAPS", Op.Half),
        new("LDEIAU", Op.Half),
        new("UMDYLDR", Op.Half),
        new("DLUL", Op.Half),
        new("EDLDRP", Op.Half),
        new("KFPRG", Op.Half),
        new("DPDSVLU", Op.Half),
        new("SDLDSUA", Op.Half),
        new("KISRM", Op.Half),
        new("SPU08LDUB", Op.Half),
        new("FRLFSDP", Op.Half),
        new("SPL08LDUW", Op.Half),
        new("SLD04LDUB", Op.Half),
        new("NLDIAPU", Op.Half),
        new("PSSOLNGRD", Op.Half),
        new("PSSOLPGRD", Op.Half),
        new("DPVLMS", Op.Half),
        new("DPVDKDWG", Op.Half),
        new("DSUGRAD", Op.Half),
        new("PUE", Op.Half),
        new("PUMN", Op.Half),
        new("PUMX", Op.Half),
        new("PVDKMN", Op.Half),
        new("PUEBKV", Op.Half),
        new("KFLDRQ2", Op.Double),
        new("LDRQ0DY", Op.Double),
        new("LDRQ0S", Op.Double),
        new("LDRQ1DY", Op.Double),
        new("LDRQ1ST", Op.Double),
        new("KFURL", Op.Double),
        new("KVLAD", Op.Double),
        new("LADFIL", Op.Double),

        // Limits the S4wiki list leaves out or marks unsure. The code compares each with a pressure, so left alone
        // they would mean twice the pressure. Same addresses and stock values in 0001 and 0002.
        Limit("LDPBN", 0x1985E, 8, 150, 150, 155, 152, 149, 145, 140, 135), // boost limit with a hot engine, 1350-1550 hPa
        Limit("ELDOB", 0x197AA, 8, 5), // over-target margin of the overboost timer, 50 hPa
        Limit("DPUPS", 0x10D95, 8, 30), // 300 hPa
        Limit("NDLDRAPU axis", 0x19998, 8, 140, 200), // ambient pressure points, 700 and 1000 hPa
        Limit("DIFFMAX", 0x168DC, 16, 51), // 2 hPa
        Limit("PUSMAX", 0x168DE, 16, 29440), // highest believable ambient pressure, 1150 hPa
        Limit("PUSMIN", 0x168E0, 16, 11520), // lowest believable ambient pressure, 450 hPa
        Limit("DPLSDWG", 0x156D8, 16, 0, 100, 1000, 2000, 3000, 4000, 5400, 6555), // 0 to 256 hPa
        Limit("Boost sensor check at 0x1BE88 (no name in the XDF)", 0x1BE88, 16, 5376), // 210 hPa
        Limit("PSAPES", 0x1C2BE, 16, 25933), // 1013 hPa
    ];

    private static Rule Limit(string title, int address, int bits, params long[] stock) =>
        new(title, Op.Half, null, new EmbeddedData(address, bits, Signed: false, LsbFirst: bits == 16, ColumnMajor: false, 1, stock.Length), stock);

    /// <summary>Entries in the definition's 5120 list that it marks unchanged or unsure. The patch doesn't touch them.</summary>
    public static IReadOnlyList<string> LeftAlone { get; } =
    [
        "ZDSU", "DSUOFS", "PUSPSMX", "FHOKH", "CWGGPBKV", "FBKVP", "DPBKVEVKEP",
        "FHODSL", "FHODTEA", "FHOE", "FHOKOB", "SPS08LDUW",
    ];

    /// <summary>Finds every rule's bytes in the definition's 5120 entries. Throws if any is missing or they overlap.</summary>
    public static IReadOnlyList<ResolvedRule> Resolve(XdfDefinition definition)
    {
        var resolved = new List<ResolvedRule>();
        foreach (var rule in Rules)
        {
            if (rule.At is { } at)
            {
                resolved.Add(new ResolvedRule(rule, at));
                continue;
            }
            var entry = definition.FindAll(rule.Title)
                .FirstOrDefault(t => t.Categories.Any(c => c.StartsWith(Category + " - ", StringComparison.Ordinal)))
                ?? throw new InvalidOperationException($"The definition has no 5120 entry for {rule.Title}.");
            var data = rule.Axis switch
            {
                null => entry.Data,
                "x" => entry.XAxis?.Data ?? throw new InvalidOperationException($"{rule.Title} has no x axis in the definition."),
                _ => throw new InvalidOperationException($"Unknown axis {rule.Axis}."),
            };
            resolved.Add(new ResolvedRule(rule, data));
        }

        var owner = new Dictionary<int, string>();
        foreach (var r in resolved)
        {
            foreach (var offset in Offsets(r.Data))
            {
                for (var i = 0; i < r.Data.ElementSizeBytes; i++)
                {
                    if (!owner.TryAdd(offset + i, r.Rule.Title))
                    {
                        throw new InvalidOperationException($"5120 entries {owner[offset + i]} and {r.Rule.Title} overlap at 0x{offset + i:X}.");
                    }
                }
            }
        }
        return resolved;
    }

    public static bool IsInstalled(RomImage image) =>
        image.Length == RomImage.Me71FlashSize
        && CodeConstants.All(c => image.Bytes.Slice(c.Address, c.New.Length).SequenceEqual(c.New));

    /// <summary>
    /// Limits that still hold their stock numbers in a file that has the patch, so the ECU reads them as twice the
    /// pressure. Happens with this app's builds up to 45 and with patches made from the S4wiki list alone.
    /// </summary>
    public static IReadOnlyList<string> UnscaledLimits(RomImage image) =>
        !IsInstalled(image)
            ? []
            : Rules.Where(r => r.At is { } at && r.Stock is { } stock && Cells(at).Select(c => image.ReadRaw(at, c.Row, c.Col)).SequenceEqual(stock))
                .Select(r => r.Title)
                .ToList();

    public static string? CheckCanInstall(XdfDefinition definition, RomImage image)
    {
        if (image.Length != RomImage.Me71FlashSize)
        {
            return "Not a 1 MB ME7.1 image.";
        }
        if (IsInstalled(image))
        {
            return "The 5120 patch is already installed.";
        }
        foreach (var c in CodeConstants)
        {
            if (!image.Bytes.Slice(c.Address, c.Stock.Length).SequenceEqual(c.Stock))
            {
                return $"The code at 0x{c.Address:X} ({c.Title}) isn't the stock 0002 code, so the 5120 patch can't be trusted for this file.";
            }
        }
        IReadOnlyList<ResolvedRule> rules;
        try
        {
            rules = Resolve(definition);
        }
        catch (InvalidOperationException ex)
        {
            return ex.Message;
        }
        foreach (var r in rules.Where(r => r.Rule.Op == Op.Double))
        {
            foreach (var (row, col) in Cells(r.Data))
            {
                if (image.ReadRaw(r.Data, row, col) * 2 > r.Data.RawMax || image.ReadRaw(r.Data, row, col) * 2 < r.Data.RawMin)
                {
                    return $"{r.Rule.Title} has a value too large to double.";
                }
            }
        }
        return null;
    }

    public static void Install(XdfDefinition definition, RomImage image)
    {
        var problem = CheckCanInstall(definition, image);
        if (problem is not null)
        {
            throw new InvalidOperationException(problem);
        }
        foreach (var r in Resolve(definition))
        {
            foreach (var (row, col) in Cells(r.Data))
            {
                image.WriteRaw(r.Data, row, col, Apply(r.Rule.Op, image.ReadRaw(r.Data, row, col)));
            }
        }
        foreach (var c in CodeConstants)
        {
            image.WriteBytes(c.Address, c.New);
        }
    }

    /// <summary>
    /// Takes the patch back out of <paramref name="working"/>. Cells still at their patched default go back to
    /// <paramref name="stock"/>; cells you edited are converted back so they keep the same real value.
    /// </summary>
    public static void Remove(XdfDefinition definition, RomImage working, RomImage stock, RomImage patchedBaseline)
    {
        foreach (var r in Resolve(definition))
        {
            foreach (var (row, col) in Cells(r.Data))
            {
                var now = working.ReadRaw(r.Data, row, col);
                var value = now == patchedBaseline.ReadRaw(r.Data, row, col)
                    ? stock.ReadRaw(r.Data, row, col)
                    : Math.Clamp(Unapply(r.Rule.Op, now), r.Data.RawMin, r.Data.RawMax);
                working.WriteRaw(r.Data, row, col, value);
            }
        }
        foreach (var c in CodeConstants)
        {
            working.WriteBytes(c.Address, stock.Bytes.Slice(c.Address, c.Stock.Length));
        }
    }

    /// <summary>
    /// How to read a stored value after the patch so it shows the same real-world number:
    /// a factor for the raw value (2 for halved values, 0.5 for doubled ones), keyed by data address.
    /// </summary>
    public static IReadOnlyDictionary<int, double> DisplayFactors(XdfDefinition definition) =>
        Resolve(definition).ToDictionary(r => r.Data.Address, r => r.Rule.Op == Op.Half ? 2.0 : 0.5);

    /// <summary>Byte ranges the patch may change, for "nothing else changed" checks.</summary>
    public static IEnumerable<(int Offset, int Length)> Regions(XdfDefinition definition) =>
        CodeConstants.Select(c => (c.Address, c.New.Length))
            .Concat(Resolve(definition).SelectMany(r => Offsets(r.Data).Select(o => (o, r.Data.ElementSizeBytes))));

    private static long Apply(Op op, long raw) => op == Op.Half ? (long)Math.Round(raw / 2.0, MidpointRounding.AwayFromZero) : raw * 2;

    private static long Unapply(Op op, long raw) => op == Op.Half ? raw * 2 : (long)Math.Round(raw / 2.0, MidpointRounding.AwayFromZero);

    private static IEnumerable<(int Row, int Col)> Cells(EmbeddedData data) =>
        Enumerable.Range(0, data.Rows).SelectMany(r => Enumerable.Range(0, data.Columns).Select(c => (r, c)));

    private static IEnumerable<int> Offsets(EmbeddedData data) =>
        Cells(data).Select(rc => data.Address + data.OffsetOf(rc.Row, rc.Col));
}
