using Me71Tuner.Core.Rom;
using Me71Tuner.Core.Xdf;

namespace Me71Tuner.Core.Tuning;

/// <summary>
/// Launch control (2-step) and no-lift shift for the 8D0907551M ("M-box").
///
/// Stock ME7.1 has neither feature. setzi62's compiled function (NefMoto community) is written into empty
/// flash, and one instruction in the ignition routine is replaced with a call to it. The bytes below are the
/// compiled function for the S4 M-box exactly as published in the S4wiki guide
/// (https://files.s4wiki.com/docs/ME7.x_LC_NLS_rev003.pdf), at the addresses the S4wiki 0002 definition uses.
///
/// The installer refuses any file where the hook instruction, the code area or the settings area don't look
/// exactly as that guide expects, so the function's built-in RAM addresses (nmot_w 0xF87A, wped 0x380B02,
/// vfil_w 0x380E40, tsrldyn 0x380DAC, B_kuppl/B_brems 0xFD56.8/.6, counter 0x384FF0) match the M-box code.
/// It has not been tested on a running car by this project.
/// </summary>
public static class AlNlsPatch
{
    public const string NotInstalled =
        "The launch control / no-lift shift patch isn't installed. Use \"Install 2-step / no-lift shift\" first.";

    /// <summary>File offset where the function goes (CPU address 0x88E800).</summary>
    public const int CodeAddress = 0x8E800;

    /// <summary>File offset of the instruction replaced by the call.</summary>
    public const int HookAddress = 0x8B3A6;

    /// <summary>File offset of the settings (speed, launch rpm, cut time, NLS rpm, pedal).</summary>
    public const int SettingsAddress = 0x17E00;

    /// <summary>The 16 bytes at 0x8B3A0 in a stock M-box, as printed in the guide. The call replaces "F3 F8 F3 8A".</summary>
    public static readonly byte[] StockHookLine =
        [0xF0, 0x49, 0xF7, 0xF8, 0xAC, 0x8D, 0xF3, 0xF8, 0xF3, 0x8A, 0xD7, 0x40, 0x06, 0x02, 0x03, 0xF8];

    private const int HookLineAddress = 0x8B3A0;

    /// <summary>calls 88h, 0E800h  (C166: DA seg, offset low, offset high).</summary>
    public static readonly byte[] HookCall = [0xDA, 0x88, 0x00, 0xE8];

    /// <summary>setzi62's v2 function for the S4 M-box, 142 bytes, ending with the replaced "movb rl4, 8AF3h" and "rets".</summary>
    public static readonly byte[] Code =
    [
        0x9A, 0x2B, 0x13, 0x80, 0xF2, 0xF4, 0x40, 0x8E, 0xD7, 0x00, 0x81, 0x00, 0xF2, 0xF9, 0x00, 0x7E,
        0x40, 0x49, 0x9D, 0x0B, 0xF2, 0xF4, 0x7A, 0xF8, 0xD7, 0x00, 0x81, 0x00, 0xF2, 0xF9, 0x02, 0x7E,
        0x40, 0x49, 0xFD, 0x03, 0xF7, 0x8E, 0xAC, 0x8D, 0x0D, 0x2F, 0x9A, 0x2B, 0x29, 0x80, 0x8A, 0x2B,
        0x22, 0x60, 0xF2, 0xF4, 0x7A, 0xF8, 0xD7, 0x00, 0x81, 0x00, 0xF2, 0xF9, 0x06, 0x7E, 0x40, 0x49,
        0xFD, 0x1A, 0xC2, 0xF4, 0x02, 0x8B, 0xD7, 0x00, 0x81, 0x00, 0xC2, 0xF9, 0x08, 0x7E, 0x40, 0x49,
        0xFD, 0x12, 0xD7, 0x00, 0x38, 0x00, 0xF2, 0xF4, 0xF0, 0x4F, 0xD7, 0x00, 0x81, 0x00, 0xF2, 0xF9,
        0x04, 0x7E, 0x40, 0x49, 0x9D, 0x11, 0xF7, 0x8E, 0xAC, 0x8D, 0x08, 0x41, 0xD7, 0x00, 0x38, 0x00,
        0xF7, 0xF8, 0xF0, 0x4F, 0x0D, 0x09, 0xD7, 0x00, 0x38, 0x00, 0xF6, 0x8F, 0xF0, 0x4F, 0x0D, 0x04,
        0xD7, 0x00, 0x38, 0x00, 0xF6, 0x8E, 0xF0, 0x4F, 0xF3, 0xF8, 0xF3, 0x8A, 0xDB, 0x00,
    ];

