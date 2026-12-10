using System.IO;
using System.Text.Json;

namespace BlueDrop;

internal sealed class AppSettings
{
    public string SaveDirectory { get; set; } = GetDefaultSaveDirectory();
    public bool AutoAccept { get; set; } = true;
    public bool KeepDiscoverable { get; set; } = false;
    public string InstallId { get; set; } = string.Empty;
    public bool InstallReported { get; set; } = false;

    private static string SettingsFilePath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BlueDrop", "settings.json");

    public static string GetDefaultSaveDirectory()
    {
        string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string downloads = Path.Combine(userProfile, "Downloads", "Bluetooth");
        return downloads;
    }

    public static AppSettings Load()
    {
        AppSettings? settings = null;
        try
        {
            if (File.Exists(SettingsFilePath))
            {
                string json = File.ReadAllText(SettingsFilePath);
                settings = JsonSerializer.Deserialize<AppSettings>(json);
            }
        }
        catch
        {
            // Fallback to defaults
        }

        bool needsSave = settings is null;
        settings ??= new AppSettings();

        if (string.IsNullOrWhiteSpace(settings.SaveDirectory))
        {
            settings.SaveDirectory = GetDefaultSaveDirectory();
            needsSave = true;
        }

        if (string.IsNullOrWhiteSpace(settings.InstallId))
        {
            settings.InstallId = Guid.NewGuid().ToString("N");
            settings.InstallReported = false;
            needsSave = true;
        }

        if (needsSave)
        {
            settings.Save();
        }

        return settings;
    }

    public void Save()
    {
        try
        {
            string? dir = Path.GetDirectoryName(SettingsFilePath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }
            string json = JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(SettingsFilePath, json);
        }
        catch
        {
            // Ignore settings write failure
        }
    }
}
