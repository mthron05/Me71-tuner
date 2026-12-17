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

        CheckThrottleModel(session, findings);
        CheckLaunchAndShift(session, findings);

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

    private static void CheckThrottleModel(TuneSession session, List<SafetyFinding> findings)
    {
        if (!ThrottleRescaler.Maps.All(m => session.Get(m).IsAvailable))
        {
            return;
        }
        var flow = session.ReadWorking("KFMSNWDK");
        for (var n = 0; n < flow.GetLength(1); n++)
        {
            if (!ThrottleRescaler.IsNonDecreasing(ThrottleRescaler.Column(flow, n)))
            {
                findings.Add(new(Severity.Error, "KFMSNWDK", "Throttle airflow must rise as the throttle opens, in every rpm column."));
                return;
            }
        }
        if (session.ChangedCellCount("KFMSNWDK") == 0 && session.ChangedCellCount("KFWDKMSN") == 0)
        {
            return;
        }
        if (ThrottleRescaler.WorstInverseMismatch(session) is { } worst && worst > 2.0)
        {
            findings.Add(new(Severity.Warning, "KFWDKMSN",
                $"KFWDKMSN no longer matches KFMSNWDK (off by up to {worst:0.#}% throttle). Use the throttle resize tool so the two stay inverses."));
        }
    }

    private static void CheckLaunchAndShift(TuneSession session, List<SafetyFinding> findings)
    {
        if (!session.AlNlsInstalled)
        {
            return;
        }
        var changed = EssentialMaps.All.Where(m => m.RequiresAlNlsPatch && session.Get(m.Name).IsAvailable)
            .Any(m => session.ChangedCellCount(m.Name) > 0);
        if (session.AlNlsAddedThisSession)
        {
            findings.Add(new(Severity.Warning, "Launch",
                "This file adds community launch control / no-lift shift code that hasn't been tested on a running car by this app. Have boot-mode recovery ready before flashing. The guide says it needs the later-style coil driver, or it can burn coil packs or blow a fuse."));
        }
        if (changed || session.AlNlsAddedThisSession)
        {
            findings.Add(new(Severity.Warning, "Launch", "2-step and no-lift shift cut spark under load. They can burn early-style coil packs and are hard on cats, turbos and the drivetrain."));
        }
        if (session.TryGetTable("LaunchRPM", out _) && session.TryGetTable("NMAX", out _))
        {
            var launch = session.ReadWorking("LaunchRPM")[0, 0];
            var nmax = session.ReadWorking("NMAX")[0, 0];
            if (launch >= nmax)
            {
                findings.Add(new(Severity.Error, "LaunchRPM", $"Launch rpm ({launch:0}) must be below the rev limit ({nmax:0})."));
            }
            else if (launch > 5000 && session.ChangedCellCount("LaunchRPM") > 0)
            {
                findings.Add(new(Severity.Warning, "LaunchRPM", $"Launch rpm of {launch:0} is high. More rpm on the 2-step means more heat and stress on launch."));
            }
        }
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
