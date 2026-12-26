using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace ArchCommander.Services;

public enum AppThemeMode
{
    System,
    Light,
    Dark,
    Amoled,
    NewYear
}

/// <summary>Цветовая палитра темы (поверхности, текст, курсор, пометки).</summary>
public sealed class ThemePalette
{
    public bool IsLight { get; init; }
    public bool IsCustom { get; init; }
    public AppThemeMode Mode { get; init; }

    public Color Page { get; init; }
    public Color Panel { get; init; }
    public Color Bar { get; init; }
    public Color Tertiary { get; init; }
    public Color Border { get; init; }
    public Color TextPrimary { get; init; }
    public Color TextSecondary { get; init; }
    public Color Accent { get; init; }

    public Color ControlFill { get; init; }
    public Color ControlFillHover { get; init; }
    public Color ControlFillPressed { get; init; }
    public Color SelectionFill { get; init; }
    public Color SelectionText { get; init; }

    // строки списка файлов
    public Color CursorActive { get; init; }
    public Color CursorInactive { get; init; }
    public Color CursorText { get; init; }
    public Color CursorMuted { get; init; }
    public Color CursorBorder { get; init; }
    public Color NormalText { get; init; }
    public Color NormalMuted { get; init; }
    public Color MarkBackground { get; init; }
    public Color MarkText { get; init; }
    public Color MarkMuted { get; init; }
    public Color MarkCursorBorder { get; init; }
    public Color Stripe { get; init; }
}

/// <summary>
/// Темы оформления: системная, светлая, тёмная, AMOLED (чисто чёрная контрастная)
/// и новогодняя (тёмно-зелёная с красным акцентом). Для AMOLED и новогодней темы
/// дополнительно подменяются системные кисти WinUI через словарь переопределений приложения.
/// </summary>
public static class ThemeService
{
    public static AppThemeMode Mode { get; private set; } = AppThemeMode.System;

    public static bool IsCustom => Mode is AppThemeMode.Amoled or AppThemeMode.NewYear;

    private static ResourceDictionary? _overrideDictionary;

    public static AppThemeMode Parse(string? value) => value switch
    {
        "Light" => AppThemeMode.Light,
        "Dark" => AppThemeMode.Dark,
        "Amoled" => AppThemeMode.Amoled,
        "NewYear" => AppThemeMode.NewYear,
        _ => AppThemeMode.System
    };

    public static string ToSetting(AppThemeMode mode) => mode switch
    {
        AppThemeMode.Light => "Light",
        AppThemeMode.Dark => "Dark",
        AppThemeMode.Amoled => "Amoled",
        AppThemeMode.NewYear => "NewYear",
        _ => "System"
    };

    public static ElementTheme ToElementTheme(AppThemeMode mode) => mode switch
    {
        AppThemeMode.Light => ElementTheme.Light,
        AppThemeMode.Dark or AppThemeMode.Amoled or AppThemeMode.NewYear => ElementTheme.Dark,
        _ => ElementTheme.Default
    };

    public static ThemePalette GetPalette(AppThemeMode mode, bool systemLight)
    {
        ThemePalette palette;
        switch (mode)
        {
            case AppThemeMode.Amoled:
                palette = AmoledPalette();
                break;
            case AppThemeMode.NewYear:
                palette = NewYearPalette();
                break;
            case AppThemeMode.Light:
                palette = NormalPalette(light: true);
                break;
            case AppThemeMode.Dark:
                palette = NormalPalette(light: false);
                break;
            default:
                palette = NormalPalette(systemLight);
                break;
        }

        return palette;
    }

    public static Color CursorAccent(ThemePalette palette) => palette.Accent;

