using Me71Tuner.Core.Xdf;

namespace Me71Tuner.Core.Tuning;

public enum MapGroup
{
    LoadAndBoostRequest,
    BoostControl,
    Fueling,
    Timing,
    Limiters,
    SensorScaling,
    ThrottleBody,
    LaunchAndShift,
    FlexFuel,
    Deletes,
    ColdStart,
    IdleAndTorque,
    Cams,
    Diagnostics,

    /// <summary>Definition entries that fit no other group.</summary>
    AllMaps,
}

/// <summary>Code patches the app can add. Some maps only exist once their patch is in the file.</summary>
public enum PatchKind
{
    None,

    /// <summary>Launch control / no-lift shift.</summary>
    AlNls,

    /// <summary>16-bit KFZW/KFZW2 load axis, for load above 191%.</summary>
    LoadAxis16Bit,

    /// <summary>Flex fuel (ethanol sensor on an EGT input).</summary>
    FlexFuel,
}

/// <summary>
/// One map the app shows. Everything else in the definition stays hidden.
/// <paramref name="XdfTitle"/> is the definition's title when it differs from <paramref name="Name"/>.
/// </summary>
public sealed record EssentialMap(
    string Name, MapGroup Group, string Purpose, string ChangeWhen, PatchKind RequiredPatch = PatchKind.None, string? XdfTitle = null)
{
    /// <summary>Only editable when the launch control / no-lift-shift code patch is already in the file.</summary>
    public bool RequiresAlNlsPatch => RequiredPatch == PatchKind.AlNls;

    public string TitleInDefinition => XdfTitle ?? Name;

    /// <summary>For maps taken straight from the definition (<see cref="MapGroup.AllMaps"/>): the exact entry.</summary>
    public XdfTable? FixedTable { get; init; }

    /// <summary>The definition's category, used to sort <see cref="MapGroup.AllMaps"/> entries.</summary>
    public string? Category { get; init; }

    /// <summary>True for maps outside the app's core tuning list.</summary>
    public bool IsExtra => FixedTable is not null;
}

/// <summary>An essential map matched to a concrete XDF entry, or the reason it couldn't be.</summary>
public sealed record ResolvedMap(EssentialMap Map, XdfTable? Table, string? Problem)
{
    public bool IsAvailable => Table is not null && Problem is null;
}

