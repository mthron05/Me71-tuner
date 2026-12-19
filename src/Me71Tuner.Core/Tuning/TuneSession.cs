using Me71Tuner.Core.Rom;
using Me71Tuner.Core.Xdf;

namespace Me71Tuner.Core.Tuning;

/// <summary>
/// A stock image, a working copy being edited, and the definition that locates maps in both.
/// The stock image is never modified.
/// </summary>
public enum MapSensor
{
    /// <summary>Stock 2.5 bar sensor (0 281 002 177).</summary>
    Stock,

    /// <summary>3 bar sensor; needs the 5120 patch.</summary>
    ThreeBar,

    /// <summary>4 bar sensor; needs the 5120 patch.</summary>
    FourBar,
}

/// <summary>
/// A stock image, a working copy being edited, and the definition that locates maps in both.
/// The stock image is never modified. "Stock" values shown and compared against come from
/// <see cref="Baseline"/>: the stock file plus any code patch added in this session, so a patch on its own
/// doesn't count as an edit.
/// </summary>
public sealed class TuneSession
{
    private readonly Dictionary<string, ResolvedMap> _baseMaps;
    private readonly IReadOnlyList<ResolvedMap> _baseList;
    private readonly Lazy<IReadOnlyDictionary<int, double>?> _pressureDisplayFactors;

    private TuneSession(string stockPath, RomImage stock, XdfDefinition definition, string? identification)
    {
        // The flex fuel patch's settings aren't in any community definition; add them so they edit like other maps.
        definition = FlexFuelPatch.WithSettingTables(definition);
        StockPath = stockPath;
        Stock = stock;
        Working = stock.Clone();
        Baseline = stock.Clone();
        Definition = definition;
        Identification = identification;
        var core = EssentialMaps.Resolve(definition);
        _baseList = [.. core, .. EssentialMaps.Extras(definition, core)];
        _baseMaps = _baseList.ToDictionary(m => m.Map.Name, StringComparer.Ordinal);
        _pressureDisplayFactors = new(() =>
        {
            try
            {
                return Pressure5120Patch.DisplayFactors(definition);
            }
            catch (InvalidOperationException)
            {
                return null;
            }
        });
    }

    public string StockPath { get; }

    public RomImage Stock { get; }

    public RomImage Working { get; }

    /// <summary>The stock file with the code patches added in this session, and nothing else.</summary>
    public RomImage Baseline { get; private set; }

    public XdfDefinition Definition { get; }

    /// <summary>The ECU ID string found in the file, e.g. "8D0907551M  2.7l V6/5VT  0002".</summary>
    public string? Identification { get; }

    /// <summary>The essential maps. Maps that belong to a patch only become available once it's in the working copy.</summary>
    public IReadOnlyList<ResolvedMap> Maps => _baseList.Select(WithPatchState).ToList();

    /// <summary>Whether any code patch was added in this session.</summary>
    public bool PatchesAddedThisSession => AlNlsAddedThisSession || LoadAxisAddedThisSession || Pressure5120AddedThisSession || FlexFuelAddedThisSession;

    // ---- Launch control / no-lift shift ----

    /// <summary>Whether the launch control / no-lift shift code is in the working copy.</summary>
    public bool AlNlsInstalled => AlNlsPatch.IsInstalled(Definition, Working);

    /// <summary>Whether the app added the patch in this session (as opposed to it being in the stock file).</summary>
    public bool AlNlsAddedThisSession => AlNlsInstalled && !AlNlsPatch.IsInstalled(Definition, Stock);

    /// <summary>Why the patch can't be added to the working copy, or null if it can.</summary>
    public string? AlNlsInstallProblem => AlNlsPatch.CheckCanInstall(Definition, Working);

    public void InstallAlNls()
    {
        AlNlsPatch.Install(Definition, Working);
        RebuildBaseline();
    }

