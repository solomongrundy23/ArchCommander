using System.IO;
using System.Text;
using ArchCommander.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics;
using Windows.UI;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.System;
using static ArchCommander.Services.Localization;

namespace ArchCommander.Dialogs;

/// <summary>
/// Встроенная программа просмотра (F3): текст, hex-дамп, изображение,
/// а также аудио и видео (со встроенным проигрывателем).
/// </summary>
public sealed class ViewerWindow : Window
{
    private static readonly string[] ImageExtensions =
    {
        ".bmp", ".gif", ".jpg", ".jpeg", ".png", ".webp", ".tif", ".tiff", ".ico"
    };

    private static readonly string[] AudioExtensions =
    {
        ".mp3", ".wav", ".wma", ".m4a", ".aac", ".flac", ".ogg", ".opus", ".aiff", ".ape"
    };

    private static readonly string[] VideoExtensions =
    {
        ".mp4", ".mkv", ".avi", ".mov", ".wmv", ".webm", ".m4v", ".mpg", ".mpeg", ".ts", ".m2ts", ".3gp", ".ogv"
    };

    private const int MaxTextBytes = 2 * 1024 * 1024;
    private const int MaxHexBytes = 64 * 1024;

    private MediaPlayer? _player;
    private readonly Grid _root;
    private TextBox? _textViewer;

    public ViewerWindow(string path)
    {
        Title = F("{0} — просмотр", Path.GetFileName(path));

        var grid = new Grid();
        _root = grid;

        App.AppearanceChanged += OnAppearanceChanged;
        var (palette, transparent) =
            ThemeService.ApplySecondaryWindowAppearance(this, grid, App.CurrentTheme);

        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var header = new TextBlock
        {
            Text = path,
            FontSize = 12,
            Opacity = 0.7,
            Margin = new Thickness(12, 6, 12, 6),
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        grid.Children.Add(header);

        try
        {
            string extension = Path.GetExtension(path).ToLowerInvariant();
            FrameworkElement content;

            if (ImageExtensions.Contains(extension))
            {
                content = CreateImageContent(path);
            }
            else if (AudioExtensions.Contains(extension))
            {
                content = CreateMediaContent(path, audio: true);
            }
            else if (VideoExtensions.Contains(extension))
            {
                content = CreateMediaContent(path, audio: false);
            }
            else
            {
                content = CreateTextContent(
                    path,
                    transparent ? ThemeService.TranslucentPanel(palette.IsLight) : null);
            }

            Grid.SetRow(content, 1);
            grid.Children.Add(content);
        }
        catch (Exception ex)
        {
            var error = new TextBlock
            {
                Text = F("Не удалось открыть файл:\n{0}", ex.Message),
                Margin = new Thickness(16),
                TextWrapping = TextWrapping.Wrap
            };
            Grid.SetRow(error, 1);
            grid.Children.Add(error);
        }

        Content = grid;

        grid.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler(OnViewerKeyDown), true);
        Closed += (_, _) => App.AppearanceChanged -= OnAppearanceChanged;

        WindowChrome.Apply(this, palette.IsLight);
        grid.Opacity = 0;
        UiAnimations.FadeIn(grid, 200);

        try
        {
            string extension = Path.GetExtension(path).ToLowerInvariant();
            AppWindow.Resize(new SizeInt32(
                VideoExtensions.Contains(extension) ? 1100 : 1000,
                VideoExtensions.Contains(extension) ? 720 : 700));
        }
        catch
        {
            // размер окна не критичен
        }
    }

    private void OnAppearanceChanged(object? sender, EventArgs e)
    {
        var (palette, transparent) =
            ThemeService.ApplySecondaryWindowAppearance(this, _root, App.CurrentTheme);

        if (_textViewer is not null)
        {
            if (transparent)
            {
                _textViewer.Background = new SolidColorBrush(ThemeService.TranslucentPanel(palette.IsLight));
            }
            else
            {
                _textViewer.ClearValue(Control.BackgroundProperty);
            }
        }

        WindowChrome.Apply(this, palette.IsLight);
    }

