using ArchCommander.Services;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.UI;
using Windows.System;
using static ArchCommander.Services.Localization;

namespace ArchCommander.Dialogs;

/// <summary>Встроенный FTP/FTPS-клиент: просмотр каталогов, скачивание и загрузка.</summary>
public sealed partial class FtpWindow : Window
{
    private static FtpWindow? _instance;

    private readonly FtpService _ftp = new();
    private readonly List<FtpEntry> _entries = new();

    private string _remotePath = "/";
    private bool _busy;

    public FtpWindow()
    {
        InitializeComponent();

        Title = T("FTP-клиент — ArchCommander");
        App.AppearanceChanged += OnAppearanceChanged;
        ApplyAppearance();

        Closed += async (_, _) =>
        {
            App.AppearanceChanged -= OnAppearanceChanged;
            if (ReferenceEquals(_instance, this)) _instance = null;
            await _ftp.DisposeAsync();
        };

        ApplySize();
        UpdateButtons();
    }

    private void OnAppearanceChanged(object? sender, EventArgs e) => ApplyAppearance();

    /// <summary>Тема, прозрачность (Mica/Acrylic) и полупрозрачный список — как в главном окне.</summary>
    private void ApplyAppearance()
    {
        var (palette, transparent) =
            ThemeService.ApplySecondaryWindowAppearance(this, RootGrid, App.CurrentTheme);

        RemoteList.Background = transparent
            ? new SolidColorBrush(ThemeService.TranslucentPanel(palette.IsLight))
            : null;

        WindowChrome.Apply(this, palette.IsLight);
    }

    public static FtpWindow ShowWindow()
    {
        _instance ??= new FtpWindow();

        if (_instance.AppWindow.Presenter is OverlappedPresenter presenter &&
            presenter.State == OverlappedPresenterState.Minimized)
        {
            presenter.Restore();
        }

        _instance.Activate();
        return _instance;
    }

