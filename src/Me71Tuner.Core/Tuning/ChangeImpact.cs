using System.Text;
using System.Text.Json;

namespace Me71Tuner.Core.Tuning;

/// <summary>A Bosch function from the function sheet.</summary>
public sealed record SheetFunction(string Code, string Title, int? Page, SheetSource Sheet = SheetSource.Alfa)
{
    public string PageText => Page is null ? "" : $"PDF page {Page} of the {FunctionSheet.ShortName(Sheet)}";
}

/// <summary>A signal (RAM variable) a function computes; <see cref="LoggerName"/> is how ME7Logger names it.</summary>
public sealed record SheetSignal(string Name, string Description, IReadOnlyList<SheetFunction> UsedBy)
{
    public string LoggerName => Name.ToLowerInvariant();
}

/// <summary>What changing one map affects: the functions that read it, what they compute, and who uses that.</summary>
public sealed record MapImpact(string Map, SheetFunction Function, IReadOnlyList<SheetFunction> AlsoUses, IReadOnlyList<SheetSignal> Outputs);

/// <summary>
/// Which ECU functions read each map, what they compute, and which functions use the result, from the
/// parameter and variable tables of the Bosch ME 7.3.1H (Alfa 2.0) sheet merged with the ME7.1 1.8T turbo sheet,
/// which adds boost control and the other turbo functions. Maps neither sheet lists have no impact entry.
/// </summary>
public static class ChangeImpact
{
    private sealed record Fn(string Title, int? Page, string[] Params, string[] In, string[] Out, SheetSource Sheet);

    private static readonly Lazy<(Dictionary<string, Fn> Functions, Dictionary<string, string> Variables,
        Dictionary<string, List<string>> ParamUsers, Dictionary<string, List<string>> Consumers)> Data = new(Load);

    /// <summary>Impacts of a map, one per function that reads it (usually one).</summary>
    public static IReadOnlyList<MapImpact> For(string title)
    {
        var d = Data.Value;
        foreach (var label in FunctionSheet.Candidates(title))
        {
            if (!d.ParamUsers.TryGetValue(label, out var users))
            {
                continue;
            }
            return users.Select(code =>
            {
                var fn = d.Functions[code];
                var also = fn.Params.Where(p => p != label).Take(12)
                    .Select(p => new SheetFunction(p, FunctionSheet.Find(p)?.Description ?? "", null)).ToList();
                var outputs = fn.Out.Select(o => new SheetSignal(
                    o,
                    d.Variables.GetValueOrDefault(o, ""),
                    d.Consumers.GetValueOrDefault(o, []).Where(c => c != code).Select(Function).ToList())).ToList();
                return new MapImpact(label, Function(code), also, outputs);
            }).ToList();
        }
        return [];
    }

    /// <summary>Plain-text explanation of what changing a map affects, or null when the sheet doesn't list it.</summary>
    public static string? Describe(string title, int maxConsumers = 8, int maxOutputs = 8)
    {
        var impacts = For(title);
        if (impacts.Count == 0)
        {
            return null;
        }
        var sb = new StringBuilder();
        foreach (var impact in impacts)
        {
            sb.Append($"Read by {impact.Function.Code} ({impact.Function.Title}), {impact.Function.PageText}.");
            if (impact.AlsoUses.Count > 0)
            {
                sb.Append($" Works together with {string.Join(", ", impact.AlsoUses.Select(a => a.Code))}.");
            }
            var shown = impact.Outputs
                .OrderBy(o => o.Name.StartsWith("Z_", StringComparison.Ordinal) ? 2 : o.Name.StartsWith("B_", StringComparison.Ordinal) ? 1 : 0)
                .ThenByDescending(o => o.UsedBy.Count)
                .Take(maxOutputs)
                .ToList();
            foreach (var output in shown)
            {
                sb.Append($"\n  Changes {output.LoggerName}");
                if (output.Description.Length > 0)
                {
                    sb.Append($" ({output.Description})");
                }
                if (output.UsedBy.Count > 0)
                {
                    sb.Append(", which feeds ")
                      .Append(string.Join(", ", output.UsedBy.Take(maxConsumers).Select(f => f.Title.Length > 0 ? $"{f.Code} ({f.Title})" : f.Code)))
                      .Append(output.UsedBy.Count > maxConsumers ? $" and {output.UsedBy.Count - maxConsumers} more" : "");
                }
                sb.Append('.');
            }
            if (impact.Outputs.Count > shown.Count)
            {
                sb.Append($"\n  ...and {impact.Outputs.Count - shown.Count} more signals (mostly diagnosis flags).");
            }
            sb.Append('\n');
        }
        return sb.ToString().TrimEnd();
    }

