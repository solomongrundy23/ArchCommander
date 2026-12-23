using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using ArchCommander.Models;
using static ArchCommander.Services.Localization;

namespace ArchCommander.Services;

public enum OperationKind
{
    Copy,
    Move,
    Delete
}

public enum BackgroundJobState
{
    Queued,
    Running,
    Paused,
    Completed,
    Cancelled,
    Failed
}

public delegate Task<OperationResult> OperationWork(
    IProgress<OperationProgress> progress,
    Func<ConflictInfo, Task<ConflictAction>> conflict,
    CancellationToken cancellationToken,
    PauseTokenSource pause);

/// <summary>Одна операция (копирование/перемещение/удаление) в очереди диспетчера.</summary>
public sealed class BackgroundJob : INotifyPropertyChanged
{
    private readonly Stopwatch _clock = new();

    private BackgroundJobState _state = BackgroundJobState.Queued;
    private string _currentItem = string.Empty;
    private string _details = string.Empty;
    private string _speed = string.Empty;
    private string _eta = string.Empty;
    private double _percent;
    private bool _isIndeterminate = true;
    private long _bytesDone;
    private long _bytesTotal;
    private int _itemsDone;
    private int _itemsTotal;

    public BackgroundJob(OperationKind kind, string title, string description, OperationWork work)
    {
        Kind = kind;
        Title = title;
        Description = description;
        Work = work;
        Id = Guid.NewGuid().ToString("N");
        Completion = new TaskCompletionSource<OperationResult?>(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    public string Id { get; }

    public OperationKind Kind { get; }

    public string Title { get; }

    public string Description { get; }

    public TaskCompletionSource<OperationResult?> Completion { get; }

    public OperationResult? Result { get; private set; }

    public List<string> Errors { get; } = new();

    internal OperationWork Work { get; }

    internal CancellationTokenSource Cts { get; } = new();

    internal PauseTokenSource Pause { get; } = new();

    public bool IsActive => State is BackgroundJobState.Queued or BackgroundJobState.Running or BackgroundJobState.Paused;

    public BackgroundJobState State
    {
        get => _state;
        private set
        {
            if (Set(ref _state, value))
            {
                Raise(nameof(StatusText));
                Raise(nameof(IsActive));
                Raise(nameof(CanPause));
                Raise(nameof(CanCancel));
            }
        }
    }

    public string StatusText => State switch
    {
        BackgroundJobState.Queued => T("В очереди"),
        BackgroundJobState.Running => T("Выполняется"),
        BackgroundJobState.Paused => T("Пауза"),
        BackgroundJobState.Completed => T("Готово"),
        BackgroundJobState.Cancelled => T("Отменено"),
        BackgroundJobState.Failed => T("Ошибка"),
        _ => string.Empty
    };

    public bool CanPause => State is BackgroundJobState.Running or BackgroundJobState.Paused;

    public bool CanCancel => State is BackgroundJobState.Queued or BackgroundJobState.Running or BackgroundJobState.Paused;

    public string CurrentItem
    {
        get => _currentItem;
        private set => Set(ref _currentItem, value);
    }

    public string Details
    {
        get => _details;
        private set => Set(ref _details, value);
    }

    public string SpeedText
    {
        get => _speed;
        private set => Set(ref _speed, value);
    }

    public string EtaText
    {
        get => _eta;
        private set => Set(ref _eta, value);
    }

    public double Percent
    {
        get => _percent;
        private set
        {
            if (Set(ref _percent, value)) Raise(nameof(ProgressText));
        }
    }

    public bool IsIndeterminate
    {
        get => _isIndeterminate;
        private set => Set(ref _isIndeterminate, value);
    }

    public string ProgressText => State switch
    {
        BackgroundJobState.Queued => T("ожидание"),
        BackgroundJobState.Completed => "100%",
        _ => IsIndeterminate ? string.Empty : $"{Percent:0}%"
    };

    public string KindText => Kind switch
    {
        OperationKind.Copy => T("Копирование"),
        OperationKind.Move => T("Перемещение"),
        OperationKind.Delete => T("Удаление"),
        _ => Title
    };

    // ------------------------------------------------------------- управление

    internal void Start()
    {
        _clock.Restart();
        State = BackgroundJobState.Running;
        CurrentItem = Description;
    }

    internal void Suspend()
    {
        if (State != BackgroundJobState.Running) return;
        Pause.Pause();
        _clock.Stop();
        State = BackgroundJobState.Paused;
    }

    internal void Resume()
    {
        if (State != BackgroundJobState.Paused) return;
        Pause.Resume();
        _clock.Start();
        State = BackgroundJobState.Running;
    }

    public void Cancel() => Cts.Cancel();

    internal void MarkCancelled()
    {
        _clock.Stop();
        State = BackgroundJobState.Cancelled;
        Pause.Resume();
    }

    internal void MarkFailed(string message)
    {
        _clock.Stop();
        Pause.Resume();
        Errors.Add(message);
        State = BackgroundJobState.Failed;
    }

    internal void Finish(OperationResult? result)
    {
        _clock.Stop();
        Pause.Resume();
        Result = result;

        if (result is not null)
        {
            Errors.AddRange(result.Errors);
        }

        if (State is BackgroundJobState.Cancelled or BackgroundJobState.Failed)
        {
            Completion.TrySetResult(result);
            return;
        }

        if (result is { Cancelled: true })
        {
            State = BackgroundJobState.Cancelled;
        }
        else
        {
            Percent = 100;
            IsIndeterminate = false;
            State = Errors.Count > 0 ? BackgroundJobState.Failed : BackgroundJobState.Completed;
        }

        SpeedText = string.Empty;
        EtaText = string.Empty;
        Completion.TrySetResult(result);
    }

    // ------------------------------------------------------------- прогресс

    internal void Apply(OperationProgress progress)
    {
        _bytesDone = progress.BytesDone;
        _bytesTotal = progress.BytesTotal;
        _itemsDone = progress.ItemsDone;
        _itemsTotal = progress.ItemsTotal;

        IsIndeterminate = progress.BytesTotal <= 0 && progress.ItemsTotal <= 0;
        Percent = progress.Percent;

        string name = Path.GetFileName(progress.CurrentItem);
        CurrentItem = string.IsNullOrEmpty(name) ? progress.CurrentItem : name;

        Details = BuildDetails();

        if (State != BackgroundJobState.Running || _clock.Elapsed.TotalSeconds < 0.5)
        {
            return;
        }

        double seconds = _clock.Elapsed.TotalSeconds;
        if (_bytesTotal > 0 && _bytesDone > 0 && seconds > 0)
        {
            double speed = _bytesDone / seconds;
            SpeedText = F("{0}/с", Formatting.FormatSize((long)speed));

            long remaining = _bytesTotal - _bytesDone;
            if (speed > 1024)
            {
                EtaText = F("осталось {0}", FormatTime(remaining / speed));
            }
        }
        else if (_itemsTotal > 0 && _itemsDone > 0)
        {
            double itemsPerSecond = _itemsDone / seconds;
            if (itemsPerSecond > 0.1)
            {
                SpeedText = F("{0:0.#} об./с", itemsPerSecond);
                EtaText = F("осталось {0}", FormatTime((_itemsTotal - _itemsDone) / itemsPerSecond));
            }
        }
    }

    private string BuildDetails()
    {
        var parts = new List<string>();

        if (_itemsTotal > 0)
        {
            parts.Add(F("{0} из {1}", _itemsDone, _itemsTotal));
        }

        if (_bytesTotal > 0)
        {
            parts.Add(F("{0} из {1}", Formatting.FormatSize(_bytesDone), Formatting.FormatSize(_bytesTotal)));
        }

        return string.Join(" · ", parts);
    }

    private static string FormatTime(double seconds)
    {
        if (double.IsNaN(seconds) || double.IsInfinity(seconds) || seconds < 0) return "—";

        var span = TimeSpan.FromSeconds(seconds);
        return span.TotalHours >= 1
            ? $"{(int)span.TotalHours}:{span.Minutes:00}:{span.Seconds:00}"
            : $"{span.Minutes}:{span.Seconds:00}";
    }

    // ------------------------------------------------------------- INotifyPropertyChanged

    public event PropertyChangedEventHandler? PropertyChanged;

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        Raise(name);
        return true;
    }

    private void Raise(string? name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>
/// Диспетчер фоновых операций: выполняет задания по одному (очередь),
/// позволяет ставить в паузу, отменять и очищать историю.
/// </summary>
public sealed class OperationManager
{
    private bool _pumping;

    public static OperationManager Instance { get; } = new();

    public ObservableCollection<BackgroundJob> Jobs { get; } = new();

    public BackgroundJob? Current { get; private set; }

    /// <summary>Обработчик конфликтов имён; задаёт главное окно.</summary>
    public Func<ConflictInfo, Task<ConflictAction>>? ConflictResolver { get; set; }

    public event EventHandler? QueueChanged;

    public event EventHandler<BackgroundJob>? JobFinished;

    public BackgroundJob Enqueue(OperationKind kind, string title, string description, OperationWork work)
    {
        var job = new BackgroundJob(kind, title, description, work);
        Jobs.Add(job);
        QueueChanged?.Invoke(this, EventArgs.Empty);
        _ = PumpAsync();
        return job;
    }

    public void PauseCurrent()
    {
        Current?.Suspend();
        QueueChanged?.Invoke(this, EventArgs.Empty);
    }

    public void ResumeCurrent()
    {
        Current?.Resume();
        QueueChanged?.Invoke(this, EventArgs.Empty);
    }

    public void CancelCurrent() => Current?.Cancel();

    public void CancelAll()
    {
        foreach (var job in Jobs.Where(j => j.IsActive).ToList())
        {
            job.Cancel();
            if (job.State == BackgroundJobState.Queued)
            {
                job.MarkCancelled();
                job.Completion.TrySetResult(null);
            }
        }

        QueueChanged?.Invoke(this, EventArgs.Empty);
    }

    public int RemoveFinished()
    {
        var finished = Jobs.Where(j => !j.IsActive).ToList();
        foreach (var job in finished) Jobs.Remove(job);

        if (finished.Count > 0) QueueChanged?.Invoke(this, EventArgs.Empty);
        return finished.Count;
    }

    public int ActiveCount => Jobs.Count(j => j.IsActive);

    private async Task PumpAsync()
    {
        if (_pumping) return;
        _pumping = true;

        try
        {
            while (true)
            {
                BackgroundJob? job = Jobs.FirstOrDefault(j => j.State == BackgroundJobState.Queued);
                if (job is null) break;

                Current = job;
                job.Start();
                PowerGuard.Acquire();   // компьютер не должен уснуть во время операции
                QueueChanged?.Invoke(this, EventArgs.Empty);

                OperationResult? result = null;
                try
                {
                    var progress = new Progress<OperationProgress>(job.Apply);
                    Func<ConflictInfo, Task<ConflictAction>> conflict =
                        ConflictResolver ?? (_ => Task.FromResult(ConflictAction.Replace));

                    result = await job.Work(progress, conflict, job.Cts.Token, job.Pause);
                }
                catch (OperationCanceledException)
                {
                    job.MarkCancelled();
                }
                catch (Exception ex)
                {
                    job.MarkFailed(ex.Message);
                }
                finally
                {
                    PowerGuard.Release();
                }

                job.Finish(result);
                Current = null;
                QueueChanged?.Invoke(this, EventArgs.Empty);
                JobFinished?.Invoke(this, job);
            }
        }
        finally
        {
            _pumping = false;
            Current = null;
        }
    }
}