    /// <summary>
    /// setzi's example settings: 3.3 km/h, launch 4500 rpm, 200 ms cut, NLS above 5500 rpm, NLS above 90% pedal.
    /// </summary>
    public static readonly byte[] DefaultSettings = [0xA6, 0x01, 0x50, 0x46, 0x0A, 0x00, 0xF0, 0x55, 0xE6];

    /// <summary>Spark start time; the guide says to set it to 0 ms.</summary>
    public const string FtomnName = "FTOMN";

    /// <summary>Byte ranges the patch writes, for "nothing else changed" checks: (offset, length).</summary>
    public static IReadOnlyList<(int Offset, int Length)> Regions { get; } =
    [
        (CodeAddress, 142),
        (HookAddress, 4),
        (SettingsAddress, 9),
    ];

    public static bool IsInstalled(XdfDefinition definition, RomImage image)
    {
        var bytes = image.Bytes;
        if (bytes.Length < CodeAddress + Code.Length)
        {
            return false;
        }
        return bytes.Slice(HookAddress, 4).SequenceEqual(HookCall)
            && bytes.Slice(CodeAddress, Code.Length).SequenceEqual(Code)
            && bytes.Slice(SettingsAddress, 9).ToArray().Any(b => b != 0xFF);
    }

    /// <summary>Why this image can't take the patch, or null if it can.</summary>
    public static string? CheckCanInstall(XdfDefinition definition, RomImage image)
    {
        var bytes = image.Bytes;
        if (bytes.Length != RomImage.Me71FlashSize)
        {
            return "Not a 1 MB ME7.1 image.";
        }
        if (IsInstalled(definition, image))
        {
            return "The patch is already installed.";
        }
        if (!bytes.Slice(HookLineAddress, StockHookLine.Length).SequenceEqual(StockHookLine))
        {
            return "The ignition routine at 0x8B3A0 doesn't match a stock M-box, so the patch's addresses can't be trusted for this file.";
        }
        if (bytes.Slice(CodeAddress, 0x100).ToArray().Any(b => b != 0xFF))
        {
            return "The space at 0x8E800 isn't empty.";
        }
        if (bytes.Slice(SettingsAddress, 0x10).ToArray().Any(b => b != 0xFF))
        {
            return "The settings space at 0x17E00 isn't empty.";
        }
        if (!definition.FindAll(FtomnName).Any(t => t.IsSupported))
        {
            return "The definition has no FTOMN, which the patch needs set to 0.";
        }
        return null;
    }

    /// <summary>Writes the function, the call to it, the default settings, and FTOMN = 0 into <paramref name="image"/>.</summary>
    public static void Install(XdfDefinition definition, RomImage image)
    {
        var problem = CheckCanInstall(definition, image);
        if (problem is not null)
        {
            throw new InvalidOperationException(problem);
        }
        image.WriteBytes(CodeAddress, Code);
        image.WriteBytes(SettingsAddress, DefaultSettings);
        image.WriteBytes(HookAddress, HookCall);
        var ftomn = definition.FindAll(FtomnName).First(t => t.IsSupported);
        MapValues.WriteCell(image, ftomn, 0, 0, 0);
    }
}
