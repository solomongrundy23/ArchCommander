namespace ArchCommander.Services;

/// <summary>
/// Позволяет приостановить длительную операцию (и продолжить её позже),
/// не отменяя: рабочий цикл ждёт снятия паузы.
/// </summary>
public sealed class PauseTokenSource
{
    private TaskCompletionSource<bool>? _paused;

    public bool IsPaused => Volatile.Read(ref _paused) is not null;

    public void Pause()
    {
        Interlocked.CompareExchange(ref _paused,
            new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously), null);
    }

    public void Resume()
    {
        TaskCompletionSource<bool>? gate = Interlocked.Exchange(ref _paused, null);
        gate?.TrySetResult(true);
    }

    public async Task WaitIfPausedAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            TaskCompletionSource<bool>? gate = Volatile.Read(ref _paused);
            if (gate is null) return;

            await gate.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}
