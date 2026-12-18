using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Me71Tuner.Core.Tuning;

/// <summary>
/// A named set of edits (for example "91 octane" or "E85") stored apart from the ECU file, so several tunes
/// can be kept for the same car and re-applied to the stock file. Values are stored as raw ECU numbers so
/// loading a profile gives back exactly what was saved.
/// </summary>
public sealed class TuneProfile
{
    public int FormatVersion { get; set; } = 2;

    public string Name { get; set; } = "";

    public string Notes { get; set; } = "";

    public DateTimeOffset SavedAt { get; set; }

    /// <summary>The definition title, e.g. "8D0907551M-0002". Profiles only load onto the same software.</summary>
    public string Definition { get; set; } = "";

    /// <summary>SHA-256 of the stock file the profile was made against, for a warning if it differs.</summary>
    public string StockSha256 { get; set; } = "";

    public bool LaunchPatch { get; set; }

    /// <summary>Whether the 16-bit ignition load axis patch (load above 191%) is part of this tune.</summary>
    public bool LoadAxisPatch { get; set; }

    /// <summary>The MAP sensor the tune is for. 3 and 4 bar mean the 5120 patch is part of the tune.</summary>
    public MapSensor MapSensor { get; set; } = MapSensor.Stock;

    /// <summary>Changed maps only: name -> rows of raw values.</summary>
    public Dictionary<string, long[][]> Maps { get; set; } = [];

    /// <summary>Changed stored axes: "0x1A2B" address -> raw values.</summary>
    public Dictionary<string, long[]> Axes { get; set; } = [];

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    public static TuneProfile Capture(TuneSession session, string name, string notes = "")
    {
        var profile = new TuneProfile
        {
            Name = name,
            Notes = notes,
            SavedAt = DateTimeOffset.Now,
            Definition = session.Definition.Title,
            StockSha256 = Sha256(session.Stock),
            LaunchPatch = session.AlNlsAddedThisSession,
            LoadAxisPatch = session.LoadAxisAddedThisSession,
            MapSensor = session.MapSensor,
        };
        foreach (var (map, _) in session.Changes())
        {
            session.TryGetTable(map, out var table);
            profile.Maps[map] = Enumerable.Range(0, table.Rows)
                .Select(r => Enumerable.Range(0, table.Columns).Select(c => session.Working.ReadRaw(table.Data, r, c)).ToArray())
                .ToArray();
        }
        foreach (var axis in session.ChangedAxes())
        {
            profile.Axes[$"0x{axis.Address:X}"] = Enumerable.Range(0, axis.Columns).Select(i => session.Working.ReadRaw(axis, 0, i)).ToArray();
        }
        return profile;
    }

    /// <summary>
    /// Resets the working copy to stock, then applies this profile. Returns warnings (nothing is applied if
    /// an error is thrown).
    /// </summary>
    public IReadOnlyList<string> ApplyTo(TuneSession session)
    {
        if (!string.Equals(Definition, session.Definition.Title, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"This profile was made for {Definition}, but the open file uses {session.Definition.Title}.");
        }
        var warnings = new List<string>();
        if (!string.Equals(StockSha256, Sha256(session.Stock), StringComparison.OrdinalIgnoreCase))
        {
            warnings.Add("The open stock file isn't byte-for-byte the one this profile was made from. Values still load by map, but double-check them.");
        }

        // Check everything before changing anything.
        foreach (var (name, rows) in Maps)
        {
            var map = session.Get(name);
            var needsPatch = (map.Map.RequiredPatch == PatchKind.AlNls && LaunchPatch)
                || (map.Map.RequiredPatch == PatchKind.LoadAxis16Bit && LoadAxisPatch);
            if (!map.IsAvailable && !needsPatch)
            {
                throw new InvalidOperationException($"{name} can't be loaded: {map.Problem}");
            }
            if (map.Table is { } table && (rows.Length != table.Rows || rows.Any(r => r.Length != table.Columns)))
            {
                throw new InvalidOperationException($"{name} in the profile has a different size than in this definition.");
            }
        }

        if (LaunchPatch && !session.AlNlsInstalled && session.AlNlsInstallProblem is { } launchProblem)
        {
            throw new InvalidOperationException("The profile uses 2-step / no-lift shift, but it can't be added to this file: " + launchProblem);
        }
        if (LoadAxisPatch && !session.LoadAxisInstalled && session.LoadAxisInstallProblem is { } axisProblem)
        {
            throw new InvalidOperationException("The profile uses the 16-bit load axis, but it can't be added to this file: " + axisProblem);
        }
        if (MapSensor != MapSensor.Stock && !session.Pressure5120Installed && session.Pressure5120InstallProblem is { } pressureProblem)
        {
            throw new InvalidOperationException("The profile is for a 3 or 4 bar MAP sensor, but the 5120 patch can't be added to this file: " + pressureProblem);
        }

        foreach (var map in session.Maps.Where(m => m.IsAvailable))
        {
            session.RevertToStock(map.Map.Name);
        }
        foreach (var axis in session.ChangedAxes())
        {
            session.RevertAxis(axis);
        }
        if (session.AlNlsAddedThisSession)
        {
            session.RemoveAlNls();
        }
        if (session.LoadAxisAddedThisSession)
        {
            session.RemoveLoadAxis();
        }
        session.SetMapSensor(MapSensor.Stock);

        if (LaunchPatch && !session.AlNlsInstalled)
        {
            session.InstallAlNls();
        }
        if (LoadAxisPatch && !session.LoadAxisInstalled)
        {
            session.InstallLoadAxis();
        }
        session.SetMapSensor(MapSensor);

        var axesByAddress = session.Maps.Where(m => m.IsAvailable)
            .SelectMany(m => new[] { m.Table!.XAxis?.Data, m.Table.YAxis?.Data })
            .OfType<Me71Tuner.Core.Xdf.EmbeddedData>()
            .GroupBy(a => $"0x{a.Address:X}")
            .ToDictionary(g => g.Key, g => g.First());
        foreach (var (address, raw) in Axes)
        {
            if (!axesByAddress.TryGetValue(address, out var axis) || axis.Columns != raw.Length)
            {
                warnings.Add($"The axis at {address} isn't in this definition, so it was skipped.");
                continue;
            }
            for (var i = 0; i < raw.Length; i++)
            {
                session.Working.WriteRaw(axis, 0, i, raw[i]);
            }
        }

        foreach (var (name, rows) in Maps)
        {
            session.TryGetTable(name, out var table);
            for (var r = 0; r < rows.Length; r++)
            {
                for (var c = 0; c < rows[r].Length; c++)
                {
                    session.Working.WriteRaw(table.Data, r, c, rows[r][c]);
                }
            }
        }
        return warnings;
    }

