using Me71Tuner.Core.Rom;
using Me71Tuner.Core.Xdf;

namespace Me71Tuner.Core.Tuning;

/// <summary>
/// Flex fuel, stage 1: reads an ethanol content sensor wired to one of the exhaust gas temperature (EGT) inputs
/// (bank 1 or bank 2, a setting) of the 8D0907551M and works out the ethanol % for logging. It does not change fuel, timing or boost yet.
///
/// How it works (found by disassembling the stock 0002 file, see docs in the flex-fuel test folder):
///  - The EGT input is a PWM (frequency) input. The ECU's capture unit already measures its period in 3.2 us ticks
///    (tccpats_w RAM 0x380120, bank 2 tccpats2_w 0x380122) inside GGATS (0x85C0DA, every 100 ms). An ethanol sensor's frequency output
///    (50 Hz = E0, 150 Hz = E100 on the common GM/Continental sensor) can go straight in, no 0-5 V converter.
///  - At the end of GGATS one instruction ("mov [A4EE], r8" at file 0x5C310) is replaced with a call to new code
///    at 0x8EC00. That code runs the replaced instruction, then:
///      * sets that bank's exhaust temperature (bank 1: tats_w 0x3824F0, tabg 0x3824EC; bank 2: tats2_w 0x3824EE,
///        tabg2 0x3824E8) to the ECU's EGT model value tabgm_w 0x381CE8, because that input no longer carries an
///        EGT signal. If the other bank's sensor is marked faulty, it gets the model value too instead of a copy;
///      * frequency x256 = 80,000,000 / period; ethanol % = (Hz - E0 Hz) / (E100 Hz - E0 Hz), limited to 0-100%;
///      * a signal outside the valid frequency range (or none) is flagged, and the last good value is kept
///        (or the fallback value, if there has never been a good reading since power-up);
///      * the result is filtered (1/8 of the change every 100 ms) and stored in free RAM for ME7Logger.
///  - EGT sensor diagnosis (CDATS) is turned off, otherwise the ECU would log an EGT sensor fault.
/// Free RAM 0x384FE0-0x384FE9 is just below the 2-step patch's counter (0x384FF0). Not tested on a car yet.
/// </summary>
public static class FlexFuelPatch
{
    public const string NotInstalled = "The flex fuel patch isn't installed. Use \"Install flex fuel (stage 1)\" first.";

    /// <summary>File offset of the new code (CPU 0x88EC00).</summary>
    public const int CodeAddress = 0x8EC00;

    /// <summary>File offset of the replaced instruction in GGATS (CPU 0x85C310).</summary>
    public const int HookAddress = 0x5C310;

    /// <summary>File offset of the settings block (CPU 0x817E40).</summary>
    public const int SettingsAddress = 0x17E40;

    public const int SettingsLength = 32;

    /// <summary>Space checked to be empty before installing.</summary>
    public const int CodeSpace = 0x200;

    /// <summary>The whole stock GGATS routine (file 0x5C0DA-0x5C319), identical in 8D0907551M-0001 and -0002.</summary>
    private const int RoutineStart = 0x5C0DA;

    private const int RoutineLength = 0x5C31A - 0x5C0DA;

    private const string StockRoutineSha256 = "DFE4F73290FD7BBACBE16378521AD8185708A5BA3FDE562559D9489049395695";

    /// <summary>calls 88h, 0EC00h.</summary>
    public static readonly byte[] HookCall = [0xDA, 0x88, 0x00, 0xEC];

    public static readonly byte[] StockHook = [0xF6, 0xF8, 0xEE, 0xA4];

    /// <summary>RAM addresses the code writes (for ME7Logger).</summary>
    public const int RamEthanolRaw = 0x384FE0;
    public const int RamEthanol = 0x384FE2;
    public const int RamFrequency = 0x384FE4;
    public const int RamSignalOk = 0x384FE8;

    /// <summary>EGT input periods from the capture unit (stock variables), usable without the patch.</summary>
    public const int RamTccpats = 0x380120;
    public const int RamTccpats2 = 0x380122;

