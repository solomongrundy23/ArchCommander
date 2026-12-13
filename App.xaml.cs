using Microsoft.UI.Xaml;

namespace ArchCommander;

public partial class App : Application
{
    public static Window? MainWindow { get; private set; }

    /// <summary>Включены ли анимации интерфейса (настройка «Вид → Анимации»).</summary>
    public static bool AnimationsEnabled { get; set; } = true;

    /// <summary>
    /// Тема, выбранная пользователем (System/Light/Dark). Её же получают диалоги
    /// и дополнительные окна, чтобы оформление совпадало с главным окном.
    /// </summary>
    public static ElementTheme CurrentTheme { get; set; } = ElementTheme.Default;

    public App()
    {
        InitializeComponent();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        MainWindow = new MainWindow();
        MainWindow.Activate();
    }

    public static ElementTheme ParseTheme(string? theme) => theme switch
    {
        "Light" => ElementTheme.Light,
        "Dark" => ElementTheme.Dark,
        _ => ElementTheme.Default
    };

    /// <summary>Каталог активной панели главного окна.</summary>
    public static string ActivePanelPath => (MainWindow as ArchCommander.MainWindow)?.ActivePanelPath ?? string.Empty;

    /// <summary>Файлы, выбранные в активной панели.</summary>
    public static IReadOnlyList<string> ActivePanelSelectedFiles =>
        (MainWindow as ArchCommander.MainWindow)?.ActivePanelSelectedFiles ?? Array.Empty<string>();
}
