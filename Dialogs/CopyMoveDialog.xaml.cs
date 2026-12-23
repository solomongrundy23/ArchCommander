using System.IO;
using ArchCommander.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;
using static ArchCommander.Services.Localization;

namespace ArchCommander.Dialogs;

public sealed partial class CopyMoveDialog : ContentDialog
{
    public CopyMoveDialog()
    {
        InitializeComponent();
    }

    public string TargetPath => TargetBox.Text.Trim();

    /// <summary>True, если пользователь выбрал «Фон» — операция уйдёт в очередь.</summary>
    public bool RunInBackground { get; private set; }

    public ConflictPolicy Policy => PolicyCombo.SelectedIndex switch
    {
        1 => ConflictPolicy.Overwrite,
        2 => ConflictPolicy.Skip,
        3 => ConflictPolicy.Rename,
        _ => ConflictPolicy.Ask
    };

    public void Configure(string title, int itemCount, string target)
    {
        Title = title;
        TargetBox.Text = target;
        InfoText.Text = F("Объектов к обработке: {0}", itemCount);
    }

    private async void OnBrowseClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new FolderPicker
            {
                SuggestedStartLocation = PickerLocationId.ComputerFolder
            };
            picker.FileTypeFilter.Add("*");

            var window = App.MainWindow;
            if (window is null) return;

            nint hwnd = WinRT.Interop.WindowNative.GetWindowHandle(window);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);

            var folder = await picker.PickSingleFolderAsync();
            if (folder is not null)
            {
                TargetBox.Text = folder.Path;
            }
        }
        catch (Exception ex)
        {
            InfoText.Text = F("Не удалось выбрать каталог: {0}", ex.Message);
        }
    }

    private void OnPrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        RunInBackground = false;
        if (!TryAcceptTarget()) args.Cancel = true;
    }

    private void OnSecondaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        RunInBackground = true;
        if (!TryAcceptTarget()) args.Cancel = true;
    }

    private bool TryAcceptTarget()
    {
        string target = TargetBox.Text.Trim();

        if (string.IsNullOrWhiteSpace(target))
        {
            InfoText.Text = T("Укажите каталог назначения.");
            return false;
        }

        try
        {
            target = FileSystemService.Normalize(target);
            if (!Directory.Exists(target))
            {
                Directory.CreateDirectory(target);
            }

            TargetBox.Text = target;
            return true;
        }
        catch (Exception ex)
        {
            InfoText.Text = F("Не удалось использовать каталог:\n{0}", ex.Message);
            return false;
        }
    }
}
