using System.Text.Json;
using System.Text.RegularExpressions;

namespace Me71Tuner.Core.Tuning;

/// <summary>What the Bosch function and data sheet says about one label.</summary>
/// <param name="Label">The label as found in the sheet (may differ from the XDF title, e.g. without "_1_A").</param>
/// <param name="Description">The sheet's one-line English description.</param>
/// <param name="Function">The Bosch function that owns it, e.g. ZWGRU.</param>
/// <param name="FunctionTitle">That function's title, e.g. "Basic ignition angle".</param>
/// <param name="Page">Page of the function's section in the PDF.</param>
public sealed record FunctionSheetEntry(string Label, string Description, string? Function, string? FunctionTitle, int? Page);

/// <summary>
/// Label descriptions from the Bosch ME 7.3.1H function and data sheet that S4wiki hosts (the English one).
/// It's a different ME7 variant (Alfa 2.0 NA), so boost control and other turbo functions are missing, and
/// details can differ from the 8D0907551M; it's shown as background, never as a rule.
/// </summary>
public static partial class FunctionSheet
{
    public const string Source = "Bosch ME 7.3.1H function and data sheet (Alfa 2.0, 2000)";

    public const string Url = "https://files.s4wiki.com/docs/ME-7.3.1H-Alfa-2_0L-FunctionAndDataSheet.pdf";

    private static readonly Lazy<(Dictionary<string, (string D, string? F, int? P)> Labels, Dictionary<string, string> Functions)> Data = new(Load);

    public static int LabelCount => Data.Value.Labels.Count;

    /// <summary>The sheet's entry for an XDF title, trying common XDF suffixes ("_1_A", " (2)", "_W") too.</summary>
    public static FunctionSheetEntry? Find(string title)
    {
        foreach (var candidate in Candidates(title))
        {
            if (Data.Value.Labels.TryGetValue(candidate, out var e))
            {
                string? functionTitle = null;
                if (e.F is not null)
                {
                    Data.Value.Functions.TryGetValue(e.F, out functionTitle);
                }
                return new FunctionSheetEntry(candidate, e.D, e.F, functionTitle, e.P);
            }
        }
        return null;
    }

    /// <summary>The title of a Bosch function (e.g. "PROKON" -> "Project configuration"), if the sheet has it.</summary>
    public static string? FunctionTitle(string function) =>
        Data.Value.Functions.TryGetValue(function, out var title) ? title : null;

    internal static IEnumerable<string> Candidates(string title)
    {
        var t = Suffix().Replace(title.Trim(), "").Replace(' ', '_').ToUpperInvariant();
        yield return t;
        foreach (var strip in new[] { "_1_A", "_A", "_W", "_1" })
        {
            if (t.EndsWith(strip, StringComparison.Ordinal) && t.Length > strip.Length)
            {
                yield return t[..^strip.Length];
            }
        }
    }

    private static (Dictionary<string, (string, string?, int?)>, Dictionary<string, string>) Load()
    {
        var labels = new Dictionary<string, (string, string?, int?)>(StringComparer.Ordinal);
        var functions = new Dictionary<string, string>(StringComparer.Ordinal);
        using var stream = typeof(FunctionSheet).Assembly.GetManifestResourceStream("function-sheet-labels.json");
        if (stream is null)
        {
            return (labels, functions);
        }
        using var doc = JsonDocument.Parse(stream);
        foreach (var f in doc.RootElement.GetProperty("functions").EnumerateObject())
        {
            functions[f.Name] = f.Value.GetString() ?? "";
        }
        foreach (var l in doc.RootElement.GetProperty("labels").EnumerateObject())
        {
            var a = l.Value;
            labels[l.Name] = (
                a[0].GetString() ?? "",
                a[1].ValueKind == JsonValueKind.String ? a[1].GetString() : null,
                a[2].ValueKind == JsonValueKind.Number ? a[2].GetInt32() : null);
        }
        return (labels, functions);
    }

    /// <summary>" (2)", " (HEX)" and similar display suffixes in XDF titles.</summary>
    [GeneratedRegex(@"\s*\([^)]*\)\s*$")]
    private static partial Regex Suffix();
}