    /// <summary>A report on every changed map: what each change affects and which signals to log to check it.</summary>
    public static string Report(TuneSession session)
    {
        var changes = session.Changes();
        var axes = session.ChangedAxes();
        if (changes.Count == 0 && axes.Count == 0)
        {
            return "No maps are changed from stock yet.";
        }
        var sb = new StringBuilder();
        foreach (var axis in axes)
        {
            sb.AppendLine($"Axis at 0x{axis.Address:X} changed. Every map using it now looks up at the new breakpoints: "
                + string.Join(", ", AxisEditor.Users(session, axis).Select(u => u.Map).Distinct()) + ".");
        }
        if (axes.Count > 0)
        {
            sb.AppendLine();
        }
        sb.AppendLine($"{changes.Count} changed map(s). Sources: {FunctionSheet.Source} and {FunctionSheet.Source18T} (preferred for boost and other turbo functions).");
        sb.AppendLine(FunctionSheet.Differences18T);
        sb.AppendLine("Treat this as a guide to what to watch, not as rules.");
        sb.AppendLine();
        var toLog = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var (name, cells) in changes)
        {
            var title = session.Get(name).Table?.Title ?? name;
            sb.AppendLine($"{name}: {cells} cell(s) changed.");
            if (Describe(title) is { } text)
            {
                sb.AppendLine(text);
                foreach (var output in For(title).SelectMany(i => i.Outputs))
                {
                    toLog.Add(output.LoggerName);
                }
            }
            else
            {
                sb.AppendLine("  Not in the function sheet.");
            }
            sb.AppendLine();
        }
        if (toLog.Count > 0)
        {
            sb.AppendLine("Signals to log to see these changes (ME7Logger names; your logger definition may not have all of them):");
            sb.AppendLine("  " + string.Join(", ", toLog));
        }
        return sb.ToString();
    }

    private static SheetFunction Function(string code) =>
        Data.Value.Functions.TryGetValue(code, out var f) ? new SheetFunction(code, f.Title, f.Page, f.Sheet) : new SheetFunction(code, "", null);

    private static (Dictionary<string, Fn>, Dictionary<string, string>, Dictionary<string, List<string>>, Dictionary<string, List<string>>) Load()
    {
        var functions = new Dictionary<string, Fn>(StringComparer.Ordinal);
        var variables = new Dictionary<string, string>(StringComparer.Ordinal);
        using var stream = typeof(ChangeImpact).Assembly.GetManifestResourceStream("function-sheet-graph.json");
        if (stream is not null)
        {
            using var doc = JsonDocument.Parse(stream);
            static string[] Arr(JsonElement e, string n) => e.GetProperty(n).EnumerateArray().Select(x => x.GetString() ?? "").ToArray();
            foreach (var f in doc.RootElement.GetProperty("functions").EnumerateObject())
            {
                var v = f.Value;
                functions[f.Name] = new Fn(
                    v.GetProperty("t").GetString() ?? "",
                    v.GetProperty("p").ValueKind == JsonValueKind.Number ? v.GetProperty("p").GetInt32() : null,
                    Arr(v, "params"), Arr(v, "in"), Arr(v, "out"),
                    v.TryGetProperty("s", out var src) && src.GetString() == "t" ? SheetSource.Audi18T : SheetSource.Alfa);
            }
            foreach (var v in doc.RootElement.GetProperty("variables").EnumerateObject())
            {
                var text = v.Value.GetString() ?? "";
                // Index lines ("CAN (1124)") sometimes land in the variable tables; they aren't descriptions.
                variables[v.Name] = System.Text.RegularExpressions.Regex.IsMatch(text, @"^[A-Z0-9]+ \(\s*\d+\)$") ? "" : FunctionSheet.English(text);
            }
        }
        var paramUsers = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var consumers = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var (code, fn) in functions)
        {
            foreach (var p in fn.Params)
            {
                (paramUsers.TryGetValue(p, out var l) ? l : paramUsers[p] = []).Add(code);
            }
            foreach (var i in fn.In)
            {
                (consumers.TryGetValue(i, out var l) ? l : consumers[i] = []).Add(code);
            }
        }
        return (functions, variables, paramUsers, consumers);
    }
}
