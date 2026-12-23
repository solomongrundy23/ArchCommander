using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;
using static ArchCommander.Services.Localization;

namespace ArchCommander.Services;

/// <summary>
/// Системные уведомления Windows о ходе операций. Такие уведомления показываются
/// и на экране блокировки (если в параметрах Windows включено
/// «Показывать уведомления на экране блокировки»), и в центре уведомлений.
/// На одну операцию приходится одно уведомление: прогресс обновляется «на месте»
/// (UpdateAsync) без новых всплывающих баннеров, а по завершении оно заменяется
/// единственным уведомлением о результате.
/// </summary>
public static class OperationNotifier
{
    private const int MinIntervalMs = 700;
    private const string Group = "archcommander-operations";

    private sealed class ProgressState
    {
        public long LastUpdateMs;
        public uint Sequence;
        public BackgroundJobState? ShownState;
        public bool Shown;
        public bool Dismissed;
    }

    private static readonly Dictionary<string, ProgressState> Active = new();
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

            // При старте активных операций ещё нет: убираем оставшиеся с прошлого запуска
            // уведомления о ходе/завершении, чтобы они не копились в центре уведомлений.
            _ = CleanupStaleAsync();
        }
        catch
        {
            // уведомления Windows недоступны (нет регистрации/AUMID) — работаем без них
            IsAvailable = false;
        }
    }

    private static async Task CleanupStaleAsync()
    {
        try
        {
            // GetAllAsync отдаёт уведомления, зарегистрированные текущим исполняемым
            // файлом (у установленной копии и Debug-сборки свои обработчики).
            var stale = await AppNotificationManager.Default.GetAllAsync();
            foreach (var notification in stale)
            {
                try
                {
                    await AppNotificationManager.Default.RemoveByIdAsync(notification.Id);
                }
                catch
                {
                    // одно уведомление не удалилось — не страшно
                }
            }
        }
        catch
        {
            // очистка — необязательная функция
        }
    }

    /// <summary>Подписывается на прогресс новых заданий.</summary>
    public static void SyncJobs(IEnumerable<BackgroundJob> jobs)
    {
        if (!IsAvailable) return;

        foreach (var job in jobs)
        {
            if (!Subscribed.Add(job.Id)) continue;
            job.PropertyChanged += (_, e) =>
                UpdateProgress(job, stateChanged: e.PropertyName == nameof(BackgroundJob.State));
        }
    }

    /// <summary>
    /// Обновляет системное уведомление о ходе операции: одно уведомление на всю операцию.
    /// Всплывающий баннер — только при старте; дальнейший прогресс (по файлам) обновляет
    /// то же уведомление без повторного всплытия.
    /// </summary>
    public static void UpdateProgress(BackgroundJob job, bool stateChanged = false)
    {
        if (!IsAvailable || !job.IsActive) return;

        long now = Environment.TickCount64;
        if (!Active.TryGetValue(job.Id, out ProgressState? state))
        {
            state = new ProgressState();
            Active[job.Id] = state;
        }

        if (state.Dismissed) return;
        if (!stateChanged && state.Shown && now - state.LastUpdateMs < MinIntervalMs) return;
        state.LastUpdateMs = now;

        try
        {
            var progress = new AppNotificationProgressData(++state.Sequence)
            {
                Title = job.Details ?? string.Empty,
                Value = Math.Clamp(job.Percent / 100.0, 0, 1),
                ValueStringOverride = $"{job.Percent:0}%",
                Status = string.IsNullOrWhiteSpace(job.EtaText) ? job.SpeedText : job.EtaText
            };

            string tag = Tag(job);

            // Первый показ — с баннером; смена состояния (пауза/продолжение) —
            // тихая замена без повторного всплытия.
            if (!state.Shown || state.ShownState != job.State)
            {
                string stateText = job.State switch
                {
                    BackgroundJobState.Queued => T("в очереди"),
                    BackgroundJobState.Paused => T("пауза"),
                    _ => T("выполняется")
                };

                var builder = new AppNotificationBuilder()
                    .AddText($"{job.Title} — {stateText}")
                    .AddText(job.Description)
                    .AddProgressBar(new AppNotificationProgressBar()
                        .BindTitle()
                        .BindValue()
                        .BindValueStringOverride()
                        .BindStatus());

                var notification = builder.BuildNotification();
                notification.Tag = tag;
                notification.Group = Group;
                notification.Progress = progress;
                notification.SuppressDisplay = state.Shown;

                AppNotificationManager.Default.Show(notification);
                state.Shown = true;
                state.ShownState = job.State;
                return;
            }

            _ = UpdateProgressSilentlyAsync(progress, tag, state);
        }
        catch
        {
            // прогресс в уведомлении — необязательная функция
        }
    }

    /// <summary>
    /// Тихий апдейт прогресса: обновляет полосу прогресса существующего уведомления
    /// без нового всплывающего баннера и без дубликатов в центре уведомлений.
    /// </summary>
    private static async Task UpdateProgressSilentlyAsync(
        AppNotificationProgressData progress, string tag, ProgressState state)
    {
        try
        {
            AppNotificationProgressResult result =
                await AppNotificationManager.Default.UpdateAsync(progress, tag, Group);

            if (result == AppNotificationProgressResult.AppNotificationNotFound)
            {
                // Пользователь сам закрыл уведомление о ходе операции — не навязываем
                // его снова; о завершении сообщит отдельное итоговое уведомление.
                state.Dismissed = true;
            }
        }
        catch
        {
            // прогресс в уведомлении — необязательная функция
        }
    }

    /// <summary>Одно итоговое уведомление на всю операцию (заменяет уведомление о ходе).</summary>
    public static void NotifyFinished(BackgroundJob job)
    {
        Active.Remove(job.Id);
        if (!IsAvailable) return;

        try
        {
            bool failed = job.State is BackgroundJobState.Failed || job.Errors.Count > 0;
            bool cancelled = job.State == BackgroundJobState.Cancelled;

            string title = failed
                ? F("{0}: ошибка", job.Title)
                : cancelled ? F("{0}: отменено", job.Title) : F("{0} завершено", job.Title);

            string details = string.IsNullOrWhiteSpace(job.Details) ? job.Description : job.Details;
            if (failed && job.Errors.Count > 0) details = job.Errors[0];

            var builder = new AppNotificationBuilder()
                .AddText(title)
                .AddText(details);

            if (failed)
            {
                builder.AddText(F("Ошибок: {0}", job.Errors.Count));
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