    private FrameworkElement CreateMediaContent(string path, bool audio)
    {
        var source = MediaSource.CreateFromUri(new Uri(path));
        var player = new MediaPlayer { AutoPlay = true, Source = source };
        _player = player;

        var element = new MediaPlayerElement
        {
            AreTransportControlsEnabled = true,
            AutoPlay = true,
            Stretch = audio ? Stretch.None : Stretch.Uniform
        };
        element.SetMediaPlayer(player);

        var grid = new Grid();
        grid.Children.Add(element);

        var error = new TextBlock
        {
            Margin = new Thickness(24),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            Visibility = Visibility.Collapsed
        };
        grid.Children.Add(error);

        if (audio)
        {
            var info = new TextBlock
            {
                FontSize = 12,
                Opacity = 0.7,
                HorizontalAlignment = HorizontalAlignment.Center,
                TextAlignment = TextAlignment.Center,
                Text = T("пробел — пауза, ←/→ — ±5 с, Esc — закрыть")
            };

            var overlay = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Spacing = 10,
                Margin = new Thickness(24, 0, 24, 70),
                IsHitTestVisible = false
            };
            overlay.Children.Add(new FontIcon
            {
                Glyph = "\uE8D6",
                FontSize = 64,
                Opacity = 0.85,
                HorizontalAlignment = HorizontalAlignment.Center
            });
            overlay.Children.Add(new TextBlock
            {
                Text = Path.GetFileName(path),
                FontSize = 16,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap
            });
            overlay.Children.Add(info);
            grid.Children.Add(overlay);

            player.MediaOpened += (_, _) =>
            {
                TimeSpan duration = player.PlaybackSession?.NaturalDuration ?? TimeSpan.Zero;
                if (duration > TimeSpan.Zero)
                {
                    info.Text = F("{0} · пробел — пауза, ←/→ — ±5 с", FormatTime(duration));
                }
            };        }

        player.MediaFailed += (_, args) =>
        {
            error.Text = T("Не удалось воспроизвести файл.\n") + args.ErrorMessage +
                         T("\n\nВозможно, для этого формата нужен дополнительный кодек Windows.");
            error.Visibility = Visibility.Visible;
        };

        Closed += (_, _) =>
        {
            try
            {
                player.Pause();
                player.Dispose();
            }
            catch
            {
                // плеер уже закрыт
            }

            try { source.Dispose(); } catch { }
        };

