using Me71Tuner.Core.Xdf;

namespace Me71Tuner.Core.Tuning;

/// <summary>Settings-only options that change existing calibration values (no new code is added).
/// Recipes follow the S4wiki ME7 tuning pages.</summary>
public enum SettingSwitch
{
    /// <summary>MSR (engine drag torque control) off: CWMSRCAN bit 0 set.</summary>
    MsrOff,

    /// <summary>ASR (traction control torque cut) off: every NASNOTKL entry at its maximum (0xFF).</summary>
    AsrOff,

    /// <summary>Anti-judder / anti-bucking (ARMD) off at wide open throttle: the last (50 % pedal) column of
    /// KFDMDARO set to 100 % in every gear.</summary>
    ArmdOff,

    /// <summary>Soft launch limiter: NMAX becomes a standstill rev limit (launch rpm) and NMAXOG the normal
    /// redline. Fixed settings: VNMX 1.25 km/h, DNMAXH 50 rpm, ITNMXH 0 s, TMOTNMX -48 °C, TNMXH 655.35 s.</summary>
    SoftLaunchLimiter,
}

/// <summary>What a switch changed, for the status line.</summary>
public sealed record SwitchResult(IReadOnlyList<string> Notes);

/// <summary>
/// Turns the simple settings switches on and off in a session's working copy. Every switch only edits maps
/// from your XDF, so the edits show in the map list, count as changes, are saved in profiles and can be
/// reverted like any other edit. Turning a switch off puts back the values from before (stock plus patches).
/// </summary>
public static class SettingSwitches
{
    public static readonly string[] SoftLimiterFixedMaps = ["VNMX", "DNMAXH", "ITNMXH", "TMOTNMX", "TNMXH"];

    public static string DisplayName(SettingSwitch s) => s switch
    {
        SettingSwitch.MsrOff => "MSR off (engine drag torque control)",
        SettingSwitch.AsrOff => "ASR off (traction control torque cut)",
        SettingSwitch.ArmdOff => "Anti-judder (ARMD) off at full throttle",
        SettingSwitch.SoftLaunchLimiter => "Soft launch limiter (standstill rev limit)",
        _ => s.ToString(),
    };

    public static string Explanation(SettingSwitch s) => s switch
    {
        SettingSwitch.MsrOff =>
            "Sets bit 0 of CWMSRCAN so the ECU ignores MSR requests from the ABS unit (MSR adds throttle when the "
            + "driven wheels slow down on a lift-off). S4wiki lists this as possible but not recommended: MSR helps "
            + "stop the rear wheels locking on downshifts in the wet.",
        SettingSwitch.AsrOff =>
            "Sets every NASNOTKL entry to its maximum so the ECU never cuts torque for traction control. You lose the "
            + "anti-stall part of ASR, and the ABS unit's EDL brake intervention can still act (and may set a warning).",
        SettingSwitch.ArmdOff =>
            "Sets the last column (50 % pedal) of KFDMDARO to 100 % in every gear, so the anti-judder torque damping "
            + "does not act at wide open throttle. Part throttle stays stock. Makes the drivetrain feel sharper and "
            + "can make it snatchier.",
        SettingSwitch.SoftLaunchLimiter =>
            "NMAX becomes the launch rev limit while the car is standing still (below 1.25 km/h) and NMAXOG becomes "
            + "your normal redline. Also sets VNMX 1.25 km/h, DNMAXH 50 rpm, ITNMXH 0 s, TMOTNMX -48 °C and TNMXH "
            + "655.35 s. This is the throttle-closing soft limiter, not a spark-cut 2-step.",
        _ => "",
    };

    public static IReadOnlyList<string> MapsFor(SettingSwitch s) => s switch
    {
        SettingSwitch.MsrOff => ["CWMSRCAN"],
        SettingSwitch.AsrOff => ["NASNOTKL"],
        SettingSwitch.ArmdOff => ["KFDMDARO"],
        SettingSwitch.SoftLaunchLimiter => ["NMAX", "NMAXOG", .. SoftLimiterFixedMaps],
        _ => [],
    };