    /// <summary>Removes a patch added in this session by restoring the stock bytes.</summary>
    public void RemoveAlNls()
    {
        if (!AlNlsAddedThisSession)
        {
            throw new InvalidOperationException("Only a patch added in this session can be removed.");
        }
        foreach (var (offset, length) in AlNlsPatch.Regions)
        {
            Working.WriteBytes(offset, Stock.Bytes.Slice(offset, length));
        }
        if (Definition.FindAll(AlNlsPatch.FtomnName).FirstOrDefault(t => t.IsSupported) is { } ftomn)
        {
            Working.WriteRaw(ftomn.Data, 0, 0, Stock.ReadRaw(ftomn.Data, 0, 0));
        }
        RebuildBaseline();
    }

    // ---- Flex fuel, stage 1 (ethanol sensor on an EGT input) ----

    public bool FlexFuelInstalled => FlexFuelPatch.IsInstalled(Working);

    public bool FlexFuelAddedThisSession => FlexFuelInstalled && !FlexFuelPatch.IsInstalled(Stock);

    public string? FlexFuelInstallProblem => FlexFuelPatch.CheckCanInstall(Definition, Working);

    public void InstallFlexFuel()
    {
        FlexFuelPatch.Install(Definition, Working);
        RebuildBaseline();
    }

    /// <summary>Removes the flex fuel patch added in this session: stock code, hook, settings space and CDATS.</summary>
    public void RemoveFlexFuel()
    {
        if (!FlexFuelAddedThisSession)
        {
            throw new InvalidOperationException("Only a patch added in this session can be removed.");
        }
        foreach (var (offset, length) in FlexFuelPatch.Regions)
        {
            Working.WriteBytes(offset, Stock.Bytes.Slice(offset, length));
        }
        if (Definition.FindAll(FlexFuelPatch.CdatsName).FirstOrDefault(t => t.IsSupported) is { } cdats)
        {
            Working.WriteRaw(cdats.Data, 0, 0, Stock.ReadRaw(cdats.Data, 0, 0));
        }
        RebuildBaseline();
    }

    // ---- 16-bit ignition load axis (load above 191%) ----

    public bool LoadAxisInstalled => LoadAxisPatch.IsInstalled(Working);

    public bool LoadAxisAddedThisSession => LoadAxisInstalled && !LoadAxisPatch.IsInstalled(Stock);

    public string? LoadAxisInstallProblem => LoadAxisPatch.CheckCanInstall(Definition, Working);

    public void InstallLoadAxis()
    {
        LoadAxisPatch.Install(Definition, Working);
        RebuildBaseline();
    }

    /// <summary>Goes back to the stock 8-bit axis. Edits to the 16-bit axis are lost; KFZW/KFZW2 values are kept.</summary>
    public void RemoveLoadAxis()
    {
        if (!LoadAxisAddedThisSession)
        {
            throw new InvalidOperationException("Only a patch added in this session can be removed.");
        }
        foreach (var (offset, length) in LoadAxisPatch.Regions)
        {
            Working.WriteBytes(offset, Stock.Bytes.Slice(offset, length));
        }
        RebuildBaseline();
    }

    // ---- MAP sensor and the 5120 patch ----

    public bool Pressure5120Installed => Pressure5120Patch.IsInstalled(Working);

    public bool Pressure5120AddedThisSession => Pressure5120Installed && !Pressure5120Patch.IsInstalled(Stock);

    public string? Pressure5120InstallProblem => Pressure5120Patch.CheckCanInstall(Definition, Working);

    /// <summary>The MAP sensor chosen for this tune. 3 and 4 bar need the 5120 patch, which choosing them adds.</summary>
    public MapSensor MapSensor { get; private set; }

    /// <summary>
    /// Chooses the MAP sensor. 3 or 4 bar adds the 5120 patch (if it isn't there yet); stock takes out a 5120
    /// patch added in this session. DSLGRAD/DSLOFS are written separately (<see cref="MapSensorScaling"/>).
    /// </summary>
    public void SetMapSensor(MapSensor sensor)
    {
        if (sensor == MapSensor)
        {
            return;
        }
        if (sensor == MapSensor.Stock)
        {
            if (Pressure5120Installed && !Pressure5120AddedThisSession)
            {
                throw new InvalidOperationException("The stock file already has the 5120 patch, so it can't be set back to the stock sensor here.");
            }
            if (Pressure5120AddedThisSession)
            {
                Pressure5120Patch.Remove(Definition, Working, Stock, Baseline);
                RebuildBaseline();
            }
        }
        else if (!Pressure5120Installed)
        {
            Pressure5120Patch.Install(Definition, Working);
            RebuildBaseline();
        }
        MapSensor = sensor;
    }

