using Microsoft.UI.Xaml.Controls;

namespace ArchCommander.Dialogs;

/// <summary>
/// Счётчик открытых модальных диалогов. Пока диалог открыт, горячие клавиши
/// главного окна не должны срабатывать.
/// </summary>
public static class ModalGate
{
    private static int _count;

    public static bool IsOpen => Volatile.Read(ref _count) > 0;

    public static IDisposable Enter()
    {
        Interlocked.Increment(ref _count);
        return new Scope();
    }

    public static async Task<ContentDialogResult> ShowModalAsync(this ContentDialog dialog)
    {
        using var scope = Enter();
        return await dialog.ShowAsync();
    }

    private sealed class Scope : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Interlocked.Decrement(ref _count);
        }
    }
}