    /// <summary>
    /// Включает Mica/Acrylic для окна по тем же правилам, что и в главном окне:
    /// эффект работает при включённой прозрачности во всех темах, кроме AMOLED
    /// (она всегда остаётся абсолютно чёрной и непрозрачной).
    /// </summary>
    public static bool ApplyWindowBackdrop(Window window, bool transparencyEnabled)
    {
        bool allowEffects = transparencyEnabled && Mode != AppThemeMode.Amoled;

        try
        {
            if (allowEffects && DesktopAcrylicController.IsSupported())
            {
                window.SystemBackdrop = new DesktopAcrylicBackdrop();
            }
            else if (allowEffects && MicaController.IsSupported())
            {
                window.SystemBackdrop = new MicaBackdrop();
            }
            else
            {
                window.SystemBackdrop = null;
            }
        }
        catch
        {
            window.SystemBackdrop = null;
        }

        return window.SystemBackdrop is not null;
    }

    /// <summary>Цвет темы с заданной прозрачностью (для полупрозрачных поверхностей).</summary>
    public static Color WithAlpha(Color color, byte alpha) => Color.FromArgb(alpha, color.R, color.G, color.B);

    /// <summary>Полупрозрачная «панель» поверх Mica/Acrylic (как у панелей главного окна).</summary>
    public static Color TranslucentPanel(ThemePalette palette) => WithAlpha(palette.Panel, 0xB4);

    /// <summary>
    /// Применяет оформление к дополнительному окну (FTP, фоновые операции, просмотрщик):
    /// тема, backdrop, прозрачный/непрозрачный фон корня. Возвращает палитру и признак
    /// активной прозрачности (true — фон корня должен быть прозрачным).
    /// </summary>
    public static (ThemePalette Palette, bool Transparent) ApplySecondaryWindowAppearance(
        Window window, Panel root, ElementTheme theme)
    {
        root.RequestedTheme = theme;

        if (IsCustom)
        {
            // Сброс кэша ThemeResource: Light → Dark заставляет WinUI перечитать
            // переопределённые кисти выбранной темы.
            root.RequestedTheme = ElementTheme.Light;
            root.RequestedTheme = ElementTheme.Dark;
        }

        bool light = theme switch
        {
            ElementTheme.Light => true,
            ElementTheme.Dark => false,
            _ => Application.Current.RequestedTheme == ApplicationTheme.Light
        };

        ThemePalette palette = GetPalette(Mode, light);
        bool backdrop = ApplyWindowBackdrop(window, App.TransparencyEnabled);
        bool transparent = backdrop;

        root.Background = new SolidColorBrush(
            transparent ? Color.FromArgb(0x00, 0x00, 0x00, 0x00) : palette.Page);

        return (palette, transparent);
    }

    private static Color Rgb(byte r, byte g, byte b, byte a = 0xFF) => Color.FromArgb(a, r, g, b);

