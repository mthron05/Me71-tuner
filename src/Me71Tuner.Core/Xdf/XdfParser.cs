using System.Globalization;
using System.Xml.Linq;

namespace Me71Tuner.Core.Xdf;

/// <summary>Reads TunerPro .xdf definition files (the format S4wiki and NefMoto publish for ME7).</summary>
public static class XdfParser
{
    // TunerPro EMBEDDEDDATA type flags.
    private const int FlagSigned = 0x01;
    private const int FlagLsbFirst = 0x02;
    private const int FlagColumnMajor = 0x04;
    private const int FlagFloat = 0x10000;

    public static XdfDefinition Load(string path)
    {
        using var stream = File.OpenRead(path);
        return Parse(stream);
    }

    public static XdfDefinition Parse(Stream stream)
    {
        var doc = XDocument.Load(stream);
        var root = doc.Root ?? throw new FormatException("Empty XDF file");
        if (root.Name.LocalName != "XDFFORMAT")
        {
            throw new FormatException("Not a TunerPro XDF file (missing XDFFORMAT root)");
        }

        var header = root.Element("XDFHEADER") ?? throw new FormatException("XDF has no XDFHEADER");
        var title = header.Element("deftitle")?.Value.Trim() ?? "";
        var baseOffset = ParseBaseOffset(header);
        var region = header.Element("REGION");
        var imageSize = ParseInt(region?.Attribute("size")?.Value) ?? 0;

        // CATEGORYMEM refers to categories by 1-based decimal index; CATEGORY declares a 0-based hex index.
        var categories = header.Elements("CATEGORY")
            .Select(c => (Index: ParseInt(c.Attribute("index")?.Value), Name: c.Attribute("name")?.Value ?? ""))
            .Where(c => c.Index is not null)
            .ToDictionary(c => c.Index!.Value, c => c.Name);

        var tables = new List<XdfTable>();
        foreach (var element in root.Elements())
        {
            switch (element.Name.LocalName)
            {
                case "XDFTABLE":
                    tables.Add(ParseTable(element, categories, baseOffset));
                    break;
                case "XDFCONSTANT":
                    tables.Add(ParseConstant(element, categories, baseOffset));
                    break;
            }
        }

        return new XdfDefinition(title, baseOffset, imageSize, tables);
    }

    /// <summary>Older files write &lt;baseoffset&gt;N&lt;/baseoffset&gt;, newer ones &lt;BASEOFFSET offset="N" subtract="0|1" /&gt;.</summary>
    private static int ParseBaseOffset(XElement header)
    {
        var element = header.Elements().FirstOrDefault(e => e.Name.LocalName.Equals("baseoffset", StringComparison.OrdinalIgnoreCase));
        var offset = ParseInt(element?.Attribute("offset")?.Value) ?? ParseInt(element?.Value) ?? 0;
        return ParseInt(element?.Attribute("subtract")?.Value) is 1 ? -offset : offset;
    }

    private static XdfTable ParseTable(XElement element, IReadOnlyDictionary<int, string> categories, int baseOffset)
    {
        var title = element.Element("title")?.Value.Trim() ?? "";
        var description = element.Element("description")?.Value.Trim() ?? "";
        var cats = ParseCategories(element, categories);
        string? unsupported = null;

        var z = element.Elements("XDFAXIS").FirstOrDefault(a => (string?)a.Attribute("id") == "z");
        var xEl = element.Elements("XDFAXIS").FirstOrDefault(a => (string?)a.Attribute("id") == "x");
        var yEl = element.Elements("XDFAXIS").FirstOrDefault(a => (string?)a.Attribute("id") == "y");

        if (z is null)
        {
            return Unsupported(title, description, cats, "table has no data axis");
        }

        var zData = ParseEmbedded(z.Element("EMBEDDEDDATA"), baseOffset, defaultRows: 1, defaultCols: 1, ref unsupported);
        var zMath = ParseMath(z, ref unsupported);
        var units = z.Element("units")?.Value.Trim() ?? "";
        var decimals = ParseInt(z.Element("decimalpl")?.Value) ?? 2;

        var xAxis = xEl is null ? null : ParseAxis(xEl, baseOffset, ref unsupported);
        var yAxis = yEl is null ? null : ParseAxis(yEl, baseOffset, ref unsupported);

        if (zData is null)
        {
            return Unsupported(title, description, cats, unsupported ?? "table data has no address");
        }

        if (xAxis is not null && xAxis.Count != zData.Columns && zData.Columns > 1)
        {
            unsupported ??= $"x axis has {xAxis.Count} points but the map has {zData.Columns} columns";
        }
        if (yAxis is not null && yAxis.Count != zData.Rows && zData.Rows > 1)
        {
            unsupported ??= $"y axis has {yAxis.Count} points but the map has {zData.Rows} rows";
        }

        return new XdfTable(title, description, cats, IsConstant: false, xAxis, yAxis, zData, zMath, units, decimals, unsupported);
    }

