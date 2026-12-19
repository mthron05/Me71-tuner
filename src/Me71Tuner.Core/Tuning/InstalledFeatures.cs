using Me71Tuner.Core.Rom;

namespace Me71Tuner.Core.Tuning;

/// <summary>Where an installed patch or switch came from.</summary>
public enum FeatureState
{
    /// <summary>Not in the file.</summary>
    Off,

    /// <summary>Already in the file you opened.</summary>
    InFile,

    /// <summary>Added (or switched on) by you in this session; not in the opened file.</summary>
    AddedNow,

    /// <summary>Some of its bytes are changed but they don't match this app's version (another tuner's code,
    /// a partial install, or a different software version).</summary>
    Different,
}

public sealed record FeatureStatus(string Name, FeatureState State, string Detail);

/// <summary>
/// Scans the open file for the code patches and switches the app knows how to install, so you can see at a glance
/// what a base file already has (2-step / no-lift shift, 16-bit load axis, 5120 MAP sensor patch, deletes and
/// simple switches). Detection only compares bytes; it changes nothing.
/// </summary>
public static class InstalledFeatures
{
    public static IReadOnlyList<FeatureStatus> Scan(TuneSession session)
    {
        var list = new List<FeatureStatus>
        {
            AlNls(session),
            LoadAxis(session),
            Pressure5120(session),
            FlexFuel(session),
        };

        foreach (var delete in Enum.GetValues<HardwareDelete>())
        {
            list.Add(Switch(session, HardwareDeletes.DisplayName(delete), HardwareDeletes.Problem(session, delete),
                HardwareDeletes.IsOn(session, delete), HardwareDeletes.MapsFor(delete)));
        }
        foreach (var s in Enum.GetValues<SettingSwitch>())
        {
            list.Add(Switch(session, SettingSwitches.DisplayName(s), SettingSwitches.Problem(session, s),
                SettingSwitches.IsOn(session, s), SettingSwitches.MapsFor(s)));
        }
        return list;
    }

    /// <summary>Short one-line summary of what's on, for the status bar.</summary>
    public static string Summary(IReadOnlyList<FeatureStatus> features)
    {
        var on = features.Where(f => f.State != FeatureState.Off).Select(f => ShortName(f)).ToList();
        return on.Count == 0 ? "No patches or switches installed" : "Installed: " + string.Join(", ", on);
    }

    private static string ShortName(FeatureStatus f)
    {
        var name = f.Name;
        var paren = name.IndexOf(" (", StringComparison.Ordinal);
        if (paren > 0)
        {
            name = name[..paren];
        }
        return f.State == FeatureState.Different ? name + " (other version?)" : name;
    }

    private static FeatureStatus AlNls(TuneSession session)
    {
        const string name = "2-step / no-lift shift (launch code)";
        var inStock = AlNlsPatch.IsInstalled(session.Definition, session.Stock);
        var inWorking = AlNlsPatch.IsInstalled(session.Definition, session.Working);
        if (inWorking)
        {
            return new(name, inStock ? FeatureState.InFile : FeatureState.AddedNow,
                $"Code at 0x{AlNlsPatch.CodeAddress:X}, hook at 0x{AlNlsPatch.HookAddress:X}, settings at 0x{AlNlsPatch.SettingsAddress:X}.");
        }
        var bytes = session.Working.Bytes;
        if (bytes.Length == RomImage.Me71FlashSize)
        {
            var hook = bytes.Slice(AlNlsPatch.HookAddress, 4);
            var stockHook = AlNlsPatch.StockHookLine.AsSpan(AlNlsPatch.HookAddress - 0x8B3A0, 4);
            var codeUsed = bytes.Slice(AlNlsPatch.CodeAddress, 0x100).ToArray().Any(b => b != 0xFF);
            if (hook.SequenceEqual(AlNlsPatch.HookCall) || codeUsed)
            {
                return new(name, FeatureState.Different,
                    "The launch hook or code area is changed, but not with this app's version. Another tuner's launch code may be in this file. " +
                    "The installer won't add a second copy.");
            }
            if (!hook.SequenceEqual(stockHook))
            {
                return new(name, FeatureState.Different,
                    $"The ignition routine at 0x{AlNlsPatch.HookAddress:X} isn't stock, so some other code change is there.");
            }
        }
        return new(name, FeatureState.Off, "Not installed.");
    }

