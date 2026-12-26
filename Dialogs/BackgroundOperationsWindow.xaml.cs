using ArchCommander.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.Graphics;
using Windows.UI;
using static ArchCommander.Services.Localization;

namespace ArchCommander.Dialogs;

/// <summary>
/// Окно диспетчера фоновых операций :
/// показывает текущую операцию, очередь, скорость, оставшееся время, позволяет
/// ставить на паузу и отменять.
/// </summary>
public sealed partial class BackgroundOperationsWindow : Window
{
    private static BackgroundOperationsWindow? _instance;

    private readonly DispatcherTimer _timer;
    private TaskCompletionSource<ConflictAction>? _pendingConflict;

    public BackgroundOperationsWindow()
    {
        InitializeComponent();

        Title = T("Фоновые операции — ArchCommander");

        App.AppearanceChanged += OnAppearanceChanged;
        ApplyAppearance();

        if (App.AnimationsEnabled)
        {
            RootGrid.Opacity = 0;
            PlayFadeIn();
        }

        JobsList.ItemsSource = OperationManager.Instance.Jobs;

        OperationManager.Instance.QueueChanged += OnQueueChanged;

        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        _timer.Tick += (_, _) => RefreshHeader();
        _timer.Start();

        Closed += OnClosed;

        ApplySize();
        RefreshHeader();
    }

    public static BackgroundOperationsWindow ShowWindow()
    {
        _instance ??= new BackgroundOperationsWindow();

        if (_instance.AppWindow.Presenter is OverlappedPresenter presenter &&
            presenter.State == OverlappedPresenterState.Minimized)
        {
            presenter.Restore();
        }

        _instance.Activate();
        return _instance;
    }

    public static BackgroundOperationsWindow? Instance => _instance;

    private void OnAppearanceChanged(object? sender, EventArgs e) => ApplyAppearance();

    /// <summary>Тема, прозрачность (Mica/Acrylic) и полупрозрачные карточки — как в главном окне.</summary>
    private void ApplyAppearance()
    {
        var (palette, transparent) =
            ThemeService.ApplySecondaryWindowAppearance(this, RootGrid, App.CurrentTheme);

        Color card = transparent ? ThemeService.TranslucentPanel(palette.IsLight) : palette.Tertiary;
        var cardBrush = new SolidColorBrush(card);
        CurrentPanel.Background = cardBrush;
        ConflictPanel.Background = cardBrush;

        WindowChrome.Apply(this, palette.IsLight);
    }

    private void PlayFadeIn()
    {
        UiAnimations.FadeInWithSlide(RootGrid, 10, 200);
    }

