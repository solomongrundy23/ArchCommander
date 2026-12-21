using System.IO;
using ArchCommander.Controls;
using ArchCommander.Dialogs;
using ArchCommander.Models;
using ArchCommander.Services;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using Windows.Storage;
using Windows.System;
using Windows.UI;
using Windows.UI.Core;

namespace ArchCommander;

public sealed partial class MainWindow : Window
{
    private readonly AppSettings _settings;
    private FilePanel _activePanel = null!;
    private bool _initialized;
    private TaskCompletionSource<ConflictAction>? _conflictTcs;
    private ContentDialog? _searchDialog;
    private readonly List<Window> _viewerWindows = new();
    private DispatcherTimer? _toastTimer;
    private DispatcherTimer? _diskSpaceTimer;
    private long _lastDiskRefresh;

    private bool _splitterDragging;
    private double _splitterStartX;
    private double _splitterStartWidth;

    public MainWindow()
    {
        InitializeComponent();
        _settings = SettingsService.Load();

        ApplyWindowSettings();
        ApplyWindowIcon();

        LeftPanel.Activated += Panel_Activated;
        RightPanel.Activated += Panel_Activated;
        LeftPanel.ItemActivated += Panel_ItemActivated;
        RightPanel.ItemActivated += Panel_ItemActivated;
        LeftPanel.StateChanged += Panel_StateChanged;
        RightPanel.StateChanged += Panel_StateChanged;
        LeftPanel.CommandRequested += Panel_CommandRequested;
        RightPanel.CommandRequested += Panel_CommandRequested;
        LeftPanel.NavigationFailed += Panel_NavigationFailed;
        RightPanel.NavigationFailed += Panel_NavigationFailed;
        LeftPanel.Notice += Panel_Notice;
        RightPanel.Notice += Panel_Notice;
        LeftPanel.DropReceived += Panel_DropReceived;
        RightPanel.DropReceived += Panel_DropReceived;

        RootGrid.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler(OnRootKeyDown), true);
        RootGrid.Loaded += OnRootLoaded;
        Closed += OnWindowClosed;

        OperationManager.Instance.ConflictResolver = HandleConflictAsync;
        OperationManager.Instance.QueueChanged += OnQueueChanged;
        OperationManager.Instance.JobFinished += OnBackgroundJobFinished;

