using System.IO;
using System.Text.Json;

namespace Me71Tuner.App;

/// <summary>Paths the app remembers between runs, stored in %AppData%\ME7 Workshop\settings.json (settings from the older Kennfeld and Me71Tuner folders are read once).</summary>
public sealed class AppSettings
{
    public string? Me7SumPath { get; set; }

    public string? NefMotoPath { get; set; }

    public string? Me7LoggerPath { get; set; }

    public string? EcuxPlotPath { get; set; }

    /// <summary>ecuflash.exe, when it isn't in the app's own "flasher" folder.</summary>
    public string? EcuflashPath { get; set; }

    /// <summary>The ME7Logger log config (.cfg) last prepared or used.</summary>
    public string? LoggerConfigPath { get; set; }

    /// <summary>Connection options for ME7Logger, e.g. "-p COM3" or "-f".</summary>
    public string? LoggerPortArgs { get; set; }

    public string? LastStockPath { get; set; }

    public string? LastXdfPath { get; set; }

    /// <summary>The XDF whose list of corrected entries was last shown, so it isn't shown on every open.</summary>
    public string? CorrectionsShownFor { get; set; }

    /// <summary>Project files, most recent first.</summary>
    public List<string> RecentProjects { get; set; } = [];

    /// <summary>The project open when the app last closed.</summary>
    public string? LastProjectPath { get; set; }

    /// <summary>Open the last project again when the app starts.</summary>
    public bool ReopenLastProject { get; set; } = true;

    public void AddRecentProject(string path)
    {
        RecentProjects.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        RecentProjects.Insert(0, path);
        if (RecentProjects.Count > 12)
        {
            RecentProjects.RemoveRange(12, RecentProjects.Count - 12);
        }
        LastProjectPath = path;
    }

    /// <summary>Folder name under %AppData% and Documents.</summary>
    public const string FolderName = "ME7 Workshop";

    /// <summary>Names the app had before; their settings and projects carry over.</summary>
    private static readonly string[] OldFolderNames = ["Kennfeld", "Me71Tuner"];

    private static string AppData => Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

    private static string FilePath => Path.Combine(AppData, FolderName, "settings.json");

    public static AppSettings Load()
    {
        try
        {
            var path = File.Exists(FilePath)
                ? FilePath
                : OldFolderNames.Select(n => Path.Combine(AppData, n, "settings.json")).FirstOrDefault(File.Exists);
            var settings = path is not null
                ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path)) ?? new AppSettings()
                : new AppSettings();
            settings.MoveOldProjects();
            return settings;
        }
        catch (JsonException)
        {
            return new AppSettings();
        }
    }

    /// <summary>
    /// Moves Documents\Kennfeld (projects and their change logs) to Documents\ME7 Workshop the first time the renamed
    /// app runs, and points the recent-project list at the new place. Leaves everything alone if it can't move.
    /// </summary>
    private void MoveOldProjects()
    {
        var documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        var target = Path.Combine(documents, FolderName);
        var old = Path.Combine(documents, "Kennfeld");
        if (Directory.Exists(target) || !Directory.Exists(old))
        {
            return;
        }
        try
        {
            Directory.Move(old, target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return;
        }
        string Fix(string p) => p.StartsWith(old + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            ? target + p[old.Length..]
            : p;
        RecentProjects = RecentProjects.Select(Fix).ToList();
        if (LastProjectPath is not null)
        {
            LastProjectPath = Fix(LastProjectPath);
        }
        try
        {
            Save();
        }
        catch (IOException)
        {
        }
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
    }
}