        return grid;
    }

    private void OnViewerKeyDown(object sender, KeyRoutedEventArgs e)
    {
        var player = _player;
        if (player is null) return;

        switch (e.Key)
        {
            case VirtualKey.Space:
                e.Handled = true;
                if (player.PlaybackSession?.PlaybackState == MediaPlaybackState.Playing) player.Pause();
                else player.Play();
                break;

            case VirtualKey.Left:
                e.Handled = true;
                Seek(player, TimeSpan.FromSeconds(-5));
                break;

            case VirtualKey.Right:
                e.Handled = true;
                Seek(player, TimeSpan.FromSeconds(5));
                break;

            case VirtualKey.Up:
                e.Handled = true;
                player.Volume = Math.Min(1, player.Volume + 0.1);
                break;

            case VirtualKey.Down:
                e.Handled = true;
                player.Volume = Math.Max(0, player.Volume - 0.1);
                break;

            case VirtualKey.Escape:
                e.Handled = true;
                Close();
                break;
        }
    }

    private static void Seek(MediaPlayer player, TimeSpan delta)
    {
        try
        {
            var session = player.PlaybackSession;
            if (session is null) return;

            TimeSpan target = session.Position + delta;
            if (target < TimeSpan.Zero) target = TimeSpan.Zero;
            if (session.NaturalDuration > TimeSpan.Zero && target > session.NaturalDuration)
            {
                target = session.NaturalDuration;
            }

            session.Position = target;
        }
        catch
        {
            // перемотка недоступна для этого файла
        }
    }

    private static string FormatTime(TimeSpan time) =>
        time.TotalHours >= 1 ? $"{(int)time.TotalHours}:{time.Minutes:00}:{time.Seconds:00}" : $"{time.Minutes}:{time.Seconds:00}";

    private static FrameworkElement CreateImageContent(string path)
    {
        var image = new Image
        {
            Source = new BitmapImage(new Uri(path)),
            Stretch = Stretch.Uniform
        };

        return new ScrollViewer
        {
            Content = image,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            ZoomMode = ZoomMode.Enabled,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center
        };
    }

    private FrameworkElement CreateTextContent(string path, Color? background)
    {
        string text = ReadPreview(path, out bool truncated, out bool isBinary, out string encodingName);

        var header = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 12,
            Margin = new Thickness(12, 0, 12, 6)
        };
        header.Children.Add(new TextBlock
        {
            Text = isBinary ? T("Двоичный файл (hex)") : F("Кодировка: {0}", encodingName),
            FontSize = 11,
            Opacity = 0.7
        });
        header.Children.Add(new TextBlock
        {
            Text = truncated ? T("(показаны первые мегабайты)") : string.Empty,
            FontSize = 11,
            Opacity = 0.7
        });

        var viewer = new TextBox
        {
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.NoWrap,
            FontFamily = new FontFamily("Consolas"),
            FontSize = 13,
            BorderThickness = new Thickness(0),
            IsSpellCheckEnabled = false,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            Text = text
        };

        if (background is Color textBackground)
        {
            viewer.Background = new SolidColorBrush(textBackground);
        }
        _textViewer = viewer;

        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.Children.Add(header);
        Grid.SetRow(viewer, 1);
        grid.Children.Add(viewer);
        return grid;
    }

    private static string ReadPreview(string path, out bool truncated, out bool isBinary, out string encodingName)
    {
        using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);

        truncated = stream.Length > MaxTextBytes;
        int length = (int)Math.Min(stream.Length, MaxTextBytes);
        var bytes = new byte[length];
        stream.ReadExactly(bytes, 0, length);

        isBinary = false;
        int probe = Math.Min(bytes.Length, 8192);
        for (int i = 0; i < probe; i++)
        {
            if (bytes[i] == 0)
            {
                isBinary = true;
                break;
            }
        }

        if (isBinary)
        {
            encodingName = "binary";
            int dumpLength = Math.Min(bytes.Length, MaxHexBytes);
            return BuildHexDump(bytes, dumpLength);
        }

        Encoding encoding = DetectEncoding(bytes, out encodingName);
        return encoding.GetString(bytes);
    }

    private static Encoding DetectEncoding(byte[] bytes, out string name)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            name = "UTF-8 (BOM)";
            return new UTF8Encoding(true);
        }

        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
        {
            name = "UTF-16 LE";
            return Encoding.Unicode;
        }

        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
        {
            name = "UTF-16 BE";
            return Encoding.BigEndianUnicode;
        }

        try
        {
            var strict = new UTF8Encoding(false, true);
            strict.GetString(bytes);
            name = "UTF-8";
            return new UTF8Encoding(false);
        }
        catch
        {
            try
            {
                Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
                name = "Windows-1251";
                return Encoding.GetEncoding(1251);
            }
            catch
            {
                name = "Latin-1";
                return Encoding.Latin1;
            }
        }
    }

    private static string BuildHexDump(byte[] bytes, int length)
    {
        var builder = new StringBuilder(length * 4);
        for (int offset = 0; offset < length; offset += 16)
        {
            builder.Append(offset.ToString("X8")).Append("  ");

            for (int i = 0; i < 16; i++)
            {
                if (offset + i < length) builder.Append(bytes[offset + i].ToString("X2")).Append(' ');
                else builder.Append("   ");
            }

            builder.Append(' ');

            for (int i = 0; i < 16 && offset + i < length; i++)
            {
                byte b = bytes[offset + i];
                builder.Append(b is >= 32 and < 127 ? (char)b : '.');
            }

            builder.AppendLine();
        }

        return builder.ToString();
    }
}