        OperationNotifier.Initialize();
        OperationNotifier.Activated += (_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            BackgroundOperationsWindow.ShowWindow();
        });
        OperationNotifier.SyncJobs(OperationManager.Instance.Jobs);

        RootGrid.ActualThemeChanged += (_, _) =>
        {
            ApplySurfaces();
            ApplyTitleBarTheme();
        };

        _activePanel = LeftPanel;

        ApplyAppearance();
    }

    // -------------------------------------------------------------- оформление

    private void ApplyAppearance()
    {
        App.CurrentTheme = App.ParseTheme(_settings.Theme);
        App.AnimationsEnabled = _settings.AnimationsEnabled;

        RootGrid.RequestedTheme = App.CurrentTheme;

        ThemeSystemItem.IsChecked = _settings.Theme == "System";
        ThemeLightItem.IsChecked = _settings.Theme == "Light";
        ThemeDarkItem.IsChecked = _settings.Theme == "Dark";
        TransparencyMenuItem.IsChecked = _settings.TransparencyEnabled;
        AnimationsMenuItem.IsChecked = _settings.AnimationsEnabled;
        NotificationsMenuItem.IsChecked = _settings.NotificationsEnabled;

        ApplyBackdrop();
        ApplySurfaces();
        ApplyTitleBarTheme();
    }

    private void ApplyWindowIcon() => WindowChrome.SetIcon(this, RootGrid.ActualTheme == ElementTheme.Light);

    private void ApplyTitleBarTheme()
    {
        bool light = RootGrid.ActualTheme == ElementTheme.Light;
        WindowChrome.SetIcon(this, light);
        WindowChrome.ApplyTitleBar(this, light);
    }
    private void ApplyBackdrop()
    {
        try
        {
            if (_settings.TransparencyEnabled && DesktopAcrylicController.IsSupported())
            {
                SystemBackdrop = new DesktopAcrylicBackdrop();
            }
            else if (_settings.TransparencyEnabled && MicaController.IsSupported())
            {
                SystemBackdrop = new MicaBackdrop();
            }
            else
            {
                SystemBackdrop = null;
            }
        }
        catch
        {
            SystemBackdrop = null;
        }
    }

    private void ApplySurfaces()
    {
        bool transparent = _settings.TransparencyEnabled && SystemBackdrop is not null;
        bool light = RootGrid.ActualTheme == ElementTheme.Light;

        Color page = !transparent
            ? light ? Color.FromArgb(0xFF, 0xF3, 0xF3, 0xF3) : Color.FromArgb(0xFF, 0x20, 0x20, 0x20)
            : Color.FromArgb(0x00, 0x00, 0x00, 0x00);

        Color surface = transparent
            ? light ? Color.FromArgb(0xA8, 0xFA, 0xFA, 0xFA) : Color.FromArgb(0xA8, 0x2C, 0x2C, 0x2C)
            : light ? Color.FromArgb(0xFF, 0xF3, 0xF3, 0xF3) : Color.FromArgb(0xFF, 0x2B, 0x2B, 0x2B);

        Color tertiary = transparent
            ? light ? Color.FromArgb(0x8C, 0xEA, 0xEA, 0xEA) : Color.FromArgb(0x8C, 0x27, 0x27, 0x27)
            : light ? Color.FromArgb(0xFF, 0xEA, 0xEA, 0xEA) : Color.FromArgb(0xFF, 0x27, 0x27, 0x27);

        RootGrid.Background = new SolidColorBrush(page);
        ToolbarBorder.Background = new SolidColorBrush(surface);
        StatusBorder.Background = new SolidColorBrush(surface);
        KeysBorder.Background = new SolidColorBrush(tertiary);

        LeftPanel.ApplySurface(transparent, light);
        RightPanel.ApplySurface(transparent, light);

        // цвета строк (курсор/метки) зависят от темы
        FileRowVisuals.SetTheme(light);
        LeftPanel.RefreshRowVisuals();
        RightPanel.RefreshRowVisuals();
    }

    private void SetTheme(string theme)
    {
        _settings.Theme = theme;
        ApplyAppearance();
        SettingsService.Save(_settings);
    }

    private void OnThemeSystemClick(object sender, RoutedEventArgs e) => SetTheme("System");

    private void OnThemeLightClick(object sender, RoutedEventArgs e) => SetTheme("Light");

    private void OnThemeDarkClick(object sender, RoutedEventArgs e) => SetTheme("Dark");

    private void OnTransparencyToggleClick(object sender, RoutedEventArgs e)
    {
        _settings.TransparencyEnabled = TransparencyMenuItem.IsChecked;
        ApplyAppearance();
        SettingsService.Save(_settings);
    }

    private void OnAnimationsToggleClick(object sender, RoutedEventArgs e)
    {
        _settings.AnimationsEnabled = AnimationsMenuItem.IsChecked;
        App.AnimationsEnabled = _settings.AnimationsEnabled;
        SettingsService.Save(_settings);
    }

    /// <summary>Плавное появление элемента (если анимации включены).</summary>
    private static void PlayFadeIn(UIElement element, double from = 0, int milliseconds = 220)
        => UiAnimations.FadeIn(element, milliseconds, from);

    // -------------------------------------------------------------- запуск

    private void ApplyWindowSettings()
    {
        try
        {
            var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary);
            var work = area.WorkArea;

            int width = Math.Clamp(_settings.WindowWidth, 900, Math.Max(900, work.Width));
            int height = Math.Clamp(_settings.WindowHeight, 600, Math.Max(600, work.Height));

            AppWindow.Resize(new SizeInt32(width, height));

            if (_settings.WindowX >= work.X - 50 && _settings.WindowY >= work.Y - 50)
            {
                int x = Math.Clamp(_settings.WindowX, work.X - 50, Math.Max(work.X, work.X + work.Width - 200));
                int y = Math.Clamp(_settings.WindowY, work.Y - 50, Math.Max(work.Y, work.Y + work.Height - 200));
                AppWindow.Move(new PointInt32(x, y));
            }
            else
            {
                int x = work.X + (work.Width - width) / 2;
                int y = work.Y + (work.Height - height) / 2;
                AppWindow.Move(new PointInt32(Math.Max(work.X, x), Math.Max(work.Y, y)));
            }

            if (_settings.WindowMaximized && AppWindow.Presenter is OverlappedPresenter presenter)
            {
                presenter.Maximize();
            }
        }
        catch
        {
            // геометрия окна не критична
        }

        Title = "ArchCommander — файловый менеджер";
    }

    private async void OnRootLoaded(object sender, RoutedEventArgs e)
    {
        if (_initialized) return;
        _initialized = true;

        if (App.AnimationsEnabled)
        {
            RootGrid.Opacity = 0;
        }

        try
        {
            ApplyPanelSettings();

            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string fallback = Directory.Exists(home)
                ? home
                : Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\";

            await LeftPanel.NavigateAsync(ValidPath(_settings.LeftPath, fallback), addToHistory: false);
            await RightPanel.NavigateAsync(ValidPath(_settings.RightPath, fallback), addToHistory: false);

            if (string.IsNullOrEmpty(LeftPanel.CurrentPath))
            {
                await LeftPanel.NavigateAsync(fallback, addToHistory: false);
            }

            if (string.IsNullOrEmpty(RightPanel.CurrentPath))
            {
                await RightPanel.NavigateAsync(fallback, addToHistory: false);
            }

            ApplyShowHidden(_settings.LeftShowHidden || _settings.RightShowHidden, refresh: false);

            ActivatePanel(LeftPanel, focus: false);
            LeftPanel.FocusList();
            RebuildFavorites();
            UpdateCommandStates();
            UpdateStatusBar();
            UpdateBackgroundIndicator();

            _diskSpaceTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
            _diskSpaceTimer.Tick += (_, _) =>
            {
                UpdateStatusBar(forceDiskInfo: true);
                LeftPanel.RefreshDriveListIfClosed();
                RightPanel.RefreshDriveListIfClosed();
            };
            _diskSpaceTimer.Start();

            if (App.AnimationsEnabled)
            {
                RootGrid.Opacity = 0;
                PlayFadeIn(RootGrid, milliseconds: 260);
            }
        }
        catch (Exception ex)
        {
            RootGrid.Opacity = 1;
            await DialogHelper.MessageAsync(RootGrid.XamlRoot, "Ошибка запуска", ex.Message);
        }
    }

    private void ApplyPanelSettings()
    {
        LeftPanel.ShowHidden = _settings.LeftShowHidden;
        RightPanel.ShowHidden = _settings.RightShowHidden;

        LeftPanel.SetSort(ParseSort(_settings.LeftSort), _settings.LeftSortDesc);
        RightPanel.SetSort(ParseSort(_settings.RightSort), _settings.RightSortDesc);
    }

    private static SortColumn ParseSort(string? value) =>
        Enum.TryParse<SortColumn>(value, ignoreCase: true, out var column) ? column : SortColumn.Name;

    private static string ValidPath(string? path, string fallback)
    {
        string normalized = FileSystemService.Normalize(path);
        return !string.IsNullOrEmpty(normalized) && Directory.Exists(normalized) ? normalized : fallback;
    }

    private void OnWindowClosed(object sender, WindowEventArgs args)
    {
        _diskSpaceTimer?.Stop();
        _diskSpaceTimer = null;

        OperationManager.Instance.ConflictResolver = null;
        OperationManager.Instance.QueueChanged -= OnQueueChanged;
        OperationManager.Instance.JobFinished -= OnBackgroundJobFinished;

        try
        {
            _settings.LeftPath = LeftPanel.CurrentPath;
            _settings.RightPath = RightPanel.CurrentPath;

            var (leftColumn, leftDesc) = LeftPanel.GetSortState();
            var (rightColumn, rightDesc) = RightPanel.GetSortState();
            _settings.LeftSort = leftColumn.ToString();
            _settings.LeftSortDesc = leftDesc;
            _settings.RightSort = rightColumn.ToString();
            _settings.RightSortDesc = rightDesc;
            _settings.LeftShowHidden = LeftPanel.ShowHidden;
            _settings.RightShowHidden = RightPanel.ShowHidden;

            bool maximized = AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Maximized };
            _settings.WindowMaximized = maximized;

            if (!maximized)
            {
                _settings.WindowWidth = AppWindow.Size.Width;
                _settings.WindowHeight = AppWindow.Size.Height;
                _settings.WindowX = AppWindow.Position.X;
                _settings.WindowY = AppWindow.Position.Y;
            }

            SettingsService.Save(_settings);
        }
        catch
        {
            // игнорируем ошибки сохранения
        }
    }

    // -------------------------------------------------------------- панели

    private FilePanel OtherPanel => ReferenceEquals(_activePanel, LeftPanel) ? RightPanel : LeftPanel;

    private void Panel_Activated(object? sender, EventArgs e)
    {
        if (sender is FilePanel panel)
        {
            ActivatePanel(panel, focus: false);
        }
    }

    private void ActivatePanel(FilePanel panel, bool focus)
    {
        bool changed = !ReferenceEquals(_activePanel, panel);
        _activePanel = panel;

        LeftPanel.SetActive(ReferenceEquals(panel, LeftPanel));
        RightPanel.SetActive(ReferenceEquals(panel, RightPanel));

        if (changed)
        {
            UpdateStatusBar();
            UpdateCommandStates();
        }

        if (focus)
        {
            panel.FocusList();
        }
    }

    private void Panel_ItemActivated(object? sender, FileEntry entry)
    {
        if (sender is FilePanel panel)
        {
            ActivatePanel(panel, focus: false);
        }

        OpenEntry(_activePanel, entry);
    }

    private void OpenEntry(FilePanel panel, FileEntry entry)
    {
        try
        {
            if (entry.IsDirectory)
            {
                _ = panel.NavigateAsync(entry.FullPath);
                return;
            }

            // архив открываем как папку
            if (ArchiveService.IsArchiveFile(entry.FullPath))
            {
                _ = panel.NavigateAsync(entry.FullPath);
                return;
            }

            // файл внутри архива — открываем во встроенном просмотрщике
            if (panel.IsArchiveMode)
            {
                _ = ViewArchiveEntryAsync(panel, entry);
                return;
            }

            ShellService.Open(entry.FullPath);
        }
        catch (Exception ex)
        {
            _ = DialogHelper.MessageAsync(RootGrid.XamlRoot, "Не удалось открыть", ex.Message);
        }
    }

    /// <summary>Распаковывает файл из архива во временный каталог и открывает просмотрщик.</summary>
    private async Task ViewArchiveEntryAsync(FilePanel panel, FileEntry entry)
    {
        string? archive = panel.ArchiveFile;
        if (archive is null) return;

        string inner = ArchiveService.NormalizeInner(entry.FullPath[archive.Length..]);
        string tempDirectory = Path.Combine(Path.GetTempPath(), "ArchCommander", "view");
        Directory.CreateDirectory(tempDirectory);

        string target = Path.Combine(tempDirectory, entry.Name);

        await Task.Run(() =>
        {
            byte[] data = ArchiveService.ReadEntry(archive, inner);
            File.WriteAllBytes(target, data);
        });

        var viewer = new ViewerWindow(target);
        _viewerWindows.Add(viewer);
        viewer.Closed += (_, _) => _viewerWindows.Remove(viewer);
        viewer.Activate();
    }

    private void Panel_StateChanged(object? sender, EventArgs e)
    {
        if (ReferenceEquals(sender, _activePanel))
        {
            UpdateStatusBar();
        }
    }

    private async void Panel_NavigationFailed(object? sender, string message)
    {
        await DialogHelper.MessageAsync(RootGrid.XamlRoot, "Переход", message);
    }

    private async void Panel_Notice(object? sender, string message)
    {
        await DialogHelper.MessageAsync(RootGrid.XamlRoot, "Портативное устройство", message);
    }

    private void Panel_CommandRequested(object? sender, PanelCommand command)
    {
        if (sender is FilePanel panel)
        {
            ActivatePanel(panel, focus: false);
        }

        switch (command)
        {
            case PanelCommand.Open:
                _activePanel.ActivateFocused();
                break;
            case PanelCommand.View:
                ViewSelected();
                break;
            case PanelCommand.Edit:
                EditSelected();
                break;
            case PanelCommand.Copy:
                _ = CopySelectedAsync(false);
                break;
            case PanelCommand.Move:
                _ = MoveSelectedAsync();
                break;
            case PanelCommand.Rename:
                _ = RenameSelectedAsync();
                break;
            case PanelCommand.Delete:
                _ = DeleteSelectedAsync(permanent: false);
                break;
            case PanelCommand.Properties:
                ShowPropertiesSelected();
                break;
            case PanelCommand.NewFolder:
                _ = CreateFolderAsync();
                break;
            case PanelCommand.Refresh:
                _ = RefreshBothAsync();
                break;
            case PanelCommand.Explorer:
                OpenInExplorerSelected();
                break;
            case PanelCommand.Console:
                OpenConsoleHere();
                break;
            case PanelCommand.Paste:
                _ = PasteFromClipboardAsync();
                break;
        }
    }

    private void UpdateStatusBar(bool forceDiskInfo = false)
    {
        StatusText.Text = string.IsNullOrEmpty(_activePanel.StatusText) ? "-" : _activePanel.StatusText;

        UpdateCommandStates();

        long now = Environment.TickCount64;
        if (forceDiskInfo || now - _lastDiskRefresh > 1000)
        {
            _lastDiskRefresh = now;
            _ = UpdateDiskInfoAsync();
        }
    }

    /// <summary>Свободное место считается в фоне: недоступный сетевой диск не подвешивает окно.</summary>
    private async Task UpdateDiskInfoAsync()
    {
        string leftPath = LeftPanel.CurrentPath;
        string rightPath = RightPanel.CurrentPath;

        (string LeftShort, string RightShort, string LeftFull, string RightFull) data;
        try
        {
            data = await Task.Run(() => (
                FileSystemService.GetFreeSpaceShort(leftPath),
                FileSystemService.GetFreeSpaceShort(rightPath),
                FileSystemService.GetFreeSpaceText(leftPath),
                FileSystemService.GetFreeSpaceText(rightPath)));
        }
        catch
        {
            return;
        }

        string left = string.IsNullOrEmpty(data.LeftShort) ? "—" : data.LeftShort;
        string right = string.IsNullOrEmpty(data.RightShort) ? "—" : data.RightShort;

        DiskText.Text = $"Свободно — левая: {left} · правая: {right}";
        ToolTipService.SetToolTip(DiskText,
            $"Левая панель: {data.LeftFull}\nПравая панель: {data.RightFull}");
    }

    private void UpdateCommandStates()
    {
        var targets = _activePanel.GetTargets();
        bool has = targets.Count > 0;
        bool single = targets.Count == 1;
        bool singleFile = single && !targets[0].IsDirectory;

        CopyButton.IsEnabled = has;
        MoveButton.IsEnabled = has;
        DeleteButton.IsEnabled = has;
        PropertiesButton.IsEnabled = single;
        NewFolderButton.IsEnabled = _activePanel.IsArchiveMode || Directory.Exists(_activePanel.CurrentPath);
    }

    // -------------------------------------------------------------- операции

    private async Task CopySelectedAsync(bool samePanel)
    {
        var targets = _activePanel.GetTargets();
        if (targets.Count == 0) return;

        string targetDirectory = samePanel ? _activePanel.CurrentPath : OtherPanel.CurrentPath;
        var dialog = new CopyMoveDialog { XamlRoot = RootGrid.XamlRoot, RequestedTheme = App.CurrentTheme };
        dialog.Configure(samePanel ? "Копирование в текущий каталог" : "Копирование", targets.Count, targetDirectory);

        ContentDialogResult result;
        try
        {
            result = await dialog.ShowModalAsync();
        }
        catch
        {
            return;
        }

        if (result is not (ContentDialogResult.Primary or ContentDialogResult.Secondary)) return;

        // из архива — только извлечение в реальный каталог
        if (_activePanel.IsArchiveMode)
        {
            await ExtractFromArchiveAsync(targets, dialog.TargetPath, dialog.RunInBackground);
            return;
        }

        var paths = targets.Select(t => t.FullPath).ToList();
        await RunOperationAsync(
            "Копирование",
            $"{Formatting.FormatCount(targets.Count, "объект", "объекта", "объектов")} → {dialog.TargetPath}",
            OperationKind.Copy,
            (progress, conflict, token, pause) =>
                FileOperations.CopyAsync(paths, dialog.TargetPath, dialog.Policy, progress, conflict, token, pause),
            background: dialog.RunInBackground);
    }

    /// <summary>Извлечение выбранных объектов из архива в каталог.</summary>
    private async Task ExtractFromArchiveAsync(IReadOnlyList<FileEntry> targets, string targetDirectory, bool background)
    {
        string? archive = _activePanel.ArchiveFile;
        if (archive is null) return;

        string root = archive;
        var inner = targets
            .Select(t => ArchiveService.NormalizeInner(t.FullPath[root.Length..]))
            .Where(p => p.Length > 0)
            .ToList();

        if (inner.Count == 0) return;

        string target = FileSystemService.Normalize(targetDirectory);
        if (string.IsNullOrEmpty(target) || !Directory.Exists(target))
        {
            await DialogHelper.MessageAsync(RootGrid.XamlRoot, "Копирование", "Каталог назначения недоступен.");
            return;
        }

        await RunOperationAsync(
            "Извлечение из архива",
            $"{Formatting.FormatCount(targets.Count, "объект", "объекта", "объектов")} → {target}",
            OperationKind.Copy,
            (progress, _, token, pause) => ArchiveService.ExtractAsync(archive, inner, target, progress, token, pause),
            background: background);
    }

    private async Task MoveSelectedAsync()
    {
        if (await BlockInArchiveAsync("перемещение")) return;

        var targets = _activePanel.GetTargets();
        if (targets.Count == 0) return;

        var dialog = new CopyMoveDialog { XamlRoot = RootGrid.XamlRoot, RequestedTheme = App.CurrentTheme };
        dialog.Configure("Перемещение", targets.Count, OtherPanel.CurrentPath);

        ContentDialogResult result;
        try
        {
            result = await dialog.ShowModalAsync();
        }
        catch
        {
            return;
        }

        if (result is not (ContentDialogResult.Primary or ContentDialogResult.Secondary)) return;

        var paths = targets.Select(t => t.FullPath).ToList();
        await RunOperationAsync(
            "Перемещение",
            $"{Formatting.FormatCount(targets.Count, "объект", "объекта", "объектов")} → {dialog.TargetPath}",
            OperationKind.Move,
            (progress, conflict, token, pause) =>
                FileOperations.MoveAsync(paths, dialog.TargetPath, dialog.Policy, progress, conflict, token, pause),
            background: dialog.RunInBackground);
    }

    private async Task DeleteSelectedAsync(bool permanent)
    {
        if (await BlockInArchiveAsync("удаление")) return;

        var targets = _activePanel.GetTargets();
        if (targets.Count == 0) return;

        string what = targets.Count == 1
            ? $"«{targets[0].Name}»"
            : Formatting.FormatCount(targets.Count, "объект", "объекта", "объектов");

        string message = permanent
            ? $"Удалить {what} без возможности восстановления?"
            : $"Переместить {what} в корзину?";

        bool confirmed = await DialogHelper.ConfirmAsync(
            RootGrid.XamlRoot,
            permanent ? "Безвозвратное удаление" : "Удаление",
            message,
            permanent ? "Удалить безвозвратно" : "Удалить");

        if (!confirmed) return;

        var paths = targets.Select(t => t.FullPath).ToList();
        await RunOperationAsync(
            permanent ? "Удаление безвозвратно" : "Удаление в корзину",
            $"{Formatting.FormatCount(targets.Count, "объект", "объекта", "объектов")}{(permanent ? " безвозвратно" : " в корзину")}",
            OperationKind.Delete,
            (progress, _, token, pause) => FileOperations.DeleteAsync(paths, permanent, progress, token, pause),
            background: false);
    }

    private async Task RenameSelectedAsync()
    {
        if (await BlockInArchiveAsync("переименование")) return;

        var targets = _activePanel.GetTargets();
        if (targets.Count != 1) return;

        var target = targets[0];
        string? newName = await DialogHelper.InputAsync(
            RootGrid.XamlRoot,
            "Переименование",
            $"Новое имя для «{target.Name}»:",
            target.Name);

        if (string.IsNullOrWhiteSpace(newName) || newName == target.Name) return;

        try
        {
            string? directory = Path.GetDirectoryName(target.FullPath);
            if (directory is null) return;

            string destination = Path.Combine(directory, newName.Trim());

            if (target.IsDirectory)
            {
                Directory.Move(target.FullPath, destination);
            }
            else
            {
                File.Move(target.FullPath, destination);
            }

            await RefreshBothAsync();
            _activePanel.SelectByName(newName.Trim());
        }
        catch (Exception ex)
        {
            await DialogHelper.MessageAsync(RootGrid.XamlRoot, "Не удалось переименовать", ex.Message);
        }
    }

    private async Task CreateFolderAsync()
    {
        if (await BlockInArchiveAsync("создание каталога")) return;

        string baseDirectory = _activePanel.CurrentPath;
        if (!Directory.Exists(baseDirectory)) return;

        string defaultName = "Новая папка";
        int suffix = 2;
        while (Directory.Exists(Path.Combine(baseDirectory, defaultName)))
        {
            defaultName = $"Новая папка ({suffix++})";
        }

        string? name = await DialogHelper.InputAsync(
            RootGrid.XamlRoot,
            "Новый каталог",
            $"Имя каталога в «{baseDirectory}»:",
            defaultName);

        if (string.IsNullOrWhiteSpace(name)) return;

        try
        {
            Directory.CreateDirectory(Path.Combine(baseDirectory, name.Trim()));
            await RefreshBothAsync();
            _activePanel.SelectByName(name.Trim());
            _activePanel.FocusList();
        }
        catch (Exception ex)
        {
            await DialogHelper.MessageAsync(RootGrid.XamlRoot, "Не удалось создать каталог", ex.Message);
        }
    }

    private async Task RefreshBothAsync()
    {
        try
        {
            await Task.WhenAll(LeftPanel.RefreshAsync(), RightPanel.RefreshAsync());
        }
        catch
        {
            // обновление панелей не должно ронять приложение
        }

        UpdateStatusBar();
    }

    private void ViewSelected()
    {
        var target = _activePanel.GetTargets().FirstOrDefault();
        if (target is null) return;

        if (_activePanel.IsArchiveMode && !target.IsDirectory)
        {
            _ = ViewArchiveEntryAsync(_activePanel, target);
            return;
        }

        if (target.IsDirectory)
        {
            _ = DialogHelper.MessageAsync(RootGrid.XamlRoot, "Просмотр",
                "Для каталога просмотр недоступен. Нажмите Enter, чтобы открыть его.");
            return;
        }

        try
        {
            var viewer = new ViewerWindow(target.FullPath);
            _viewerWindows.Add(viewer);
            viewer.Closed += (_, _) => _viewerWindows.Remove(viewer);
            viewer.Activate();
        }
        catch (Exception ex)
        {
            _ = DialogHelper.MessageAsync(RootGrid.XamlRoot, "Ошибка просмотра", ex.Message);
        }
    }

    private void EditSelected()
    {
        var target = _activePanel.GetTargets().FirstOrDefault();
        if (target is null || target.IsDirectory) return;

        if (_activePanel.IsArchiveMode)
        {
            _ = DialogHelper.MessageAsync(RootGrid.XamlRoot, "Архив",
                "Файл находится внутри архива и доступен только для чтения.\n\nСкопируйте его (F5) в обычный каталог и откройте там.");
            return;
        }

        try
        {
            ShellService.OpenWithNotepad(target.FullPath);
        }
        catch (Exception ex)
        {
            _ = DialogHelper.MessageAsync(RootGrid.XamlRoot, "Не удалось открыть редактор", ex.Message);
        }
    }

    private void ShowPropertiesSelected()
    {
        var target = _activePanel.GetTargets().FirstOrDefault();

        if (_activePanel.IsArchiveMode)
        {
            if (target is null) return;

            string kind = target.IsDirectory ? "Папка в архиве" : "Файл в архиве";
            string size = target.IsDirectory ? "—" : Formatting.FormatSize(target.Size);
            string date = target.DateText;

            _ = DialogHelper.MessageAsync(RootGrid.XamlRoot, "Свойства",
                $"{kind}\n\nИмя: {target.Name}\nПуть: {_activePanel.ArchiveInnerPath}\n" +
                $"Размер: {size}\nИзменён: {date}\n\nАрхив: {_activePanel.ArchiveFile}");
            return;
        }

        string path = target?.FullPath ?? _activePanel.CurrentPath;
        if (string.IsNullOrEmpty(path)) return;

        try
        {
            ShellService.ShowProperties(path, WinRT.Interop.WindowNative.GetWindowHandle(this));
        }
        catch (Exception ex)
        {
            _ = DialogHelper.MessageAsync(RootGrid.XamlRoot, "Свойства", ex.Message);
        }
    }

    /// <summary>Архив доступен только для чтения — предупреждаем и блокируем операцию.</summary>
    private async Task<bool> BlockInArchiveAsync(string action)
    {
        if (!_activePanel.IsArchiveMode) return false;

        await DialogHelper.MessageAsync(RootGrid.XamlRoot, "Архив",
            $"Архив открыт только для чтения.\n\n{char.ToUpper(action[0])}{action[1..]} недоступно. " +
            "Скопируйте нужные файлы (F5) в обычный каталог — там их можно изменять.");
        return true;
    }

    private void OpenInExplorerSelected()
    {
        var target = _activePanel.GetTargets().FirstOrDefault();
        string path = target?.FullPath ?? _activePanel.CurrentPath;
        if (string.IsNullOrEmpty(path)) return;

        try
        {
            ShellService.ShowInExplorer(path);
        }
        catch (Exception ex)
        {
            _ = DialogHelper.MessageAsync(RootGrid.XamlRoot, "Проводник", ex.Message);
        }
    }

    private void OpenConsoleHere()
    {
        try
        {
            ShellService.OpenConsole(_activePanel.CurrentPath);
        }
        catch (Exception ex)
        {
            _ = DialogHelper.MessageAsync(RootGrid.XamlRoot, "Командная строка", ex.Message);
        }
    }

    // -------------------------------------------------------------- операции и очередь

    private BackgroundJob? _overlayJob;

    /// <summary>
    /// Ставит операцию в очередь диспетчера. Если <paramref name="background"/> = true,
    /// операция выполняется в фоне (окно фоновых операций), иначе её прогресс
    /// показывается оверлеем поверх главного окна (с возможностью увести в фон).
    /// </summary>
    private async Task RunOperationAsync(
        string title,
        string description,
        OperationKind kind,
        OperationWork work,
        bool background)
    {
        BackgroundJob job = OperationManager.Instance.Enqueue(kind, title, description, work);

        if (background)
        {
            BackgroundOperationsWindow.ShowWindow();
            return;
        }

        AttachOverlay(job);

        try
        {
            await job.Completion.Task;
        }
        finally
        {
            DetachOverlay(job);
        }
    }

    private void AttachOverlay(BackgroundJob job)
    {
        _overlayJob = job;
        job.PropertyChanged += OnOverlayJobChanged;

        OpTitle.Text = job.Title;
        ConflictPanel.Visibility = Visibility.Collapsed;
        OpCancel.IsEnabled = true;
        OperationOverlay.Visibility = Visibility.Visible;

        if (App.AnimationsEnabled)
        {
            OperationOverlay.Opacity = 0;
            UiAnimations.ScaleFadeIn(OperationOverlay, 0.97, 180);
        }

        UpdateOverlay();
    }

    private void OnOverlayJobChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) => UpdateOverlay();

    private void UpdateOverlay()
    {
        BackgroundJob? job = _overlayJob;
        if (job is null) return;

        bool queued = job.State == BackgroundJobState.Queued;
        bool paused = job.State == BackgroundJobState.Paused;

        OpTitle.Text = queued ? $"{job.Title} — в очереди" : paused ? $"{job.Title} — пауза" : job.Title;
        OpCurrent.Text = queued || string.IsNullOrEmpty(job.CurrentItem) ? job.Description : job.CurrentItem;
        OpProgress.IsIndeterminate = queued || job.IsIndeterminate;
        OpProgress.Value = job.Percent;
        OpDetails.Text = job.Details;
        OpSpeed.Text = string.IsNullOrEmpty(job.EtaText)
            ? job.SpeedText
            : string.IsNullOrEmpty(job.SpeedText) ? job.EtaText : $"{job.SpeedText} · {job.EtaText}";

        OpPause.IsEnabled = job.CanPause;
        OpPause.Content = paused ? "Продолжить" : "Пауза";
        OpCancel.IsEnabled = job.CanCancel;
    }

    private void DetachOverlay(BackgroundJob job)
    {
        job.PropertyChanged -= OnOverlayJobChanged;

        if (!ReferenceEquals(_overlayJob, job)) return;

        _overlayJob = null;
        UiAnimations.FadeOut(OperationOverlay, 120, () =>
        {
            // не скрываем, если за это время открылась новая операция
            if (_overlayJob is null) OperationOverlay.Visibility = Visibility.Collapsed;
        });
        ConflictPanel.Visibility = Visibility.Collapsed;
        OpSpeed.Text = string.Empty;

        TaskCompletionSource<ConflictAction>? tcs = _conflictTcs;
        _conflictTcs = null;
        tcs?.TrySetResult(ConflictAction.Cancel);

        _activePanel.FocusList();
        UpdateStatusBar();
    }

    // -------------------------------------------------------------- конфликты имён

    private Task<ConflictAction> HandleConflictAsync(ConflictInfo info)
    {
        var tcs = new TaskCompletionSource<ConflictAction>(TaskCreationOptions.RunContinuationsAsynchronously);

        DispatcherQueue.TryEnqueue(() => ShowConflict(info, tcs));

        return tcs.Task;
    }

    private async void ShowConflict(ConflictInfo info, TaskCompletionSource<ConflictAction> tcs)
    {
        try
        {
            bool overlayActive = OperationOverlay.Visibility == Visibility.Visible
                                 && _overlayJob is not null
                                 && ReferenceEquals(_overlayJob, OperationManager.Instance.Current);

            if (overlayActive)
            {
                if (_conflictTcs is not null)
                {
                    tcs.TrySetResult(ConflictAction.Cancel);
                    return;
                }

                _conflictTcs = tcs;
                ConflictText.Text = $"Объект уже существует:\n{info.TargetPath}";
                ConflictPanel.Visibility = Visibility.Visible;
                return;
            }

            BackgroundOperationsWindow window = BackgroundOperationsWindow.ShowWindow();
            tcs.TrySetResult(await window.AskConflictAsync(info));
        }
        catch
        {
            tcs.TrySetResult(ConflictAction.Cancel);
        }
    }

    private void ResolveConflict(ConflictAction action)
    {
        TaskCompletionSource<ConflictAction>? tcs = _conflictTcs;
        _conflictTcs = null;
        ConflictPanel.Visibility = Visibility.Collapsed;
        tcs?.TrySetResult(action);
    }

    private void OnConflictReplaceClick(object sender, RoutedEventArgs e) => ResolveConflict(ConflictAction.Replace);

    private void OnConflictReplaceAllClick(object sender, RoutedEventArgs e) => ResolveConflict(ConflictAction.ReplaceAll);

    private void OnConflictSkipClick(object sender, RoutedEventArgs e) => ResolveConflict(ConflictAction.Skip);

    private void OnConflictSkipAllClick(object sender, RoutedEventArgs e) => ResolveConflict(ConflictAction.SkipAll);

    private void OnConflictCancelClick(object sender, RoutedEventArgs e)
    {
        OperationManager.Instance.CancelCurrent();
        ResolveConflict(ConflictAction.Cancel);
    }

    private void OnCancelOperationClick(object sender, RoutedEventArgs e)
    {
        OperationManager.Instance.CancelCurrent();
        OpCancel.IsEnabled = false;
    }

    private void OnPauseOperationClick(object sender, RoutedEventArgs e)
    {
        BackgroundJob? job = _overlayJob;
        if (job is null) return;

        if (job.State == BackgroundJobState.Paused) OperationManager.Instance.ResumeCurrent();
        else OperationManager.Instance.PauseCurrent();

        UpdateOverlay();
    }

    private void OnSendToBackgroundClick(object sender, RoutedEventArgs e)
    {
        BackgroundJob? job = _overlayJob;
        if (job is null)
        {
            OperationOverlay.Visibility = Visibility.Collapsed;
            return;
        }

        DetachOverlay(job);
        BackgroundOperationsWindow.ShowWindow();
    }

    private void CancelOperation() => OperationManager.Instance.CancelCurrent();

    // -------------------------------------------------------------- события очереди

    private async void OnBackgroundJobFinished(object? sender, BackgroundJob job)
    {
        UpdateBackgroundIndicator();

        // Одно уведомление о завершении на всю операцию и сразу, не дожидаясь
        // обновления панелей (большие каталоги могут обновляться заметное время).
        ShowCompletionToast(job);
        OperationNotifier.NotifyFinished(job);

        await RefreshBothAsync();
        _activePanel.FocusList();
        UpdateStatusBar();
        LeftPanel.RefreshDriveListIfClosed();
        RightPanel.RefreshDriveListIfClosed();

        if (job.Errors.Count > 0)
        {
            string text = string.Join("\n\n", job.Errors.Take(25));
            if (job.Errors.Count > 25)
            {
                text += $"\n\n…и ещё {job.Errors.Count - 25}";
            }

            await DialogHelper.MessageAsync(RootGrid.XamlRoot, $"Ошибки ({job.Errors.Count})", text);
        }
        else if (job.State == BackgroundJobState.Completed && OperationManager.Instance.Current is null)
        {
            StatusText.Text = $"{job.Title}: готово";
            UiAnimations.Pulse(StatusText, 320, 0.4);
        }
    }

    // -------------------------------------------------------------- уведомления

    private void OnNotificationsToggleClick(object sender, RoutedEventArgs e)
    {
        _settings.NotificationsEnabled = NotificationsMenuItem.IsChecked;
        SettingsService.Save(_settings);
    }

    /// <summary>Всплывающее уведомление о завершении операции.</summary>
    private void ShowCompletionToast(BackgroundJob job)
    {
        if (!_settings.NotificationsEnabled) return;

        bool failed = job.State is BackgroundJobState.Failed || job.Errors.Count > 0;
        bool cancelled = job.State == BackgroundJobState.Cancelled;

        ToastIcon.Glyph = failed ? "\uE7BA" : cancelled ? "\uE711" : "\uE73E";
        ToastTitle.Text = failed
            ? $"{job.Title}: ошибка"
            : cancelled ? $"{job.Title}: отменено" : $"{job.Title} завершено";

        string details = job.Details;
        if (string.IsNullOrWhiteSpace(details)) details = job.Description;
        if (failed && job.Errors.Count > 0) details = $"{details}\n{job.Errors[0]}";

        ToastText.Text = JobSummary(job, details);
        ToastAction.Visibility = OperationManager.Instance.Jobs.Count > 0
            ? Visibility.Visible
            : Visibility.Collapsed;

        ToastHost.Visibility = Visibility.Visible;
        UiAnimations.FadeInWithSlide(ToastHost, 14, 180);

        _toastTimer?.Stop();
        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(failed ? 10 : 6) };
        _toastTimer.Tick += (_, _) => HideToast();
        _toastTimer.Start();

        if (!SystemNotification.IsWindowActive(WinRT.Interop.WindowNative.GetWindowHandle(this)))
        {
            SystemNotification.FlashTaskbar(WinRT.Interop.WindowNative.GetWindowHandle(this));
            SystemNotification.Beep();
        }
    }

    private static string JobSummary(BackgroundJob job, string details)
    {
        return string.IsNullOrWhiteSpace(details) ? job.Description : details;
    }

    private void HideToast()
    {
        _toastTimer?.Stop();
        _toastTimer = null;

        UiAnimations.FadeOut(ToastHost, 140, () => ToastHost.Visibility = Visibility.Collapsed);
    }

    private void OnToastCloseClick(object sender, RoutedEventArgs e) => HideToast();

    private void OnToastOpenClick(object sender, RoutedEventArgs e)
    {
        HideToast();
        BackgroundOperationsWindow.ShowWindow();
    }

    private void OnQueueChanged(object? sender, EventArgs e)
    {
        UpdateBackgroundIndicator();
        OperationNotifier.SyncJobs(OperationManager.Instance.Jobs);
    }

    /// <summary>Каталог активной панели (для FTP-клиента).</summary>
    public string ActivePanelPath => _activePanel.CurrentPath;

    /// <summary>Файлы, выбранные в активной панели (для загрузки на FTP).</summary>
    public IReadOnlyList<string> ActivePanelSelectedFiles =>
        _activePanel.GetTargets().Where(t => !t.IsDirectory).Select(t => t.FullPath).ToList();

    private void UpdateBackgroundIndicator()
    {
        int active = OperationManager.Instance.ActiveCount;
        int total = OperationManager.Instance.Jobs.Count;

        BackgroundButton.Visibility = total > 0 ? Visibility.Visible : Visibility.Collapsed;
        BackgroundButton.Content = active > 0
            ? $"Фоновые операции: {active}"
            : $"Фоновые операции: {total}";
    }

    private void OnBackgroundButtonClick(object sender, RoutedEventArgs e) => BackgroundOperationsWindow.ShowWindow();

    // -------------------------------------------------------------- горячие клавиши

    private void OnRootKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (ModalGate.IsOpen) return;

        if (OperationOverlay.Visibility == Visibility.Visible)
        {
            if (e.Key == VirtualKey.Escape)
            {
                CancelOperation();
            }

            e.Handled = true;
            return;
        }

        bool ctrl = IsKeyDown(VirtualKey.Control);
        bool shift = IsKeyDown(VirtualKey.Shift);
        bool alt = IsKeyDown(VirtualKey.Menu);

        bool inTextBox = IsTextInputFocused();

        if (alt && e.Key == VirtualKey.F1)
        {
            e.Handled = true;
            ActivatePanel(LeftPanel, focus: false);
            LeftPanel.ShowDriveList();
            return;
        }

        if (alt && e.Key == VirtualKey.F2)
        {
            e.Handled = true;
            ActivatePanel(RightPanel, focus: false);
            RightPanel.ShowDriveList();
            return;
        }

        switch (e.Key)
        {
            case VirtualKey.F1:
                e.Handled = true;
                ShowHelp();
                return;
            case VirtualKey.F2:
                e.Handled = true;
                _ = _activePanel.RefreshAsync();
                return;
            case VirtualKey.F3:
                e.Handled = true;
                ViewSelected();
                return;
            case VirtualKey.F4:
                e.Handled = true;
                EditSelected();
                return;
            case VirtualKey.F5:
                e.Handled = true;
                _ = CopySelectedAsync(samePanel: shift);
                return;
            case VirtualKey.F6:
                e.Handled = true;
                if (shift) _ = RenameSelectedAsync();
                else _ = MoveSelectedAsync();
                return;
            case VirtualKey.F7:
                e.Handled = true;
                _ = CreateFolderAsync();
                return;
            case VirtualKey.F8:
                e.Handled = true;
                _ = DeleteSelectedAsync(permanent: shift);
                return;
            case VirtualKey.F9:
                e.Handled = true;
                MainMenu.Focus(FocusState.Programmatic);
                return;
            case VirtualKey.F10:
                e.Handled = true;
                if (shift) _activePanel.ShowContextMenuForCursor();
                else Close();
                return;
        }

        if (alt && e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            ShowPropertiesSelected();
            return;
        }

        if (alt && e.Key == VirtualKey.Left)
        {
            e.Handled = true;
            _ = _activePanel.GoBackAsync();
            return;
        }

        if (alt && e.Key == VirtualKey.Right)
        {
            e.Handled = true;
            _ = _activePanel.GoForwardAsync();
            return;
        }

        if (e.Key == VirtualKey.Tab)
        {
            e.Handled = true;
            ActivatePanel(OtherPanel, focus: true);
            return;
        }

        if (inTextBox) return;

        switch (e.Key)
        {
            case VirtualKey.Enter:
                e.Handled = true;
                _activePanel.ActivateFocused();
                return;
            case VirtualKey.Back:
                e.Handled = true;
                _ = _activePanel.GoUpAsync();
                return;
            case VirtualKey.Delete:
                e.Handled = true;
                _ = DeleteSelectedAsync(permanent: false);
                return;
            case VirtualKey.Insert:
                e.Handled = true;
                _activePanel.ToggleMarkAndAdvance();
                return;
            case VirtualKey.Left:
                if (ctrl)
                {
                    e.Handled = true;
                    _ = _activePanel.GoBackAsync();
                }
                return;
            case VirtualKey.Right:
                if (ctrl)
                {
                    e.Handled = true;
                    _ = _activePanel.GoForwardAsync();
                }
                return;
        }

        if (!ctrl) return;

        switch (e.Key)
        {
            case VirtualKey.A:
                e.Handled = true;
                if (shift) _activePanel.ClearSelection();
                else _activePanel.SelectAll();
                break;
            case VirtualKey.I:
                e.Handled = true;
                _activePanel.InvertSelection();
                break;
            case VirtualKey.H:
                e.Handled = true;
                ApplyShowHidden(!LeftPanel.ShowHidden);
                break;
            case VirtualKey.F:
                e.Handled = true;
                _ = ShowSearchAsync();
                break;
            case VirtualKey.R:
                e.Handled = true;
                _ = _activePanel.RefreshAsync();
                break;
            case VirtualKey.L:
                e.Handled = true;
                _activePanel.FocusAddress();
                break;
            case VirtualKey.D:
                e.Handled = true;
                FavoritesButton.Flyout?.ShowAt(FavoritesButton);
                break;
            case VirtualKey.C:
                e.Handled = true;
                _ = CopySelectionToClipboardAsync();
                break;
            case VirtualKey.V:
                e.Handled = true;
                _ = PasteFromClipboardAsync();
                break;
        }
    }

    private static bool IsKeyDown(VirtualKey key) => KeyboardState.IsDown(key);

    private bool IsTextInputFocused()
    {
        try
        {
            return FocusManager.GetFocusedElement(RootGrid.XamlRoot) is TextBox;
        }
        catch
        {
            return false;
        }
    }

    // -------------------------------------------------------------- буфер обмена

    private async Task CopySelectionToClipboardAsync()
    {
        var targets = _activePanel.GetTargets();
        if (targets.Count == 0) return;

        try
        {
            var items = new List<IStorageItem>();
            foreach (var target in targets)
            {
                try
                {
                    if (target.IsDirectory)
                    {
                        items.Add(await StorageFolder.GetFolderFromPathAsync(target.FullPath));
                    }
                    else
                    {
                        items.Add(await StorageFile.GetFileFromPathAsync(target.FullPath));
                    }
                }
                catch
                {
                    // недоступный объект пропускаем
                }
            }

            if (items.Count == 0) return;

            var package = new DataPackage { RequestedOperation = DataPackageOperation.Copy };
            package.SetStorageItems(items);
            Clipboard.SetContent(package);
            Clipboard.Flush();

            StatusText.Text = $"Скопировано в буфер обмена: {items.Count}";
        }
        catch (Exception ex)
        {
            await DialogHelper.MessageAsync(RootGrid.XamlRoot, "Буфер обмена", ex.Message);
        }
    }

    private async Task PasteFromClipboardAsync()
    {
        try
        {
            var content = Clipboard.GetContent();
            if (content is null || !content.Contains(StandardDataFormats.StorageItems)) return;

            var items = await content.GetStorageItemsAsync();
            var paths = items.Select(i => i.Path).Where(p => !string.IsNullOrEmpty(p)).ToList();
            if (paths.Count == 0) return;

            bool move = content.RequestedOperation == DataPackageOperation.Move;
            string target = _activePanel.CurrentPath;

            await RunOperationAsync(
                move ? "Перемещение из буфера" : "Вставка из буфера",
                $"{Formatting.FormatCount(paths.Count, "объект", "объекта", "объектов")} → {target}",
                move ? OperationKind.Move : OperationKind.Copy,
                (progress, conflict, token, pause) => move
                    ? FileOperations.MoveAsync(paths, target, ConflictPolicy.Ask, progress, conflict, token, pause)
                    : FileOperations.CopyAsync(paths, target, ConflictPolicy.Ask, progress, conflict, token, pause),
                background: false);
        }
        catch (Exception ex)
        {
            await DialogHelper.MessageAsync(RootGrid.XamlRoot, "Вставка", ex.Message);
        }
    }

    private async void Panel_DropReceived(object? sender, (IReadOnlyList<string> Paths, bool Move) e)
    {
        if (sender is not FilePanel panel) return;

        ActivatePanel(panel, focus: false);

        string target = panel.CurrentPath;
        if (string.IsNullOrEmpty(target)) return;

        await RunOperationAsync(
            e.Move ? "Перемещение" : "Копирование",
            $"{Formatting.FormatCount(e.Paths.Count, "объект", "объекта", "объектов")} → {target}",
            e.Move ? OperationKind.Move : OperationKind.Copy,
            (progress, conflict, token, pause) => e.Move
                ? FileOperations.MoveAsync(e.Paths, target, ConflictPolicy.Ask, progress, conflict, token, pause)
                : FileOperations.CopyAsync(e.Paths, target, ConflictPolicy.Ask, progress, conflict, token, pause),
            background: false);
    }

    // -------------------------------------------------------------- поиск

    private async Task ShowSearchAsync()
    {
        if (_searchDialog is not null) return;

        var panel = new SearchPanel { RootPath = _activePanel.CurrentPath };

        var dialog = new ContentDialog
        {
            XamlRoot = RootGrid.XamlRoot,
            RequestedTheme = App.CurrentTheme,
            Title = "Поиск файлов",
            Content = panel,
            CloseButtonText = "Закрыть"
        };

        try
        {
            dialog.Resources["ContentDialogMaxWidth"] = 820.0;
        }
        catch
        {
            // ширина не критична
        }

        panel.ResultActivated += async (_, result) =>
        {
            dialog.Hide();
            string? directory = Path.GetDirectoryName(result.FullPath);
            if (directory is null) return;

            await _activePanel.NavigateAsync(directory);
            _activePanel.SelectByName(result.Name);
            _activePanel.FocusList();
        };

        _searchDialog = dialog;
        try
        {
            await dialog.ShowModalAsync();
        }
        finally
        {
            _searchDialog = null;
        }
    }

    // -------------------------------------------------------------- избранное

    private void RebuildFavorites()
    {
        var flyout = new MenuFlyout();

        foreach (string path in _settings.Favorites.ToList())
        {
            if (!Directory.Exists(path)) continue;

            var item = new MenuFlyoutItem
            {
                Text = path,
                Icon = new FontIcon { Glyph = "\uE8B7" }
            };

            string target = path;
            item.Click += async (_, _) => await NavigateActiveAsync(target);
            flyout.Items.Add(item);
        }

        if (flyout.Items.Count > 0)
        {
            flyout.Items.Add(new MenuFlyoutSeparator());
        }

        var add = new MenuFlyoutItem
        {
            Text = "Добавить текущий каталог",
            Icon = new FontIcon { Glyph = "\uE710" }
        };
        add.Click += (_, _) => AddCurrentToFavorites();
        flyout.Items.Add(add);

        var remove = new MenuFlyoutItem { Text = "Убрать текущий каталог из избранного" };
        remove.Click += (_, _) => RemoveCurrentFromFavorites();
        flyout.Items.Add(remove);

        FavoritesButton.Flyout = flyout;
    }

    private void AddCurrentToFavorites()
    {
        string path = _activePanel.CurrentPath;
        if (string.IsNullOrEmpty(path) || !Directory.Exists(path)) return;

        if (_settings.Favorites.Any(p => FileSystemService.PathsEqual(p, path))) return;

        _settings.Favorites.Add(path);
        SettingsService.Save(_settings);
        RebuildFavorites();
        StatusText.Text = $"Добавлено в избранное: {path}";
    }

    private void RemoveCurrentFromFavorites()
    {
        string path = _activePanel.CurrentPath;
        _settings.Favorites.RemoveAll(p => FileSystemService.PathsEqual(p, path));
        SettingsService.Save(_settings);
        RebuildFavorites();
    }

    private async Task NavigateActiveAsync(string path)
    {
        bool ok = await _activePanel.NavigateAsync(path);
        if (!ok)
        {
            await DialogHelper.MessageAsync(RootGrid.XamlRoot, "Переход", $"Не удалось открыть каталог:\n{path}");
        }

        _activePanel.FocusList();
        UpdateStatusBar();
    }

    // -------------------------------------------------------------- разное

    private void ApplyShowHidden(bool show, bool refresh = true)
    {
        LeftPanel.ShowHidden = show;
        RightPanel.ShowHidden = show;
        HiddenToggle.IsChecked = show;
        HiddenMenuItem.IsChecked = show;
        _settings.LeftShowHidden = show;
        _settings.RightShowHidden = show;

        if (refresh)
        {
            _ = RefreshBothAsync();
        }
    }

    private void OnFunctionBarClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.Tag is not string tag) return;

        switch (tag)
        {
            case "F1": ShowHelp(); break;
            case "F2": _ = _activePanel.RefreshAsync(); break;
            case "F3": ViewSelected(); break;
            case "F4": EditSelected(); break;
            case "F5": _ = CopySelectedAsync(false); break;
            case "F6": _ = MoveSelectedAsync(); break;
            case "F7": _ = CreateFolderAsync(); break;
            case "F8": _ = DeleteSelectedAsync(false); break;
            case "F9": MainMenu.Focus(FocusState.Programmatic); break;
            case "F10": Close(); break;
        }
    }

    private void ShowHelp()
    {
        _ = DialogHelper.MessageAsync(RootGrid.XamlRoot, "Горячие клавиши",
            """
            F1 — эта справка
            F2 — обновить панель
            F3 — просмотр файла
            F4 — открыть в Блокноте
            F5 — копировать в другую панель (Shift+F5 — в текущий каталог)
            F6 — переместить в другую панель (Shift+F6 — переименовать)
            F7 — создать каталог
            F8 — удалить в корзину (Shift+F8 — безвозвратно)
            F9 — перейти к меню
            F10 — выход (Shift+F10 — контекстное меню)

            Tab — сменить активную панель
            Enter — открыть каталог или файл
            Backspace — подняться на уровень выше
            Insert — выделить / снять выделение
            Delete — удалить в корзину
            Alt+Enter — свойства
            Alt+← / Alt+→ — назад / вперёд
            Alt+F1 / Alt+F2 — выбор диска левой / правой панели
            Ctrl+A — выделить всё
            Ctrl+Shift+A — снять выделение
            Ctrl+I — инвертировать выделение
            Ctrl+F — поиск файлов
            Ctrl+H — показать скрытые и системные файлы
            Ctrl+L — переход к строке пути
            Ctrl+D — избранные каталоги
            Ctrl+C / Ctrl+V — копировать / вставить

            Курсор и пометки:
              • помеченная строка — инверсия цвета: в светлой теме чёрный фон
                с белым текстом, в тёмной — белый фон с чёрным текстом;
              • синяя строка в рамке — курсор панели;
              • ↑ / ↓, PgUp / PgDn, Home / End — двигают только курсор;
              • Пробел или Insert — пометить / снять пометку и перейти ниже;
              • Shift+↑ / Shift+↓ — пометить диапазон;
              • Ctrl+A — пометить всё, Ctrl+Shift+A — снять, Ctrl+I — инвертировать;
              • клик — пометить один файл, Ctrl+клик — добавить/снять,
                Shift+клик — пометить диапазон.

            Панель:
              • «..» — переход в родительский каталог (Enter или двойной щелчок);
              • правая кнопка — только выделяет элемент, меню не открывается;
              • удержание правой кнопки (~0,5 с) — контекстное меню;
              • Shift+F10 — контекстное меню для строки под курсором;
              • правая кнопка по уже выделенному элементу сохраняет групповое выделение.

            Оформление (меню «Вид»):
              • Тема — как в системе, светлая или тёмная;
              • Эффекты прозрачности — полупрозрачные панели и размытие фона
                (Mica/Acrylic, Windows 11);
              • Анимации — плавное появление окна и окна операции;
              • Уведомления о завершении — всплывающая плашка с итогом операции,
                мигание задачи и звук, если окно не активно.
              • Во время копирования/перемещения Windows показывает уведомление
                с прогрессом — оно видно и на экране блокировки, если в параметрах
                Windows включено «Показывать уведомления на экране блокировки».
              • Пока идёт операция, компьютер не уходит в сон (Power Request,
                как у Проводника; видно в powercfg /requests).

            Сеть (кнопка «Сеть» на панели инструментов):
              • «Подключить сетевую папку (SMB)…» — \\сервер\ресурс с логином и паролем,
                папка открывается в активной панели как обычный каталог;
              • «FTP-клиент…» — FTP/FTPS: подключение, навигация, скачивание в панель
                и загрузка из панели (передачи идут через очередь фоновых операций).

            Фоновые операции:
              • кнопка «Фон» в диалоге копирования/перемещения — операция сразу
                уходит в очередь и выполняется в фоне;              • кнопка «В фон» в окне прогресса — продолжить текущую операцию в фоне;
              • операции выполняются по одной, остальные ждут в очереди;
              • «Команды → Фоновые операции…» или кнопка в строке состояния —
                открыть окно очереди (пауза, отмена, скорость, оставшееся время).
            """);
    }

    private void OnAboutClick(object sender, RoutedEventArgs e)
    {
        _ = DialogHelper.MessageAsync(RootGrid.XamlRoot, "О программе",
            "ArchCommander — двухпанельный файловый менеджер.\n\n" +
            "WinUI 3 / Windows App SDK, .NET 10.\n\n" +
            "Возможности: две независимые панели, история переходов, сортировка и фильтры, " +
            "копирование и перемещение с обработкой конфликтов и прогрессом, " +
            "фоновые операции с очередью, паузой и скоростью, удаление в корзину, " +
            "поиск файлов, встроенный просмотрщик, избранные каталоги, буфер обмена и drag-and-drop.");
    }

    // -------------------------------------------------------------- обработчики меню и кнопок

    private void OnViewClick(object sender, RoutedEventArgs e) => ViewSelected();

    private void OnEditClick(object sender, RoutedEventArgs e) => EditSelected();

    private void OnCopyClick(object sender, RoutedEventArgs e) => _ = CopySelectedAsync(false);

    private void OnMoveClick(object sender, RoutedEventArgs e) => _ = MoveSelectedAsync();

    private void OnRenameClick(object sender, RoutedEventArgs e) => _ = RenameSelectedAsync();

    private void OnNewFolderClick(object sender, RoutedEventArgs e) => _ = CreateFolderAsync();

    private void OnDeleteClick(object sender, RoutedEventArgs e) => _ = DeleteSelectedAsync(permanent: false);

    private void OnPropertiesClick(object sender, RoutedEventArgs e) => ShowPropertiesSelected();

    private void OnExitClick(object sender, RoutedEventArgs e) => Close();

    private void OnSelectAllClick(object sender, RoutedEventArgs e) => _activePanel.SelectAll();

    private void OnClearSelectionClick(object sender, RoutedEventArgs e) => _activePanel.ClearSelection();

    private void OnInvertSelectionClick(object sender, RoutedEventArgs e) => _activePanel.InvertSelection();

    private void OnCopyPathClick(object sender, RoutedEventArgs e)
    {
        var targets = _activePanel.GetTargets();
        string text = targets.Count > 0
            ? string.Join(Environment.NewLine, targets.Select(t => t.FullPath))
            : _activePanel.CurrentPath;

        try
        {
            var package = new DataPackage();
            package.SetText(text);
            Clipboard.SetContent(package);
            Clipboard.Flush();
            StatusText.Text = "Путь скопирован в буфер обмена";
        }
        catch (Exception ex)
        {
            _ = DialogHelper.MessageAsync(RootGrid.XamlRoot, "Буфер обмена", ex.Message);
        }
    }

    private void OnPasteClick(object sender, RoutedEventArgs e) => _ = PasteFromClipboardAsync();

    private void OnRefreshClick(object sender, RoutedEventArgs e) => _ = RefreshBothAsync();

    private void OnHiddenToggleClick(object sender, RoutedEventArgs e) => ApplyShowHidden(!LeftPanel.ShowHidden);

    private void OnSortNameClick(object sender, RoutedEventArgs e) => _activePanel.SetSort(SortColumn.Name);

    private void OnSortSizeClick(object sender, RoutedEventArgs e) => _activePanel.SetSort(SortColumn.Size);

    private void OnSortDateClick(object sender, RoutedEventArgs e) => _activePanel.SetSort(SortColumn.Modified);

    private void OnSortAttrClick(object sender, RoutedEventArgs e) => _activePanel.SetSort(SortColumn.Attributes);

    private void OnTogglePanelClick(object sender, RoutedEventArgs e) => ActivatePanel(OtherPanel, focus: true);

    private void OnFocusAddressClick(object sender, RoutedEventArgs e) => _activePanel.FocusAddress();

    private void OnUpClick(object sender, RoutedEventArgs e) => _ = _activePanel.GoUpAsync();

    private void OnBackClick(object sender, RoutedEventArgs e) => _ = _activePanel.GoBackAsync();

    private void OnForwardClick(object sender, RoutedEventArgs e) => _ = _activePanel.GoForwardAsync();

    private void OnFavoritesClick(object sender, RoutedEventArgs e) => FavoritesButton.Flyout?.ShowAt(FavoritesButton);

    private void OnDesktopClick(object sender, RoutedEventArgs e) =>
        NavigateToFolder(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));

    private void OnDocumentsClick(object sender, RoutedEventArgs e) =>
        NavigateToFolder(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));

    private void OnDownloadsClick(object sender, RoutedEventArgs e) =>
        NavigateToFolder(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"));

    private void OnHomeClick(object sender, RoutedEventArgs e) =>
        NavigateToFolder(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

    private void NavigateToFolder(string path)
    {
        if (Directory.Exists(path)) _ = NavigateActiveAsync(path);
    }

    private void OnSelectLeftDriveClick(object sender, RoutedEventArgs e)
    {
        ActivatePanel(LeftPanel, focus: false);
        LeftPanel.ShowDriveList();
    }

    private void OnSelectRightDriveClick(object sender, RoutedEventArgs e)
    {
        ActivatePanel(RightPanel, focus: false);
        RightPanel.ShowDriveList();
    }

    private void OnSearchClick(object sender, RoutedEventArgs e) => _ = ShowSearchAsync();

    private void OnBackgroundOpsClick(object sender, RoutedEventArgs e) => BackgroundOperationsWindow.ShowWindow();

    private void OnFtpClientClick(object sender, RoutedEventArgs e) => FtpWindow.ShowWindow();

    private async void OnSmbConnectClick(object sender, RoutedEventArgs e) => await ShowSmbConnectAsync();

    /// <summary>Диалог подключения к сетевой папке (SMB) с логином и паролем.</summary>
    private async Task ShowSmbConnectAsync()
    {
        var pathBox = new TextBox
        {
            Header = "Сетевая папка",
            PlaceholderText = @"\\сервер\ресурс",
            Text = @"\\"
        };

        var userBox = new TextBox
        {
            Header = "Пользователь (пусто — текущие учётные данные Windows)",
            PlaceholderText = @"DOMAIN\user или user"
        };

        var passwordBox = new PasswordBox { Header = "Пароль" };

        var persistentBox = new CheckBox
        {
            Content = "Запомнить подключение (профиль Windows)",
            IsChecked = true
        };

        var error = new TextBlock
        {
            Foreground = new SolidColorBrush(Color.FromArgb(0xFF, 0xC8, 0x50, 0x50)),
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed
        };

        var panel = new StackPanel { Spacing = 10, Width = 420 };
        panel.Children.Add(pathBox);
        panel.Children.Add(userBox);
        panel.Children.Add(passwordBox);
        panel.Children.Add(persistentBox);
        panel.Children.Add(error);

        var dialog = new ContentDialog
        {
            XamlRoot = RootGrid.XamlRoot,
            RequestedTheme = App.CurrentTheme,
            Title = "Подключение к сетевой папке",
            Content = panel,
            PrimaryButtonText = "Подключить",
            CloseButtonText = "Отмена",
            DefaultButton = ContentDialogButton.Primary
        };

        dialog.PrimaryButtonClick += (s, args) =>
        {
            string path = pathBox.Text.Trim();
            if (path.Length <= 2)
            {
                error.Text = @"Укажите путь вида \\сервер\ресурс";
                error.Visibility = Visibility.Visible;
                args.Cancel = true;
                return;
            }

            var result = NetworkShares.Connect(path, userBox.Text, passwordBox.Password, persistentBox.IsChecked == true);
            if (!result.Success)
            {
                error.Text = result.Message;
                error.Visibility = Visibility.Visible;
                args.Cancel = true;
                return;
            }

            _ = NavigateActiveAsync(FileSystemService.Normalize(path));
        };

        await dialog.ShowModalAsync();
    }

    private void OnExplorerClick(object sender, RoutedEventArgs e) => OpenInExplorerSelected();

    private void OnConsoleClick(object sender, RoutedEventArgs e) => OpenConsoleHere();

    private void OnHotkeysClick(object sender, RoutedEventArgs e) => ShowHelp();

    // -------------------------------------------------------------- разделитель панелей

    private void OnSplitterPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        _splitterDragging = true;
        _splitterStartX = e.GetCurrentPoint(PanelsGrid).Position.X;
        _splitterStartWidth = PanelsGrid.ColumnDefinitions[0].ActualWidth;
        Splitter.CapturePointer(e.Pointer);
        e.Handled = true;
    }

    private void OnSplitterPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_splitterDragging) return;

        double x = e.GetCurrentPoint(PanelsGrid).Position.X;
        double available = PanelsGrid.ActualWidth - 300;
        double width = Math.Clamp(_splitterStartWidth + (x - _splitterStartX), 260, Math.Max(260, available));

        PanelsGrid.ColumnDefinitions[0].Width = new GridLength(width);
        PanelsGrid.ColumnDefinitions[2].Width = new GridLength(1, GridUnitType.Star);
        e.Handled = true;
    }

    private void OnSplitterPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        _splitterDragging = false;
        Splitter.ReleasePointerCapture(e.Pointer);
        e.Handled = true;
    }

    private void OnPanelsGridSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (PanelsGrid.ColumnDefinitions[0].Width.IsAbsolute && PanelsGrid.ActualWidth > 0)
        {
            double maximum = Math.Max(260, PanelsGrid.ActualWidth - 320);
            if (PanelsGrid.ColumnDefinitions[0].ActualWidth > maximum)
            {
                PanelsGrid.ColumnDefinitions[0].Width = new GridLength(maximum);
            }
        }
    }
}