    private static ThemePalette NormalPalette(bool light)
    {
        return light
            ? new ThemePalette
            {
                IsLight = true,
                Mode = AppThemeMode.Light,
                Page = Rgb(0xF3, 0xF3, 0xF3),
                Panel = Rgb(0xF9, 0xF9, 0xF9),
                Bar = Rgb(0xF3, 0xF3, 0xF3),
                Tertiary = Rgb(0xEA, 0xEA, 0xEA),
                Border = Rgb(0xE0, 0xE0, 0xE0),
                TextPrimary = Rgb(0x1A, 0x1A, 0x1A),
                TextSecondary = Rgb(0x6E, 0x6E, 0x6E),
                Accent = Rgb(0x11, 0x5E, 0xB8),
                ControlFill = Rgb(0xFC, 0xFC, 0xFC),
                ControlFillHover = Rgb(0xF0, 0xF0, 0xF0),
                ControlFillPressed = Rgb(0xE6, 0xE6, 0xE6),
                SelectionFill = Rgb(0x40, 0x00, 0x67, 0xC0),
                SelectionText = Rgb(0x00, 0x00, 0x00),
                CursorActive = Rgb(0x11, 0x5E, 0xB8),
                CursorInactive = Rgb(0x9A, 0x9A, 0x9A),
                CursorText = Rgb(0xFF, 0xFF, 0xFF),
                CursorMuted = Rgb(0xFF, 0xFF, 0xFF, 0xD8),
                CursorBorder = Rgb(0xFF, 0xFF, 0xFF, 0xE6),
                NormalText = Rgb(0x1A, 0x1A, 0x1A),
                NormalMuted = Rgb(0x6E, 0x6E, 0x6E),
                MarkBackground = Rgb(0x00, 0x00, 0x00),
                MarkText = Rgb(0xFF, 0xFF, 0xFF),
                MarkMuted = Rgb(0xFF, 0xFF, 0xFF, 0xD8),
                MarkCursorBorder = Rgb(0xFF, 0xFF, 0xFF),
                Stripe = Rgb(0xE5, 0x39, 0x35)
            }
            : new ThemePalette
            {
                IsLight = false,
                Mode = AppThemeMode.Dark,
                Page = Rgb(0x20, 0x20, 0x20),
                Panel = Rgb(0x1F, 0x1F, 0x1F),
                Bar = Rgb(0x2B, 0x2B, 0x2B),
                Tertiary = Rgb(0x27, 0x27, 0x27),
                Border = Rgb(0x3A, 0x3A, 0x3A),
                TextPrimary = Rgb(0xF2, 0xF2, 0xF2),
                TextSecondary = Rgb(0xA8, 0xA8, 0xA8),
                Accent = Rgb(0x1E, 0x5A, 0xA8),
                ControlFill = Rgb(0x2D, 0x2D, 0x2D),
                ControlFillHover = Rgb(0x38, 0x38, 0x38),
                ControlFillPressed = Rgb(0x44, 0x44, 0x44),
                SelectionFill = Rgb(0x4D, 0x5A, 0xA9, 0xFF),
                SelectionText = Rgb(0xFF, 0xFF, 0xFF),
                CursorActive = Rgb(0x1E, 0x5A, 0xA8),
                CursorInactive = Rgb(0x55, 0x55, 0x55),
                CursorText = Rgb(0xFF, 0xFF, 0xFF),
                CursorMuted = Rgb(0xFF, 0xFF, 0xFF, 0xD8),
                CursorBorder = Rgb(0xFF, 0xFF, 0xFF, 0xE6),
                NormalText = Rgb(0xF2, 0xF2, 0xF2),
                NormalMuted = Rgb(0xA8, 0xA8, 0xA8),
                MarkBackground = Rgb(0xFF, 0xFF, 0xFF),
                MarkText = Rgb(0x00, 0x00, 0x00),
                MarkMuted = Rgb(0x00, 0x00, 0x00, 0xC0),
                MarkCursorBorder = Rgb(0x00, 0x00, 0x00),
                Stripe = Rgb(0xFF, 0x6B, 0x6B)
            };
    }

    /// <summary>AMOLED: абсолютно чёрный фон и максимум контраста.</summary>
    private static ThemePalette AmoledPalette() => new()
    {
        IsLight = false,
        IsCustom = true,
        Mode = AppThemeMode.Amoled,
        Page = Rgb(0x00, 0x00, 0x00),
        Panel = Rgb(0x00, 0x00, 0x00),
        Bar = Rgb(0x00, 0x00, 0x00),
        Tertiary = Rgb(0x0A, 0x0A, 0x0A),
        Border = Rgb(0x4A, 0x4A, 0x4A),
        TextPrimary = Rgb(0xFF, 0xFF, 0xFF),
        TextSecondary = Rgb(0xD0, 0xD0, 0xD0),
        Accent = Rgb(0x00, 0xA2, 0xFF),
        ControlFill = Rgb(0x0E, 0x0E, 0x0E),
        ControlFillHover = Rgb(0x1C, 0x1C, 0x1C),
        ControlFillPressed = Rgb(0x2A, 0x2A, 0x2A),
        SelectionFill = Rgb(0x5A, 0xA9, 0xFF, 0x66),
        SelectionText = Rgb(0xFF, 0xFF, 0xFF),
        CursorActive = Rgb(0x00, 0x78, 0xD4),
        CursorInactive = Rgb(0x38, 0x38, 0x38),
        CursorText = Rgb(0xFF, 0xFF, 0xFF),
        CursorMuted = Rgb(0xFF, 0xFF, 0xFF, 0xE0),
        CursorBorder = Rgb(0xFF, 0xFF, 0xFF),
        NormalText = Rgb(0xFF, 0xFF, 0xFF),
        NormalMuted = Rgb(0xB8, 0xB8, 0xB8),
        MarkBackground = Rgb(0xFF, 0xFF, 0xFF),
        MarkText = Rgb(0x00, 0x00, 0x00),
        MarkMuted = Rgb(0x00, 0x00, 0x00, 0xCC),
        MarkCursorBorder = Rgb(0x00, 0x00, 0x00),
        Stripe = Rgb(0xFF, 0x52, 0x52)
    };

