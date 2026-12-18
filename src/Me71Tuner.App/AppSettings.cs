using System.IO;
using System.Text.Json;

namespace Me71Tuner.App;

/// <summary>Paths the app remembers between runs, stored in %AppData%\Kennfeld\settings.json (settings from the older %AppData%\Me71Tuner folder are read once).</summary>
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

    private static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Kennfeld", "settings.json");

    private static string OldFilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Me71Tuner", "settings.json");

    public static AppSettings Load()
    {
        try
        {
            var path = File.Exists(FilePath) ? FilePath : File.Exists(OldFilePath) ? OldFilePath : null;
            return path is not null
                ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path)) ?? new AppSettings()
                : new AppSettings();
        }
        catch (JsonException)
        {
            return new AppSettings();
        }
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
    }
}
