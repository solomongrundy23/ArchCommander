using System.ComponentModel;
using ArchCommander.Services;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace ArchCommander.Models;

/// <summary>
/// Неизменяемое описание элемента файловой системы для отображения в панели.
/// </summary>
public sealed class FileEntry : INotifyPropertyChanged
{
    private static readonly Dictionary<Color, SolidColorBrush> BrushCache = new();

    private bool _isMarked;
    private bool _isCursor;
    private bool _panelActive = true;

    public string Name { get; init; } = string.Empty;
    public string FullPath { get; init; } = string.Empty;
    public bool IsDirectory { get; init; }
    public long Size { get; init; }
    public DateTime Modified { get; init; }
    public string AttributesText { get; init; } = string.Empty;
    public bool IsHidden { get; init; }
    public bool IsSystem { get; init; }
    public bool IsReadOnly { get; init; }
    public bool IsLink { get; init; }
    public string Extension { get; init; } = string.Empty;

    /// <summary>Служебная строка «..» (переход в родительский каталог).</summary>
    public bool IsParent { get; init; }

    // ------------------------------------------------------------ выделение (как в TC)

    /// <summary>Файл помечен («выделен»).</summary>
    public bool IsMarked
    {
        get => _isMarked;
        set
        {
            if (_isMarked == value) return;
            _isMarked = value;
            NotifyVisual();
        }
    }

    /// <summary>На этой строке стоит курсор панели.</summary>
    public bool IsCursor
    {
        get => _isCursor;
        set
        {
            if (_isCursor == value) return;
            _isCursor = value;
            NotifyVisual();
        }
    }

    /// <summary>Панель, в которой находится элемент, активна.</summary>
    public bool PanelActive
    {
        get => _panelActive;
        set
        {
            if (_panelActive == value) return;
            _panelActive = value;
            NotifyVisual();
        }
    }

    public Brush? RowBackground => FileRowVisuals.Background(_isMarked, _isCursor, _panelActive);

    public Brush? RowForeground => FileRowVisuals.Foreground(_isMarked, _isCursor, _panelActive);

    public Brush? RowForegroundMuted => FileRowVisuals.MutedForeground(_isMarked, _isCursor, _panelActive);

    /// <summary>Рамка курсора: видна и на реверсивной (помеченной) строке.</summary>
    public Brush? CursorBorder => FileRowVisuals.CursorBorder(_isMarked, _isCursor);

    public Brush? MarkStripe => FileRowVisuals.MarkStripe(_isMarked);

    public void RefreshVisuals() => NotifyVisual();

    public event PropertyChangedEventHandler? PropertyChanged;

    private void NotifyVisual()
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(RowBackground)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(RowForeground)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(RowForegroundMuted)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(MarkStripe)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CursorBorder)));
    }

    // ------------------------------------------------------------ отображение

    public string SizeText => IsParent ? Localization.T("ВВЕРХ") : IsDirectory ? Localization.T("<ПАПКА>") : Formatting.FormatSize(Size);
    public string DateText => IsParent || Modified == default ? string.Empty : Modified.ToString("dd.MM.yyyy HH:mm");

    public override string ToString() => Name;

    public string IconGlyph => ResolveIcon().Glyph;

    public Brush IconBrush
    {
        get
        {
            Color color = ResolveIcon().Color;
            if (BrushCache.TryGetValue(color, out var cached)) return cached;
            var brush = new SolidColorBrush(color);
            BrushCache[color] = brush;
            return brush;
        }
    }

    private (string Glyph, Color Color) ResolveIcon()
    {
        if (IsParent) return ("\uE74A", Color.FromArgb(255, 214, 158, 60));

        if (IsDirectory) return ("\uE8B7", Color.FromArgb(255, 214, 158, 60));

        if (IsLink) return ("\uE71B", Color.FromArgb(255, 120, 160, 210));

        string ext = Extension.ToLowerInvariant();
        return ext switch
        {
            ".txt" or ".log" or ".md" or ".nfo" or ".rtf" or ".doc" or ".docx" or ".odt" =>
                ("\uE8A5", Color.FromArgb(255, 120, 154, 200)),

            ".bmp" or ".gif" or ".jpg" or ".jpeg" or ".png" or ".webp" or ".tif" or ".tiff" or ".ico" or ".svg" =>
                ("\uE8B9", Color.FromArgb(255, 160, 120, 200)),

            ".avi" or ".mkv" or ".mov" or ".mp4" or ".mpeg" or ".mpg" or ".webm" or ".wmv" =>
                ("\uE714", Color.FromArgb(255, 200, 100, 100)),

            ".aac" or ".flac" or ".m4a" or ".mp3" or ".ogg" or ".wav" or ".wma" =>
                ("\uE8D6", Color.FromArgb(255, 90, 170, 170)),

            ".zip" or ".7z" or ".rar" or ".tar" or ".gz" or ".bz2" or ".xz" or ".cab" or ".iso" =>
                ("\uE7B8", Color.FromArgb(255, 200, 165, 90)),

            ".cs" or ".cpp" or ".c" or ".h" or ".hpp" or ".js" or ".ts" or ".py" or ".java" or ".json"
                or ".xml" or ".xaml" or ".html" or ".htm" or ".css" or ".sql" or ".ps1" or ".bat"
                or ".cmd" or ".sh" or ".yml" or ".yaml" or ".ini" or ".cfg" or ".config" or ".csproj" or ".sln" =>
                ("\uE7C3", Color.FromArgb(255, 110, 170, 120)),

            ".exe" or ".msi" or ".com" or ".dll" or ".sys" =>
                ("\uE8A5", Color.FromArgb(255, 110, 175, 110)),

            ".pdf" =>
                ("\uE8A5", Color.FromArgb(255, 205, 95, 95)),

            _ => ("\uE8A5", Color.FromArgb(255, 140, 140, 140))
        };
    }
}

