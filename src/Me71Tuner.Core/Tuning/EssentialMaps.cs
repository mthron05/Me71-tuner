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
}

/// <summary>One map the app shows. Everything else in the definition stays hidden.</summary>
public sealed record EssentialMap(string Name, MapGroup Group, string Purpose, string ChangeWhen);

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
        new("KFDLULS", MapGroup.BoostControl, "Overboost delta before the P1555 cut", "Higher boost causes overboost cuts"),
        new("KFLDRXO", MapGroup.BoostControl, "Load allowed during overboost", "Higher boost causes overboost cuts"),
        new("LDORXN", MapGroup.BoostControl, "Maximum load after an overboost fault", "Higher boost causes overboost cuts"),

        new("KRKTE", MapGroup.Fueling, "Injector constant (fuel mass to injection time)", "Bigger injectors"),
        new("TVUB", MapGroup.Fueling, "Injector dead time by battery voltage", "Bigger injectors"),
        new("TEMIN", MapGroup.Fueling, "Minimum injector on-time", "Bigger injectors"),
        new("FKVA", MapGroup.Fueling, "Fuel-consumption display factor", "Injectors past 776 cc"),
        new("MLHFM", MapGroup.Fueling, "MAF voltage to airflow curve", "Bigger MAF housing"),
        new("KFMLDMX", MapGroup.Fueling, "MAF 'airflow too high' diagnosis threshold", "Bigger MAF housing"),
        new("MLMAX", MapGroup.Fueling, "Maximum airflow used for load", "Bigger MAF housing"),
        new("LAMFA", MapGroup.Fueling, "Driver-requested lambda", "Richer or leaner full-throttle mixture"),
        new("KFLBTS_0_A", MapGroup.Fueling, "Lambda for exhaust-temp protection (KFLBTS)", "Setting a safe full-load mixture"),
        new("DLBTS", MapGroup.Fueling, "Delta lambda for exhaust-temp protection", "Setting a safe full-load mixture"),

        new("KFZW", MapGroup.Timing, "Base ignition timing", "Fuel octane or power"),
        new("KFZW2", MapGroup.Timing, "Base ignition timing, second cam state", "Fuel octane or power"),
        new("KFZWOP", MapGroup.Timing, "Optimal timing for the torque model", "Kept in step with KFZW"),
        new("KFZWOP2", MapGroup.Timing, "Optimal timing for the torque model, second cam state", "Kept in step with KFZW2"),
        new("KFZWWLNM", MapGroup.Timing, "Intake-temp timing correction", "Hot intake temps"),

        new("NMAX", MapGroup.Limiters, "Rev limit", "Raising the rev limit"),
        new("NMAXF", MapGroup.Limiters, "Over-rev fault threshold (keep 300+ above NMAX)", "Raising the rev limit"),
        new("VMAXNB", MapGroup.Limiters, "Speed limiter", "Removing the speed limit"),

        new("DSLGRAD", MapGroup.SensorScaling, "MAP sensor slope", "A higher-range MAP sensor"),
        new("DSLOFS", MapGroup.SensorScaling, "MAP sensor offset", "A higher-range MAP sensor"),
    ];

    /// <summary>
    /// Categories used by the S4wiki definitions for optional code patches (e.g. "5120 - Scalar changes").
    /// Their entries describe the same addresses after a patch, so they're wrong for an unpatched file.
    /// </summary>
    private static readonly string[] PatchCategorySuffixes =
        [" - Code patches", " - Map changes", " - Axis changes", " - Scalar changes"];

    public static IReadOnlyList<ResolvedMap> Resolve(XdfDefinition definition) =>
        All.Select(m => Resolve(definition, m)).ToList();

    public static ResolvedMap Resolve(XdfDefinition definition, EssentialMap map)
    {
        var candidates = definition.FindAll(map.Name)
            .Where(t => !t.Categories.Any(c => PatchCategorySuffixes.Any(s => c.EndsWith(s, StringComparison.Ordinal))))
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

    public static string DisplayName(MapGroup group) => group switch
    {
        MapGroup.LoadAndBoostRequest => "Load and boost request",
        MapGroup.BoostControl => "Boost control",
        MapGroup.Fueling => "Fueling",
        MapGroup.Timing => "Timing",
        MapGroup.Limiters => "Limiters",
        MapGroup.SensorScaling => "Sensor scaling",
        _ => group.ToString(),
    };
}