/// <summary>
/// The short list of maps needed to tune a 2.7T on the 8D0907551M, as laid out in the project plan.
/// Sources: S4wiki tuning guide (https://s4wiki.com/wiki/Tuning).
/// </summary>
public static class EssentialMaps
{
    public static IReadOnlyList<EssentialMap> All { get; } =
    [
        new("LDRXN", MapGroup.LoadAndBoostRequest, "Maximum requested load by rpm", "Every boost change"),
        new("KFLDHBN", MapGroup.LoadAndBoostRequest, "Maximum pressure ratio by rpm and intake temp", "Raising boost past stock"),
        new("KFMIRL", MapGroup.LoadAndBoostRequest, "Torque request to load request (inverse of KFMIOP)", "Load request above the stock axis"),
        new("KFMIOP", MapGroup.LoadAndBoostRequest, "Load to optimal torque (inverse of KFMIRL)", "Kept consistent with KFMIRL"),
        new("KFTARX", MapGroup.LoadAndBoostRequest, "Intake-temp correction of maximum load", "Hot-weather tuning"),

        new("KFLDRL", MapGroup.BoostControl, "Wastegate duty linearization after the PID", "Bigger turbos, or boost oscillates"),
        new("KFLDIMX", MapGroup.BoostControl, "Limit on the boost PID's I term", "Boost under- or overshoots"),
        new("KFVPDKSD", MapGroup.BoostControl, "Base pressure ratio across the throttle (dynamic)", "Different wastegate springs or turbos"),
        new("KFVPDKSE", MapGroup.BoostControl, "Base pressure ratio across the throttle (steady)", "Different wastegate springs or turbos"),
        new("LDRQ0DY", MapGroup.BoostControl, "Boost PID P gain (dynamic) by rpm", "Boost oscillates or responds slowly"),
        new("LDRQ1DY", MapGroup.BoostControl, "Boost PID I gain (dynamic) by rpm", "Boost settles slowly or overshoots"),
        new("KFLDRQ2", MapGroup.BoostControl, "Boost PID D gain by control error and rpm", "Overshoot when boost comes on"),
        new("LDRQ0S", MapGroup.BoostControl, "Boost PID P gain (steady)", "Boost hunts once on target"),
        new("LDRQ1ST", MapGroup.BoostControl, "Boost PID I gain (steady) by rpm", "Boost hunts once on target"),
        new("UMDYLDR", MapGroup.BoostControl, "Control error where the PID switches from dynamic to steady gains", "Tuning PID behavior near target"),
        new("KFDLULS", MapGroup.BoostControl, "Overboost delta before the P1555 cut", "Higher boost causes overboost cuts"),
        new("KFLDRXO", MapGroup.BoostControl, "Load allowed during overboost", "Higher boost causes overboost cuts"),
        new("LDORXN", MapGroup.BoostControl, "Maximum load after an overboost fault", "Higher boost causes overboost cuts"),

        new("KRKTE", MapGroup.Fueling, "Injector constant (fuel mass to injection time)", "Bigger injectors"),
        new("TVUB", MapGroup.Fueling, "Injector dead time by battery voltage", "Bigger injectors"),
        new("TEMIN", MapGroup.Fueling, "Minimum injector on-time", "Bigger injectors"),
        new("FKVA", MapGroup.Fueling, "Fuel-consumption display factor", "Injectors past 776 cc"),
        new("MLHFM", MapGroup.Fueling, "MAF voltage to airflow curve", "Bigger MAF housing"),
        new("MLOFS", MapGroup.Fueling, "Airflow offset subtracted from MLHFM (S4wiki: Bosch MAF 200, Hitachi 0)", "Changing MAF sensor type"),
        new("KFMLDMX", MapGroup.Fueling, "MAF 'airflow too high' diagnosis threshold", "Bigger MAF housing"),
        new("MLMAX", MapGroup.Fueling, "Maximum airflow used for load", "Bigger MAF housing"),
        new("LAMFA", MapGroup.Fueling, "Driver-requested lambda", "Richer or leaner full-throttle mixture"),
        new("KFLBTS_0_A", MapGroup.Fueling, "Lambda for exhaust-temp protection (KFLBTS)", "Setting a safe full-load mixture"),
        new("DLBTS", MapGroup.Fueling, "Delta lambda for exhaust-temp protection", "Setting a safe full-load mixture"),

        new("KFZW", MapGroup.Timing, "Base ignition timing", "Fuel octane or power"),
        new("KFZW2", MapGroup.Timing, "Base ignition timing, second cam state", "Fuel octane or power"),
        new("KFZWOP", MapGroup.Timing, "Optimal timing for the torque model", "Kept in step with KFZW"),
        new("KFZWOP2", MapGroup.Timing, "Optimal timing for the torque model, second cam state", "Kept in step with KFZW2"),
        new(LoadAxisPatch.AxisMapName, MapGroup.Timing, "Load points (%) of KFZW and KFZW2 once the 16-bit axis is installed", "Load above 191%",
            PatchKind.LoadAxis16Bit, LoadAxisPatch.AxisXdfTitle),
        new("KFZWWLNM", MapGroup.Timing, "Intake-temp timing correction", "Hot intake temps"),

        new("NMAX", MapGroup.Limiters, "Rev limit", "Raising the rev limit"),
        new("NMAXF", MapGroup.Limiters, "Over-rev fault threshold (keep 300+ above NMAX)", "Raising the rev limit"),
        new("VMAXNB", MapGroup.Limiters, "Speed limiter", "Removing the speed limit"),

        new("DSLGRAD", MapGroup.SensorScaling, "MAP sensor slope", "A higher-range MAP sensor"),
        new("DSLOFS", MapGroup.SensorScaling, "MAP sensor offset", "A higher-range MAP sensor"),

        new("KFMSNWDK", MapGroup.ThrottleBody, "Airflow through the throttle by angle and rpm", "A different throttle body (use the resize tool)"),
        new("KFWDKMSN", MapGroup.ThrottleBody, "Throttle angle for a desired airflow (inverse of KFMSNWDK)", "A different throttle body (use the resize tool)"),
        new("WDKUGDN", MapGroup.ThrottleBody, "Angle past which the throttle stops restricting flow", "A different throttle body (use the resize tool)"),
        new("KFWDKSMX", MapGroup.ThrottleBody, "Maximum desired throttle angle by rpm", "Throttle won't open fully after a swap"),
        new("KFWDKPP", MapGroup.ThrottleBody, "Fallback throttle angle from load (limp mode)", "Rarely; only for limp-mode behavior"),
        new("WDKPMXN", MapGroup.ThrottleBody, "Maximum throttle angle for the load plausibility check", "EPC or plausibility faults after a swap"),

        new("CDATS", MapGroup.Deletes, "EGT sensor diagnosis on/off (1 = on, 0 = off)", "EGT sensors removed (use Deletes in the Setup panel)"),
        new("CDATR", MapGroup.Deletes, "EGT regulation diagnosis on/off (1 = on, 0 = off)", "EGT sensors removed (use Deletes in the Setup panel)"),
        new("CATR", MapGroup.Deletes, "EGT closed-loop regulation configuration byte", "EGT sensors removed (use Deletes in the Setup panel)"),
        new("ESKONF", MapGroup.Deletes, "Output stage diagnosis: 2 bits per valve/relay; 00 = full diagnosis, 11 = diagnosis off", "A valve such as N249 removed (use Deletes in the Setup panel)"),

        new("LaunchRPM", MapGroup.LaunchAndShift, "2-step: rpm held while the clutch is down and the car is stopped", "Setting launch rpm", PatchKind.AlNls),
        new("SpeedThreshold", MapGroup.LaunchAndShift, "2-step only works below this road speed", "Setting launch rpm", PatchKind.AlNls),
        new("RPMThreshold", MapGroup.LaunchAndShift, "No-lift shift only works above this rpm", "Setting no-lift shift", PatchKind.AlNls),
        new("AccPedalThreshold", MapGroup.LaunchAndShift, "No-lift shift needs at least this much pedal", "Setting no-lift shift", PatchKind.AlNls),
        new("IgnitionCutDuration", MapGroup.LaunchAndShift, "How long spark is cut during a no-lift shift", "Setting no-lift shift", PatchKind.AlNls),

        new(FlexFuelPatch.InputBankName, MapGroup.FlexFuel, "Which EGT sensor input the ethanol sensor is wired to: 1 = bank 1, 2 = bank 2. That bank's exhaust temperature then comes from the ECU's model", "Wiring the sensor to the other EGT input", PatchKind.FlexFuel),
        new(FlexFuelPatch.E0FrequencyName, MapGroup.FlexFuel, "Ethanol sensor frequency at E0 (pure gasoline); 50 Hz on the common GM/Continental sensor", "Your sensor's data sheet says otherwise", PatchKind.FlexFuel),
        new(FlexFuelPatch.E100FrequencyName, MapGroup.FlexFuel, "Ethanol sensor frequency at E100 (pure ethanol); 150 Hz on the common GM/Continental sensor", "Your sensor's data sheet says otherwise", PatchKind.FlexFuel),
        new(FlexFuelPatch.MinFrequencyName, MapGroup.FlexFuel, "Lowest sensor frequency treated as a good signal; anything lower (or no signal) is a sensor fault", "Faults logged with a working sensor", PatchKind.FlexFuel),
        new(FlexFuelPatch.MaxFrequencyName, MapGroup.FlexFuel, "Highest sensor frequency treated as a good signal; anything higher is a sensor fault", "Faults logged with a working sensor", PatchKind.FlexFuel),
        new(FlexFuelPatch.FallbackName, MapGroup.FlexFuel, "Ethanol % assumed when the sensor hasn't given a good reading since the ECU powered up", "Choosing what the engine should assume without a sensor reading", PatchKind.FlexFuel),
    ];