    /// <summary>Maps whose values differ between this profile and the session's working copy, with cell counts.</summary>
    public IReadOnlyList<(string Map, int DifferentCells)> CompareWith(TuneSession session)
    {
        var result = new List<(string, int)>();
        foreach (var map in session.Maps.Where(m => m.IsAvailable))
        {
            var table = map.Table!;
            Maps.TryGetValue(map.Map.Name, out var rows);
            var differences = 0;
            for (var r = 0; r < table.Rows; r++)
            {
                for (var c = 0; c < table.Columns; c++)
                {
                    var profileRaw = rows?[r][c] ?? session.Baseline.ReadRaw(table.Data, r, c);
                    if (profileRaw != session.Working.ReadRaw(table.Data, r, c))
                    {
                        differences++;
                    }
                }
            }
            if (differences > 0)
            {
                result.Add((map.Map.Name, differences));
            }
        }
        return result;
    }

    public void Save(string path) => File.WriteAllText(path, JsonSerializer.Serialize(this, JsonOptions));

    public static TuneProfile Load(string path) =>
        JsonSerializer.Deserialize<TuneProfile>(File.ReadAllText(path), JsonOptions)
        ?? throw new InvalidDataException("Empty profile file.");

    private static string Sha256(Rom.RomImage image) => Convert.ToHexString(SHA256.HashData(image.Bytes));
}

/// <summary>Injector arithmetic from the S4wiki tuning guide. It only does the maths you ask for.</summary>
public static class InjectorMath
{
    /// <summary>2.671 l / 6 cylinders x 74, per S4wiki: KRKTE [ms/%] = 32.9 / (flow in cc/min at your fuel pressure).</summary>
    public const double Krkte27TConstant = 74 * (2.671 / 6);

    /// <summary>Stoichiometric air/fuel ratio of pump gasoline.</summary>
    public const double GasolineStoich = 14.7;

    /// <summary>Typical stoichiometric AFR of E85 (about 85% ethanol). Real pump E85 varies with season and region
    /// (roughly 9 to 11 for 51-83% ethanol), so the calculator lets you change it.</summary>
    public const double E85Stoich = 9.8;

    /// <summary>Stoichiometric AFR of pure ethanol.</summary>
    public const double EthanolStoich = 9.0;

    private const double EthanolDensity = 0.789;
    private const double GasolineDensity = 0.745;

    /// <summary>Stoichiometric AFR of a gasoline/ethanol blend from its ethanol content in % by volume (what pump labels
    /// and ethanol test kits give). The volume share is turned into a mass share with typical densities (ethanol 0.789,
    /// gasoline 0.745 kg/l), then the two stoich values are mixed by mass: E85 gives about 9.8, E10 about 14.1.</summary>
    public static double BlendStoich(double ethanolPercent)
    {
        if (ethanolPercent is < 0 or > 100)
        {
            throw new ArgumentOutOfRangeException(nameof(ethanolPercent), "Ethanol content must be 0 to 100%.");
        }
        var v = ethanolPercent / 100;
        var massShare = v * EthanolDensity / ((v * EthanolDensity) + ((1 - v) * GasolineDensity));
        return (massShare * EthanolStoich) + ((1 - massShare) * GasolineStoich);
    }

    /// <summary>How much more fuel mass a fuel needs than gasoline for the same air: gasoline stoich ÷ the fuel's stoich
    /// (14.7 ÷ 9.8 = 1.5 for E85). KRKTE is multiplied by this.</summary>
    public static double FuelFactor(double fuelStoich)
    {
        if (fuelStoich is <= 0 or > GasolineStoich)
        {
            throw new ArgumentOutOfRangeException(nameof(fuelStoich), $"Stoichiometric AFR must be above 0 and at most {GasolineStoich}.");
        }
        return GasolineStoich / fuelStoich;
    }

    /// <summary>Injector flow at a different pressure: scales with the square root of the pressure ratio.</summary>
    public static double FlowAtPressure(double ratedCcMin, double ratedBar, double actualBar) =>
        ratedCcMin * Math.Sqrt(actualBar / ratedBar);

    /// <summary>KRKTE for the 2.7T, times an optional multiplier you choose (1.0 = the formula as-is).</summary>
    public static double Krkte(double ratedCcMin, double ratedBar, double actualBar, double multiplier = 1.0, double fuelFactor = 1.0)
    {
        if (fuelFactor <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(fuelFactor), "Fuel factor must be positive.");
        }
        if (ratedCcMin <= 0 || ratedBar <= 0 || actualBar <= 0 || multiplier <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(ratedCcMin), "Flow, pressures and multiplier must all be positive.");
        }
        return Krkte27TConstant / FlowAtPressure(ratedCcMin, ratedBar, actualBar) * multiplier * fuelFactor;
    }
}
