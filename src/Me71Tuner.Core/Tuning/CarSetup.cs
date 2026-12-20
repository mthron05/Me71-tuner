using System.Text.Json;
using System.Text.Json.Serialization;

namespace Me71Tuner.Core.Tuning;

/// <summary>
/// A car's modifications, entered by the user on the Car setup page, saved as its own file so it can be applied to
/// any 8D0907551M file. Every value is optional: null or false leaves that part of the file alone. The app never
/// fills in hardware values; each one comes from the user.
/// </summary>
public sealed class CarSetup
{
    public int FormatVersion { get; set; } = 1;

    public string Name { get; set; } = "";

    // Injectors -> KRKTE.
    public double? InjectorFlowCcMin { get; set; }

    public double? InjectorRatedBar { get; set; }

    public double? FuelPressureBar { get; set; }

    public double InjectorMultiplier { get; set; } = 1.0;

    /// <summary>Running an ethanol blend: KRKTE is scaled by gasoline stoich ÷ the blend's stoich.</summary>
    public bool E85 { get; set; }

    /// <summary>Ethanol content of the fuel in % by volume; null means 85.</summary>
    public double? EthanolPercent { get; set; }

    // MAF.
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public MafSensorType? MafSensor { get; set; }

    /// <summary>MLOFS in kg/h for the chosen sensor; null uses S4wiki's typical value for the type.</summary>
    public double? MafOffset { get; set; }

    public double? MafOldDiameterMm { get; set; }

    public double? MafNewDiameterMm { get; set; }

    // MAP sensor.
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public MapSensor? MapSensor { get; set; }

    public double? Dslgrad { get; set; }

    public double? Dslofs { get; set; }

    // Throttle body.
    public double? ThrottleStockMm { get; set; }

    public double? ThrottleNewMm { get; set; }

    // Patches, deletes and switches.
    public bool LoadAxis16Bit { get; set; }

    public bool EgtSensorsRemoved { get; set; }

    public bool N249Removed { get; set; }

    public bool MsrOff { get; set; }

    public bool AsrOff { get; set; }

    public bool ArmdOff { get; set; }

    public double? LaunchLimiterRpm { get; set; }

    public double? RedlineRpm { get; set; }

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public void Save(string path) => File.WriteAllText(path, JsonSerializer.Serialize(this, Json));

    public static CarSetup Load(string path) =>
        JsonSerializer.Deserialize<CarSetup>(File.ReadAllText(path), Json) ?? throw new InvalidDataException("Not a car setup file.");

    /// <summary>Problems with the entered values (half-filled sections and impossible numbers), empty when fine.</summary>
    public IReadOnlyList<string> Validate()
    {
        var problems = new List<string>();
        var injector = new double?[] { InjectorFlowCcMin, InjectorRatedBar, FuelPressureBar };
        if (injector.Any(v => v is not null) && injector.Any(v => v is null or <= 0))
        {
            problems.Add("Injectors: enter flow, rated pressure and your fuel pressure (all above 0), or leave all three empty.");
        }
        if (E85 && EthanolPercent is < 0 or > 100)
        {
            problems.Add("Ethanol content must be 0 to 100%.");
        }
        if ((MafOldDiameterMm is null) != (MafNewDiameterMm is null) || MafOldDiameterMm <= 0 || MafNewDiameterMm <= 0)
        {
            problems.Add("MAF housing: enter both the old and the new inside diameter, or neither.");
        }
        if ((ThrottleStockMm is null) != (ThrottleNewMm is null) || ThrottleStockMm <= 0 || ThrottleNewMm <= 0)
        {
            problems.Add("Throttle body: enter both the stock and the new bore, or neither.");
        }
        if (MapSensor is Tuning.MapSensor.ThreeBar or Tuning.MapSensor.FourBar && (Dslgrad is null) != (Dslofs is null))
        {
            problems.Add("MAP sensor: enter both DSLGRAD and DSLOFS, or leave both empty to use the 3/4 bar values built into the app.");
        }
        if ((LaunchLimiterRpm is null) != (RedlineRpm is null))
        {
            problems.Add("Soft launch limiter: enter both the launch rpm and the redline, or neither.");
        }
        else if (LaunchLimiterRpm is { } launch && RedlineRpm is { } redline && SettingSwitches.CheckSoftLimiterRpm(launch, redline) is { } bad)
        {
            problems.Add("Soft launch limiter: " + bad);
        }
        return problems;
    }
}