    /// <summary>
    /// Categories used by the S4wiki definitions for optional code patches (e.g. "5120 - Scalar changes").
    /// Their entries describe the same addresses after a patch, so they're wrong for an unpatched file.
    /// </summary>
    private static readonly string[] PatchCategorySuffixes =
        [" - Code patches", " - Map changes", " - Axis changes", " - Scalar changes"];

    public static IReadOnlyList<ResolvedMap> Resolve(XdfDefinition definition) =>
        All.Select(m => Resolve(definition, m)).ToList();

    /// <summary>
    /// Categories whose entries are never offered as plain maps: code patch bytes (and the pre/post views of patched
    /// entries) and the launch-control settings, which only mean something once the app installs that patch.
    /// </summary>
    private static readonly string[] HiddenCategories = ["AL/NLS", "Hexdump"];

    /// <summary>
    /// Every definition entry that isn't already one of the core maps, as extra maps grouped by XDF category.
    /// Entries pointing at the same data as a core map are left out, so one set of bytes has one place to edit.
    /// Names are the XDF title; repeated titles get " (2)", " (3)" ... in file order.
    /// </summary>
    public static IReadOnlyList<ResolvedMap> Extras(XdfDefinition definition, IReadOnlyList<ResolvedMap> core)
    {
        var used = new HashSet<string>(core.Select(m => m.Map.Name), StringComparer.Ordinal);
        var coreAddresses = new HashSet<int>(
            core.Where(m => m.Table is not null).Select(m => m.Table!.Data.Address));
        var result = new List<ResolvedMap>();
        foreach (var table in definition.Tables)
        {
            if (table.Categories.Any(c => HiddenCategories.Contains(c, StringComparer.Ordinal)
                    || PatchCategorySuffixes.Any(s => c.EndsWith(s, StringComparison.Ordinal)))
                || coreAddresses.Contains(table.Data.Address)
                || string.IsNullOrWhiteSpace(table.Title))
            {
                continue;
            }
            var name = table.Title.Trim();
            for (var n = 2; used.Contains(name); n++)
            {
                name = $"{table.Title.Trim()} ({n})";
            }
            used.Add(name);
            var description = FirstLine(table.Description);
            var category = table.Categories.FirstOrDefault(c => !string.IsNullOrWhiteSpace(c)) ?? "Uncategorized";
            var map = new EssentialMap(name, GroupFor(category, FunctionSheet.Find(table.Title)?.Function, table.Title), description.Length > 0 ? description : "No description in the XDF", "")
            {
                FixedTable = table,
                Category = category,
                XdfTitle = table.Title,
            };
            result.Add(new ResolvedMap(map, table, table.IsSupported ? null : table.UnsupportedReason));
        }
        return result;
    }

