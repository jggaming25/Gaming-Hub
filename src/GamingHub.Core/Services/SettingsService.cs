using System.Text.Json;
using System.Text.Json.Serialization;
using GamingHub.Core.Models;

namespace GamingHub.Core.Services;

/// <summary>
/// Loads and persists application settings to %AppData%\GamingHub\settings.json.
/// </summary>
public sealed class SettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public string DataDirectory { get; }
    public string SettingsPath { get; }
    public AppSettings Settings { get; private set; } = new();

    public SettingsService()
    {
        DataDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "GamingHub");
        Directory.CreateDirectory(DataDirectory);
        SettingsPath = Path.Combine(DataDirectory, "settings.json");
        Load();
    }

    public void Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                string json = File.ReadAllText(SettingsPath);
                Settings = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions) ?? new AppSettings();
            }
        }
        catch
        {
            Settings = new AppSettings();
        }

        if (Settings.FirstEverLaunchUtc is null)
        {
            Settings.FirstEverLaunchUtc = Settings.FirstRunUtc == default ? DateTime.UtcNow : Settings.FirstRunUtc;
            Save();
        }
    }

    public void Save()
    {
        try
        {
            string json = JsonSerializer.Serialize(Settings, JsonOptions);
            File.WriteAllText(SettingsPath, json);
        }
        catch
        {
            // ignore persistence errors
        }
    }

    /// <summary>Schreibt die aktuellen Einstellungen als lesbare JSON-Datei.</summary>
    public void ExportTo(string path)
    {
        string json = JsonSerializer.Serialize(Settings, JsonOptions);
        File.WriteAllText(path, json);
    }

    /// <summary>Liest Einstellungen aus einer JSON-Datei und übernimmt sie sofort.</summary>
    public (bool Ok, string Error) ImportFrom(string path)
    {
        try
        {
            string json = File.ReadAllText(path);
            var imported = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
            if (imported is null)
                return (false, "Die Datei enthält keine gültigen Einstellungen.");

            // Pflichtfelder defensiv reparieren, damit ein manuell bearbeiteter
            // Export die App nicht in einen unbrauchbaren Zustand bringt.
            imported.CleanupScanPaths ??= new List<string>();
            imported.GamingModeCloseProcesses ??= new List<string>();
            if (imported.FirstEverLaunchUtc is null)
                imported.FirstEverLaunchUtc = Settings.FirstEverLaunchUtc ?? DateTime.UtcNow;
            if (imported.FirstRunUtc == default)
                imported.FirstRunUtc = Settings.FirstRunUtc;

            Settings = imported;
            Save();
            return (true, string.Empty);
        }
        catch (JsonException)
        {
            return (false, "Die Datei ist keine gültige Gaming-Hub-Einstellungsdatei.");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }
}