    private void RebuildBaseline()
    {
        var baseline = Stock.Clone();
        if (AlNlsAddedThisSession)
        {
            AlNlsPatch.Install(Definition, baseline);
        }
        if (LoadAxisAddedThisSession)
        {
            LoadAxisPatch.Install(Definition, baseline);
        }
        if (Pressure5120AddedThisSession)
        {
            Pressure5120Patch.Install(Definition, baseline);
        }
        if (FlexFuelAddedThisSession)
        {
            FlexFuelPatch.Install(Definition, baseline);
        }
        Baseline = baseline;
    }

    private ResolvedMap WithPatchState(ResolvedMap m)
    {
        if (!m.IsAvailable)
        {
            return m;
        }
        if (m.Map.RequiredPatch == PatchKind.AlNls && !AlNlsInstalled)
        {
            return m with { Problem = AlNlsPatch.NotInstalled };
        }
        if (m.Map.RequiredPatch == PatchKind.FlexFuel && !FlexFuelInstalled)
        {
            return m with { Problem = FlexFuelPatch.NotInstalled };
        }
        if (m.Map.RequiredPatch == PatchKind.LoadAxis16Bit && !LoadAxisInstalled)
        {
            return m with { Problem = LoadAxisPatch.NotInstalled };
        }

        var table = m.Table!;
        if (m.Map.Name is "KFZW" or "KFZW2" && LoadAxisInstalled)
        {
            if (LoadAxisPatch.SixteenBitVariant(Definition, m.Map.Name) is not { } sixteen)
            {
                return m with { Problem = "The definition has no 16-bit-load version of this map." };
            }
            table = sixteen;
        }
        if (Pressure5120Installed && _pressureDisplayFactors.Value is { } factors)
        {
            table = WithPressureScaling(table, factors);
        }
        return ReferenceEquals(table, m.Table) ? m : m with { Table = table };
    }

    /// <summary>Reads 5120-rescaled values so they still show the same real-world number.</summary>
    private static XdfTable WithPressureScaling(XdfTable table, IReadOnlyDictionary<int, double> factors)
    {
        static XdfAxis? Axis(XdfAxis? axis, IReadOnlyDictionary<int, double> factors) =>
            axis?.Data is { } d && factors.TryGetValue(d.Address, out var f) ? axis with { Math = axis.Math.WithInputScaled(f) } : axis;

        var math = factors.TryGetValue(table.Data.Address, out var factor) ? table.Math.WithInputScaled(factor) : table.Math;
        var x = Axis(table.XAxis, factors);
        var y = Axis(table.YAxis, factors);
        return ReferenceEquals(math, table.Math) && ReferenceEquals(x, table.XAxis) && ReferenceEquals(y, table.YAxis)
            ? table
            : table with { Math = math, XAxis = x, YAxis = y };
    }