    private static XdfTable ParseConstant(XElement element, IReadOnlyDictionary<int, string> categories, int baseOffset)
    {
        var title = element.Element("title")?.Value.Trim() ?? "";
        var description = element.Element("description")?.Value.Trim() ?? "";
        var cats = ParseCategories(element, categories);
        string? unsupported = null;

        var data = ParseEmbedded(element.Element("EMBEDDEDDATA"), baseOffset, 1, 1, ref unsupported);
        var math = ParseMath(element, ref unsupported);
        var units = element.Element("units")?.Value.Trim() ?? "";
        var decimals = ParseInt(element.Element("decimalpl")?.Value) ?? 2;

        if (data is null)
        {
            return Unsupported(title, description, cats, unsupported ?? "constant has no address");
        }

        return new XdfTable(title, description, cats, IsConstant: true, null, null, data with { Rows = 1, Columns = 1 }, math, units, decimals, unsupported);
    }

    private static XdfAxis ParseAxis(XElement axis, int baseOffset, ref string? unsupported)
    {
        var count = ParseInt(axis.Element("indexcount")?.Value) ?? 1;
        var units = axis.Element("units")?.Value.Trim() ?? "";
        var math = ParseMath(axis, ref unsupported);
        var embedded = axis.Element("EMBEDDEDDATA");
        EmbeddedData? data = null;
        if (ParseInt(embedded?.Attribute("mmedaddress")?.Value) is not null)
        {
            data = ParseEmbedded(embedded, baseOffset, 1, count, ref unsupported);
            if (data is not null)
            {
                data = data with { Rows = 1, Columns = count };
            }
        }

        var labels = axis.Elements("LABEL")
            .OrderBy(l => ParseInt(l.Attribute("index")?.Value) ?? 0)
            .Select(l => double.TryParse(l.Attribute("value")?.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : double.NaN)
            .ToList();

        return new XdfAxis(units, count, data, math, labels);
    }

    private static EmbeddedData? ParseEmbedded(XElement? embedded, int baseOffset, int defaultRows, int defaultCols, ref string? unsupported)
    {
        if (embedded is null)
        {
            return null;
        }
        var address = ParseInt(embedded.Attribute("mmedaddress")?.Value);
        if (address is null)
        {
            return null;
        }
        var bits = ParseInt(embedded.Attribute("mmedelementsizebits")?.Value) ?? 8;
        var flags = ParseInt(embedded.Attribute("mmedtypeflags")?.Value) ?? 0;
        var rows = ParseInt(embedded.Attribute("mmedrowcount")?.Value) ?? defaultRows;
        var cols = ParseInt(embedded.Attribute("mmedcolcount")?.Value) ?? defaultCols;

        if (bits is not (8 or 16 or 32))
        {
            unsupported ??= $"element size of {bits} bits";
        }
        if ((flags & FlagFloat) != 0)
        {
            unsupported ??= "floating point data";
        }
        if (rows < 1 || cols < 1)
        {
            unsupported ??= "empty table";
            rows = Math.Max(rows, 1);
            cols = Math.Max(cols, 1);
        }

        return new EmbeddedData(
            address.Value + baseOffset,
            bits,
            Signed: (flags & FlagSigned) != 0,
            LsbFirst: (flags & FlagLsbFirst) != 0,
            ColumnMajor: (flags & FlagColumnMajor) != 0,
            rows,
            cols);
    }

    private static Expression ParseMath(XElement parent, ref string? unsupported)
    {
        var math = parent.Element("MATH");
        if (math is null)
        {
            return Expression.Identity;
        }
        var equation = math.Attribute("equation")?.Value ?? "X";
        var vars = math.Elements("VAR").Select(v => (string?)v.Attribute("id")).ToList();
        if (vars.Any(v => !string.Equals(v, "X", StringComparison.OrdinalIgnoreCase)))
        {
            unsupported ??= $"equation \"{equation}\" links to other values";
            return Expression.Identity;
        }
        if (!Expression.TryParse(equation, out var expression))
        {
            unsupported ??= $"equation \"{equation}\" is not supported";
            return Expression.Identity;
        }
        return expression!;
    }

    private static IReadOnlyList<string> ParseCategories(XElement element, IReadOnlyDictionary<int, string> categories) =>
        element.Elements("CATEGORYMEM")
            .Select(c => int.TryParse(c.Attribute("category")?.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i) ? i - 1 : -1)
            .Select(i => categories.TryGetValue(i, out var name) ? name : "")
            .Where(n => n.Length > 0)
            .ToList();

    private static XdfTable Unsupported(string title, string description, IReadOnlyList<string> cats, string reason) =>
        new(title, description, cats, false, null, null, new EmbeddedData(0, 8, false, false, false, 1, 1), Expression.Identity, "", 0, reason);

    /// <summary>Parses "0x1DCF4", "1DCF4" style hex used by XDF attributes, or plain decimal.</summary>
    internal static int? ParseInt(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }
        text = text.Trim();
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            return int.TryParse(text.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var hex) ? hex : null;
        }
        return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var dec) ? dec : null;
    }
}
