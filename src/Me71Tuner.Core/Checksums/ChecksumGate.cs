using System.Diagnostics;
using System.Text.RegularExpressions;

namespace Me71Tuner.Core.Checksums;

public sealed record ChecksumResult(bool Ok, int ErrorsFound, string Output);

/// <summary>Checks and corrects ME7.1 checksums. Implemented by running ME7Sum; replaceable in tests.</summary>
public interface IChecksumTool
{
    /// <summary>Checks a file without changing it.</summary>
    Task<ChecksumResult> CheckAsync(string path, CancellationToken cancellationToken = default);

    /// <summary>Writes a copy of <paramref name="input"/> with corrected checksums to <paramref name="output"/>.</summary>
    Task<ChecksumResult> CorrectAsync(string input, string output, CancellationToken cancellationToken = default);
}

/// <summary>
/// Runs nyetwurk's ME7Sum (BSD licensed, https://github.com/nyetwurk/ME7Sum).
/// The user downloads ME7Sum.exe themselves and points the app at it.
/// </summary>
public sealed partial class Me7SumTool(string executablePath) : IChecksumTool
{
    public string ExecutablePath { get; } = executablePath;

    public async Task<ChecksumResult> CheckAsync(string path, CancellationToken cancellationToken = default)
    {
        var (exitCode, output) = await RunAsync([path], cancellationToken);
        return Interpret(exitCode, output);
    }

    public async Task<ChecksumResult> CorrectAsync(string input, string output, CancellationToken cancellationToken = default)
    {
        var (exitCode, text) = await RunAsync([input, output], cancellationToken);
        var result = Interpret(exitCode, text);

        // ME7Sum doesn't write an output file when nothing needed correcting.
        if (exitCode == 0 && NoErrorsNoOutput().IsMatch(text) && !File.Exists(output))
        {
            File.Copy(input, output);
            return new ChecksumResult(true, 0, text);
        }
        return result with { Ok = exitCode == 0 && File.Exists(output) };
    }

    /// <summary>Reads ME7Sum's summary line. Anything unexpected counts as a failure.</summary>
    internal static ChecksumResult Interpret(int exitCode, string output)
    {
        if (output.Contains("ABORTING", StringComparison.Ordinal) || output.Contains("uncorrected error", StringComparison.Ordinal))
        {
            return new ChecksumResult(false, -1, output);
        }
        var check = CheckSummary().Match(output);
        if (check.Success)
        {
            var errors = int.Parse(check.Groups[1].Value);
            return new ChecksumResult(exitCode == 0 && errors == 0, errors, output);
        }
        var corrected = CorrectSummary().Match(output);
        if (corrected.Success)
        {
            return new ChecksumResult(exitCode == 0 && corrected.Groups[1].Value == corrected.Groups[2].Value, int.Parse(corrected.Groups[2].Value), output);
        }
        if (NoErrorsNoOutput().IsMatch(output))
        {
            return new ChecksumResult(exitCode == 0, 0, output);
        }
        return new ChecksumResult(false, -1, output);
    }

    private async Task<(int ExitCode, string Output)> RunAsync(IReadOnlyList<string> args, CancellationToken cancellationToken)
    {
        if (!File.Exists(ExecutablePath))
        {
            throw new FileNotFoundException("ME7Sum was not found. Set its location in Settings.", ExecutablePath);
        }
        var psi = new ProcessStartInfo(ExecutablePath)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var arg in args)
        {
            psi.ArgumentList.Add(arg);
        }
        using var process = Process.Start(psi) ?? throw new InvalidOperationException("Could not start ME7Sum");
        var stdout = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderr = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken);
        return (process.ExitCode, await stdout + await stderr);
    }

    // "*** DONE! 0 error(s) in file.bin! ***"
    [GeneratedRegex(@"DONE! (\d+) error\(s\) in ")]
    private static partial Regex CheckSummary();

    // "*** DONE! 3/3 error(s) in in.bin corrected in out.bin! ***"
    [GeneratedRegex(@"DONE! (\d+)/(\d+) error\(s\) in .* corrected in ")]
    private static partial Regex CorrectSummary();

    // "*** No errors were found and so no "out.bin" was generated."
    [GeneratedRegex(@"No errors were found")]
    private static partial Regex NoErrorsNoOutput();
}

