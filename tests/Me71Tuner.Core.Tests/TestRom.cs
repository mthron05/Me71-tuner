using System.Text;
using Me71Tuner.Core.Xdf;

namespace Me71Tuner.Core.Tests;

/// <summary>Builds a synthetic 1 MB image and a matching XDF so tests don't need a real (copyrighted) ECU file.</summary>
internal static class TestRom
{
    public const string Id = "8D0907551M  2.7l V6/5VT         0002";

    public static string WriteImage(string dir, Action<byte[]>? edit = null)
    {
        var bytes = new byte[0x100000];
        Encoding.ASCII.GetBytes(Id).CopyTo(bytes, 0x1000);

        // KFZW-like 2x3 signed 8-bit map at 0x11000: raw 20..25 -> 15..18.75 degrees.
        for (var i = 0; i < 6; i++)
        {
            bytes[0x11000 + i] = (byte)(20 + i);
        }
        // KFZW axes: x (3 x 8-bit) at 0x10F00, y (2 x 8-bit) at 0x10F10.
        bytes[0x10F00] = 40; bytes[0x10F01] = 80; bytes[0x10F02] = 120;
        bytes[0x10F10] = 25; bytes[0x10F11] = 100;

        // LDRXN-like 1x4 16-bit LSB-first at 0x12000: raw 6400 -> 150.0%.
        for (var i = 0; i < 4; i++)
        {
            BitConverter.GetBytes((ushort)6400).CopyTo(bytes, 0x12000 + (i * 2));
        }

        // NMAX at 0x13000 (16-bit, 0.25 * X): 6800 rpm; NMAXF at 0x13002: 7200 rpm.
        BitConverter.GetBytes((ushort)(6800 * 4)).CopyTo(bytes, 0x13000);
        BitConverter.GetBytes((ushort)(7200 * 4)).CopyTo(bytes, 0x13002);

        // MLHFM-like 1x4 16-bit at 0x14000, increasing.
        for (var i = 0; i < 4; i++)
        {
            BitConverter.GetBytes((ushort)(1000 * (i + 1))).CopyTo(bytes, 0x14000 + (i * 2));
        }

        // KRKTE big-endian 16-bit (no LSB-first flag) at 0x15000.
        bytes[0x15000] = 0x01; bytes[0x15001] = 0x2C; // 300

        edit?.Invoke(bytes);
        var path = Path.Combine(dir, "stock.bin");
        File.WriteAllBytes(path, bytes);
        return path;
    }

    public const string Xdf = """
        <XDFFORMAT version="1.80">
          <XDFHEADER>
            <deftitle>8D0907551M-0002</deftitle>
            <baseoffset>0</baseoffset>
            <REGION type="0xFFFFFFFF" startaddress="0x0" size="0x100000" />
            <CATEGORY index="0x0" name="Timing" />
            <CATEGORY index="0x1" name="5120 - Scalar changes" />
          </XDFHEADER>
          <XDFTABLE uniqueid="0x1">
            <title>KFZW</title>
            <description>Ignition angle map</description>
            <CATEGORYMEM index="0" category="1" />
            <XDFAXIS id="x">
              <EMBEDDEDDATA mmedaddress="0x10F00" mmedelementsizebits="8" mmedmajorstridebits="8" />
              <units>%</units>
              <indexcount>3</indexcount>
              <MATH equation="0.75 * X"><VAR id="X" /></MATH>
            </XDFAXIS>
            <XDFAXIS id="y">
              <EMBEDDEDDATA mmedaddress="0x10F10" mmedelementsizebits="8" mmedmajorstridebits="8" />
              <units>U/min</units>
              <indexcount>2</indexcount>
              <MATH equation="40 * X"><VAR id="X" /></MATH>
            </XDFAXIS>
            <XDFAXIS id="z">
              <EMBEDDEDDATA mmedtypeflags="0x01" mmedaddress="0x11000" mmedelementsizebits="8" mmedrowcount="2" mmedcolcount="3" />
              <units>grad KW</units>
              <MATH equation="0.75 * X"><VAR id="X" /></MATH>
            </XDFAXIS>
          </XDFTABLE>
          <XDFTABLE uniqueid="0x2">
            <title>LDRXN</title>
            <description>Maximum specified load</description>
            <XDFAXIS id="x">
              <units>U/min</units>
              <indexcount>4</indexcount>
              <LABEL index="0" value="2000" /><LABEL index="1" value="3000" /><LABEL index="2" value="4000" /><LABEL index="3" value="5000" />
              <MATH equation="X"><VAR id="X" /></MATH>
            </XDFAXIS>
            <XDFAXIS id="y"><indexcount>1</indexcount><MATH equation="X"><VAR id="X" /></MATH></XDFAXIS>
            <XDFAXIS id="z">
              <EMBEDDEDDATA mmedtypeflags="0x02" mmedaddress="0x12000" mmedelementsizebits="16" mmedrowcount="1" mmedcolcount="4" />
              <units>%</units>
              <MATH equation="0.023438 * X"><VAR id="X" /></MATH>
            </XDFAXIS>
          </XDFTABLE>
          <XDFTABLE uniqueid="0x3">
            <title>MLHFM</title>
            <description>MAF</description>
            <XDFAXIS id="z">
              <EMBEDDEDDATA mmedtypeflags="0x02" mmedaddress="0x14000" mmedelementsizebits="16" mmedrowcount="1" mmedcolcount="4" />
              <MATH equation="0.1 * X"><VAR id="X" /></MATH>
            </XDFAXIS>
          </XDFTABLE>
          <XDFCONSTANT uniqueid="0x4">
            <title>NMAX</title>
            <EMBEDDEDDATA mmedtypeflags="0x02" mmedaddress="0x13000" mmedelementsizebits="16" />
            <MATH equation="0.25 * X"><VAR id="X" /></MATH>
          </XDFCONSTANT>
          <XDFCONSTANT uniqueid="0x5">
            <title>NMAXF</title>
            <EMBEDDEDDATA mmedtypeflags="0x02" mmedaddress="0x13002" mmedelementsizebits="16" />
            <MATH equation="0.25 * X"><VAR id="X" /></MATH>
          </XDFCONSTANT>
          <XDFCONSTANT uniqueid="0x6">
            <title>KRKTE</title>
            <EMBEDDEDDATA mmedaddress="0x15000" mmedelementsizebits="16" />
            <MATH equation="307432 / X"><VAR id="X" /></MATH>
          </XDFCONSTANT>
          <XDFCONSTANT uniqueid="0x7">
            <title>DSLGRAD</title>
            <CATEGORYMEM index="0" category="2" />
            <EMBEDDEDDATA mmedtypeflags="0x02" mmedaddress="0x16000" mmedelementsizebits="16" />
            <MATH equation="0.03125 * X"><VAR id="X" /></MATH>
          </XDFCONSTANT>
        </XDFFORMAT>
        """;

    public static XdfDefinition Definition() => XdfParser.Parse(new MemoryStream(Encoding.UTF8.GetBytes(Xdf)));

    public static string TempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "me71-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }
}