    /// <summary>
    /// The stage 1 routine, 346 bytes. Built from the annotated listing in the flex-fuel test folder
    /// (flexfuel-stage1.asm); the unit tests check these bytes decode back to that listing's key instructions.
    /// </summary>
    public static readonly byte[] Code = Convert.FromHexString(
        "F6F8EEA4ECF4ECF5ECF6EC06EC07EC87F2F4E89CD7008100F2F5507E9AF50D00F6F4EEA4F6F4E8A4" +
        "F2F564BB9AF50200F6F4ECA4F2F422810D0CF6F4F0A4F6F4ECA4F2F566BB9AF50200F6F4E8A4F2F4" +
        "208146F464008D60D7008100F2F5407EF6F50CFED7008100F2F5427EF6F50EFE7B444D52F2F50EFE" +
        "D7003800F6F5E44FD700810042F5447E8D47D700810042F5467EED42D7008100F2F64A7ED7008100" +
        "22F6487EFD39D700810022F5487E9D01E005E6F410271B547B665D03E6F510270D07F2F50EFE46F5" +
        "1027FD02E6F51027D7003800F6F5E04FE014D7003800F6F4E84FD7003800F2F4E64F46F45AA53D08" +
        "D7003800F2F6E24F2056BC3500650D01F065D7003800F6F6E24FE6F45AA5D7003800F6F4E64F0D1A" +
        "E004D7003800F6F4E84FD7003800F2F4E64F46F45AA52D0ED7008100F2F64C7ED7003800F6F6E24F" +
        "E6F45AA5D7003800F6F4E64FFC87FC07FC06FCF6FCF5FCF4DB00");

    // ---- Settings block (16-bit little-endian words at 0x17E40) ----

    /// <summary>+0/+2: 80,000,000 = 256 x 1 s / 3.2 us, high word first. Fixed by the ECU hardware.</summary>
    private const uint TickConstant = 80_000_000;

    public const string MinFrequencyName = "FLEX_FMIN";
    public const string MaxFrequencyName = "FLEX_FMAX";
    public const string E0FrequencyName = "FLEX_F0";
    public const string E100FrequencyName = "FLEX_F100";
    public const string FallbackName = "FLEX_ETHFB";
    public const string InputBankName = "FLEX_BANK";

    public static IReadOnlyList<string> SettingNames { get; } =
        [InputBankName, E0FrequencyName, E100FrequencyName, MinFrequencyName, MaxFrequencyName, FallbackName];

    /// <summary>+14: marks the block as this patch's settings (version 1).</summary>
    private const ushort SettingsMarker = 0xF101;

    /// <summary>
    /// Sensor defaults: the common GM/Continental sensor reads 50 Hz at E0 and 150 Hz at E100. Signals below 40 Hz or
    /// above 160 Hz count as faulty. Fallback 0% until you set it. These describe the sensor, not a tune.
    /// </summary>
    public static byte[] DefaultSettings()
    {
        var s = new byte[SettingsLength];
        PutWord(s, 0, (ushort)(TickConstant >> 16));
        PutWord(s, 2, (ushort)(TickConstant & 0xFFFF));
        PutWord(s, 4, 40 * 256);
        PutWord(s, 6, 160 * 256);
        PutWord(s, 8, 50 * 256);
        PutWord(s, 10, 150 * 256);
        PutWord(s, 12, 0);
        PutWord(s, 14, SettingsMarker);
        PutWord(s, 16, 0);
        for (var i = 18; i < SettingsLength; i++)
        {
            s[i] = 0xFF;
        }
        return s;
    }

    private static void PutWord(byte[] b, int at, ushort v)
    {
        b[at] = (byte)v;
        b[at + 1] = (byte)(v >> 8);
    }

    public const string CdatsName = "CDATS";

    public static IReadOnlyList<(int Offset, int Length)> Regions { get; } =
    [
        (CodeAddress, Code.Length),
        (HookAddress, 4),
        (SettingsAddress, SettingsLength),
    ];

