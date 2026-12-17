namespace Me71Tuner.Core.Tuning;

public enum Severity
{
    /// <summary>Allowed after the user confirms they've read it.</summary>
    Warning,

    /// <summary>Blocks saving.</summary>
    Error,
}

public sealed record SafetyFinding(Severity Severity, string Map, string Message);

/// <summary>Starting limits. They are deliberately conservative and meant to be agreed with the owner.</summary>
public sealed record SafetyLimits
{
    /// <summary>Most timing (degrees) any KFZW/KFZW2 cell may be raised above stock without a warning.</summary>
    public double MaxTimingAdvanceOverStock { get; init; } = 2.0;

    /// <summary>KFMIOP's load axis ends at 191.2%; requesting more than this is past what the torque model covers.</summary>
    public double MaxLoadPercent { get; init; } = 191.0;

    /// <summary>ME7 pressure values stop at 2559.96 hPa absolute with the stock sensor scaling.</summary>
    public double StockMapSensorLimitHpa { get; init; } = 2559.96;

    public double SeaLevelHpa { get; init; } = 1013.25;

    /// <summary>NMAXF should sit at least this far above NMAX (S4wiki).</summary>
    public double MinOverRevMarginRpm { get; init; } = 300;

    public double MaxRevLimitIncreaseRpm { get; init; } = 300;

    /// <summary>How much leaner than stock (in lambda) a fuel target may go without a warning.</summary>
    public double MaxLeanerThanStockLambda { get; init; } = 0.02;
}

/// <summary>Checks the working image against stock and against hard limits before it can be saved.</summary>
public static class SafetyChecker
{
    public static IReadOnlyList<SafetyFinding> Check(TuneSession session, SafetyLimits? limits = null)
    {
        limits ??= new SafetyLimits();
        var findings = new List<SafetyFinding>();

        if (session.HasChangesOutsideEssentialMaps())
        {
            findings.Add(new(Severity.Error, "(file)", "Bytes outside the essential maps changed. This is a bug; the file won't be saved."));
        }

        foreach (var name in new[] { "KFZW", "KFZW2" })
        {
            CompareToStock(session, name, findings, (stock, now) => now - stock > limits.MaxTimingAdvanceOverStock,
                (count, worst) => $"{count} cells have more than {limits.MaxTimingAdvanceOverStock:0.#}° more timing than stock (up to +{worst:0.##}°). Check logs for knock retard before keeping this.",
                (stock, now) => now - stock);
        }

        foreach (var name in new[] { "LDRXN", "KFMIRL" })
        {
            CompareToStock(session, name, findings, (stock, now) => now > stock && now > limits.MaxLoadPercent,
                (count, worst) => $"{count} cells request more than {limits.MaxLoadPercent:0.#}% load (up to {worst:0.#}%). The torque model (KFMIOP) only covers up to 191.2%, so torque calculations past it are unreliable.",
                (stock, now) => now);
        }

        CheckMapSensorRange(session, limits, findings);
        CheckRevLimits(session, limits, findings);

        foreach (var name in new[] { "LAMFA", "KFLBTS_0_A" })
        {
            CompareToStock(session, name, findings, (stock, now) => now - stock > limits.MaxLeanerThanStockLambda,
                (count, worst) => $"{count} cells target a leaner mixture than stock (up to {worst:0.###} lambda leaner). Leaner at full load raises exhaust temps and knock risk.",
                (stock, now) => now - stock);
        }

        if (session.TryGetTable("MLHFM", out _))
        {
            var mlhfm = session.ReadWorking("MLHFM");
            for (var c = 1; c < mlhfm.GetLength(1); c++)
            {
                if (mlhfm[0, c] < mlhfm[0, c - 1])
                {
                    findings.Add(new(Severity.Error, "MLHFM", $"The MAF curve goes down at point {c}. It must never decrease as voltage rises."));
                    break;
                }
            }
        }

        if (session.TryGetTable("KRKTE", out _) && session.TryGetTable("TVUB", out _)
            && session.ChangedCellCount("KRKTE") > 0 && session.ChangedCellCount("TVUB") == 0)
        {
            findings.Add(new(Severity.Warning, "TVUB", "KRKTE changed but injector dead times (TVUB) are still stock. New injectors usually need both."));
        }

        return findings;
    }

    public static bool CanSave(IReadOnlyList<SafetyFinding> findings, bool warningsAcknowledged) =>
        !findings.Any(f => f.Severity == Severity.Error) && (warningsAcknowledged || findings.Count == 0);

    private static void CheckMapSensorRange(TuneSession session, SafetyLimits limits, List<SafetyFinding> findings)
    {
        if (!session.TryGetTable("KFLDHBN", out _))
        {
            return;
        }
        var sensorRescaled = session.TryGetTable("DSLGRAD", out _) && session.ChangedCellCount("DSLGRAD") > 0;
        if (sensorRescaled)
        {
            return;
        }
        // Stock KFLDHBN already contains ratios up to 3.0 that boost never reaches, so only flag cells raised
        // above stock into a range the sensor can't read.
        var limitRatio = limits.StockMapSensorLimitHpa / limits.SeaLevelHpa;
        CompareToStock(session, "KFLDHBN", findings, (stock, now) => now > stock && now > limitRatio,
            (count, worst) => $"{count} cells were raised to pressure ratios the stock MAP sensor setup can't read (above {limitRatio:0.##}, about {limits.StockMapSensorLimitHpa:0} hPa at sea level; highest {worst:0.##}). Boost control is blind above that.",
            (stock, now) => now);
    }

    private static void CheckRevLimits(TuneSession session, SafetyLimits limits, List<SafetyFinding> findings)
    {
        if (!session.TryGetTable("NMAX", out _) || !session.TryGetTable("NMAXF", out _))
        {
            return;
        }
        var nmax = session.ReadWorking("NMAX")[0, 0];
        var nmaxStock = session.ReadStock("NMAX")[0, 0];
        var nmaxf = session.ReadWorking("NMAXF")[0, 0];
        if (nmaxf < nmax + limits.MinOverRevMarginRpm)
        {
            findings.Add(new(Severity.Error, "NMAXF",
                $"Over-rev threshold {nmaxf:0} rpm must be at least {limits.MinOverRevMarginRpm:0} rpm above the rev limit ({nmax:0} rpm)."));
        }
        if (nmax - nmaxStock > limits.MaxRevLimitIncreaseRpm)
        {
            findings.Add(new(Severity.Warning, "NMAX",
                $"Rev limit raised {nmax - nmaxStock:0} rpm over stock ({nmaxStock:0} to {nmax:0}). Check valvetrain and turbo limits."));
        }
    }

    private static void CompareToStock(
        TuneSession session,
        string name,
        List<SafetyFinding> findings,
        Func<double, double, bool> isRisky,
        Func<int, double, string> message,
        Func<double, double, double> amount)
    {
        if (!session.TryGetTable(name, out _))
        {
            return;
        }
        var stock = session.ReadStock(name);
        var now = session.ReadWorking(name);
        var count = 0;
        var worst = double.MinValue;
        for (var r = 0; r < stock.GetLength(0); r++)
        {
            for (var c = 0; c < stock.GetLength(1); c++)
            {
                if (isRisky(stock[r, c], now[r, c]))
                {
                    count++;
                    worst = Math.Max(worst, amount(stock[r, c], now[r, c]));
                }
            }
        }
        if (count > 0)
        {
            findings.Add(new(Severity.Warning, name, message(count, worst)));
        }
    }
}