    private static string FirstLine(string text)
    {
        var line = text.Replace("\r", "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? "";
        return line.TrimEnd('.');
    }

    public static ResolvedMap Resolve(XdfDefinition definition, EssentialMap map)
    {
        if (map.FixedTable is { } fixedTable)
        {
            return new ResolvedMap(map, fixedTable, fixedTable.IsSupported ? null : fixedTable.UnsupportedReason);
        }

        // Maps that only exist after one of the app's own patches may live in the patch categories.
        var candidates = definition.FindAll(map.TitleInDefinition)
            .Where(t => map.RequiredPatch == PatchKind.LoadAxis16Bit
                || !t.Categories.Any(c => PatchCategorySuffixes.Any(s => c.EndsWith(s, StringComparison.Ordinal))))
            .ToList();

        if (candidates.Count == 0)
        {
            return new ResolvedMap(map, null, "Not in this definition file");
        }

        // When a definition lists the same map twice (e.g. lambda and AFR views of LAMFA), the first
        // entry is the base Bosch view. Later entries must at least point at the same data to be ignored safely.
        var chosen = candidates[0];
        var conflicting = candidates.Skip(1).FirstOrDefault(t => t.Data.Address != chosen.Data.Address);
        if (conflicting is not null)
        {
            return new ResolvedMap(map, null,
                $"Definition has two {map.Name} entries at different addresses (0x{chosen.Data.Address:X} and 0x{conflicting.Data.Address:X})");
        }
        if (!chosen.IsSupported)
        {
            return new ResolvedMap(map, chosen, chosen.UnsupportedReason);
        }
        return new ResolvedMap(map, chosen, null);
    }

    /// <summary>
    /// Which group an XDF entry belongs in: first by its XDF category, then by its Bosch function (from the function
    /// sheets), then by name. Anything left over goes in "Other maps".
    /// </summary>
    public static MapGroup GroupFor(string category, string? function, string title)
    {
        var c = category.ToLowerInvariant();
        var f = (function ?? "").ToUpperInvariant();
        var t = title.ToUpperInvariant();

        // XDF categories (community 8D0907551M XDFs and similar).
        if (c.Contains("diag") || c.Contains("dtc") || c.Contains("misfire") || c.StartsWith("prokon") || c.StartsWith("kdiag")
            || c == "can" || c.Contains("emission") || c.Contains("brake booster") || c.Contains("my maps"))
        {
            return MapGroup.Diagnostics;
        }
        if (c.Contains("rlmax") || c.Contains("pssol") || c.Contains("plsol"))
        {
            return MapGroup.LoadAndBoostRequest;
        }
        if (c.Contains("boost") || c.Contains("ldob"))
        {
            return MapGroup.BoostControl;
        }
        if (c.Contains("start and warm") || c.Contains("warm up") || c.Contains("warm-up"))
        {
            return MapGroup.ColdStart;
        }
        if (c.Contains("knock") || c.Contains("timing") || c.Contains("ignition"))
        {
            return MapGroup.Timing;
        }
        if (c.Contains("fuel") || c.Contains("lambda") || c.Contains("esuka") || c.Contains("exhaust gas temperature") || c.Contains("injection"))
        {
            return MapGroup.Fueling;
        }
        if (c.Contains("speed maximum") || c.Contains("speed limiter") || c.Contains("engine speed (misc)") || c.Contains("rev limit"))
        {
            return MapGroup.Limiters;
        }
        if (c.Contains("idle") || c.Contains("torque") || c.Contains("armd") || c.StartsWith("md") || c.StartsWith("ggcasr")
            || c.Contains("asr") || c.Contains("compressor") || c.StartsWith("kos"))
        {
            return MapGroup.IdleAndTorque;
        }
        if (c.Contains("cam"))
        {
            return MapGroup.Cams;
        }
        if (c.Contains("throttle") || c.Contains("pedal"))
        {
            return MapGroup.ThrottleBody;
        }
        if (c.Contains("maf") || c.StartsWith("gg") || c.Contains("sensor"))
        {
            return MapGroup.SensorScaling;
        }

        // Bosch function names.
        if (f.Length > 0)
        {
            if (f is "ESSTT" or "ESNST" or "ESWL" or "STADAP")
            {
                return MapGroup.ColdStart;
            }
            if (f is "LDRLMX" or "BGSRM" or "BGPLGU" or "LDRPLS")
            {
                return MapGroup.LoadAndBoostRequest;
            }
            if (f.StartsWith("LD") || f is "LDOB" or "GGDSAS")
            {
                return MapGroup.BoostControl;
            }
            if (f.StartsWith("ZW") || f.StartsWith("KR") || f == "ZUESZ")
            {
                return MapGroup.Timing;
            }
            if (f.StartsWith("ES") || f.StartsWith("LAM") || f.StartsWith("RK") || f == "ATR")
            {
                return MapGroup.Fueling;
            }
            if (f.StartsWith("NMAX") || f == "BGVMAX" || f == "DNMAX")
            {
                return MapGroup.Limiters;
            }
            if (f.StartsWith("LLR") || f.StartsWith("MD") || f == "ARMD" || f == "KOS")
            {
                return MapGroup.IdleAndTorque;
            }
            if (f.StartsWith("NW"))
            {
                return MapGroup.Cams;
            }
            if (f.StartsWith("GGPED") || f.StartsWith("BGWDK") || f == "BGWPFGR")
            {
                return MapGroup.ThrottleBody;
            }
            if (f.StartsWith("GG"))
            {
                return MapGroup.SensorScaling;
            }
            if (f.StartsWith('D') || f.StartsWith("PROKON"))
            {
                return MapGroup.Diagnostics;
            }
        }

        // Names, as a last resort.
        if (t.StartsWith("KFZW") || t.StartsWith("KR"))
        {
            return MapGroup.Timing;
        }
        if (t.StartsWith("KFLDR") || t.StartsWith("LDR") || t.StartsWith("KFLDI"))
        {
            return MapGroup.BoostControl;
        }
        if (t.StartsWith("NMAX"))
        {
            return MapGroup.Limiters;
        }
        if (t.StartsWith("CD") || t.StartsWith("CLA") || t.StartsWith("CW"))
        {
            return MapGroup.Diagnostics;
        }
        return MapGroup.AllMaps;
    }

    public static string DisplayName(MapGroup group) => group switch
    {
        MapGroup.LoadAndBoostRequest => "Load and boost request",
        MapGroup.BoostControl => "Boost control",
        MapGroup.Fueling => "Fueling",
        MapGroup.Timing => "Timing",
        MapGroup.Limiters => "Limiters",
        MapGroup.SensorScaling => "Sensor scaling",
        MapGroup.ThrottleBody => "Throttle and pedal",
        MapGroup.LaunchAndShift => "Launch and no-lift shift",
        MapGroup.FlexFuel => "Flex fuel",
        MapGroup.Deletes => "Sensor and valve deletes",
        MapGroup.ColdStart => "Cold start and warm-up",
        MapGroup.IdleAndTorque => "Idle, torque and drivability",
        MapGroup.Cams => "Cam timing",
        MapGroup.Diagnostics => "Diagnostics and configuration",
        MapGroup.AllMaps => "Other maps",
        _ => group.ToString(),
    };
}