    /// <summary>
    /// Opens any 1 MB ME7.1 file as the base for editing: stock, another software version or an already modified file.
    /// Only a wrong size is refused. A missing or different part number, a software version that doesn't match the
    /// definition, or maps that don't look right at the definition's addresses are listed in <see cref="OpenWarnings"/>
    /// for you to judge. Checksums are checked separately, see <see cref="Checksums.ChecksumGate"/>.
    /// </summary>
    public static TuneSession Open(string stockPath, XdfDefinition definition)
    {
        var image = RomImage.Load(stockPath);
        if (image.Length != RomImage.Me71FlashSize)
        {
            throw new InvalidDataException($"Expected a 1 MB (1,048,576 byte) ME7.1 image, but the file is {image.Length:N0} bytes.");
        }
        if (definition.ImageSize != 0 && definition.ImageSize != image.Length)
        {
            throw new InvalidDataException($"The definition describes a {definition.ImageSize:N0} byte image, but the file is {image.Length:N0} bytes.");
        }

        var warnings = new List<string>();
        var id = image.FindIdentification();
        if (id is null)
        {
            warnings.Add("No 8D0907551 part number was found in the file (it may have been changed or removed). Make sure the definition matches this file.");
        }
        else if (!id.StartsWith("8D0907551M", StringComparison.Ordinal))
        {
            warnings.Add($"The file identifies as {id}, not an 8D0907551M. Make sure the definition matches this file.");
        }

        var version = id is null ? null : TrailingVersion(id);
        var defVersion = TrailingVersion(definition.Title);
        if (version is not null && defVersion is not null && version != defVersion)
        {
            warnings.Add($"The file is software version {version} but the definition says {defVersion}. If the addresses differ, maps will read wrong values.");
        }

        var session = new TuneSession(stockPath, image, definition, id);
        warnings.AddRange(session.DefinitionFitProblems());
        session.OpenWarnings = warnings;
        return session;
    }

    /// <summary>Things to double-check about this file and definition, found when it was opened.</summary>
    public IReadOnlyList<string> OpenWarnings { get; private set; } = [];

    /// <summary>
    /// A quick test that the definition fits the file: axes of a few core maps must rise, as every real ME7 axis does.
    /// Falling or flat axes usually mean the addresses are for a different software version.
    /// </summary>
    internal IReadOnlyList<string> DefinitionFitProblems()
    {
        var bad = new List<string>();
        foreach (var name in new[] { "KFZW", "KFMIRL", "LDRXN", "MLHFM", "KFLDRL" })
        {
            if (!TryGetTable(name, out var table))
            {
                continue;
            }
            foreach (var (axis, count) in new[] { (table.XAxis, table.Columns), (table.YAxis, table.Rows) })
            {
                if (axis?.Data is null || count < 3)
                {
                    continue;
                }
                var values = MapValues.ReadAxis(Working, axis, count);
                if (values.Any(double.IsNaN) || values.Zip(values.Skip(1)).Any(p => p.Second <= p.First))
                {
                    bad.Add(name);
                    break;
                }
            }
        }
        return bad.Count == 0
            ? []
            : [$"These maps' axes don't rise at the definition's addresses: {string.Join(", ", bad.Distinct())}. The definition probably doesn't match this file's software version."];
    }

    public ResolvedMap Get(string name) =>
        _baseMaps.TryGetValue(name, out var map) ? WithPatchState(map) : throw new KeyNotFoundException($"{name} is not a map in this definition");

    public bool TryGetTable(string name, out XdfTable table)
    {
        if (_baseMaps.TryGetValue(name, out var found) && WithPatchState(found) is { IsAvailable: true } map)
        {
            table = map.Table!;
            return true;
        }
        table = null!;
        return false;
    }

    /// <summary>Values before your edits: the stock file, plus any patch added in this session.</summary>
    public double[,] ReadStock(string name) => MapValues.Read(Baseline, RequireTable(name));

    public double[,] ReadWorking(string name) => MapValues.Read(Working, RequireTable(name));

    public IReadOnlyList<double> XAxis(string name)
    {
        var table = RequireTable(name);
        return MapValues.ReadAxis(Working, table.XAxis, table.Columns);
    }

    public IReadOnlyList<double> YAxis(string name)
    {
        var table = RequireTable(name);
        return MapValues.ReadAxis(Working, table.YAxis, table.Rows);
    }

    /// <summary>Sets one cell in real units and returns the value actually stored after rounding.</summary>
    public double SetValue(string name, int row, int col, double value) =>
        MapValues.WriteCell(Working, RequireTable(name), row, col, value);

    public void RevertToStock(string name)
    {
        var table = RequireTable(name);
        for (var r = 0; r < table.Rows; r++)
        {
            for (var c = 0; c < table.Columns; c++)
            {
                Working.WriteRaw(table.Data, r, c, Baseline.ReadRaw(table.Data, r, c));
            }
        }
    }