    /// <summary>Why this switch can't be used with the session's definition, or null if it can.</summary>
    public static string? Problem(TuneSession session, SettingSwitch s)
    {
        foreach (var name in MapsFor(s))
        {
            if (!session.TryGetTable(name, out _))
            {
                return $"{name} is not in your XDF (or not usable).";
            }
        }
        return null;
    }

    public static bool IsOn(TuneSession session, SettingSwitch s)
    {
        if (Problem(session, s) is not null)
        {
            return false;
        }
        switch (s)
        {
            case SettingSwitch.MsrOff:
                return (Raw(session, "CWMSRCAN", 0, 0) & 1) == 1;
            case SettingSwitch.AsrOff:
            {
                var data = Data(session, "NASNOTKL");
                return Cells(data).All(c => session.Working.ReadRaw(data, c.Row, c.Col) == data.RawMax);
            }
            case SettingSwitch.ArmdOff:
            {
                var values = session.ReadWorking("KFDMDARO");
                var last = values.GetLength(1) - 1;
                return Enumerable.Range(0, values.GetLength(0)).All(r => values[r, last] >= 99.9);
            }
            case SettingSwitch.SoftLaunchLimiter:
                // VNMX at one step (1.25 km/h) and the hold time maxed are the tell-tales of the soft limiter.
                return Raw(session, "VNMX", 0, 0) == 1 && Raw(session, "TNMXH", 0, 0) == Data(session, "TNMXH").RawMax;
            default:
                return false;
        }
    }

    /// <summary>Turns MSR off, ASR off or ARMD off on or off.</summary>
    public static SwitchResult Set(TuneSession session, SettingSwitch s, bool on)
    {
        if (s == SettingSwitch.SoftLaunchLimiter)
        {
            if (on)
            {
                throw new ArgumentException("Use SetSoftLaunchLimiter with your launch rpm and redline.");
            }
            return RemoveSoftLaunchLimiter(session);
        }
        if (Problem(session, s) is { } problem)
        {
            throw new InvalidOperationException(problem);
        }
        switch (s)
        {
            case SettingSwitch.MsrOff:
            {
                var data = Data(session, "CWMSRCAN");
                var current = session.Working.ReadRaw(data, 0, 0);
                var baseline = session.Baseline.ReadRaw(data, 0, 0);
                session.Working.WriteRaw(data, 0, 0, on ? current | 1 : (current & ~1L) | (baseline & 1));
                return new([on ? "CWMSRCAN bit 0 set (MSR requests ignored)." : "CWMSRCAN bit 0 back to stock."]);
            }
            case SettingSwitch.AsrOff:
            {
                var data = Data(session, "NASNOTKL");
                foreach (var (r, c) in Cells(data))
                {
                    session.Working.WriteRaw(data, r, c, on ? data.RawMax : session.Baseline.ReadRaw(data, r, c));
                }
                return new([on ? "NASNOTKL set to its maximum in every cell." : "NASNOTKL back to stock."]);
            }
            case SettingSwitch.ArmdOff:
            {
                var data = Data(session, "KFDMDARO");
                var rows = data.Rows;
                var last = data.Columns - 1;
                // Some definitions scale this map so its top value reads just under 100 %.
                var full = Math.Min(100, session.Get("KFDMDARO").Table!.Math.Evaluate(data.RawMax));
                for (var r = 0; r < rows; r++)
                {
                    if (on)
                    {
                        session.SetValue("KFDMDARO", r, last, full);
                    }
                    else
                    {
                        session.Working.WriteRaw(data, r, last, session.Baseline.ReadRaw(data, r, last));
                    }
                }
                return new([on ? "KFDMDARO last column (50 % pedal) set to 100 % in every gear." : "KFDMDARO last column back to stock."]);
            }
            default:
                throw new ArgumentOutOfRangeException(nameof(s));
        }
    }

    /// <summary>Why these limiter rpms can't be used, or null if they can.</summary>
    public static string? CheckSoftLimiterRpm(double launchRpm, double redlineRpm)
    {
        if (launchRpm < 1500)
        {
            return "Launch rpm must be at least 1500.";
        }
        if (redlineRpm > 9000)
        {
            return "Redline can't be above 9000 rpm here.";
        }
        if (launchRpm >= redlineRpm)
        {
            return "Launch rpm must be below the redline.";
        }
        return null;
    }

