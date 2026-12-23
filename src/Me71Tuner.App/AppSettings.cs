using System.IO;
using System.Text.Json;

namespace Me71Tuner.App;

/// <summary>Paths the app remembers between runs, stored in %AppData%\ME7 Workshop\settings.json (settings from the older Kennfeld and Me71Tuner folders are read once).</summary>
public sealed class AppSettings
{
    public string? Me7SumPath { get; set; }

    public string? LastStockPath { get; set; }

    public string? LastXdfPath { get; set; }

    /// <summary>The XDF whose list of corrected entries was last shown, so it isn't shown on every open.</summary>
    public string? CorrectionsShownFor { get; set; }

    /// <summary>Folder name under %AppData%.</summary>
    public const string FolderName = "ME7 Workshop";

    /// <summary>Names the app had before; their settings carry over.</summary>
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
            return settings;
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