/// <summary>
/// Цвета строк: курсор — акцент темы, пометка — «реверсивная» (контрастная),
/// в неактивной панели курсор приглушён. Палитра задаётся темой (ThemeService).
/// </summary>
public static class FileRowVisuals
{
    private static ArchCommander.Services.ThemePalette _palette =
        ArchCommander.Services.ThemeService.GetPalette(
            ArchCommander.Services.AppThemeMode.Light, systemLight: true);

    private static SolidColorBrush? _cursorActive;
    private static SolidColorBrush? _cursorInactive;
    private static SolidColorBrush? _marked;
    private static SolidColorBrush? _onCursor;
    private static SolidColorBrush? _onMarked;
    private static SolidColorBrush? _mutedNormal;
    private static SolidColorBrush? _mutedOnSelection;
    private static SolidColorBrush? _normalForeground;
    private static SolidColorBrush? _stripe;
    private static SolidColorBrush? _noStripe;
    private static SolidColorBrush? _cursorBorder;
    private static SolidColorBrush? _cursorBorderOnMarked;
    private static SolidColorBrush? _mutedOnMarked;

    public static void SetTheme(ArchCommander.Services.ThemePalette palette)
    {
        _palette = palette;

        _cursorActive = null;
        _cursorInactive = null;
        _marked = null;
        _onCursor = null;
        _onMarked = null;
        _mutedNormal = null;
        _mutedOnSelection = null;
        _normalForeground = null;
        _stripe = null;
        _cursorBorder = null;
        _cursorBorderOnMarked = null;
        _mutedOnMarked = null;
    }

    public static Brush? Background(bool marked, bool cursor, bool panelActive)
    {
        // Пометка — «реверсивный» цвет: в светлой теме чёрный фон,
        // в тёмной/AMOLED/новогодней — светлый фон с тёмным текстом.
        if (marked)
        {
            return _marked ??= new SolidColorBrush(_palette.MarkBackground);
        }

        if (cursor)
        {
            if (!panelActive)
            {
                return _cursorInactive ??= new SolidColorBrush(_palette.CursorInactive);
            }

            return _cursorActive ??= new SolidColorBrush(_palette.CursorActive);
        }

        return null;
    }

    public static Brush? Foreground(bool marked, bool cursor, bool panelActive)
    {
        if (marked)
        {
            return _onMarked ??= new SolidColorBrush(_palette.MarkText);
        }

        if (cursor)
        {
            return _onCursor ??= new SolidColorBrush(_palette.CursorText);
        }

        return _normalForeground ??= new SolidColorBrush(_palette.NormalText);
    }

    public static Brush? MutedForeground(bool marked, bool cursor, bool panelActive)
    {
        if (marked)
        {
            return _mutedOnMarked ??= new SolidColorBrush(_palette.MarkMuted);
        }

        if (cursor)
        {
            return _mutedOnSelection ??= new SolidColorBrush(_palette.CursorMuted);
        }

        return _mutedNormal ??= new SolidColorBrush(_palette.NormalMuted);
    }

    public static Brush? MarkStripe(bool marked)
    {
        if (!marked) return _noStripe ??= new SolidColorBrush(Color.FromArgb(0x00, 0x00, 0x00, 0x00));

        return _stripe ??= new SolidColorBrush(_palette.Stripe);
    }

    /// <summary>Рамка курсора: контрастна и на помеченной (реверсивной) строке.</summary>
    public static Brush? CursorBorder(bool marked, bool cursor)
    {
        if (!cursor) return _noStripe ??= new SolidColorBrush(Color.FromArgb(0x00, 0x00, 0x00, 0x00));

        if (marked)
        {
            return _cursorBorderOnMarked ??= new SolidColorBrush(_palette.MarkCursorBorder);
        }

        return _cursorBorder ??= new SolidColorBrush(_palette.CursorBorder);
    }
}