    private static FeatureStatus LoadAxis(TuneSession session)
    {
        const string name = "16-bit load axis (load above 191%)";
        if (session.LoadAxisInstalled)
        {
            return new(name, session.LoadAxisAddedThisSession ? FeatureState.AddedNow : FeatureState.InFile,
                $"KFZW/KFZW2 read the 16-bit load axis at 0x{LoadAxisPatch.AxisHeaderAddress:X}.");
        }
        var bytes = session.Working.Bytes;
        if (bytes.Length == RomImage.Me71FlashSize
            && (!bytes.Slice(LoadAxisPatch.Patch1Address, 8).SequenceEqual(LoadAxisPatch.Patch1Stock)
                || !bytes.Slice(LoadAxisPatch.Patch2Address, 4).SequenceEqual(LoadAxisPatch.Patch2Stock)))
        {
            return new(name, FeatureState.Different,
                "The load axis code bytes aren't stock and don't match this app's patch. A different load patch may be installed.");
        }
        return new(name, FeatureState.Off, "Not installed (stock 8-bit axis, load up to 191%).");
    }

    private static FeatureStatus Pressure5120(TuneSession session)
    {
        const string name = "5120 patch (3 or 4 bar MAP sensor)";
        if (session.Pressure5120Installed)
        {
            return new(name, session.Pressure5120AddedThisSession ? FeatureState.AddedNow : FeatureState.InFile,
                "Pressure values use the 5120 hPa scaling. Check DSLGRAD/DSLOFS match your sensor.");
        }
        var working = session.Working;
        if (working.Length == RomImage.Me71FlashSize
            && Pressure5120Patch.CodeConstants.Any(c => working.Bytes.Slice(c.Address, c.New.Length).SequenceEqual(c.New)
                && !c.New.AsSpan().SequenceEqual(c.Stock)))
        {
            return new(name, FeatureState.Different, "Some of the 5120 code constants are changed, but not all. The patch looks partly installed.");
        }
        return new(name, FeatureState.Off, "Not installed (stock 2.5 bar pressure scaling).");
    }

    private static FeatureStatus FlexFuel(TuneSession session)
    {
        const string name = "Flex fuel stage 1 (ethanol sensor on an EGT input)";
        if (session.FlexFuelInstalled)
        {
            return new(name, session.FlexFuelAddedThisSession ? FeatureState.AddedNow : FeatureState.InFile,
                $"Code at 0x{FlexFuelPatch.CodeAddress:X}, hook at 0x{FlexFuelPatch.HookAddress:X}, settings at 0x{FlexFuelPatch.SettingsAddress:X}. Reads ethanol % for logging; fuel, timing and boost are unchanged.");
        }
        var bytes = session.Working.Bytes;
        if (bytes.Length == RomImage.Me71FlashSize
            && (bytes.Slice(FlexFuelPatch.HookAddress, 4).SequenceEqual(FlexFuelPatch.HookCall)
                || bytes.Slice(FlexFuelPatch.CodeAddress, FlexFuelPatch.CodeSpace).ToArray().Any(b => b != 0xFF)))
        {
            return new(name, FeatureState.Different,
                "The flex fuel hook or code area is changed, but not with this app's version. The installer won't add a second copy.");
        }
        return new(name, FeatureState.Off, "Not installed.");
    }

    private static FeatureStatus Switch(TuneSession session, string name, string? problem, bool on, IReadOnlyList<string> maps)
    {
        if (problem is not null)
        {
            return new(name, FeatureState.Off, "Can't check: " + problem);
        }
        if (!on)
        {
            return new(name, FeatureState.Off, "Off.");
        }
        var changedNow = maps.Any(m => session.ChangedCellCount(m) > 0);
        return new(name, changedNow ? FeatureState.AddedNow : FeatureState.InFile, "Maps: " + string.Join(", ", maps) + ".");
    }
}
