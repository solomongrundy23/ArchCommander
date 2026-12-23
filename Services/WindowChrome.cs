using System.IO;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Windows.UI;

namespace ArchCommander.Services;

/// <summary>Иконка и оформление заголовка окна (для unpackaged-приложений задаётся явно).</summary>
public static class WindowChrome
{
    public static bool IsLight(ElementTheme theme) => theme switch
    {
        ElementTheme.Light => true,
        ElementTheme.Dark => false,
        _ => Application.Current.RequestedTheme == ApplicationTheme.Light
    };

    /// <summary>
    /// Иконка окна под тему: на светлой теме — тёмное исполнение,
    /// на тёмной — светлое (файлы Assets\ArchCommander.onLight/onDark.ico).
    /// </summary>
    public static void SetIcon(Window window, bool light)
    {
        try
        {
            string name = light ? "ArchCommander.onLight.ico" : "ArchCommander.onDark.ico";
            string icon = Path.Combine(AppContext.BaseDirectory, "Assets", name);
            if (!File.Exists(icon))
            {
                icon = Path.Combine(AppContext.BaseDirectory, "Assets", "ArchCommander.ico");
            }

            if (File.Exists(icon))
            {
                window.AppWindow.SetIcon(icon);
            }
        }
        catch
        {
            // иконка не критична
        }
    }

    public static void ApplyTitleBar(Window window, bool light)
    {
        try
        {
            var titleBar = window.AppWindow.TitleBar;
            ThemePalette palette = ThemeService.GetPalette(ThemeService.Mode, light);
            bool custom = palette.IsCustom;

            Color background = custom
                ? palette.Page
                : light
                    ? Color.FromArgb(0xFF, 0xF3, 0xF3, 0xF3)
                    : Color.FromArgb(0xFF, 0x20, 0x20, 0x20);
            Color foreground = custom
                ? palette.TextPrimary
                : light
                    ? Color.FromArgb(0xFF, 0x1A, 0x1A, 0x1A)
                    : Color.FromArgb(0xFF, 0xF2, 0xF2, 0xF2);
            Color inactiveForeground = custom
                ? palette.TextSecondary
                : light
                    ? Color.FromArgb(0xFF, 0x6A, 0x6A, 0x6A)
                    : Color.FromArgb(0xFF, 0xA0, 0xA0, 0xA0);
            Color hover = custom
                ? Color.FromArgb(0x22, palette.TextPrimary.R, palette.TextPrimary.G, palette.TextPrimary.B)
                : light
                    ? Color.FromArgb(0x22, 0x00, 0x00, 0x00)
                    : Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF);
            Color pressed = custom
                ? Color.FromArgb(0x33, palette.TextPrimary.R, palette.TextPrimary.G, palette.TextPrimary.B)
                : light
                    ? Color.FromArgb(0x33, 0x00, 0x00, 0x00)
                    : Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF);
            Color transparent = Color.FromArgb(0x00, 0x00, 0x00, 0x00);

            titleBar.BackgroundColor = background;
            titleBar.ForegroundColor = foreground;
            titleBar.InactiveBackgroundColor = background;
            titleBar.InactiveForegroundColor = inactiveForeground;

            titleBar.ButtonBackgroundColor = transparent;
            titleBar.ButtonInactiveBackgroundColor = transparent;
            titleBar.ButtonForegroundColor = foreground;
            titleBar.ButtonInactiveForegroundColor = inactiveForeground;
            titleBar.ButtonHoverBackgroundColor = hover;
            titleBar.ButtonHoverForegroundColor = foreground;
            titleBar.ButtonPressedBackgroundColor = pressed;
            titleBar.ButtonPressedForegroundColor = foreground;
        }
        catch
        {
            // на старых версиях Windows настройка заголовка недоступна
        }
    }

    public static void Apply(Window window, bool light)
    {
        SetIcon(window, light);
        ApplyTitleBar(window, light);
    }
}
