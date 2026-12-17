using System.Text;
using Me71Tuner.Core.Xdf;

namespace Me71Tuner.Core.Rom;

/// <summary>An in-memory copy of a flash image, with typed reads and writes of XDF-described values.</summary>
public sealed class RomImage
{
    public const int Me71FlashSize = 0x100000; // 1 MB, 29F800 flash on the 551M

    private readonly byte[] _bytes;

    public RomImage(byte[] bytes)
    {
        _bytes = bytes ?? throw new ArgumentNullException(nameof(bytes));
    }

    public static RomImage Load(string path) => new(File.ReadAllBytes(path));

    public int Length => _bytes.Length;

    public ReadOnlySpan<byte> Bytes => _bytes;

    public RomImage Clone() => new((byte[])_bytes.Clone());

    public void Save(string path) => File.WriteAllBytes(path, _bytes);

    /// <summary>
    /// Finds the ECU identification (e.g. "8D0907551M  2.7l V6/5VT         0002") stored in the image, if any.
    /// </summary>
    public string? FindIdentification(string partNumberPrefix = "8D0907551")
    {
        var ascii = Encoding.ASCII.GetString(_bytes);
        var index = ascii.IndexOf(partNumberPrefix, StringComparison.Ordinal);
        if (index < 0)
        {
            return null;
        }
        var end = index;
        while (end < ascii.Length && end - index < 64 && ascii[end] >= 0x20 && ascii[end] < 0x7F)
        {
            end++;
        }
        return ascii[index..end].Trim();
    }

    /// <summary>Overwrites bytes in place. The image never changes length.</summary>
    public void WriteBytes(int offset, ReadOnlySpan<byte> data)
    {
        if (offset < 0 || offset + data.Length > _bytes.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(offset), $"0x{offset:X} + {data.Length} bytes is outside the image");
        }
        data.CopyTo(_bytes.AsSpan(offset));
    }

    public long ReadRaw(EmbeddedData data, int row, int col)
    {
        var offset = CheckedOffset(data, row, col);
        ulong value = 0;
        var size = data.ElementSizeBytes;
        for (var i = 0; i < size; i++)
        {
            var b = _bytes[offset + (data.LsbFirst ? i : size - 1 - i)];
            value |= (ulong)b << (8 * i);
        }
        if (data.Signed)
        {
            var shift = 64 - data.ElementSizeBits;
            return (long)(value << shift) >> shift;
        }
        return (long)value;
    }

    public void WriteRaw(EmbeddedData data, int row, int col, long raw)
    {
        if (raw < data.RawMin || raw > data.RawMax)
        {
            throw new ArgumentOutOfRangeException(nameof(raw), raw, $"Value does not fit in {data.ElementSizeBits} bits ({data.RawMin} to {data.RawMax})");
        }
        var offset = CheckedOffset(data, row, col);
        var value = (ulong)raw;
        var size = data.ElementSizeBytes;
        for (var i = 0; i < size; i++)
        {
            _bytes[offset + (data.LsbFirst ? i : size - 1 - i)] = (byte)(value >> (8 * i));
        }
    }

    private int CheckedOffset(EmbeddedData data, int row, int col)
    {
        if (row < 0 || row >= data.Rows || col < 0 || col >= data.Columns)
        {
            throw new ArgumentOutOfRangeException(nameof(row), $"Cell ({row},{col}) is outside a {data.Rows}x{data.Columns} table");
        }
        var offset = data.Address + data.OffsetOf(row, col);
        if (offset < 0 || offset + data.ElementSizeBytes > _bytes.Length)
        {
            throw new InvalidOperationException($"Address 0x{offset:X} is outside the {_bytes.Length}-byte image");
        }
        return offset;
    }
}