    /// <summary>Turns the soft launch limiter on with your launch rpm (NMAX) and redline (NMAXOG). NMAXF is raised
    /// if needed so it stays the over-rev margin above the redline.</summary>
    public static SwitchResult SetSoftLaunchLimiter(TuneSession session, double launchRpm, double redlineRpm)
    {
        if (Problem(session, SettingSwitch.SoftLaunchLimiter) is { } problem)
        {
            throw new InvalidOperationException(problem);
        }
        if (CheckSoftLimiterRpm(launchRpm, redlineRpm) is { } bad)
        {
            throw new ArgumentException(bad);
        }
        var notes = new List<string>();
        var launch = session.SetValue("NMAX", 0, 0, launchRpm);
        var redline = session.SetValue("NMAXOG", 0, 0, redlineRpm);
        notes.Add($"NMAX (launch limit) {launch:0} rpm, NMAXOG (redline) {redline:0} rpm.");
        session.SetValue("VNMX", 0, 0, 1.25);
        session.SetValue("DNMAXH", 0, 0, 50);
        session.SetValue("ITNMXH", 0, 0, 0);
        var tmot = Data(session, "TMOTNMX");
        session.Working.WriteRaw(tmot, 0, 0, 0); // -48 °C, the bottom of the scale
        var tnmxh = Data(session, "TNMXH");
        session.Working.WriteRaw(tnmxh, 0, 0, tnmxh.RawMax); // 655.35 s
        notes.Add("VNMX 1.25 km/h, DNMAXH 50 rpm, ITNMXH 0 s, TMOTNMX -48 °C, TNMXH 655.35 s.");
        if (RaiseOverRev(session) is { } raised)
        {
            notes.Add(raised);
        }
        return new(notes);
    }

    /// <summary>Puts the fixed limiter maps back and sets NMAX to the redline you had in NMAXOG, so the rev
    /// limit stays where you set it.</summary>
    private static SwitchResult RemoveSoftLaunchLimiter(TuneSession session)
    {
        if (Problem(session, SettingSwitch.SoftLaunchLimiter) is { } problem)
        {
            throw new InvalidOperationException(problem);
        }
        var redline = session.ReadWorking("NMAXOG")[0, 0];
        var nmax = session.SetValue("NMAX", 0, 0, redline);
        foreach (var name in SoftLimiterFixedMaps)
        {
            session.RevertToStock(name);
        }
        return new([$"NMAX set back to your redline ({nmax:0} rpm); VNMX, DNMAXH, ITNMXH, TMOTNMX and TNMXH back to stock."]);
    }

    /// <summary>The rpm the engine can actually reach: the higher of NMAX and NMAXOG (NMAXOG is the moving
    /// redline when the soft launch limiter is on).</summary>
    public static double EffectiveRevLimit(TuneSession session)
    {
        var nmax = session.ReadWorking("NMAX")[0, 0];
        return session.TryGetTable("NMAXOG", out _) ? Math.Max(nmax, session.ReadWorking("NMAXOG")[0, 0]) : nmax;
    }

    /// <summary>Raises NMAXF to the over-rev margin above the effective rev limit if it is too low.</summary>
    internal static string? RaiseOverRev(TuneSession session)
    {
        if (!session.TryGetTable("NMAX", out _) || !session.TryGetTable("NMAXF", out _))
        {
            return null;
        }
        var limit = EffectiveRevLimit(session);
        if (session.ReadWorking("NMAXF")[0, 0] >= limit + LinkedMaps.OverRevMarginRpm)
        {
            return null;
        }
        var stored = session.SetValue("NMAXF", 0, 0, limit + LinkedMaps.OverRevMarginRpm);
        return $"NMAXF raised to {stored:0} rpm, {LinkedMaps.OverRevMarginRpm:0} above the rev limit.";
    }

    private static EmbeddedData Data(TuneSession session, string name)
    {
        session.TryGetTable(name, out var table);
        return table.Data;
    }

    private static long Raw(TuneSession session, string name, int row, int col) =>
        session.Working.ReadRaw(Data(session, name), row, col);

    private static IEnumerable<(int Row, int Col)> Cells(EmbeddedData data) =>
        from r in Enumerable.Range(0, data.Rows) from c in Enumerable.Range(0, data.Columns) select (r, c);
}
