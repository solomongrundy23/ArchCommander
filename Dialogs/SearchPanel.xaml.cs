using System.Collections.ObjectModel;
using System.IO;
using System.Text.RegularExpressions;
using ArchCommander.Models;
using ArchCommander.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using static ArchCommander.Services.Localization;

namespace ArchCommander.Dialogs;

public sealed record SearchResult(string Name, string FullPath, string Location, string SizeText)
{
    public override string ToString() => Name;
}

public sealed partial class SearchPanel : UserControl
{
    private const int MaxResults = 2000;

    private readonly ObservableCollection<SearchResult> _results = new();
    private CancellationTokenSource? _cts;

    public SearchPanel()
    {
        InitializeComponent();
        ResultsList.ItemsSource = _results;
        Unloaded += (_, _) => _cts?.Cancel();
    }

    public string RootPath { get; set; } = string.Empty;

    public event EventHandler<SearchResult>? ResultActivated;

    public void StartSearch() => OnSearchClick(this, new RoutedEventArgs());

    private async void OnSearchClick(object sender, RoutedEventArgs e)
    {
        if (_cts is not null)
        {
            _cts.Cancel();
            return;
        }

        string root = RootPath;
        if (string.IsNullOrEmpty(root) || !Directory.Exists(root))
        {
            StatusLabel.Text = T("Каталог для поиска недоступен.");
            return;
        }

        string mask = MaskBox.Text.Trim();
        bool recurse = RecurseBox.IsChecked == true;
        Regex[]? masks = FileSystemService.BuildMask(mask);

        _results.Clear();
        var cts = new CancellationTokenSource();
        _cts = cts;
        CancellationToken token = cts.Token;

        SearchButton.Content = T("Остановить");
        SearchProgress.Visibility = Visibility.Visible;
        StatusLabel.Text = T("Поиск…");

        var dispatcher = DispatcherQueue;
        int found = 0;

        try
        {
            await Task.Run(() =>
            {
                var options = new EnumerationOptions
                {
                    IgnoreInaccessible = true,
                    AttributesToSkip = 0,
                    RecurseSubdirectories = false
                };

                var pending = new Stack<string>();
                pending.Push(root);

                while (pending.Count > 0)
                {
                    token.ThrowIfCancellationRequested();
                    if (Volatile.Read(ref found) >= MaxResults) break;

                    string directory = pending.Pop();

                    FileSystemInfo[] items;
                    try
                    {
                        items = new DirectoryInfo(directory).EnumerateFileSystemInfos("*", options).ToArray();
                    }
                    catch
                    {
                        continue;
                    }

                    dispatcher.TryEnqueue(() => StatusLabel.Text = F("Поиск… {0}", directory));

                    foreach (var info in items)
                    {
                        token.ThrowIfCancellationRequested();

                        try
                        {
                            FileAttributes attributes = info.Attributes;
                            if ((attributes & FileAttributes.Directory) != 0)
                            {
                                if (recurse && (attributes & FileAttributes.ReparsePoint) == 0)
                                {
                                    pending.Push(info.FullName);
                                }

                                continue;
                            }

                            if (masks is { Length: > 0 } && !MatchesAny(info.Name, masks)) continue;

                            long size = 0;
                            try { size = ((FileInfo)info).Length; } catch { }

                            var result = new SearchResult(
                                info.Name,
                                info.FullName,
                                directory,
                                Formatting.FormatSize(size));

                            dispatcher.TryEnqueue(() =>
                            {
                                if (_results.Count >= MaxResults) return;
                                _results.Add(result);
                                found = _results.Count;
                                StatusLabel.Text = F("Найдено: {0}", found);
                            });
                        }
                        catch
                        {
                            // пропускаем недоступные элементы
                        }
                    }
                }
            }, token);

            StatusLabel.Text = F("Поиск завершён. Найдено: {0}", _results.Count);
        }
        catch (OperationCanceledException)
        {
            StatusLabel.Text = F("Поиск остановлен. Найдено: {0}", _results.Count);
        }
        catch (Exception ex)
        {
            StatusLabel.Text = F("Ошибка поиска: {0}", ex.Message);
        }
        finally
        {
            cts.Dispose();
            if (ReferenceEquals(_cts, cts)) _cts = null;
            SearchButton.Content = T("Найти");
            SearchProgress.Visibility = Visibility.Collapsed;
        }
    }

    private static bool MatchesAny(string name, Regex[] masks)
    {
        foreach (var regex in masks)
        {
            if (regex.IsMatch(name)) return true;
        }

        return false;
    }

    private void OnResultsDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (ResultsList.SelectedItem is SearchResult result)
        {
            ResultActivated?.Invoke(this, result);
        }
    }

    public void ActivateSelected()
    {
        if (ResultsList.SelectedItem is SearchResult result)
        {
            ResultActivated?.Invoke(this, result);
        }
    }
}
