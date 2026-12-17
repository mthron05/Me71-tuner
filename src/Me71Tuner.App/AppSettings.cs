using System.IO;
using System.Text.Json;

namespace Me71Tuner.App;

/// <summary>Paths the app remembers between runs, stored in %AppData%\Me71Tuner\settings.json.</summary>
public sealed class AppSettings
{
    public string? Me7SumPath { get; set; }

    public string? NefMotoPath { get; set; }

    public string? LastStockPath { get; set; }

    public string? LastXdfPath { get; set; }

    private static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Me71Tuner", "settings.json");

    public static AppSettings Load()
    {
        try
        {
            return File.Exists(FilePath)
                ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new AppSettings()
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