public sealed record SaveResult(bool Saved, string Message, string? Path = null);

/// <summary>
/// The only way a tuned file gets written: correct the checksums, then check them again independently.
/// If any step fails, nothing is left at the output path.
/// </summary>
public static class ChecksumGate
{
    public static async Task<ChecksumResult> VerifyStockAsync(IChecksumTool tool, string stockPath, CancellationToken ct = default) =>
        await tool.CheckAsync(stockPath, ct);

    public static async Task<SaveResult> SaveAsync(
        IChecksumTool tool,
        Rom.RomImage tunedImage,
        string stockPath,
        string outputPath,
        CancellationToken ct = default)
    {
        var fullOut = Path.GetFullPath(outputPath);
        if (string.Equals(fullOut, Path.GetFullPath(stockPath), StringComparison.OrdinalIgnoreCase))
        {
            return new SaveResult(false, "Choose a new file name. The stock file is never overwritten.");
        }
        if (File.Exists(fullOut))
        {
            return new SaveResult(false, "A file with that name already exists. Choose a new name.");
        }

        var tempDir = Path.Combine(Path.GetTempPath(), "me71-tuner-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        var unsummed = Path.Combine(tempDir, "edited-unsummed.bin");
        var summed = Path.Combine(tempDir, "edited-summed.bin");
        try
        {
            tunedImage.Save(unsummed);

            var corrected = await tool.CorrectAsync(unsummed, summed, ct);
            if (!corrected.Ok || !File.Exists(summed))
            {
                return new SaveResult(false, "Checksum correction failed, so nothing was saved.\n\n" + corrected.Output);
            }

            var verified = await tool.CheckAsync(summed, ct);
            if (!verified.Ok)
            {
                return new SaveResult(false, "Checksums still fail after correction, so nothing was saved.\n\n" + verified.Output);
            }

            var summedBytes = await File.ReadAllBytesAsync(summed, ct);
            if (summedBytes.Length != tunedImage.Length)
            {
                return new SaveResult(false, "The checksum tool changed the file size, so nothing was saved.");
            }

            File.Copy(summed, fullOut, overwrite: false);
            return new SaveResult(true, "Saved with verified checksums.", fullOut);
        }
        finally
        {
            try
            {
                Directory.Delete(tempDir, recursive: true);
            }
            catch (IOException)
            {
                // Temp files are harmless if they can't be removed.
            }
        }
    }

    /// <summary>
    /// Corrects the checksums of any 1 MB file (for example one saved from TunerPro) and checks them again.
    /// The output may be the input itself: it is only replaced once the corrected copy passes.
    /// </summary>
    public static async Task<SaveResult> FixFileAsync(IChecksumTool tool, string inputPath, string outputPath, CancellationToken ct = default)
    {
        var length = new FileInfo(inputPath).Length;
        if (length != Rom.RomImage.Me71FlashSize)
        {
            return new SaveResult(false, $"This file is {length:N0} bytes; an ME7.1 flash file is {Rom.RomImage.Me71FlashSize:N0} bytes. Nothing was changed.");
        }
        var tempDir = Path.Combine(Path.GetTempPath(), "me71-tuner-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        var copy = Path.Combine(tempDir, "input.bin");
        var summed = Path.Combine(tempDir, "summed.bin");
        try
        {
            File.Copy(inputPath, copy);
            var corrected = await tool.CorrectAsync(copy, summed, ct);
            if (!corrected.Ok || !File.Exists(summed))
            {
                return new SaveResult(false, "Checksum correction failed, so nothing was changed.\n\n" + corrected.Output);
            }
            var verified = await tool.CheckAsync(summed, ct);
            if (!verified.Ok)
            {
                return new SaveResult(false, "Checksums still fail after correction, so nothing was changed.\n\n" + verified.Output);
            }
            if (new FileInfo(summed).Length != length)
            {
                return new SaveResult(false, "The checksum tool changed the file size, so nothing was changed.");
            }
            var fullOut = Path.GetFullPath(outputPath);
            File.Copy(summed, fullOut, overwrite: true);
            return new SaveResult(true, corrected.Output, fullOut);
        }
        finally
        {
            try
            {
                Directory.Delete(tempDir, recursive: true);
            }
            catch (IOException)
            {
                // Temp files are harmless if they can't be removed.
            }
        }
    }
}
