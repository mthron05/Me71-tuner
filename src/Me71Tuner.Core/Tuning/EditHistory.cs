using Me71Tuner.Core.Rom;

namespace Me71Tuner.Core.Tuning;

/// <summary>A run of bytes that one edit changed.</summary>
public sealed record BytePatch(int Offset, byte[] Old, byte[] New);

/// <summary>One recorded edit: what it was, when, which maps it touched, and the bytes to put back.</summary>
public sealed record EditStep(string Description, DateTime At, IReadOnlyList<string> Maps, IReadOnlyList<BytePatch> Patches);

/// <summary>
/// Undo and redo for the working file. It compares the working image with a snapshot after each change, so every
/// kind of edit is covered (cells, range tools, linked maps, tool dialogs, patches) without each tool tracking its
/// own changes. Each step can also be written to a change log.
/// </summary>
public sealed class EditHistory
{
    private const int MaxSteps = 200;
    private readonly List<EditStep> _undo = [];
    private readonly List<EditStep> _redo = [];
    private byte[] _snapshot;

    public EditHistory(RomImage working)
    {
        _snapshot = working.Bytes.ToArray();
    }

    public bool CanUndo => _undo.Count > 0;

    public bool CanRedo => _redo.Count > 0;

    public string? NextUndo => _undo.Count > 0 ? _undo[^1].Description : null;

    public string? NextRedo => _redo.Count > 0 ? _redo[^1].Description : null;

    public IReadOnlyList<EditStep> Steps => _undo;

    /// <summary>Records whatever changed since the last snapshot as one step. Returns it, or null if nothing changed.</summary>
    public EditStep? Record(TuneSession session, string description)
    {
        var now = session.Working.Bytes;
        var patches = Diff(_snapshot, now);
        if (patches.Count == 0)
        {
            return null;
        }
        var step = new EditStep(description, DateTime.Now, MapsTouched(session, patches), patches);
        _undo.Add(step);
        if (_undo.Count > MaxSteps)
        {
            _undo.RemoveAt(0);
        }
        _redo.Clear();
        _snapshot = now.ToArray();
        return step;
    }

    public EditStep? Undo(TuneSession session)
    {
        Record(session, "Edit");
        if (_undo.Count == 0)
        {
            return null;
        }
        var step = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        foreach (var p in step.Patches)
        {
            session.Working.WriteBytes(p.Offset, p.Old);
        }
        _redo.Add(step);
        _snapshot = session.Working.Bytes.ToArray();
        return step;
    }

    public EditStep? Redo(TuneSession session)
    {
        if (_redo.Count == 0)
        {
            return null;
        }
        var step = _redo[^1];
        _redo.RemoveAt(_redo.Count - 1);
        foreach (var p in step.Patches)
        {
            session.Working.WriteBytes(p.Offset, p.New);
        }
        _undo.Add(step);
        _snapshot = session.Working.Bytes.ToArray();
        return step;
    }

    /// <summary>Forgets all steps (for example after a profile replaces every edit) and takes a new snapshot.</summary>
    public void Reset(RomImage working)
    {
        _undo.Clear();
        _redo.Clear();
        _snapshot = working.Bytes.ToArray();
    }

    /// <summary>A change log line: time, description, maps.</summary>
    public static string LogLine(EditStep step, string verb = "") =>
        $"{step.At:yyyy-MM-dd HH:mm:ss}  {verb}{step.Description}  [{string.Join(", ", step.Maps)}]  {step.Patches.Sum(p => p.New.Length)} byte(s)";

    private static List<BytePatch> Diff(byte[] before, ReadOnlySpan<byte> after)
    {
        var patches = new List<BytePatch>();
        var n = Math.Min(before.Length, after.Length);
        var i = 0;
        while (i < n)
        {
            if (before[i] == after[i])
            {
                i++;
                continue;
            }
            var start = i;
            // Join runs separated by short equal gaps so one map edit stays one patch.
            var end = i;
            while (i < n && (before[i] != after[i] || (i - end) < 8))
            {
                if (before[i] != after[i])
                {
                    end = i;
                }
                i++;
            }
            var length = end - start + 1;
            patches.Add(new BytePatch(start, before.AsSpan(start, length).ToArray(), after.Slice(start, length).ToArray()));
            i = end + 1;
        }
        return patches;
    }

    private static List<string> MapsTouched(TuneSession session, IReadOnlyList<BytePatch> patches)
    {
        var names = new List<string>();
        foreach (var map in session.Maps.Where(m => m.IsAvailable))
        {
            var d = map.Table!.Data;
            var start = d.Address;
            var end = start + (d.Count * d.ElementSizeBytes);
            if (patches.Any(p => p.Offset < end && p.Offset + p.New.Length > start))
            {
                names.Add(map.Map.Name);
            }
        }
        if (names.Count == 0)
        {
            names.Add("axes or patch code");
        }
        return names;
    }
}
