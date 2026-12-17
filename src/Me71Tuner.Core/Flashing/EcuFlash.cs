using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Me71Tuner.Core.Flashing;

/// <summary>Connection settings passed to every ecuflash command.</summary>
public sealed record FlashConnection(bool SlowInit = false, int? UsbIndex = null, int? Baud = null);

/// <summary>What one ecuflash run printed and how it ended.</summary>
public sealed record FlashResult(int ExitCode, string Output, string Errors)
{
    public bool Succeeded => ExitCode == 0;
}

/// <summary>
/// Builds command lines for NefMoto's open-source <c>ecuflash</c> command-line flasher (GPL-3.0,
/// https://github.com/NefMoto/NefMotoOpenSource) and runs it. The app ships ecuflash as a separate program and
/// only starts it; none of its code is compiled into this app.
/// </summary>
public static partial class EcuFlash
{
    /// <summary>The M-box uses a 1 MB bottom-boot 29F800BB flash chip.</summary>
    public const string Layout = "29F800BB";

    /// <summary>NefMoto commit the bundled ecuflash is built from.</summary>
    public const string SourceCommit = "cf72e23da9085fd264b850b40200ddae3e782ee1";

    public static IReadOnlyList<string> InfoArgs(FlashConnection c) => [.. Common(c), "kwp", "info"];

    public static IReadOnlyList<string> ReadDtcArgs(FlashConnection c) => [.. Common(c), "kwp", "dtc", "read"];

    public static IReadOnlyList<string> ClearDtcArgs(FlashConnection c) => [.. Common(c), "kwp", "dtc", "clear"];

    public static IReadOnlyList<string> UsbListArgs() => ["usb"];

    /// <summary>Full read of the flash into <paramref name="outputPath"/> (a backup).</summary>
    public static IReadOnlyList<string> ReadFullArgs(FlashConnection c, string outputPath) =>
        [.. Common(c), "-f", "kwp", "read", "full", "--layout", Layout, outputPath];

    /// <summary>
    /// Writes <paramref name="imagePath"/>. "diff" only erases and writes the sectors that differ from what's on
    /// the ECU (ecuflash checksums each sector on the ECU to find them); "full" writes everything. Both verify.
    /// </summary>
    public static IReadOnlyList<string> WriteArgs(FlashConnection c, string imagePath, bool diff) =>
        [.. Common(c), "-f", "kwp", "write", diff ? "diff" : "full", "--layout", Layout, imagePath];

    private static List<string> Common(FlashConnection c)
    {
        var args = new List<string>();
        if (c.SlowInit)
        {
            args.Add("--slow");
        }
        if (c.UsbIndex is { } usb)
        {
            args.Add("--usb");
            args.Add(usb.ToString(CultureInfo.InvariantCulture));
        }
        if (c.Baud is { } baud)
        {
            args.Add("--baud");
            args.Add(baud.ToString(CultureInfo.InvariantCulture));
        }
        return args;
    }

    /// <summary>The percentage in an ecuflash progress update like "\r 42%", or null.</summary>
    public static int? ParsePercent(string text)
    {
        var match = PercentRegex().Match(text.Trim());
        return match.Success ? int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) : null;
    }

    /// <summary>Finds the ECU part number (e.g. "8D0907551M") in <c>kwp info</c> output, or null.</summary>
    public static string? FindPartNumber(string infoOutput)
    {
        var match = PartRegex().Match(infoOutput);
        return match.Success ? match.Value.ToUpperInvariant() : null;
    }

    /// <summary>
    /// The 4-digit software version that follows the part number (e.g. "0002" in "8D0907551M  2.7l V6/5VT  0002"),
    /// looked for on the same line as the part number. Null if there isn't one.
    /// </summary>
    public static string? FindSoftwareVersion(string text, string? partNumber)
    {
        if (partNumber is null)
        {
            return null;
        }
        foreach (var line in text.Split('\n'))
        {
            var at = line.IndexOf(partNumber, StringComparison.OrdinalIgnoreCase);
            if (at < 0)
            {
                continue;
            }
            var match = VersionRegex().Match(line[(at + partNumber.Length)..].TrimEnd());
            if (match.Success)
            {
                return match.Groups[1].Value;
            }
        }
        return null;
    }

    /// <summary>
    /// Runs ecuflash. Progress updates (ecuflash rewrites them with a carriage return) and every other line of
    /// its error stream go to <paramref name="onLine"/> as they arrive.
    /// </summary>
    public static async Task<FlashResult> RunAsync(string ecuflashPath, IReadOnlyList<string> args, Action<string> onLine, CancellationToken cancel = default)
    {
        var start = new ProcessStartInfo(ecuflashPath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            WorkingDirectory = Path.GetDirectoryName(ecuflashPath) ?? "",
        };
        foreach (var a in args)
        {
            start.ArgumentList.Add(a);
        }
        using var process = Process.Start(start) ?? throw new InvalidOperationException("ecuflash didn't start.");
        // Nothing should ask a question with -f, but never leave a prompt waiting forever.
        process.StandardInput.Close();

        var output = new StringBuilder();
        var errors = new StringBuilder();
        var stdout = Pump(process.StandardOutput, line =>
        {
            output.AppendLine(line);
            onLine(line);
        });
        var stderr = Pump(process.StandardError, line =>
        {
            errors.AppendLine(line);
            onLine(line);
        });
        await process.WaitForExitAsync(cancel).ConfigureAwait(false);
        await Task.WhenAll(stdout, stderr).ConfigureAwait(false);
        return new FlashResult(process.ExitCode, output.ToString(), errors.ToString());
    }

    /// <summary>Splits a stream on both \r and \n, so progress lines arrive one by one.</summary>
    private static async Task Pump(StreamReader reader, Action<string> onLine)
    {
        var buffer = new char[256];
        var line = new StringBuilder();
        int read;
        while ((read = await reader.ReadAsync(buffer).ConfigureAwait(false)) > 0)
        {
            for (var i = 0; i < read; i++)
            {
                var ch = buffer[i];
                if (ch is '\r' or '\n')
                {
                    if (line.Length > 0)
                    {
                        onLine(line.ToString());
                        line.Clear();
                    }
                }
                else
                {
                    line.Append(ch);
                }
            }
        }
        if (line.Length > 0)
        {
            onLine(line.ToString());
        }
    }

    [GeneratedRegex(@"\s(\d{4})$")]
    private static partial Regex VersionRegex();

    [GeneratedRegex(@"^(\d{1,3})%$")]
    private static partial Regex PercentRegex();

    [GeneratedRegex(@"\b[0-9][A-Z][0-9]9[0-9]{5}[A-Z]{0,2}\b", RegexOptions.IgnoreCase)]
    private static partial Regex PartRegex();
}