/// <summary>Applies a <see cref="CarSetup"/> to a session using the app's own tools.</summary>
public static class CarSetupApplier
{
    /// <summary>
    /// Applies every filled-in part of the setup. Parts that rescale (MAF housing, throttle body) start from the
    /// stock maps, so applying the same setup twice gives the same file. Returns one line per change.
    /// </summary>
    public static IReadOnlyList<string> Apply(TuneSession session, CarSetup setup)
    {
        if (setup.Validate() is { Count: > 0 } problems)
        {
            throw new ArgumentException(string.Join("\n", problems));
        }
        // Check every patch the setup needs before anything is written, so a refusal never leaves half a setup.
        if (setup.LoadAxis16Bit && !session.LoadAxisInstalled && session.LoadAxisInstallProblem is { } axisProblem)
        {
            throw new InvalidOperationException("16-bit load axis: " + axisProblem);
        }
        if (setup.MapSensor is MapSensor.ThreeBar or MapSensor.FourBar && !session.Pressure5120Installed
            && session.Pressure5120InstallProblem is { } sensorProblem)
        {
            throw new InvalidOperationException("MAP sensor (5120 patch): " + sensorProblem);
        }
        var notes = new List<string>();

        // Code patches first: they change what the other maps mean.
        if (setup.LoadAxis16Bit && !session.LoadAxisInstalled)
        {
            if (session.LoadAxisInstallProblem is { } p)
            {
                throw new InvalidOperationException("16-bit load axis: " + p);
            }
            session.InstallLoadAxis();
            notes.Add("Added the 16-bit ignition load axis patch (load above 191%).");
        }
        if (setup.MapSensor is { } sensor)
        {
            session.SetMapSensor(sensor);
            if (setup.Dslgrad is { } grad && setup.Dslofs is { } ofs)
            {
                session.SetValue("DSLGRAD", 0, 0, grad);
                session.SetValue("DSLOFS", 0, 0, ofs);
                notes.Add($"MAP sensor: {sensor}, DSLGRAD {grad}, DSLOFS {ofs}.");
            }
            else if (sensor != MapSensor.Stock)
            {
                notes.Add($"MAP sensor: {sensor}. " + MapSensorScaling.Write(session, sensor));
            }
            else
            {
                notes.Add("MAP sensor: stock.");
            }
        }

        foreach (var (delete, on) in new[] { (HardwareDelete.EgtSensors, setup.EgtSensorsRemoved), (HardwareDelete.N249, setup.N249Removed) })
        {
            if (on != HardwareDeletes.IsOn(session, delete) && HardwareDeletes.Problem(session, delete) is null)
            {
                HardwareDeletes.Set(session, delete, on);
                notes.Add($"{HardwareDeletes.DisplayName(delete)}: {(on ? "on" : "off")}.");
            }
        }
        foreach (var (sw, on) in new[] { (SettingSwitch.MsrOff, setup.MsrOff), (SettingSwitch.AsrOff, setup.AsrOff), (SettingSwitch.ArmdOff, setup.ArmdOff) })
        {
            if (on != SettingSwitches.IsOn(session, sw) && SettingSwitches.Problem(session, sw) is null)
            {
                SettingSwitches.Set(session, sw, on);
                notes.Add($"{SettingSwitches.DisplayName(sw)}: {(on ? "on" : "off")}.");
            }
        }
        if (setup.LaunchLimiterRpm is { } launch && setup.RedlineRpm is { } redline)
        {
            notes.AddRange(SettingSwitches.SetSoftLaunchLimiter(session, launch, redline).Notes);
        }

        if (setup.InjectorFlowCcMin is { } flow && setup.InjectorRatedBar is { } rated && setup.FuelPressureBar is { } fuel)
        {
            var fuelFactor = setup.E85 ? InjectorMath.FuelFactor(InjectorMath.BlendStoich(setup.EthanolPercent ?? 85)) : 1.0;
            var krkte = InjectorMath.Krkte(flow, rated, fuel, setup.InjectorMultiplier, fuelFactor);
            var stored = session.SetValue("KRKTE", 0, 0, krkte);
            notes.Add($"KRKTE {stored:0.#####} ms/% for {flow:0} cc/min at {rated:0.##} bar, run at {fuel:0.##} bar"
                + (setup.E85 ? $", on E{setup.EthanolPercent ?? 85:0} (x{fuelFactor:0.###})." : "."));
        }

        if (setup.MafSensor is not null || setup.MafNewDiameterMm is not null)
        {
            session.RevertToStock(MafScaling.Curve);
            if (session.TryGetTable(MafScaling.OffsetMap, out _))
            {
                session.RevertToStock(MafScaling.OffsetMap);
            }
            if (setup.MafSensor is { } type)
            {
                notes.AddRange(MafScaling.SetOffset(session, setup.MafOffset ?? MafScaling.TypicalOffset(type), keepAirflow: true).Notes);
            }
            if (setup.MafOldDiameterMm is { } oldD && setup.MafNewDiameterMm is { } newD)
            {
                notes.AddRange(MafScaling.Scale(session, MafScaling.HousingFactor(oldD, newD)).Notes);
            }
        }

        if (setup.ThrottleStockMm is { } stockBore && setup.ThrottleNewMm is { } newBore)
        {
            var result = ThrottleRescaler.Apply(session, stockBore, newBore);
            notes.Add($"Throttle maps rescaled for a {newBore:0.#} mm bore (stock {stockBore:0.#} mm): {string.Join(", ", result.ChangedMaps)}.");
        }
        if (notes.Count == 0)
        {
            notes.Add("Nothing to change: the setup has no entries, or the file already matches it.");
        }
        return notes;
    }
}