    private void ApplySize()
    {
        try
        {
            var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary);
            var work = area.WorkArea;

            int width = Math.Min(820, work.Width - 40);
            int height = Math.Min(560, work.Height - 40);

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

    private void OnQueueChanged(object? sender, EventArgs e) => RefreshHeader();

    private void OnClosed(object sender, WindowEventArgs args)
    {
        App.AppearanceChanged -= OnAppearanceChanged;
        _timer.Stop();
        OperationManager.Instance.QueueChanged -= OnQueueChanged;

        _pendingConflict?.TrySetResult(ConflictAction.Cancel);
        _pendingConflict = null;

        if (ReferenceEquals(_instance, this)) _instance = null;
    }

    private void RefreshHeader()
    {
        OperationManager manager = OperationManager.Instance;
        BackgroundJob? job = manager.Current;

        int active = manager.ActiveCount;
        int total = manager.Jobs.Count;

        QueueSummary.Text = active > 0
            ? F("в очереди: {0}", active)
            : total > 0 ? T("все операции завершены") : string.Empty;

        KeepAwakeText.Visibility = PowerGuard.IsActive ? Visibility.Visible : Visibility.Collapsed;

        CancelAllButton.IsEnabled = active > 0;

        if (job is null)
        {
            CurrentTitle.Text = active > 0 ? T("Подготовка…") : T("Нет активных операций");
            CurrentItem.Text = string.Empty;
            CurrentDetails.Text = string.Empty;
            CurrentSpeed.Text = string.Empty;
            CurrentProgress.Visibility = Visibility.Collapsed;
            PauseButton.IsEnabled = false;
            PauseButton.Content = T("Пауза");
            CancelButton.IsEnabled = false;
            return;
        }

        CurrentTitle.Text = $"{job.KindText} — {job.StatusText}";
        CurrentItem.Text = job.State == BackgroundJobState.Queued ? job.Description : job.CurrentItem;

        CurrentProgress.Visibility = Visibility.Visible;
        CurrentProgress.IsIndeterminate = job.IsIndeterminate || job.State == BackgroundJobState.Queued;
        CurrentProgress.Value = job.Percent;

        CurrentDetails.Text = job.Details;
        CurrentSpeed.Text = string.IsNullOrEmpty(job.EtaText)
            ? job.SpeedText
            : string.IsNullOrEmpty(job.SpeedText) ? job.EtaText : $"{job.SpeedText} · {job.EtaText}";

        PauseButton.IsEnabled = job.CanPause;
        PauseButton.Content = job.State == BackgroundJobState.Paused ? T("Продолжить") : T("Пауза");
        CancelButton.IsEnabled = job.CanCancel;
    }

    // ---------------------------------------------------------------- конфликты

    public Task<ConflictAction> AskConflictAsync(ConflictInfo info)
    {
        var tcs = new TaskCompletionSource<ConflictAction>(TaskCreationOptions.RunContinuationsAsynchronously);

        if (DispatcherQueue.HasThreadAccess)
        {
            ShowConflict(info, tcs);
        }
        else
        {
            DispatcherQueue.TryEnqueue(() => ShowConflict(info, tcs));
        }

        return tcs.Task;
    }

    private void ShowConflict(ConflictInfo info, TaskCompletionSource<ConflictAction> tcs)
    {
        if (_pendingConflict is not null)
        {
            tcs.TrySetResult(ConflictAction.Cancel);
            return;
        }

        _pendingConflict = tcs;
        ConflictText.Text = F("Объект уже существует:\n{0}", info.TargetPath);
        ConflictPanel.Visibility = Visibility.Visible;
        Activate();
    }

    private void ResolveConflict(ConflictAction action)
    {
        TaskCompletionSource<ConflictAction>? tcs = _pendingConflict;
        _pendingConflict = null;
        ConflictPanel.Visibility = Visibility.Collapsed;
        tcs?.TrySetResult(action);
    }

    private void OnConflictReplaceClick(object sender, RoutedEventArgs e) => ResolveConflict(ConflictAction.Replace);

    private void OnConflictReplaceAllClick(object sender, RoutedEventArgs e) => ResolveConflict(ConflictAction.ReplaceAll);

    private void OnConflictSkipClick(object sender, RoutedEventArgs e) => ResolveConflict(ConflictAction.Skip);

    private void OnConflictSkipAllClick(object sender, RoutedEventArgs e) => ResolveConflict(ConflictAction.SkipAll);

    private void OnConflictCancelClick(object sender, RoutedEventArgs e) => ResolveConflict(ConflictAction.Cancel);

    // ---------------------------------------------------------------- кнопки

    private void OnPauseClick(object sender, RoutedEventArgs e)
    {
        BackgroundJob? job = OperationManager.Instance.Current;
        if (job is null) return;

        if (job.State == BackgroundJobState.Paused)
        {
            OperationManager.Instance.ResumeCurrent();
        }
        else
        {
            OperationManager.Instance.PauseCurrent();
        }

        RefreshHeader();
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        OperationManager.Instance.CancelCurrent();
        CancelButton.IsEnabled = false;
    }

    private void OnCancelAllClick(object sender, RoutedEventArgs e)
    {
        OperationManager.Instance.CancelAll();
        CancelAllButton.IsEnabled = false;
    }

    private void OnClearClick(object sender, RoutedEventArgs e) => OperationManager.Instance.RemoveFinished();

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