    public static bool IsInstalled(RomImage image)
    {
        var bytes = image.Bytes;
        return bytes.Length == RomImage.Me71FlashSize
            && bytes.Slice(HookAddress, 4).SequenceEqual(HookCall)
            && bytes.Slice(CodeAddress, Code.Length).SequenceEqual(Code)
            && bytes[SettingsAddress + 14] == (SettingsMarker & 0xFF)
            && bytes[SettingsAddress + 15] == (byte)(SettingsMarker >> 8);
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
            return "The flex fuel patch is already installed.";
        }
        if (!bytes.Slice(HookAddress, 4).SequenceEqual(StockHook)
            || Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes.Slice(RoutineStart, RoutineLength))) != StockRoutineSha256)
        {
            return "The EGT routine at 0x5C0DA doesn't match a stock 8D0907551M (software 0001 or 0002), so the patch's addresses can't be trusted for this file.";
        }
        if (bytes.Slice(CodeAddress, CodeSpace).ToArray().Any(b => b != 0xFF))
        {
            return "The space at 0x8EC00 isn't empty (another patch may be using it).";
        }
        if (bytes.Slice(SettingsAddress, SettingsLength).ToArray().Any(b => b != 0xFF))
        {
            return "The settings space at 0x17E40-0x17E5F isn't empty.";
        }
        if (!definition.FindAll(CdatsName).Any(t => t.IsSupported))
        {
            return "The definition has no CDATS (EGT sensor diagnosis), which the patch turns off.";
        }
        return null;
    }

    /// <summary>Writes the code, the call to it, default settings, and CDATS = 0.</summary>
    public static void Install(XdfDefinition definition, RomImage image)
    {
        var problem = CheckCanInstall(definition, image);
        if (problem is not null)
        {
            throw new InvalidOperationException(problem);
        }
        image.WriteBytes(CodeAddress, Code);
        image.WriteBytes(SettingsAddress, DefaultSettings());
        image.WriteBytes(HookAddress, HookCall);
        var cdats = definition.FindAll(CdatsName).First(t => t.IsSupported);
        MapValues.WriteCell(image, cdats, 0, 0, 0);
    }

    // ---- Editable settings as definition entries ----

    public const string Category = "Flex fuel";

    /// <summary>
    /// The settings as definition entries, so they show and edit like any other map. They're added to every
    /// definition the app opens; the app only offers them once the patch is in the file.
    /// </summary>
    public static IReadOnlyList<XdfTable> SettingTables(int baseOffset = 0) =>
    [
        Word(E0FrequencyName, "Flex: sensor frequency at E0 (pure gasoline)", 8, "X/256", "Hz", 1, baseOffset),
        Word(E100FrequencyName, "Flex: sensor frequency at E100 (pure ethanol)", 10, "X/256", "Hz", 1, baseOffset),
        Word(MinFrequencyName, "Flex: lowest valid sensor frequency; below this the signal counts as faulty", 4, "X/256", "Hz", 1, baseOffset),
        Word(MaxFrequencyName, "Flex: highest valid sensor frequency; above this the signal counts as faulty", 6, "X/256", "Hz", 1, baseOffset),
        Word(InputBankName, "Flex: which EGT input the ethanol sensor is wired to (1 = bank 1, 2 = bank 2)", 16, "X+1", "bank", 0, baseOffset),
        Word(FallbackName, "Flex: ethanol % used when the sensor has given no good reading since the engine was switched on", 12, "X/100", "%", 0, baseOffset),
    ];

    private static XdfTable Word(string title, string description, int offset, string math, string units, int decimals, int baseOffset) =>
        new(title, description, [Category], IsConstant: true, XAxis: null, YAxis: null,
            new EmbeddedData(SettingsAddress + offset, 16, Signed: false, LsbFirst: true, ColumnMajor: false, 1, 1),
            Expression.Parse(math), units, decimals, UnsupportedReason: null);

    /// <summary>The definition plus the flex fuel settings entries (unless it already has entries with those names).</summary>
    public static XdfDefinition WithSettingTables(XdfDefinition definition)
    {
        var extra = SettingTables().Where(t => definition.FindAll(t.Title).Count == 0).ToList();
        return extra.Count == 0 ? definition : definition with { Tables = [.. definition.Tables, .. extra] };
    }

    // ---- Logging ----

    /// <summary>
    /// ME7Logger [Measurements] lines for the patch's values (paste into the .ecu file made by ME7Info).
    /// tccpats_w / tccpats2_w work on any 0001/0002 file, with or without the patch: Hz = 312500 / value.
    /// </summary>
    public static IReadOnlyList<string> LoggerLines { get; } =
    [
        "flexeth_w                , {EthanolContent}                  , 0x384FE2,  2,  0x0000, {%}       , 0, 0,         0.01,      0, {flex fuel: ethanol content, filtered}",
        "flexethr_w               , {EthanolContentRaw}               , 0x384FE0,  2,  0x0000, {%}       , 0, 0,         0.01,      0, {flex fuel: ethanol content, unfiltered}",
        "flexhz_w                 , {FlexSensorFrequency}             , 0x384FE4,  2,  0x0000, {Hz}      , 0, 0,   0.00390625,      0, {flex fuel: sensor frequency}",
        "flexok_w                 , {FlexSignalOk}                    , 0x384FE8,  2,  0x0000, {-}       , 0, 0,            1,      0, {flex fuel: 1 = signal in range, 0 = fault}",
        "tccpats_w                , {EgtBank1Period}                  , 0x380120,  2,  0x0000, {ticks}   , 0, 0,            1,      0, {EGT bank 1 input period, 3.2 us ticks (Hz = 312500 / value)}",
        "tccpats2_w               , {EgtBank2Period}                  , 0x380122,  2,  0x0000, {ticks}   , 0, 0,            1,      0, {EGT bank 2 input period, 3.2 us ticks (Hz = 312500 / value)}",
    ];

    public static IReadOnlyList<string> LoggerVariableNames { get; } = ["flexeth_w", "flexethr_w", "flexhz_w", "flexok_w", "tccpats_w", "tccpats2_w"];

    /// <summary>
    /// Adds <see cref="LoggerLines"/> to an ME7Logger .ecu file under [Measurements], skipping names already there.
    /// Returns the new file lines and how many were added.
    /// </summary>
    public static (IReadOnlyList<string> Lines, int Added) AddLoggerLines(IReadOnlyList<string> ecuFile)
    {
        var lines = ecuFile.ToList();
        var section = lines.FindIndex(l => l.Trim().Equals("[Measurements]", StringComparison.OrdinalIgnoreCase));
        if (section < 0)
        {
            throw new InvalidDataException("This file has no [Measurements] section. Pick the .ecu file ME7Info made for your ECU.");
        }
        var end = lines.FindIndex(section + 1, l => l.TrimStart().StartsWith('['));
        if (end < 0)
        {
            end = lines.Count;
        }
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = section + 1; i < end; i++)
        {
            var name = lines[i].TrimStart().TrimStart(';').Split(',')[0].Trim();
            if (name.Length > 0)
            {
                existing.Add(name);
            }
        }
        var toAdd = LoggerLines.Where(l => !existing.Contains(l.Split(',')[0].Trim())).ToList();
        if (toAdd.Count > 0)
        {
            lines.InsertRange(end, [";Flex fuel (ME7 Workshop)", .. toAdd]);
        }
        return (lines, toAdd.Count);
    }

    /// <summary>Ethanol % the patch would work out for a given sensor frequency with the default settings (for checks and docs).</summary>
    public static double EthanolPercentFor(double hz, double e0Hz = 50, double e100Hz = 150) =>
        Math.Clamp((hz - e0Hz) / (e100Hz - e0Hz) * 100, 0, 100);
}
