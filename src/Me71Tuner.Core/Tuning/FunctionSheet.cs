using System.Text.Json;
using System.Text.RegularExpressions;

namespace Me71Tuner.Core.Tuning;

/// <summary>What the Bosch function and data sheet says about one label.</summary>
/// <param name="Label">The label as found in the sheet (may differ from the XDF title, e.g. without "_1_A").</param>
/// <param name="Description">The sheet's one-line English description.</param>
/// <param name="Function">The Bosch function that owns it, e.g. ZWGRU.</param>
/// <param name="FunctionTitle">That function's title, e.g. "Basic ignition angle".</param>
/// <param name="Page">Page of the function's section in the PDF.</param>
/// <param name="Sheet">Which sheet the function and page come from.</param>
public sealed record FunctionSheetEntry(string Label, string Description, string? Function, string? FunctionTitle, int? Page, SheetSource Sheet = SheetSource.Alfa)
{
    /// <summary>"PDF page 867 of the 1.8T sheet".</summary>
    public string PageText => Page is null ? "" : $"PDF page {Page} of the {FunctionSheet.ShortName(Sheet)}";
}

/// <summary>The two Bosch function sheets the app uses.</summary>
public enum SheetSource
{
    /// <summary>ME 7.3.1H, Alfa 2.0 non-turbo, English (S4wiki).</summary>
    Alfa,

    /// <summary>ME7.1 Funktionsrahmen, Audi 1.8T 132 kW turbo, German (supplied by the owner). Preferred for boost
    /// control, overboost, EGT control and other turbo functions the Alfa sheet doesn't have.</summary>
    Audi18T,
}

/// <summary>
/// Label descriptions from two Bosch function sheets: the English ME 7.3.1H sheet that S4wiki hosts (Alfa 2.0 NA) and
/// the German ME7.1 Funktionsrahmen for the Audi 1.8T 132 kW, which adds boost control (LDR), overboost, EGT control
/// and the pressure sensors. Neither is the 8D0907551M itself (2.7T twin turbo, two banks, narrowband lambda control),
/// so it's shown as background, never as a rule. 1.8T descriptions of tuning maps were translated to English;
/// other German text gets the rough word-by-word translation.
/// </summary>
public static partial class FunctionSheet
{
    public const string Source = "Bosch ME 7.3.1H function and data sheet (Alfa 2.0, 2000)";

    public const string Url = "https://files.s4wiki.com/docs/ME-7.3.1H-Alfa-2_0L-FunctionAndDataSheet.pdf";

    public const string Source18T = "Bosch ME7.1 Funktionsrahmen, Audi 1.8T 132 kW (2001, German)";

    /// <summary>How the 1.8T sheet differs from the 551M, for help text and reports.</summary>
    public const string Differences18T =
        "The 1.8T sheet is a single-turbo, single-bank 4-cylinder with a wideband (LSU) front O2 sensor, secondary air and an electric "
        + "brake booster pump. The 551M is a twin-turbo V6 with two banks and narrowband sensors, and its ME7.1 software version is "
        + "older, so some labels, axes and functions differ. Boost control (LDRPID, LDRLMX, LDTVMA), overboost and the pressure "
        + "sensors work the same way in outline.";

    public static string ShortName(SheetSource sheet) => sheet == SheetSource.Audi18T ? "1.8T sheet" : "Alfa 2.0 sheet";

    private static readonly Lazy<(Dictionary<string, (string D, string? F, int? P, SheetSource S)> Labels, Dictionary<string, string> Functions)> Data = new(Load);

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
                return new FunctionSheetEntry(candidate, English(e.D), e.F, functionTitle, e.P, e.S);
            }
        }
        return null;
    }

    /// <summary>The title of a Bosch function (e.g. "PROKON" -> "Project configuration"), if the sheet has it.</summary>
    public static string? FunctionTitle(string function) =>
        Data.Value.Functions.TryGetValue(function, out var title) ? title : null;

    /// <summary>German text gets the rough word-by-word translation, marked as such.</summary>
    internal static string English(string text) =>
        MapHelp.RoughTranslation(text) is { } rough ? rough + " (rough translation)" : text;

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

    private static (Dictionary<string, (string, string?, int?, SheetSource)>, Dictionary<string, string>) Load()
    {
        var labels = new Dictionary<string, (string, string?, int?, SheetSource)>(StringComparer.Ordinal);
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
                a[2].ValueKind == JsonValueKind.Number ? a[2].GetInt32() : null,
                a.GetArrayLength() > 3 && a[3].GetString() == "t" ? SheetSource.Audi18T : SheetSource.Alfa);
        }
        return (labels, functions);
    }

    /// <summary>" (2)", " (HEX)" and similar display suffixes in XDF titles.</summary>
    [GeneratedRegex(@"\s*\([^)]*\)\s*$")]
    private static partial Regex Suffix();
}
