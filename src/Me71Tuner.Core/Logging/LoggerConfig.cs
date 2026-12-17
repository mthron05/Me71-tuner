namespace Me71Tuner.Core.Logging;

/// <summary>
/// Prepares an ME7Logger log configuration. ME7Info (part of ME7Logger) writes a template for your file with
/// every known variable commented out by a leading ";". This turns on the ones the log analysis uses and
/// leaves everything else as it was.
/// </summary>
public static class LoggerConfig
{
    public sealed record Result(IReadOnlyList<string> Lines, IReadOnlyList<string> Enabled, IReadOnlyList<string> NotInTemplate);

    public static Result EnableVariables(IReadOnlyList<string> template, IReadOnlyList<string> wanted, int? samplesPerSecond = null)
    {
        var lines = template.ToList();
        var enabled = new List<string>();
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < lines.Count; i++)
        {
            var trimmed = lines[i].TrimStart();
            if (samplesPerSecond is { } sps && trimmed.StartsWith("SamplesPerSecond", StringComparison.OrdinalIgnoreCase) && trimmed.Contains('='))
            {
                lines[i] = $"SamplesPerSecond = {sps}";
                continue;
            }
            var uncommented = trimmed.TrimStart(';').TrimStart();
            var name = FirstToken(uncommented);
            if (name.Length == 0)
            {
                continue;
            }
            // Prefix match so "wkr_x" turns on every cylinder's knock retard variable.
            var match = wanted.FirstOrDefault(w => name.Equals(w, StringComparison.OrdinalIgnoreCase)
                || (w.EndsWith("_x", StringComparison.OrdinalIgnoreCase) && name.StartsWith(w, StringComparison.OrdinalIgnoreCase)));
            if (match is null)
            {
                continue;
            }
            found.Add(match);
            if (trimmed.StartsWith(';'))
            {
                lines[i] = uncommented;
                enabled.Add(name);
            }
        }
        return new Result(lines, enabled, wanted.Where(w => !found.Contains(w)).ToList());
    }

    private static string FirstToken(string text)
    {
        var end = 0;
        while (end < text.Length && (char.IsLetterOrDigit(text[end]) || text[end] is '_' or '[' or ']' or '.'))
        {
            end++;
        }
        // Only lines that look like "name   {alias} ..." or "name" are variable lines.
        if (end == 0 || (end < text.Length && !char.IsWhiteSpace(text[end]) && text[end] != '{' && text[end] != ';'))
        {
            return "";
        }
        return text[..end];
    }
}