    /// <summary>Новогодняя: тёмно-зелёный (хвоя) с красным акцентом.</summary>
    private static ThemePalette NewYearPalette() => new()
    {
        IsLight = false,
        IsCustom = true,
        Mode = AppThemeMode.NewYear,
        Page = Rgb(0x02, 0x12, 0x0A),
        Panel = Rgb(0x04, 0x1B, 0x0F),
        Bar = Rgb(0x07, 0x28, 0x16),
        Tertiary = Rgb(0x0A, 0x33, 0x1D),
        Border = Rgb(0x1F, 0x5C, 0x3A),
        TextPrimary = Rgb(0xF4, 0xFF, 0xF8),
        TextSecondary = Rgb(0xB2, 0xD6, 0xC0),
        Accent = Rgb(0xE6, 0x39, 0x46),
        ControlFill = Rgb(0x0C, 0x36, 0x20),
        ControlFillHover = Rgb(0x14, 0x4E, 0x30),
        ControlFillPressed = Rgb(0x1C, 0x64, 0x40),
        SelectionFill = Rgb(0xE6, 0x39, 0x46, 0x55),
        SelectionText = Rgb(0xF4, 0xFF, 0xF8),
        CursorActive = Rgb(0xD9, 0x26, 0x38),
        CursorInactive = Rgb(0x5E, 0x24, 0x2A),
        CursorText = Rgb(0xFF, 0xFF, 0xFF),
        CursorMuted = Rgb(0xFF, 0xFF, 0xFF, 0xD8),
        CursorBorder = Rgb(0xFF, 0xC2, 0xC7),
        NormalText = Rgb(0xF4, 0xFF, 0xF8),
        NormalMuted = Rgb(0xA6, 0xCE, 0xB5),
        MarkBackground = Rgb(0xF4, 0xFF, 0xF8),
        MarkText = Rgb(0x04, 0x18, 0x0D),
        MarkMuted = Rgb(0x04, 0x18, 0x0D, 0xCC),
        MarkCursorBorder = Rgb(0x04, 0x18, 0x0D),
        Stripe = Rgb(0xFF, 0x4D, 0x57)
    };

    /// <summary>
    /// Подменяет системные кисти WinUI для AMOLED и новогодней темы (фон, текст,
    /// кнопки, списки, диалоги, всплывающие меню). Для обычных тем словарь убирается.
    /// </summary>
    public static void ApplyResourceOverrides(AppThemeMode mode, bool systemLight, bool transparencyEnabled = false)
    {
        var app = Application.Current;
        if (app is null) return;

        if (_overrideDictionary is not null)
        {
            app.Resources.MergedDictionaries.Remove(_overrideDictionary);
            _overrideDictionary = null;
        }

        Mode = mode;
        if (mode is not (AppThemeMode.Amoled or AppThemeMode.NewYear)) return;

        ThemePalette p = GetPalette(mode, systemLight: false);
        bool transparent = transparencyEnabled && mode != AppThemeMode.Amoled;

        // Каждому ключу ThemeDictionaries нужен собственный экземпляр словаря
        // (один и тот же нельзя добавить в несколько мест).
        var dict = new ResourceDictionary();
        dict.ThemeDictionaries["Default"] = BuildBrushDictionary(p, transparent);
        dict.ThemeDictionaries["Dark"] = BuildBrushDictionary(p, transparent);
        dict.ThemeDictionaries["Light"] = BuildBrushDictionary(p, transparent);

        _overrideDictionary = dict;
        app.Resources.MergedDictionaries.Add(dict);
    }

