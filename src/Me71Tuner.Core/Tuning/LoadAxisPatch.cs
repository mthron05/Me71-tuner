using Me71Tuner.Core.Rom;
using Me71Tuner.Core.Xdf;

namespace Me71Tuner.Core.Tuning;

/// <summary>
/// Raises the load limit of the ignition maps above 191%.
///
/// KFZW and KFZW2 look up load on an 8-bit axis (0.75% per step), so the last column can't be above 191.25%.
/// This patch, published in the S4wiki 0002 definition (category "16bKFZW"), changes two instructions so the
/// ignition lookup reads a 16-bit load axis (0.0234375% per step, up to 1536%) from empty flash at 0x10030.
/// The new axis starts as a copy of the stock one, so timing is unchanged until you edit the axis yourself.
/// The ECU looks load up once for all ignition maps, so KFZWMS (latest allowed timing) moves to the new axis too.
/// </summary>
public static class LoadAxisPatch
{
    public const string NotInstalled =
        "The 16-bit load axis patch isn't installed. Choose \"Load axis: 16-bit\" first.";

    /// <summary>Essential map name for the new axis.</summary>
    public const string AxisMapName = "KFZW load axis";

    /// <summary>Title of the axis entry in the S4wiki definition.</summary>
    public const string AxisXdfTitle = "Axis: Load (KFZW, 16bit)";

    public const int Patch1Address = 0x5F49;
    public const int Patch2Address = 0x5F55;

    /// <summary>Count word, then 12 load points.</summary>
    public const int AxisHeaderAddress = 0x10030;
    public const int AxisDataAddress = 0x10032;
    public const int AxisPoints = 12;

    /// <summary>File offset of the stock 8-bit load axis (count byte, then 12 points).</summary>
    public const int StockAxisHeaderAddress = 0x100FE;
    public const int StockAxisDataAddress = StockAxisHeaderAddress + 1;

    public static readonly byte[] Patch1Stock = [0xFC, 0xFE, 0x00, 0xC2, 0xFD, 0x8B, 0xF9, 0xF2];
    public static readonly byte[] Patch1New = [0xFC, 0x30, 0x00, 0xF2, 0xFD, 0x90, 0xF9, 0xF2];
    public static readonly byte[] Patch2Stock = [0x00, 0xD2, 0x75, 0xF6];
    public static readonly byte[] Patch2New = [0x00, 0x42, 0x76, 0xF6];

    /// <summary>The definition's default 16-bit axis: count 12, then 9.75% ... 191.2%, little-endian.</summary>
    public static readonly byte[] DefaultAxis =
    [
        0x0C, 0x00,
        0xA0, 0x01, 0x00, 0x03, 0x80, 0x04, 0x80, 0x06, 0x60, 0x08, 0x60, 0x0A,
        0x5F, 0x0C, 0x3F, 0x10, 0x1F, 0x14, 0x1F, 0x18, 0x00, 0x1C, 0xDF, 0x1F,
    ];

    /// <summary>The stock 8-bit axis the default 16-bit one copies (raw 0.75% steps).</summary>
    public static readonly byte[] StockAxis8Bit = [0x0C, 13, 24, 36, 52, 67, 83, 99, 130, 161, 193, 224, 255];

    public static IReadOnlyList<(int Offset, int Length)> Regions { get; } =
    [
        (Patch1Address, 8),
        (Patch2Address, 4),
        (AxisHeaderAddress, DefaultAxis.Length),
    ];

    public static bool IsInstalled(RomImage image)
    {
        var bytes = image.Bytes;
        return bytes.Length == RomImage.Me71FlashSize
            && bytes.Slice(Patch1Address, 8).SequenceEqual(Patch1New)
            && bytes.Slice(Patch2Address, 4).SequenceEqual(Patch2New)
            && bytes[AxisHeaderAddress] == AxisPoints && bytes[AxisHeaderAddress + 1] == 0;
    }

    /// <summary>Why this image can't take the patch, or null if it can.</summary>
    public static string? CheckCanInstall(XdfDefinition definition, RomImage image)
    {
        var bytes = image.Bytes;
        if (bytes.Length != RomImage.Me71FlashSize)
        {
            return "Not a 1 MB ME7.1 image.";
        }
        if (IsInstalled(image))
        {
            return "The 16-bit load axis patch is already installed.";
        }
        if (!bytes.Slice(Patch1Address, 8).SequenceEqual(Patch1Stock) || !bytes.Slice(Patch2Address, 4).SequenceEqual(Patch2Stock))
        {
            return "The ignition load lookup code at 0x5F49 doesn't match the stock 0002 code, so the patch can't be trusted for this file.";
        }
        if (bytes.Slice(AxisHeaderAddress, DefaultAxis.Length).ToArray().Any(b => b != 0xFF))
        {
            return "The space for the new axis at 0x10030 isn't empty.";
        }
        if (!bytes.Slice(StockAxisHeaderAddress, StockAxis8Bit.Length).SequenceEqual(StockAxis8Bit))
        {
            return "The 8-bit KFZW load axis isn't stock, so the default 16-bit axis wouldn't match it.";
        }
        if (!definition.Tables.Any(t => t.Title == AxisXdfTitle && t.Data.Address == AxisDataAddress && t.Data.ElementSizeBits == 16))
        {
            return $"The definition has no \"{AxisXdfTitle}\" entry at 0x10032.";
        }
        foreach (var name in new[] { "KFZW", "KFZW2" })
        {
            if (SixteenBitVariant(definition, name) is null)
            {
                return $"The definition has no 16-bit-load version of {name}.";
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
        image.WriteBytes(AxisHeaderAddress, DefaultAxis);
        image.WriteBytes(Patch2Address, Patch2New);
        image.WriteBytes(Patch1Address, Patch1New);
    }

    /// <summary>The definition's view of an ignition map that reads its load from the 16-bit axis.</summary>
    public static XdfTable? SixteenBitVariant(XdfDefinition definition, string name) =>
        definition.FindAll(name).FirstOrDefault(t =>
            t.IsSupported && t.XAxis?.Data is { Address: AxisDataAddress, ElementSizeBits: 16 });
}
