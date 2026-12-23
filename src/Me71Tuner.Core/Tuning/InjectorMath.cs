namespace Me71Tuner.Core.Tuning;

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