    private static ResourceDictionary BuildBrushDictionary(ThemePalette p, bool transparent)
    {
        var d = new ResourceDictionary();
        AddThemeBrushes(d, p, transparent);
        return d;
    }

    private static void AddThemeBrushes(ResourceDictionary d, ThemePalette p, bool transparent)
    {
        void B(string key, Color color) => d[key] = new SolidColorBrush(color);
        Color border = p.Border;
        Color hover = Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF);
        Color pressed = Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF);

        // При включённой прозрачности поверхности и элементы управления в новогодней
        // теме тоже полупрозрачные — как в обычной тёмной теме, чтобы Mica/Acrylic
        // просвечивал через панели, кнопки, поля и меню. AMOLED всегда непрозрачна.
        bool t = transparent;
        Color whiteTint = p.TextPrimary;

        B("ApplicationPageBackgroundThemeBrush", t ? WithAlpha(p.Page, 0xB4) : p.Page);
        B("SolidBackgroundFillColorBaseBrush", t ? WithAlpha(p.Page, 0xB4) : p.Page);
        B("SolidBackgroundFillColorBaseAltBrush", t ? WithAlpha(p.Panel, 0xB4) : p.Panel);
        B("SolidBackgroundFillColorSecondaryBrush", t ? WithAlpha(p.Bar, 0xA8) : p.Bar);
        B("SolidBackgroundFillColorTertiaryBrush", t ? WithAlpha(p.Tertiary, 0x8C) : p.Tertiary);
        B("SolidBackgroundFillColorQuarternaryBrush", t ? WithAlpha(p.Tertiary, 0x8C) : p.Tertiary);
        B("SolidBackgroundFillColorTransparentBrush", Color.FromArgb(0x00, 0x00, 0x00, 0x00));
        B("LayerFillColorDefaultBrush", t ? WithAlpha(p.Panel, 0xB4) : p.Panel);
        B("LayerFillColorAltBrush", t ? WithAlpha(p.Bar, 0xA8) : p.Bar);
        B("CardBackgroundFillColorDefaultBrush", t ? WithAlpha(p.Bar, 0xB4) : p.Bar);
        B("CardBackgroundFillColorSecondaryBrush", t ? WithAlpha(p.Tertiary, 0x8C) : p.Tertiary);
        B("ControlFillColorDefaultBrush", t ? WithAlpha(whiteTint, 0x14) : p.ControlFill);
        B("ControlFillColorSecondaryBrush", t ? WithAlpha(whiteTint, 0x1F) : p.ControlFillHover);
        B("ControlFillColorTertiaryBrush", t ? WithAlpha(whiteTint, 0x33) : p.ControlFillPressed);
        B("ControlFillColorQuarternaryBrush", t ? WithAlpha(whiteTint, 0x4D) : p.ControlFillPressed);
        B("ControlFillColorDisabledBrush", Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF));
        B("ControlAltFillColorSecondaryBrush", t ? WithAlpha(whiteTint, 0x0F) : p.Bar);
        B("ControlAltFillColorTertiaryBrush", t ? WithAlpha(whiteTint, 0x1A) : p.Tertiary);
        B("ControlAltFillColorQuarternaryBrush", t ? WithAlpha(whiteTint, 0x26) : p.ControlFill);
        B("ControlSolidFillColorDefaultBrush", t ? WithAlpha(p.Bar, 0xE6) : p.ControlFill);
        B("SubtleFillColorSecondaryBrush", hover);
        B("SubtleFillColorTertiaryBrush", pressed);
        B("SubtleFillColorTransparentBrush", Color.FromArgb(0x00, 0x00, 0x00, 0x00));
        B("ControlStrokeColorDefaultBrush", border);
        B("ControlStrokeColorSecondaryBrush", border);
        B("ControlStrokeColorTertiaryBrush", border);
        B("ControlStrokeColorOnAccentDefaultBrush", border);
        B("CardStrokeColorDefaultBrush", border);
        B("CardStrokeColorDefaultSolidBrush", border);
        B("DividerStrokeColorDefaultBrush", border);
        B("SurfaceStrokeColorDefaultBrush", border);
        B("SurfaceStrokeColorFlyoutBrush", border);
        B("FocusStrokeColorOuterBrush", p.Accent);
        B("FocusStrokeColorInnerBrush", p.Page);
        B("TextFillColorPrimaryBrush", p.TextPrimary);
        B("TextFillColorSecondaryBrush", p.TextSecondary);
        B("TextFillColorTertiaryBrush", p.TextSecondary);
        B("TextFillColorDisabledBrush", Color.FromArgb(0x80, 0xB8, 0xB8, 0xB8));
        B("TextFillColorInverseBrush", p.MarkText);
        B("TextOnAccentFillColorPrimaryBrush", RgbFor(p.Mode));
        B("TextOnAccentFillColorSecondaryBrush", RgbFor(p.Mode));
        B("AccentFillColorDefaultBrush", p.Accent);
        B("AccentFillColorSecondaryBrush", p.Accent);
        B("AccentFillColorTertiaryBrush", p.Accent);
        B("AccentFillColorDisabledBrush", Color.FromArgb(0x55, p.Accent.R, p.Accent.G, p.Accent.B));
        B("SystemAccentColor", p.Accent);
        B("SystemAccentColorLight1", p.Accent);
        B("SystemAccentColorLight2", p.Accent);
        B("SystemAccentColorLight3", p.Accent);
        B("SystemAccentColorDark1", p.Accent);
        B("SystemAccentColorDark2", p.Accent);
        B("SystemAccentColorDark3", p.Accent);
        B("ListViewItemBackgroundSelected", p.SelectionFill);
        B("ListViewItemBackgroundSelectedPointerOver", p.SelectionFill);
        B("ListViewItemBackgroundSelectedPressed", p.SelectionFill);
        B("ListViewItemBackgroundPointerOver", Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF));
        B("ListViewItemBackgroundPressed", Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF));
        B("ListViewItemForegroundSelected", p.SelectionText);
        B("MenuBarItemBackgroundPointerOver", Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF));
        B("MenuBarItemBackgroundPressed", Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF));
        B("MenuFlyoutPresenterBackground", t ? WithAlpha(p.Bar, 0xD9) : p.Bar);
        B("MenuFlyoutPresenterBorderBrush", border);
        B("FlyoutPresenterBackground", t ? WithAlpha(p.Bar, 0xD9) : p.Bar);
        B("FlyoutPresenterBorderBrush", border);
        B("ContentDialogBackground", t ? WithAlpha(p.Panel, 0xE6) : p.Panel);
        B("ContentDialogBorderBrush", border);
        B("ScrollBarTrackFill", t ? Color.FromArgb(0x00, 0x00, 0x00, 0x00) : Color.FromArgb(0xFF, p.Page.R, p.Page.G, p.Page.B));
        B("ScrollBarThumbFill", Color.FromArgb(0x99, p.TextSecondary.R, p.TextSecondary.G, p.TextSecondary.B));
        B("ScrollBarThumbFillPointerOver", Color.FromArgb(0xCC, p.TextSecondary.R, p.TextSecondary.G, p.TextSecondary.B));
        B("ScrollBarThumbFillPressed", p.TextSecondary);
    }

    private static Color RgbFor(AppThemeMode mode) => Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF);
}
