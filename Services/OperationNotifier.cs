using ArchCommander.Services;
using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;

namespace ArchCommander.Services;

/// <summary>
/// Системные уведомления Windows о ходе операций. Такие уведомления показываются
/// и на экране блокировки (если в параметрах Windows включено
/// «Показывать уведомления на экране блокировки»), и в центре уведомлений.
/// </summary>
public static class OperationNotifier
{
    private const int MinIntervalMs = 700;
    private const string Group = "archcommander-operations";

    private static readonly Dictionary<string, long> LastUpdate = new();
    private static readonly HashSet<string> Subscribed = new();

    private static bool _initialized;

    public static bool IsAvailable { get; private set; }

    /// <summary>Событие: пользователь нажал на уведомление.</summary>
    public static event EventHandler? Activated;

    public static void Initialize()
    {
        if (_initialized) return;
        _initialized = true;

        try
        {
            AppNotificationManager.Default.NotificationInvoked += (_, _) =>
            {
                try
                {
                    Activated?.Invoke(null, EventArgs.Empty);
                }
                catch
                {
                    // обработчик не должен ронять приложение
                }
            };

            AppNotificationManager.Default.Register();
            IsAvailable = true;
        }
        catch (Exception ex)
        {
            // уведомления Windows недоступны (нет регистрации/AUMID) — работаем без них
            IsAvailable = false;
            try
            {
                File.AppendAllText(Path.Combine(Path.GetTempPath(), "dc_toast.log"), $"register failed: {ex.GetType().Name}: {ex.Message}\n");
            }
            catch { }
        }

        try
        {
            File.AppendAllText(Path.Combine(Path.GetTempPath(), "dc_toast.log"), $"init: available={IsAvailable}\n");
        }
        catch { }
    }

    /// <summary>Подписывается на прогресс новых заданий.</summary>
    public static void SyncJobs(IEnumerable<BackgroundJob> jobs)
    {
        if (!IsAvailable) return;

        foreach (var job in jobs)
        {
            if (!Subscribed.Add(job.Id)) continue;
            job.PropertyChanged += (_, _) => UpdateProgress(job);
        }
    }

    public static void UpdateProgress(BackgroundJob job)
    {
        if (!IsAvailable || !job.IsActive) return;

        long now = Environment.TickCount64;
        if (LastUpdate.TryGetValue(job.Id, out long last) && now - last < MinIntervalMs) return;
        LastUpdate[job.Id] = now;

        try
        {
            string state = job.State switch
            {
                BackgroundJobState.Queued => "в очереди",
                BackgroundJobState.Paused => "пауза",
                _ => "выполняется"
            };

            var builder = new AppNotificationBuilder()
                .AddText($"{job.Title} — {state}")
                .AddText(job.Description)
                .AddProgressBar(new AppNotificationProgressBar
                {
                    Title = job.Details,
                    Value = Math.Clamp(job.Percent / 100.0, 0, 1),
                    ValueStringOverride = $"{job.Percent:0}%",
                    Status = string.IsNullOrWhiteSpace(job.EtaText) ? job.SpeedText : job.EtaText
                });

            var notification = builder.BuildNotification();
            notification.Tag = Tag(job);
            notification.Group = Group;

            AppNotificationManager.Default.Show(notification);
        }
        catch
        {
            // прогресс в уведомлении — необязательная функция
        }
    }

    public static void NotifyFinished(BackgroundJob job)
    {
        if (!IsAvailable) return;

        LastUpdate.Remove(job.Id);

        try
        {
            bool failed = job.State is BackgroundJobState.Failed || job.Errors.Count > 0;
            bool cancelled = job.State == BackgroundJobState.Cancelled;

            string title = failed
                ? $"{job.Title}: ошибка"
                : cancelled ? $"{job.Title}: отменено" : $"{job.Title} завершено";

            string details = string.IsNullOrWhiteSpace(job.Details) ? job.Description : job.Details;
            if (failed && job.Errors.Count > 0) details = job.Errors[0];

            var builder = new AppNotificationBuilder()
                .AddText(title)
                .AddText(details);

            if (failed)
            {
                builder.AddText($"Ошибок: {job.Errors.Count}");
            }

            var notification = builder.BuildNotification();
            notification.Tag = Tag(job);
            notification.Group = Group;

            AppNotificationManager.Default.Show(notification);
        }
        catch
        {
            // уведомление о завершении — необязательная функция
        }
    }

    private static string Tag(BackgroundJob job) => job.Id.Length > 16 ? job.Id[..16] : job.Id;
}