    private void ApplySize()
    {
        try
        {
            var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary);
            var work = area.WorkArea;

            int width = Math.Min(980, work.Width - 40);
            int height = Math.Min(640, work.Height - 40);

            AppWindow.Resize(new SizeInt32(width, height));
            AppWindow.Move(new PointInt32(
                work.X + (work.Width - width) / 2,
                work.Y + (work.Height - height) / 2));
        }
        catch
        {
            // геометрия окна не критична
        }
    }

    // ---------------------------------------------------------------- подключение

    private async void OnConnectClick(object sender, RoutedEventArgs e)
    {
        if (_busy) return;

        if (_ftp.IsConnected)
        {
            await _ftp.DisconnectAsync();
            ConnectButton.Content = T("Подключиться");
            RemoteList.ItemsSource = null;
            _entries.Clear();
            PathBox.Text = string.Empty;
            UpdateButtons();
            return;
        }

        string host = HostBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(host))
        {
            ShowError(T("Укажите адрес FTP-сервера."));
            return;
        }

        int port = int.TryParse(PortBox.Text.Trim(), out int parsed) ? parsed : 21;

        var settings = new FtpConnectionSettings
        {
            Host = host,
            Port = port,
            User = UserBox.Text.Trim(),
            Password = PasswordBox.Password,
            Passive = PassiveBox.IsChecked == true,
            UseTls = TlsBox.IsChecked == true
        };

        SetBusy(true, T("Подключение…"));

        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(25));
            await _ftp.ConnectAsync(settings, cts.Token);
            ConnectButton.Content = T("Отключиться");
            await LoadAsync("/");
        }
        catch (Exception ex)
        {
            ShowError(F("Не удалось подключиться:\n{0}", ex.Message));
        }
        finally
        {
            SetBusy(false, null);
        }
    }

    private async Task LoadAsync(string path)
    {
        if (!_ftp.IsConnected) return;

        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var entries = await _ftp.ListAsync(path, cts.Token);

            _entries.Clear();
            _entries.AddRange(entries.OrderByDescending(e => e.IsDirectory).ThenBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase));

            RemoteList.ItemsSource = null;
            RemoteList.ItemsSource = _entries;

            _remotePath = _ftp.CurrentPath;
            PathBox.Text = _remotePath;
            UpButton.IsEnabled = _remotePath != "/";
            UpdateButtons();
        }
        catch (Exception ex)
        {
            ShowError(F("Не удалось прочитать каталог:\n{0}", ex.Message));
        }
    }

    private async void OnRefreshClick(object sender, RoutedEventArgs e) => await LoadAsync(_remotePath);

    private async void OnUpClick(object sender, RoutedEventArgs e) => await LoadAsync(await _ftp.GetParentAsync());

    private async void OnPathKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Enter) return;

        e.Handled = true;
        await LoadAsync(FtpService.NormalizePath(PathBox.Text));
    }

    private async void OnItemDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (RemoteList.SelectedItem is not FtpEntry entry) return;
        if (!entry.IsDirectory) return;

        await LoadAsync(entry.FullPath);
    }

    // ---------------------------------------------------------------- операции

    private async void OnDownloadClick(object sender, RoutedEventArgs e)
    {
        if (_busy || !_ftp.IsConnected) return;

        var selected = RemoteList.SelectedItems.OfType<FtpEntry>().ToList();
        if (selected.Count == 0) return;

        string target = App.ActivePanelPath;
        if (string.IsNullOrWhiteSpace(target) || !Directory.Exists(target))
        {
            ShowError(T("Активная панель указывает на недоступный каталог."));
            return;
        }

        var plan = new List<(string Remote, string Local, long Size)>();
        SetBusy(true, T("Подготовка списка файлов…"));

        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            foreach (var entry in selected)
            {
                if (entry.IsDirectory)
                {
                    await CollectRemoteAsync(entry.FullPath, Path.Combine(target, entry.Name), plan, cts.Token);
                }
                else
                {
                    plan.Add((entry.FullPath, Path.Combine(target, entry.Name), entry.Size));
                }
            }
        }
        catch (Exception ex)
        {
            SetBusy(false, null);
            ShowError(F("Не удалось получить список файлов:\n{0}", ex.Message));
            return;
        }

        SetBusy(false, null);

        if (plan.Count == 0)
        {
            ShowError(T("В выбранных объектах нет файлов."));
            return;
        }

        long totalBytes = plan.Sum(p => p.Size);
        int totalItems = plan.Count;

        var job = OperationManager.Instance.Enqueue(
            OperationKind.Copy,
            T("Загрузка с FTP"),
            F("{0} файлов → {1}", totalItems, target),
            async (progress, _, token, pause) =>
            {
                var result = new OperationResult();
                long doneBytes = 0;
                int doneItems = 0;

                foreach (var item in plan)
                {
                    token.ThrowIfCancellationRequested();
                    await pause.WaitIfPausedAsync(token);

                    string name = Path.GetFileName(item.Local);
                    try
                    {
                        long baseBytes = doneBytes;
                        long size = item.Size;
                        var fileProgress = new Progress<double>(percent =>
                        {
                            long partial = baseBytes + (long)(size * Math.Clamp(percent, 0, 100) / 100.0);
                            progress.Report(new OperationProgress(name, partial, totalBytes, doneItems, totalItems));
                        });

                        await _ftp.DownloadAsync(item.Remote, item.Local, fileProgress, token);
                        doneBytes += item.Size;
                        doneItems++;
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        result.Errors.Add($"{item.Remote}: {ex.Message}");
                        doneBytes += item.Size;
                        doneItems++;
                    }

                    progress.Report(new OperationProgress(name, doneBytes, totalBytes, doneItems, totalItems));
                }

                result.ItemsDone = doneItems;
                return result;
            });

        await TrackJobAsync(job);
    }

    private async void OnUploadClick(object sender, RoutedEventArgs e)
    {
        if (_busy || !_ftp.IsConnected) return;

        var files = App.ActivePanelSelectedFiles;
        if (files.Count == 0)
        {
            ShowError(T("В активной панели не выбраны файлы для загрузки."));
            return;
        }

        string remoteDirectory = _remotePath;
        long totalBytes = 0;
        foreach (string file in files)
        {
            try { totalBytes += new FileInfo(file).Length; } catch { }
        }

        int totalItems = files.Count;
        string description = F("{0} файлов → {1}", totalItems, remoteDirectory);

        var job = OperationManager.Instance.Enqueue(
            OperationKind.Copy,
            T("Отправка на FTP"),
            description,
            async (progress, _, token, pause) =>
            {
                var result = new OperationResult();
                long doneBytes = 0;
                int doneItems = 0;

                foreach (string file in files)
                {
                    token.ThrowIfCancellationRequested();
                    await pause.WaitIfPausedAsync(token);

                    string name = Path.GetFileName(file);
                    long size = 0;
                    try { size = new FileInfo(file).Length; } catch { }

                    try
                    {
                        long baseBytes = doneBytes;
                        var fileProgress = new Progress<double>(percent =>
                        {
                            long partial = baseBytes + (long)(size * Math.Clamp(percent, 0, 100) / 100.0);
                            progress.Report(new OperationProgress(name, partial, totalBytes, doneItems, totalItems));
                        });

                        await _ftp.UploadAsync(file, FtpService.Combine(remoteDirectory, name), fileProgress, token);
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        result.Errors.Add($"{file}: {ex.Message}");
                    }

                    doneBytes += size;
                    doneItems++;
                    progress.Report(new OperationProgress(name, doneBytes, totalBytes, doneItems, totalItems));
                }

                result.ItemsDone = doneItems;
                return result;
            });

        await TrackJobAsync(job);
    }

    private async Task TrackJobAsync(BackgroundJob job)
    {
        ProgressPanel.Visibility = Visibility.Visible;
        CancelButton.Visibility = Visibility.Visible;
        TransferProgress.Value = 0;
        ProgressText.Text = T("Подготовка…");

        void Update()
        {
            TransferProgress.IsIndeterminate = job.IsIndeterminate;
            TransferProgress.Value = job.Percent;
            ProgressText.Text = string.IsNullOrEmpty(job.Details)
                ? job.CurrentItem
                : $"{job.CurrentItem} · {job.Details}";
        }

        job.PropertyChanged += (_, _) => DispatcherQueue.TryEnqueue(Update);
        Update();

        try
        {
            await job.Completion.Task;
        }
        finally
        {
            ProgressPanel.Visibility = Visibility.Collapsed;
            CancelButton.Visibility = Visibility.Collapsed;
            ProgressText.Text = string.Empty;

            await LoadAsync(_remotePath);
        }
    }

    private async void OnDeleteClick(object sender, RoutedEventArgs e)
    {
        if (_busy || !_ftp.IsConnected) return;

        var selected = RemoteList.SelectedItems.OfType<FtpEntry>().ToList();
        if (selected.Count == 0) return;

        var dialog = new ContentDialog
        {
            XamlRoot = RootGrid.XamlRoot,
            Title = T("Удаление на сервере"),
            Content = new TextBlock
            {
                Text = F("Удалить {0} объект(ов) без возможности восстановления?", selected.Count),
                TextWrapping = TextWrapping.Wrap
            },
            PrimaryButtonText = T("Удалить"),
            CloseButtonText = T("Отмена"),
            DefaultButton = ContentDialogButton.Close
        };

        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

        SetBusy(true, T("Удаление…"));
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            foreach (var entry in selected)
            {
                await _ftp.DeleteAsync(entry, cts.Token);
            }
        }
        catch (Exception ex)
        {
            ShowError(F("Не удалось удалить:\n{0}", ex.Message));
        }
        finally
        {
            SetBusy(false, null);
        }

        await LoadAsync(_remotePath);
    }

    private async void OnCreateFolderClick(object sender, RoutedEventArgs e)
    {
        if (_busy || !_ftp.IsConnected) return;

        var input = new TextBox { PlaceholderText = T("Имя каталога") };
        var dialog = new ContentDialog
        {
            XamlRoot = RootGrid.XamlRoot,
            Title = T("Новый каталог"),
            Content = input,
            PrimaryButtonText = T("Создать"),
            CloseButtonText = T("Отмена"),
            DefaultButton = ContentDialogButton.Primary
        };

        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

        string name = input.Text.Trim();
        if (name.Length == 0) return;

        SetBusy(true, T("Создание каталога…"));
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await _ftp.CreateDirectoryAsync(name, cts.Token);
        }
        catch (Exception ex)
        {
            ShowError(F("Не удалось создать каталог:\n{0}", ex.Message));
        }
        finally
        {
            SetBusy(false, null);
        }

        await LoadAsync(_remotePath);
    }

    private async void OnRenameClick(object sender, RoutedEventArgs e)
    {
        if (_busy || !_ftp.IsConnected) return;
        if (RemoteList.SelectedItem is not FtpEntry entry) return;

        var input = new TextBox { Text = entry.Name, SelectionStart = 0, SelectionLength = entry.Name.Length };
        var dialog = new ContentDialog
        {
            XamlRoot = RootGrid.XamlRoot,
            Title = T("Переименование на сервере"),
            Content = input,
            PrimaryButtonText = T("Переименовать"),
            CloseButtonText = T("Отмена"),
            DefaultButton = ContentDialogButton.Primary
        };

        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

        string name = input.Text.Trim();
        if (name.Length == 0 || name == entry.Name) return;

        SetBusy(true, T("Переименование…"));
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await _ftp.RenameAsync(entry, name, cts.Token);
        }
        catch (Exception ex)
        {
            ShowError(F("Не удалось переименовать:\n{0}", ex.Message));
        }
        finally
        {
            SetBusy(false, null);
        }

        await LoadAsync(_remotePath);
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => OperationManager.Instance.CancelCurrent();

    private async void OnCloseClick(object sender, RoutedEventArgs e)
    {
        await _ftp.DisconnectAsync();
        Close();
    }

    // ---------------------------------------------------------------- вспомогательное

    private async Task CollectRemoteAsync(string path, string localDirectory, List<(string, string, long)> plan, CancellationToken token)
    {
        var entries = await _ftp.ListAsync(path, token);
        Directory.CreateDirectory(localDirectory);

        foreach (var entry in entries)
        {
            token.ThrowIfCancellationRequested();

            if (entry.IsDirectory)
            {
                await CollectRemoteAsync(entry.FullPath, Path.Combine(localDirectory, entry.Name), plan, token);
            }
            else
            {
                plan.Add((entry.FullPath, Path.Combine(localDirectory, entry.Name), entry.Size));
            }
        }
    }

    private void SetBusy(bool busy, string? message)
    {
        _busy = busy;
        ConnectButton.IsEnabled = !busy;
        HostBox.IsEnabled = !busy;
        PortBox.IsEnabled = !busy;
        UserBox.IsEnabled = !busy;
        PasswordBox.IsEnabled = !busy;
        PassiveBox.IsEnabled = !busy;
        TlsBox.IsEnabled = !busy;

        if (message is not null)
        {
            ProgressPanel.Visibility = Visibility.Visible;
            TransferProgress.IsIndeterminate = true;
            ProgressText.Text = message;
        }
        else if (!_busy && (ProgressText.Text == T("Подключение…") || ProgressText.Text == T("Удаление…") ||
                            ProgressText.Text == T("Создание каталога…") || ProgressText.Text == T("Переименование…") ||
                            ProgressText.Text == T("Подготовка списка файлов…")))
        {
            ProgressPanel.Visibility = Visibility.Collapsed;
            ProgressText.Text = string.Empty;
            TransferProgress.IsIndeterminate = false;
        }

        UpdateButtons();
    }

    private void UpdateButtons()
    {
        bool connected = _ftp.IsConnected;
        bool idle = !_busy;

        RefreshButton.IsEnabled = connected && idle;
        PathBox.IsEnabled = connected && idle;
        DownloadButton.IsEnabled = connected && idle;
        UploadButton.IsEnabled = connected && idle;
        MkDirButton.IsEnabled = connected && idle;
        DeleteButton.IsEnabled = connected && idle;
        RenameButton.IsEnabled = connected && idle && RemoteList.SelectedItems.Count == 1;
    }

    private async void ShowError(string message)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = RootGrid.XamlRoot,
            Title = "FTP",
            Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
            CloseButtonText = T("Закрыть")
        };

        await dialog.ShowAsync();
    }
}
