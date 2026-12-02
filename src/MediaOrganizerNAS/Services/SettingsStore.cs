using System.IO;
using System.Text.Json;
using MediaOrganizerNAS.Models;

namespace MediaOrganizerNAS.Services;

/// <summary>
/// Carica e salva la configurazione in %AppData%\MediaOrganizerNAS\settings.json.
/// </summary>
public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    public string SettingsDirectory { get; }
    public string SettingsFilePath { get; }
    public string LogsDirectory { get; }

    public SettingsStore(string? baseDirectory = null)
    {
        SettingsDirectory = baseDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "MediaOrganizerNAS");
        SettingsFilePath = Path.Combine(SettingsDirectory, "settings.json");
        LogsDirectory = Path.Combine(SettingsDirectory, "logs");
    }

    public AppSettings Load()
    {
        try
        {
            if (File.Exists(SettingsFilePath))
            {
                string json = File.ReadAllText(SettingsFilePath);
                var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                if (loaded is not null)
                {
                    Normalize(loaded);
                    return loaded;
                }
            }
        }
        catch
        {
            // Se il file di configurazione è corrotto, riparti dai default sicuri.
        }

        var defaults = new AppSettings();
        Normalize(defaults);
        return defaults;
    }

    public void Save(AppSettings settings)
    {
        Normalize(settings);
        Directory.CreateDirectory(SettingsDirectory);
        string json = JsonSerializer.Serialize(settings, JsonOptions);
        string tempPath = SettingsFilePath + ".tmp";
        File.WriteAllText(tempPath, json);
        File.Move(tempPath, SettingsFilePath, overwrite: true);
    }

    private static void Normalize(AppSettings settings)
    {
        settings.SourceDirectories = settings.SourceDirectories
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        settings.PhotoExtensions = NormalizeExtensions(settings.PhotoExtensions);
        settings.VideoExtensions = NormalizeExtensions(settings.VideoExtensions);

        if (settings.WatchDebounceSeconds < 2)
        {
            settings.WatchDebounceSeconds = 2;
        }
    }

    private static List<string> NormalizeExtensions(IEnumerable<string> extensions) =>
        extensions
            .Where(e => !string.IsNullOrWhiteSpace(e))
            .Select(e => e.Trim().StartsWith('.') ? e.Trim().ToLowerInvariant() : "." + e.Trim().ToLowerInvariant())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
}
