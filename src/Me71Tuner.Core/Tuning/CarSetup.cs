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

    /// <summary>Running E85: KRKTE is scaled by gasoline stoich ÷ <see cref="E85Stoich"/>.</summary>
    public bool E85 { get; set; }

    /// <summary>Stoichiometric AFR of your E85; null uses the typical 9.8.</summary>
    public double? E85Stoich { get; set; }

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
        if (E85 && E85Stoich is <= 0 or > InjectorMath.GasolineStoich)
        {
            problems.Add($"E85: the stoichiometric AFR must be above 0 and at most {InjectorMath.GasolineStoich}.");
        }
        if ((MafOldDiameterMm is null) != (MafNewDiameterMm is null) || MafOldDiameterMm <= 0 || MafNewDiameterMm <= 0)
        {
            problems.Add("MAF housing: enter both the old and the new inside diameter, or neither.");
        }
        if ((ThrottleStockMm is null) != (ThrottleNewMm is null) || ThrottleStockMm <= 0 || ThrottleNewMm <= 0)
        {
            problems.Add("Throttle body: enter both the stock and the new bore, or neither.");
        }
        if (MapSensor is Tuning.MapSensor.ThreeBar or Tuning.MapSensor.FourBar && (Dslgrad is null || Dslofs is null))
        {
            problems.Add("MAP sensor: a 3 or 4 bar sensor needs your sensor's DSLGRAD and DSLOFS.");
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
            if (setup.Dslgrad is { } grad)
            {
                session.SetValue("DSLGRAD", 0, 0, grad);
            }
            if (setup.Dslofs is { } ofs)
            {
                session.SetValue("DSLOFS", 0, 0, ofs);
            }
            notes.Add($"MAP sensor: {sensor}" + (setup.Dslgrad is null ? "." : $", DSLGRAD {setup.Dslgrad}, DSLOFS {setup.Dslofs}."));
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
            var fuelFactor = setup.E85 ? InjectorMath.FuelFactor(setup.E85Stoich ?? InjectorMath.E85Stoich) : 1.0;
            var krkte = InjectorMath.Krkte(flow, rated, fuel, setup.InjectorMultiplier, fuelFactor);
            var stored = session.SetValue("KRKTE", 0, 0, krkte);
            notes.Add($"KRKTE {stored:0.#####} ms/% for {flow:0} cc/min at {rated:0.##} bar, run at {fuel:0.##} bar"
                + (setup.E85 ? $", on E85 (x{fuelFactor:0.###})." : "."));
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
