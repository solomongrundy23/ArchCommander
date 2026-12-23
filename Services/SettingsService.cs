using System.Text.Json;

namespace ArchCommander.Services;

public sealed class AppSettings
{
    public string LeftPath { get; set; } = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    public string RightPath { get; set; } = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    public bool LeftShowHidden { get; set; }
    public bool RightShowHidden { get; set; }
    public string LeftSort { get; set; } = "Name";
    public bool LeftSortDesc { get; set; }
    public string RightSort { get; set; } = "Name";
    public bool RightSortDesc { get; set; }
    public int WindowWidth { get; set; } = 1320;
    public int WindowHeight { get; set; } = 840;
    public int WindowX { get; set; } = -1;
    public int WindowY { get; set; } = -1;
    public bool WindowMaximized { get; set; }
    public List<string> Favorites { get; set; } = new();

    /// <summary>System | Light | Dark</summary>
    public string Theme { get; set; } = "System";

    /// <summary>Эффекты прозрачности (Mica/Acrylic) и полупрозрачные поверхности.</summary>
    public bool TransparencyEnabled { get; set; } = true;

    /// <summary>Анимации интерфейса.</summary>
    public bool AnimationsEnabled { get; set; } = true;

    /// <summary>Уведомления о завершении операций.</summary>
    public bool NotificationsEnabled { get; set; } = true;

    /// <summary>Язык интерфейса: "auto" (как в системе) или код из Localization.Languages.</summary>
    public string Language { get; set; } = "auto";
}

public static class SettingsService
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true
    };

    public static string SettingsDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ArchCommander");

    public static string SettingsPath => Path.Combine(SettingsDirectory, "settings.json");

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                string json = File.ReadAllText(SettingsPath);
                var settings = JsonSerializer.Deserialize<AppSettings>(json, Options);
                if (settings is not null)
                {
                    EnsureDefaults(settings);
                    return settings;
                }
            }
        }
        catch
        {
            // повреждённый файл настроек — используем значения по умолчанию
        }

        var fresh = new AppSettings();
        EnsureDefaults(fresh);
        return fresh;
    }

    public static void Save(AppSettings settings)
    {
        try
        {
            Directory.CreateDirectory(SettingsDirectory);
            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(settings, Options));
        }
        catch
        {
            // сохранение настроек не должно ронять приложение
        }
    }

    private static void EnsureDefaults(AppSettings settings)
    {
        settings.Favorites ??= new List<string>();

        if (string.IsNullOrWhiteSpace(settings.Theme) ||
            (settings.Theme is not ("System" or "Light" or "Dark" or "Amoled" or "NewYear")))
        {
            settings.Theme = "System";
        }

        if (settings.Favorites.Count == 0)
        {
            foreach (var folder in new[]
                     {
                         Environment.SpecialFolder.DesktopDirectory,
                         Environment.SpecialFolder.MyDocuments,
                         Environment.SpecialFolder.UserProfile
                     })
            {
                string path = Environment.GetFolderPath(folder);
                if (!string.IsNullOrEmpty(path)) settings.Favorites.Add(path);
            }

            string downloads = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            if (Directory.Exists(downloads)) settings.Favorites.Add(downloads);
        }

        settings.Favorites = settings.Favorites.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }
}
