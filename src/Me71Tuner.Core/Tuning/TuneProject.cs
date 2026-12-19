using System.Text.Json;
using System.Text.Json.Serialization;

namespace Me71Tuner.Core.Tuning;

/// <summary>
/// Everything needed to pick up where you left off: the base file and XDF, your edits (stored like a profile, so the
/// base file itself is never changed), the car setup, the map you were on, the logs you had loaded and the tool
/// settings. Saved as one .me71project.json file.
/// </summary>
public sealed class TuneProject
{
    public const string Extension = ".me71project.json";

    public int FormatVersion { get; set; } = 1;

    public string Name { get; set; } = "";

    public string Notes { get; set; } = "";

    public DateTimeOffset SavedAt { get; set; }

    public string BasePath { get; set; } = "";

    public string XdfPath { get; set; } = "";

    /// <summary>The edits on top of the base file, patches included. Null until something is saved.</summary>
    public TuneProfile? Edits { get; set; }

    /// <summary>The car setup page as last applied or saved in this project.</summary>
    public CarSetup? CarSetup { get; set; }

    public string? SelectedMap { get; set; }

    public List<string> LogPaths { get; set; } = [];

    public string? LastSavedPath { get; set; }

    public bool UpdateLinkedMaps { get; set; } = true;

    public bool MirrorCamMaps { get; set; }

    /// <summary>The cold start tool's temperature/factor text and ethanol content.</summary>
    public string? ColdStartPoints { get; set; }

    public double? EthanolPercent { get; set; }

    /// <summary>What was typed in the Auto-tune window (box name -> text), so the targets come back with the project.</summary>
    public Dictionary<string, string>? AutoTuneInputs { get; set; }

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    /// <summary>Saves through a temporary file so a crash mid-save never leaves a half-written project.</summary>
    public void Save(string path)
    {
        SavedAt = DateTimeOffset.Now;
        var dir = Path.GetDirectoryName(Path.GetFullPath(path))!;
        Directory.CreateDirectory(dir);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(this, Json));
        File.Move(temp, path, overwrite: true);
    }

    public static TuneProject Load(string path) =>
        JsonSerializer.Deserialize<TuneProject>(File.ReadAllText(path), Json) ?? throw new InvalidDataException("Not a project file.");

    /// <summary>A file name made from the project name (characters Windows doesn't allow are replaced).</summary>
    public static string FileNameFor(string name)
    {
        var bad = Path.GetInvalidFileNameChars().Concat(['<', '>', ':', '"', '/', '\\', '|', '?', '*']).ToHashSet();
        var clean = new string(name.Trim().Select(c => bad.Contains(c) ? '_' : c).ToArray());
        return (clean.Length == 0 ? "Project" : clean) + Extension;
    }

    /// <summary>Records the session's current edits.</summary>
    public void CaptureFrom(TuneSession session) => Edits = TuneProfile.Capture(session, Name, "Project autosave");

    /// <summary>Puts the project's edits back onto a freshly opened session. Returns warnings.</summary>
    public IReadOnlyList<string> RestoreTo(TuneSession session) => Edits is null ? [] : Edits.ApplyTo(session);
}
