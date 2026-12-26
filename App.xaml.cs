using System.IO;
using ArchCommander.Services;
using Microsoft.UI.Xaml;

namespace ArchCommander;

public partial class App : Application
{
    public static Window? MainWindow { get; private set; }

    /// <summary>Включены ли анимации интерфейса (настройка «Вид → Анимации»).</summary>
    public static bool AnimationsEnabled { get; set; } = true;

    /// <summary>
    /// Тема, выбранная пользователем. Её же получают диалоги
    /// и дополнительные окна, чтобы оформление совпадало с главным окном.
    /// </summary>
    public static ElementTheme CurrentTheme { get; set; } = ElementTheme.Default;

    /// <summary>Режим темы: System / Light / Dark / Amoled / NewYear.</summary>
    public static AppThemeMode ThemeMode { get; set; } = AppThemeMode.System;

    /// <summary>Включены ли эффекты прозрачности (Mica/Acrylic) в главном и дополнительных окнах.</summary>
    public static bool TransparencyEnabled { get; set; } = true;

    /// <summary>Оформление (тема/прозрачность) изменилось — дополнительные окна обновляют вид.</summary>
    public static event EventHandler? AppearanceChanged;

    public static void NotifyAppearanceChanged() => AppearanceChanged?.Invoke(null, EventArgs.Empty);

    public App()
    {
        InitializeComponent();

        UnhandledException += (_, e) =>
        {
            LogError("XamlUnhandled", e.Exception);
        };

        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            LogError("AppDomain", e.ExceptionObject as Exception);
        };

        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            LogError("Task", e.Exception);
        };
    }

    private static void LogError(string source, Exception? exception)
    {
        try
        {
            string path = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "ArchCommander", "crash.log");

            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.AppendAllText(path,
                $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{source}] {exception}\n\n");
        }
        catch
        {
            // логирование не должно мешать
        }
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        MainWindow = new MainWindow();
        MainWindow.Activate();
    }

    /// <summary>Режимы оформления (хранятся в настройках как строки).</summary>
    public static readonly string[] ThemeSettings = ["System", "Light", "Dark", "Amoled", "NewYear"];

    public static AppThemeMode ParseThemeMode(string? theme) => ThemeService.Parse(theme);

    public static ElementTheme ParseTheme(string? theme) =>
        ThemeService.ToElementTheme(ThemeService.Parse(theme));

    /// <summary>Каталог активной панели главного окна.</summary>
    public static string ActivePanelPath => (MainWindow as ArchCommander.MainWindow)?.ActivePanelPath ?? string.Empty;

    /// <summary>Файлы, выбранные в активной панели.</summary>
    public static IReadOnlyList<string> ActivePanelSelectedFiles =>
        (MainWindow as ArchCommander.MainWindow)?.ActivePanelSelectedFiles ?? Array.Empty<string>();
}