    public int ChangedCellCount(string name)
    {
        var table = RequireTable(name);
        var count = 0;
        for (var r = 0; r < table.Rows; r++)
        {
            for (var c = 0; c < table.Columns; c++)
            {
                if (Working.ReadRaw(table.Data, r, c) != Baseline.ReadRaw(table.Data, r, c))
                {
                    count++;
                }
            }
        }
        return count;
    }

    /// <summary>Maps whose values differ from stock, with how many cells changed.</summary>
    public IReadOnlyList<(string Name, int ChangedCells)> Changes() =>
        Maps.Where(m => m.IsAvailable)
            .Select(m => (m.Map.Name, ChangedCellCount(m.Map.Name)))
            .Where(c => c.Item2 > 0)
            .ToList();

    /// <summary>
    /// True when bytes outside the essential maps differ from the baseline (stock plus added patches). The app only writes essential maps,
    /// so this should never happen; it guards against bugs.
    /// </summary>
    public bool HasChangesOutsideEssentialMaps()
    {
        var allowed = new bool[Stock.Length];
        foreach (var data in EditableRegions())
        {
            for (var r = 0; r < data.Rows; r++)
            {
                for (var c = 0; c < data.Columns; c++)
                {
                    var offset = data.Address + data.OffsetOf(r, c);
                    for (var i = 0; i < data.ElementSizeBytes; i++)
                    {
                        allowed[offset + i] = true;
                    }
                }
            }
        }
        // Patches added in this session are already in Baseline, so their bytes don't show up as differences.
        var stock = Baseline.Bytes;
        var working = Working.Bytes;
        for (var i = 0; i < stock.Length; i++)
        {
            if (stock[i] != working[i] && !allowed[i])
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>The data of every available map plus the stored axes those maps read (axes can be edited too).</summary>
    public IEnumerable<EmbeddedData> EditableRegions()
    {
        foreach (var map in Maps.Where(m => m.IsAvailable))
        {
            yield return map.Table!.Data;
            if (map.Table.XAxis?.Data is { } x)
            {
                yield return x;
            }
            if (map.Table.YAxis?.Data is { } y)
            {
                yield return y;
            }
        }
    }

    /// <summary>Stored axes (by address) whose values differ from the baseline.</summary>
    public IReadOnlyList<EmbeddedData> ChangedAxes()
    {
        var seen = new HashSet<int>();
        var changed = new List<EmbeddedData>();
        foreach (var map in Maps.Where(m => m.IsAvailable))
        {
            foreach (var axis in new[] { map.Table!.XAxis?.Data, map.Table.YAxis?.Data })
            {
                if (axis is null || !seen.Add(axis.Address))
                {
                    continue;
                }
                if (Enumerable.Range(0, axis.Columns).Any(i => Working.ReadRaw(axis, 0, i) != Baseline.ReadRaw(axis, 0, i)))
                {
                    changed.Add(axis);
                }
            }
        }
        return changed;
    }

    /// <summary>Puts a stored axis back to its baseline values (maps' values are left as they are).</summary>
    public void RevertAxis(EmbeddedData axis)
    {
        for (var i = 0; i < axis.Columns; i++)
        {
            Working.WriteRaw(axis, 0, i, Baseline.ReadRaw(axis, 0, i));
        }
    }

    private XdfTable RequireTable(string name)
    {
        var map = Get(name);
        if (!map.IsAvailable)
        {
            throw new InvalidOperationException($"{name} can't be edited: {map.Problem}");
        }
        return map.Table!;
    }

    /// <summary>"... 0002" -> "0002"; "8D0907551M-0002" -> "0002".</summary>
    internal static string? TrailingVersion(string text)
    {
        var trimmed = text.TrimEnd();
        var i = trimmed.Length;
        while (i > 0 && char.IsDigit(trimmed[i - 1]))
        {
            i--;
        }
        var digits = trimmed[i..];
        return digits.Length == 4 ? digits : null;
    }
}