/// <summary>
/// DSLGRAD (hPa per volt) and DSLOFS (hPa at 0 V) for the 3 and 4 bar sensors, as supplied by the app's owner
/// (2026-12-19) for Bosch 0 281 002 401 (3 bar, 20-300 kPa over 0.4-4.65 V) and 0 281 006 059 (4 bar,
/// 50-400 kPa over 0.5-4.5 V); the slope and offset reproduce those ranges exactly. Filled in when one of those
/// sensors is picked; you can still overwrite them.
/// </summary>
public static class MapSensorScaling
{
    public static string PartNumber(MapSensor sensor) => sensor switch
    {
        MapSensor.ThreeBar => "Bosch 0 281 002 401",
        MapSensor.FourBar => "Bosch 0 281 006 059",
        _ => "stock",
    };

    /// <summary>Highest pressure the sensor itself measures (hPa absolute), or null for the stock sensor.</summary>
    public static double? SensorMaxHpa(MapSensor sensor) => sensor switch
    {
        MapSensor.ThreeBar => 3000,
        MapSensor.FourBar => 4000,
        _ => null,
    };

    /// <summary>
    /// Pressures at the boost sensor's fault voltages (UADPLMN/UADPLMX) with the file's DSLGRAD/DSLOFS: outside
    /// this range the ECU flags the sensor and goes to limp mode. Null if the definition lacks the maps.
    /// </summary>
    public static (double MinHpa, double MaxHpa)? FaultRange(TuneSession session)
    {
        foreach (var n in new[] { "DSLGRAD", "DSLOFS", "UADPLMN", "UADPLMX" })
        {
            if (!session.TryGetTable(n, out _))
            {
                return null;
            }
        }
        var grad = session.ReadWorking("DSLGRAD")[0, 0];
        var ofs = session.ReadWorking("DSLOFS")[0, 0];
        return ((grad * session.ReadWorking("UADPLMN")[0, 0]) + ofs, (grad * session.ReadWorking("UADPLMX")[0, 0]) + ofs);
    }

    public static (double Dslgrad, double Dslofs)? For(MapSensor sensor) => sensor switch
    {
        MapSensor.ThreeBar => (658.82, -63.53),
        MapSensor.FourBar => (875, 62.5),
        _ => null,
    };

    /// <summary>
    /// Writes the sensor's DSLGRAD/DSLOFS (3 or 4 bar), or puts the opened file's values back for the stock sensor.
    /// Returns a line saying what was written, or null if the definition lacks the maps.
    /// </summary>
    public static string? Write(TuneSession session, MapSensor sensor)
    {
        if (!session.TryGetTable("DSLGRAD", out _) || !session.TryGetTable("DSLOFS", out _))
        {
            return null;
        }
        if (For(sensor) is not { } values)
        {
            session.RevertToStock("DSLGRAD");
            session.RevertToStock("DSLOFS");
            return "DSLGRAD and DSLOFS put back to the opened file's values.";
        }
        var grad = session.SetValue("DSLGRAD", 0, 0, values.Dslgrad);
        var ofs = session.SetValue("DSLOFS", 0, 0, values.Dslofs);
        return $"DSLGRAD set to {grad:0.##} and DSLOFS to {ofs:0.##} for the {(sensor == MapSensor.ThreeBar ? "3" : "4")} bar sensor.";
    }
}
