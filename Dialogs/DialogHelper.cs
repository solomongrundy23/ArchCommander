using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static ArchCommander.Services.Localization;

namespace ArchCommander.Dialogs;

public static class DialogHelper
{
    private static bool _isOpen;

    public static async Task MessageAsync(XamlRoot? root, string title, string message)
    {
        if (root is null || _isOpen) return;

        _isOpen = true;
        try
        {
            var dialog = new ContentDialog
            {
                XamlRoot = root,
                RequestedTheme = App.CurrentTheme,
                Title = title,
                CloseButtonText = T("Закрыть"),
                Content = new ScrollViewer
                {
                    MaxHeight = 380,
                    Content = new TextBlock
                    {
                        Text = message,
                        TextWrapping = TextWrapping.Wrap,
                        IsTextSelectionEnabled = true
                    }
                }
            };

            await dialog.ShowModalAsync();
        }
        catch
        {
            // диалог мог быть закрыт принудительно
        }
        finally
        {
            _isOpen = false;
        }
    }

    public static async Task<bool> ConfirmAsync(
        XamlRoot? root,
        string title,
        string message,
        string? primaryText = null,
        string? closeText = null)
    {
        if (root is null || _isOpen) return false;

        primaryText ??= T("Да");
        closeText ??= T("Отмена");

        _isOpen = true;
        try
        {
            var dialog = new ContentDialog
            {
                XamlRoot = root,
                RequestedTheme = App.CurrentTheme,
                Title = title,
                Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
                PrimaryButtonText = primaryText,
                CloseButtonText = closeText,
                DefaultButton = ContentDialogButton.Primary
            };

            return await dialog.ShowModalAsync() == ContentDialogResult.Primary;
        }
        catch
        {
            return false;
        }
        finally
        {
            _isOpen = false;
        }
    }

    public static async Task<string?> InputAsync(
        XamlRoot? root,
        string title,
        string label,
        string initialText = "",
        string placeholder = "")
    {
        if (root is null || _isOpen) return null;

        _isOpen = true;
        try
        {
            var input = new TextBox
            {
                Text = initialText,
                PlaceholderText = placeholder,
                SelectionStart = 0,
                SelectionLength = initialText.Length
            };

            var content = new StackPanel { Spacing = 8 };
            content.Children.Add(new TextBlock { Text = label });
            content.Children.Add(input);

            var error = new TextBlock
            {
                Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(255, 200, 80, 80)),
                Visibility = Visibility.Collapsed,
                TextWrapping = TextWrapping.Wrap
            };
            content.Children.Add(error);

            var dialog = new ContentDialog
            {
                XamlRoot = root,
                RequestedTheme = App.CurrentTheme,
                Title = title,
                Content = content,
                PrimaryButtonText = T("ОК"),
                CloseButtonText = T("Отмена"),
                DefaultButton = ContentDialogButton.Primary
            };

            dialog.PrimaryButtonClick += (_, args) =>
            {
                string value = input.Text.Trim();

                if (string.IsNullOrWhiteSpace(value))
                {
                    error.Text = T("Значение не может быть пустым");
                    error.Visibility = Visibility.Visible;
                    args.Cancel = true;
                    return;
                }

                if (value.IndexOfAny(new[] { '\\', '/', ':', '*', '?', '"', '<', '>', '|' }) >= 0)
                {
                    error.Text = T("Имя не должно содержать символы \\ / : * ? \" < > |");
                    error.Visibility = Visibility.Visible;
                    args.Cancel = true;
                }
            };

            if (await dialog.ShowModalAsync() != ContentDialogResult.Primary) return null;

            string result = input.Text.Trim();
            return string.IsNullOrWhiteSpace(result) ? null : result;
        }
        catch
        {
            return null;
        }
        finally
        {
            _isOpen = false;
        }
    }
}
