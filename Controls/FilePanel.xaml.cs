using System.IO;
using ArchCommander.Dialogs;
using ArchCommander.Models;
using ArchCommander.Services;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;
using Windows.Foundation;
using Windows.UI;
using Windows.UI.Core;
using static ArchCommander.Services.Localization;

namespace ArchCommander.Controls;

public enum PanelCommand
{
    Open,
    View,
    Edit,
    Copy,
    Move,
    Rename,
    Delete,
    Properties,
    NewFolder,
    Refresh,
    Explorer,
    Console,
    Paste
}

public sealed partial class FilePanel : UserControl
{
    private List<FileEntry> _entries = new();
    private readonly List<string> _history = new();
    private int _historyIndex = -1;
    private CancellationTokenSource? _navigationCts;
    private FileSystemService.DriveItem[] _drives = Array.Empty<FileSystemService.DriveItem>();
    private bool _suppressEvents;
    private bool _loaded;
    private int _cursorIndex = -1;
    private bool _active = true;

    private DispatcherTimer? _longPressTimer;
    private FileEntry? _contextEntry;
    private Point _contextPoint;
    private bool _longPressReached;
    private bool _rightPressActive;
    private bool _rightDragging;
    private Point _rightPressPoint;
    private int _rightAnchorIndex = -1;
    private HashSet<FileEntry>? _rightDragSnapshot;
    private IReadOnlyList<FileEntry>? _contextTargets;
    private bool _shiftHeld;
    private bool _ctrlHeld;
    private DispatcherTimer? _loadingTimer;

    private SortColumn _sortColumn = SortColumn.Name;
    private bool _sortDescending;
    private bool _showHidden;
    private string _filterMask = string.Empty;

    private Brush _accentBrush = new SolidColorBrush(Color.FromArgb(255, 0, 120, 215));
    private readonly Brush _transparentBrush = new SolidColorBrush(Colors.Transparent);

    public FilePanel()
    {
        InitializeComponent();

        PanelBorder.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(OnPanelPointerPressed), true);
        FileListView.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(OnListPointerPressed), true);
        FileListView.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler(OnListPointerMoved), true);
        FileListView.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(OnListPointerReleased), true);
        FileListView.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler(OnListPointerCaptureLost), true);
        FileListView.AddHandler(UIElement.ContextRequestedEvent,
            new TypedEventHandler<UIElement, ContextRequestedEventArgs>(OnListContextRequested), true);
        FileListView.Holding += OnListHolding;
        FileListView.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler(OnListKeyDown), true);
        FileListView.AddHandler(UIElement.KeyUpEvent, new KeyEventHandler(OnListKeyUp), true);

        // Пробел обрабатываем до того, как список применит своё поведение
        // (иначе выделение сбрасывается на одиночное).
        var spaceAccelerator = new KeyboardAccelerator { Key = VirtualKey.Space };
        spaceAccelerator.Invoked += OnSpaceAccelerator;
        FileListView.KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden;
        FileListView.KeyboardAccelerators.Add(spaceAccelerator);

        // Стрелки двигают только курсор (метки не меняются), поэтому
        // перехватываем их раньше списка.
        AddCursorAccelerator(VirtualKey.Up, -1);
        AddCursorAccelerator(VirtualKey.Down, 1);
        AddCursorAccelerator(VirtualKey.PageUp, -15);
        AddCursorAccelerator(VirtualKey.PageDown, 15);

        // Shift+стрелки — пометка диапазона (модификатор должен совпадать точно)
        AddCursorAccelerator(VirtualKey.Up, -1, VirtualKeyModifiers.Shift, markRange: true);
        AddCursorAccelerator(VirtualKey.Down, 1, VirtualKeyModifiers.Shift, markRange: true);

        Loaded += OnLoaded;
        EnableExternalDrop();
    }

    private void OnSpaceAccelerator(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        ToggleMarkAndAdvance();
    }

    private void OnListKeyDown(object sender, KeyRoutedEventArgs e)
    {
        switch (e.Key)
        {
            case VirtualKey.Shift:
            case VirtualKey.LeftShift:
            case VirtualKey.RightShift:
                _shiftHeld = true;
                break;
            case VirtualKey.Control:
            case VirtualKey.LeftControl:
            case VirtualKey.RightControl:
                _ctrlHeld = true;
                break;
        }
    }

    private void OnListKeyUp(object sender, KeyRoutedEventArgs e)
    {
        switch (e.Key)
        {
            case VirtualKey.Shift:
            case VirtualKey.LeftShift:
            case VirtualKey.RightShift:
                _shiftHeld = false;
                break;
            case VirtualKey.Control:
            case VirtualKey.LeftControl:
            case VirtualKey.RightControl:
                _ctrlHeld = false;
                break;
        }
    }

    private bool ShiftPressed => _shiftHeld || KeyboardState.Shift;

    private bool ControlPressed => _ctrlHeld || KeyboardState.Control;

    private void AddCursorAccelerator(VirtualKey key, int delta, VirtualKeyModifiers modifiers = VirtualKeyModifiers.None, bool markRange = false)
    {
        var accelerator = new KeyboardAccelerator { Key = key, Modifiers = modifiers };

        accelerator.Invoked += (_, args) =>
        {
            args.Handled = true;
            MoveCursorBy(delta, markRange: markRange || ShiftPressed);
        };

        FileListView.KeyboardAccelerators.Add(accelerator);
    }

    public event EventHandler? Activated;
    public event EventHandler<string>? Notice;
    public event EventHandler<FileEntry>? ItemActivated;
    public event EventHandler? StateChanged;
    public event EventHandler<PanelCommand>? CommandRequested;
    public event EventHandler<string>? NavigationFailed;

    public string CurrentPath { get; private set; } = string.Empty;

    /// <summary>Файл архива, открытого в панели (null — обычный каталог).</summary>
    public string? ArchiveFile { get; private set; }

    /// <summary>Путь внутри архива ('' — корень архива).</summary>
    public string ArchiveInnerPath { get; private set; } = string.Empty;

    public bool IsArchiveMode => ArchiveFile is not null;

    /// <summary>Открывает архив как папку.</summary>
    private async Task<bool> OpenArchiveAsync(
        string archiveFile,
        string innerPath,
        string displayPath,
        bool addToHistory,
        string? selectName)
    {
        _navigationCts?.Cancel();
        var cts = new CancellationTokenSource();
        _navigationCts = cts;

        ShowLoading(T("Чтение архива…"));

        List<FileEntry> entries;
        try
        {
            SortColumn sortColumn = _sortColumn;
            bool sortDescending = _sortDescending;

            entries = await Task.Run(() =>
            {
                List<FileEntry> list = ArchiveService.Enumerate(archiveFile, innerPath);
                FileSystemService.Sort(list, sortColumn, sortDescending);

                string? parentPath = string.IsNullOrEmpty(innerPath)
                    ? Path.GetDirectoryName(archiveFile)
                    : ArchiveService.BuildPath(archiveFile, ParentInner(innerPath));

                if (!string.IsNullOrEmpty(parentPath))
                {
                    list.Insert(0, new FileEntry
                    {
                        Name = "..",
                        FullPath = parentPath,
                        IsDirectory = true,
                        IsParent = true
                    });
                }

                return list;
            }, cts.Token);
        }
        catch (OperationCanceledException)
        {
            HideLoading();
            return false;
        }
        catch (Exception ex)
        {
            HideLoading();
            NavigationFailed?.Invoke(this, F("Не удалось открыть архив:\n{0}", ex.Message));
            return false;
        }

        if (cts.IsCancellationRequested)
        {
            HideLoading();
            return false;
        }

        ArchiveFile = archiveFile;
        ArchiveInnerPath = innerPath;
        CurrentPath = displayPath;
        _entries = entries;

        if (addToHistory)
        {
            PushHistory(displayPath);
        }

        Rebind(selectName, restoreSelection: false);
        UpdatePathUi();
        HideLoading();
        PathChanged?.Invoke(this, EventArgs.Empty);
        RaiseStateChanged();
        return true;
    }

    private static string ParentInner(string innerPath)
    {
        int index = innerPath.LastIndexOf('/');
        return index <= 0 ? string.Empty : innerPath[..index];
    }

    public event EventHandler? PathChanged;

    public string StatusText { get; private set; } = string.Empty;

    public bool ShowHidden
    {
        get => _showHidden;
        set
        {
            if (_showHidden == value) return;
            _showHidden = value;
            if (_loaded) _ = RefreshAsync();
        }
    }

    public string FilterMask
    {
        get => _filterMask;
        set
        {
            _filterMask = value ?? string.Empty;
            FilterBox.Text = _filterMask;
            if (_loaded) _ = RefreshAsync();
        }
    }

    public bool CanGoBack => _historyIndex > 0;
    public bool CanGoForward => _historyIndex >= 0 && _historyIndex < _history.Count - 1;

    public IReadOnlyList<FileEntry> SelectedEntries =>
        _entries.Where(e => e.IsMarked && !e.IsParent).ToList();

    /// <summary>Элемент под курсором панели (может быть служебной строкой «..»).</summary>
    public FileEntry? FocusedItem =>
        _cursorIndex >= 0 && _cursorIndex < _entries.Count ? _entries[_cursorIndex] : null;

    public FileEntry? FocusedEntry => FocusedItem is { IsParent: false } entry ? entry : null;


    public IReadOnlyList<FileEntry> GetTargets()
    {
        // Меню, открытое удержанием ПКМ на непомеченном элементе, действует именно на него.
        if (_contextTargets is { Count: > 0 } targets) return targets;
        var selected = SelectedEntries;
        if (selected.Count > 0) return selected;
        return FocusedEntry is { } focused ? new[] { focused } : Array.Empty<FileEntry>();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_loaded) return;
        _loaded = true;

        try
        {
            if (Application.Current.Resources["AccentFillColorDefaultBrush"] is Brush accent)
            {
                _accentBrush = accent;
            }
        }
        catch
        {
            // используем цвет по умолчанию
        }

        _ = RefreshDrivesAsync();
        UpdateHeaders();
    }

    // -------------------------------------------------------------- навигация

    public async Task<bool> NavigateAsync(string path, bool addToHistory = true, string? selectName = null)
    {
        string normalized = FileSystemService.Normalize(path);
        if (string.IsNullOrEmpty(normalized)) return false;

        // путь внутри архива: «C:\dir\file.zip\sub\file.txt»
        if (ArchiveService.TrySplit(normalized, out string archiveFile, out string archiveInner))
        {
            return await OpenArchiveAsync(archiveFile, archiveInner, normalized, addToHistory, selectName);
        }

        if (!Directory.Exists(normalized))
        {
            string? parent = FileSystemService.GetParent(normalized);
            while (parent is not null && !Directory.Exists(parent))
            {
                parent = FileSystemService.GetParent(parent);
            }

            if (parent is null) return false;
            normalized = parent;
        }

        _navigationCts?.Cancel();
        var cts = new CancellationTokenSource();
        _navigationCts = cts;

        List<FileEntry> entries;
        ShowLoading(T("Открытие каталога…"));

        try
        {
            string mask = _filterMask;
            bool hidden = _showHidden;
            SortColumn sortColumn = _sortColumn;
            bool sortDescending = _sortDescending;

            entries = await Task.Run(() =>
            {
                List<FileEntry> list = FileSystemService.Enumerate(normalized, mask, hidden);
                FileSystemService.Sort(list, sortColumn, sortDescending);

                string? parentPath = FileSystemService.GetParent(normalized);
                if (parentPath is not null)
                {
                    list.Insert(0, new FileEntry
                    {
                        Name = "..",
                        FullPath = parentPath,
                        IsDirectory = true,
                        IsParent = true
                    });
                }

                return list;
            }, cts.Token);
        }
        catch (OperationCanceledException)
        {
            HideLoading();
            return false;
        }
        catch (Exception ex)
        {
            HideLoading();
            NavigationFailed?.Invoke(this, F("Не удалось открыть каталог:\n{0}", ex.Message));
            return false;
        }

        if (cts.IsCancellationRequested)
        {
            HideLoading();
            return false;
        }

        string? previousFocus = addToHistory ? null : FocusedEntry?.Name;

        CurrentPath = normalized;
        _entries = entries;
        ArchiveFile = null;
        ArchiveInnerPath = string.Empty;

        if (addToHistory)
        {
            PushHistory(normalized);
        }

        Rebind(selectName ?? previousFocus, restoreSelection: previousFocus is not null);
        UpdatePathUi();
        HideLoading();
        PathChanged?.Invoke(this, EventArgs.Empty);
        RaiseStateChanged();
        return true;
    }

    public async Task RefreshAsync()
    {
        if (string.IsNullOrEmpty(CurrentPath))
        {
            return;
        }

        var marked = SelectedEntries.Select(e => e.FullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        string? focus = FocusedItem?.Name;

        await NavigateAsync(CurrentPath, addToHistory: false, selectName: focus);

        if (marked.Count > 0)
        {
            foreach (var entry in _entries)
            {
                if (marked.Contains(entry.FullPath)) entry.IsMarked = true;
            }

            UpdatePanelStatus();
        }
    }

    public async Task GoUpAsync()
    {
        string? parent = FileSystemService.GetParent(CurrentPath);
        if (parent is null) return;

        string currentName = Path.GetFileName(CurrentPath.TrimEnd('\\'));
        await NavigateAsync(parent, addToHistory: true, selectName: currentName);
    }

    public Task GoBackAsync()
    {
        if (!CanGoBack) return Task.CompletedTask;
        _historyIndex--;
        return NavigateAsync(_history[_historyIndex], addToHistory: false);
    }

    public Task GoForwardAsync()
    {
        if (!CanGoForward) return Task.CompletedTask;
        _historyIndex++;
        return NavigateAsync(_history[_historyIndex], addToHistory: false);
    }

    private void PushHistory(string path)
    {
        if (_historyIndex >= 0 && FileSystemService.PathsEqual(_history[_historyIndex], path)) return;

        if (_historyIndex < _history.Count - 1)
        {
            _history.RemoveRange(_historyIndex + 1, _history.Count - _historyIndex - 1);
        }

        _history.Add(path);
        _historyIndex = _history.Count - 1;
    }

    // -------------------------------------------------------------- отображение

    private void Rebind(string? selectName, bool restoreSelection = false)
    {
        foreach (var entry in _entries)
        {
            entry.IsMarked = false;
            entry.IsCursor = false;
            entry.PanelActive = _active;
        }

        FileListView.ItemsSource = _entries;

        bool onlyParent = _entries.All(e => e.IsParent);
        EmptyLabel.Visibility = onlyParent ? Visibility.Visible : Visibility.Collapsed;

        int index = 0;
        if (!string.IsNullOrEmpty(selectName))
        {
            int match = _entries.FindIndex(e =>
                string.Equals(e.Name, selectName, StringComparison.OrdinalIgnoreCase));
            if (match >= 0) index = match;
        }

        SetCursor(index, scroll: true);

        // плавное появление списка при смене каталога
        UiAnimations.FadeInWithSlide(FileListView, 6, 170);

        UpdatePanelStatus();
    }

    private void UpdatePathUi()
    {
        _suppressEvents = true;

        PathBox.Text = CurrentPath;
        PathBox.SelectionStart = 0;
        PathBox.SelectionLength = 0;

        string? root = Path.GetPathRoot(CurrentPath);
        var drive = _drives.FirstOrDefault(d =>
            root is not null && FileSystemService.PathsEqual(d.RootPath, root));
        if (drive is not null && !ReferenceEquals(DriveCombo.SelectedItem, drive))
        {
            DriveCombo.SelectedItem = drive;
        }

        _suppressEvents = false;
    }

    /// <summary>Показывает индикатор загрузки, если операция длится дольше 180 мс.</summary>
    private void ShowLoading(string message)
    {
        LoadingText.Text = message;

        _loadingTimer?.Stop();
        _loadingTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
        _loadingTimer.Tick += (_, _) =>
        {
            _loadingTimer?.Stop();
            _loadingTimer = null;

            LoadingRing.IsActive = true;
            LoadingPanel.Visibility = Visibility.Visible;
            FileListView.Opacity = 0.45;
            EmptyLabel.Opacity = 0.45;
        };
        _loadingTimer.Start();
    }

    private void HideLoading()
    {
        _loadingTimer?.Stop();
        _loadingTimer = null;

        LoadingRing.IsActive = false;
        LoadingPanel.Visibility = Visibility.Collapsed;
        FileListView.Opacity = 1;
        EmptyLabel.Opacity = 1;
    }

    private async Task RefreshDrivesAsync()
    {
        List<FileSystemService.DriveItem> drives;
        try
        {
            drives = await Task.Run(() => FileSystemService.GetDrives());
        }
        catch
        {
            return;
        }

        ApplyDrives(drives);
    }

    private void RefreshDrives()
    {
        ApplyDrives(FileSystemService.GetDrives());
    }

    /// <summary>Обновляет список дисков в фоне, если он изменился (свободное место, новые диски).</summary>
    public void RefreshDriveListIfClosed()
    {
        if (DriveCombo.IsDropDownOpen) return;
        _ = RefreshDrivesIfChangedAsync();
    }

    private async Task RefreshDrivesIfChangedAsync()
    {
        List<FileSystemService.DriveItem> drives;
        try
        {
            drives = await Task.Run(() => FileSystemService.GetDrives());
        }
        catch
        {
            return;
        }

        bool same = drives.Count == _drives.Length &&
                    drives.Select(d => d.RootPath + "|" + d.Display)
                        .SequenceEqual(
                            _drives.Select(d => d.RootPath + "|" + d.Display),
                            StringComparer.OrdinalIgnoreCase);

        if (same) return;

        ApplyDrives(drives);
    }

    private void ApplyDrives(List<FileSystemService.DriveItem> drives)
    {
        _drives = drives.ToArray();

        _suppressEvents = true;
        DriveCombo.ItemsSource = _drives;

        string? root = Path.GetPathRoot(CurrentPath);
        DriveCombo.SelectedItem = _drives.FirstOrDefault(d =>
            !d.IsPortable && root is not null && FileSystemService.PathsEqual(d.RootPath, root));

        _suppressEvents = false;
    }

    private void UpdateHeaders()
    {
        NameHeader.Content = HeaderText(T("Имя"), SortColumn.Name);
        SizeHeader.Content = HeaderText(T("Размер"), SortColumn.Size);
        DateHeader.Content = HeaderText(T("Изменён"), SortColumn.Modified);
        AttrHeader.Content = HeaderText(T("Атр."), SortColumn.Attributes);
    }

    private string HeaderText(string title, SortColumn column)
    {
        if (column != _sortColumn) return title;
        return title + (_sortDescending ? " ▼" : " ▲");
    }

    public void SetSort(SortColumn column, bool? descending = null)
    {
        if (column == _sortColumn)
        {
            _sortDescending = descending ?? !_sortDescending;
        }
        else
        {
            _sortColumn = column;
            _sortDescending = descending ?? false;
        }

        UpdateHeaders();

        if (_entries.Count == 0) return;

        FileEntry? cursorEntry = FocusedItem;

        FileSystemService.Sort(_entries, _sortColumn, _sortDescending);

        // строка «..» всегда остаётся первой
        int parentIndex = _entries.FindIndex(e => e.IsParent);
        if (parentIndex > 0)
        {
            var parentEntry = _entries[parentIndex];
            _entries.RemoveAt(parentIndex);
            _entries.Insert(0, parentEntry);
        }

        FileListView.ItemsSource = _entries.ToList();

        // метки остаются на тех же объектах, курсор — на той же строке
        int cursorIndex = cursorEntry is null ? 0 : Math.Max(0, _entries.IndexOf(cursorEntry));
        SetCursor(cursorIndex, scroll: false);

        UpdatePanelStatus();
    }

    public (SortColumn Column, bool Descending) GetSortState() => (_sortColumn, _sortDescending);

    private void UpdatePanelStatus()
    {
        int directories = _entries.Count(e => e.IsDirectory && !e.IsParent);
        int files = _entries.Count(e => !e.IsDirectory);
        var selected = SelectedEntries;
        long selectedSize = selected.Where(e => !e.IsDirectory).Sum(e => e.Size);

        string text = $"{Formatting.FormatCount(directories, "папка", "папки", "папок")} · " +
                      Formatting.FormatCount(files, "файл", "файла", "файлов");
        if (selected.Count > 0)
        {
            text += F(" · выделено {0} ({1})", selected.Count, Formatting.FormatSize(selectedSize));
        }

        if (IsArchiveMode)
        {
            text += T(" · архив, только чтение");
        }

        PanelStatus.Text = text;
        StatusText = text;
        RaiseStateChanged();
    }

    private void RaiseStateChanged()
    {
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    // -------------------------------------------------------------- клавиатура

    public void ActivateFocused()
    {
        if (FocusedItem is not { } entry) return;

        if (entry.IsParent)
        {
            _ = GoUpAsync();
            return;
        }

        ItemActivated?.Invoke(this, entry);
    }

    public void ToggleSelection()
    {
        var item = FocusedItem;
        if (item is null || item.IsParent) return;

        item.IsMarked = !item.IsMarked;
        UpdatePanelStatus();
    }

    /// <summary>
    /// Insert / пробел : пометить/снять пометку текущего
    /// элемента и перейти строкой ниже.
    /// </summary>
    public void ToggleMarkAndAdvance()
    {
        var item = FocusedItem;
        if (item is null) return;

        if (!item.IsParent) item.IsMarked = !item.IsMarked;

        UpdatePanelStatus();
        MoveCursorBy(1);
    }

    /// <summary>Перемещение курсора без изменения пометок.</summary>
    public void MoveCursorBy(int delta, bool markRange = false)
    {
        if (_entries.Count == 0) return;

        int index = _cursorIndex < 0 ? 0 : _cursorIndex;
        int next = Math.Clamp(index + delta, 0, _entries.Count - 1);
        if (next == index && !markRange) return;

        if (markRange)
        {
            int from = Math.Min(index, next);
            int to = Math.Max(index, next);
            if (next < index) (from, to) = (next, index);

            for (int i = from; i <= to; i++)
            {
                if (!_entries[i].IsParent) _entries[i].IsMarked = true;
            }

            if (!_entries[next].IsParent) _entries[next].IsMarked = true;
        }

        SetCursor(next, scroll: true);
        UpdatePanelStatus();
    }

    public void MoveCursorToEdge(bool end)
    {
        if (_entries.Count == 0) return;
        SetCursor(end ? _entries.Count - 1 : 0, scroll: true);
        UpdatePanelStatus();
    }

    public void SelectAll()
    {
        foreach (var entry in _entries)
        {
            if (entry.IsParent) continue;
            entry.IsMarked = true;
        }

        UpdatePanelStatus();
    }

    public void ClearSelection()
    {
        foreach (var entry in _entries) entry.IsMarked = false;
        UpdatePanelStatus();
    }

    public void InvertSelection()
    {
        foreach (var entry in _entries)
        {
            if (entry.IsParent) continue;
            entry.IsMarked = !entry.IsMarked;
        }

        UpdatePanelStatus();
    }

    public void SelectByName(string name)
    {
        int match = _entries.FindIndex(e => string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase));
        if (match < 0) return;

        SetCursor(match, scroll: true);
        UpdatePanelStatus();
    }

    /// <summary>Устанавливает курсор на указанную строку.</summary>
    private void SetCursor(int index, bool scroll)
    {
        if (_entries.Count == 0)
        {
            _cursorIndex = -1;
            return;
        }

        index = Math.Clamp(index, 0, _entries.Count - 1);

        if (_cursorIndex >= 0 && _cursorIndex < _entries.Count && _cursorIndex != index)
        {
            _entries[_cursorIndex].IsCursor = false;
        }

        _cursorIndex = index;

        var entry = _entries[index];
        entry.IsCursor = true;
        entry.PanelActive = _active;

        if (scroll) FileListView.ScrollIntoView(entry);
    }

    public void FocusList()
    {
        _ = FocusListAsync();
    }

    private async Task FocusListAsync()
    {
        for (int attempt = 0; attempt < 8; attempt++)
        {
            if (attempt > 0)
            {
                await Task.Delay(40);
            }

            try
            {
                FileListView.UpdateLayout();
            }
            catch
            {
                // разметка обновится сама
            }

            if (FileListView.Focus(FocusState.Programmatic))
            {
                return;
            }
        }

        // фокус остаётся на строке пути — это допустимо
    }

    public void FocusAddress()
    {
        PathBox.Focus(FocusState.Programmatic);
        PathBox.SelectAll();
    }

    public void ShowDriveList()
    {
        _ = RefreshDrivesIfChangedAsync();
        DriveCombo.IsDropDownOpen = true;
    }

    /// <summary>Пересчитывает цвета строк (после смены темы).</summary>
    public void RefreshRowVisuals()
    {
        foreach (var entry in _entries) entry.RefreshVisuals();
    }

    /// <summary>Обновляет строки панели при смене языка интерфейса.</summary>
    public void RefreshLocalizedTexts()
    {
        UpdateHeaders();
        UpdatePanelStatus();
        _ = RefreshAsync();
    }

    public void SetActive(bool active)
    {
        _active = active;
        PanelBorder.BorderBrush = active ? _accentBrush : _transparentBrush;

        foreach (var entry in _entries) entry.PanelActive = active;
    }

    /// <summary>
    /// Полупрозрачные (или обычные) поверхности панели — для режима
    /// «эффекты прозрачности».
    /// </summary>
    public void ApplySurface(bool transparent, bool light)
    {
        ThemePalette palette = ThemeService.GetPalette(ThemeService.Mode, light);
        bool useTransparency = transparent && !palette.IsCustom;

        Color panel = useTransparency
            ? light ? Color.FromArgb(0xB4, 0xFB, 0xFB, 0xFB) : Color.FromArgb(0xB4, 0x1E, 0x1E, 0x1E)
            : palette.Panel;

        Color bar = useTransparency
            ? light ? Color.FromArgb(0x99, 0xF3, 0xF3, 0xF3) : Color.FromArgb(0x99, 0x2B, 0x2B, 0x2B)
            : palette.Bar;

        PanelBorder.Background = new SolidColorBrush(panel);
        NavBorder.Background = new SolidColorBrush(bar);
        HeaderBorder.Background = new SolidColorBrush(bar);
        PanelStatusBar.Background = new SolidColorBrush(bar);

        _accentBrush = new SolidColorBrush(palette.Accent);
        PanelBorder.BorderBrush = _active ? _accentBrush : _transparentBrush;
    }

    // -------------------------------------------------------------- события UI

    private void OnPanelPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        Activated?.Invoke(this, EventArgs.Empty);
    }

    private void OnControlGotFocus(object sender, RoutedEventArgs e)
    {
        Activated?.Invoke(this, EventArgs.Empty);
    }

    private void OnListGotFocus(object sender, RoutedEventArgs e)
    {
        Activated?.Invoke(this, EventArgs.Empty);
    }

    private void OnListDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (FindEntry(e.OriginalSource) is not { } entry) return;

        if (entry.IsParent)
        {
            _ = GoUpAsync();
            return;
        }

        ItemActivated?.Invoke(this, entry);
    }

    // Левая кнопка: клик — курсор + пометка только этого элемента (Ctrl — переключить,
    // Shift — пометить диапазон).
    //
    // Правая кнопка — как в Total Commander (режим выделения правой кнопкой):
    // короткий щелчок помечает / снимает пометку файла, не сбрасывая остальные
    // и не двигая курсор; перетаскивание с зажатой ПКМ помечает диапазон;
    // удержание (~0,5 с) открывает контекстное меню.

    private void OnListPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(FileListView);
        FileEntry? entry = FindEntry(e.OriginalSource);

        if (point.Properties.IsLeftButtonPressed)
        {
            StopLongPress();

            if (entry is null) return;

            int index = _entries.IndexOf(entry);
            if (index < 0) return;

            bool ctrl = ControlPressed;
            bool shift = ShiftPressed;

            if (entry.IsParent)
            {
                SetCursor(index, scroll: false);
                return;
            }

            if (shift && _cursorIndex >= 0)
            {
                int from = Math.Min(_cursorIndex, index);
                int to = Math.Max(_cursorIndex, index);
                for (int i = from; i <= to; i++)
                {
                    if (!_entries[i].IsParent) _entries[i].IsMarked = true;
                }
            }
            else if (ctrl)
            {
                entry.IsMarked = !entry.IsMarked;
            }
            else
            {
                foreach (var item in _entries) item.IsMarked = false;
                entry.IsMarked = true;
            }

            SetCursor(index, scroll: false);
            UpdatePanelStatus();
            return;
        }

        if (!point.Properties.IsRightButtonPressed) return;

        _contextEntry = entry;
        _contextPoint = point.Position;
        _rightPressPoint = point.Position;
        _rightAnchorIndex = entry is null ? -1 : _entries.IndexOf(entry);
        _rightDragSnapshot = null;
        _rightDragging = false;
        _longPressReached = false;
        _rightPressActive = true;

        StartLongPress();
    }

    private static bool IsKeyDown(VirtualKey key) => KeyboardState.IsDown(key);

    /// <summary>
    /// Движение мыши с зажатой ПКМ: удержание превращается в выделение диапазона
    /// (как в Total Commander), таймер контекстного меню отменяется.
    /// </summary>
    private void OnListPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_rightPressActive) return;

        var point = e.GetCurrentPoint(FileListView);
        if (!point.Properties.IsRightButtonPressed) return;

        if (!_rightDragging)
        {
            double dx = point.Position.X - _rightPressPoint.X;
            double dy = point.Position.Y - _rightPressPoint.Y;
            if (dx * dx + dy * dy < 36) return; // сдвиг меньше 6 px — ещё щелчок/удержание

            StopLongPress();
            _rightDragging = true;
            _rightDragSnapshot = _entries.Where(x => x.IsMarked).ToHashSet();

            if (!IsValidRightAnchor()) return;
            _contextEntry = _entries[_rightAnchorIndex];
        }

        if (!IsValidRightAnchor()) return;

        FileEntry? over = FindEntryAtPoint(FileListView, point.Position) ?? FindEntry(e.OriginalSource);
        if (over is null || over.IsParent) return;

        int index = _entries.IndexOf(over);
        if (index < 0) return;

        MarkRightDragRange(index);
    }

    private bool IsValidRightAnchor() =>
        _rightAnchorIndex >= 0 && _rightAnchorIndex < _entries.Count &&
        !_entries[_rightAnchorIndex].IsParent;

    private void MarkRightDragRange(int index)
    {
        if (_rightDragSnapshot is null) return;

        int from = Math.Min(_rightAnchorIndex, index);
        int to = Math.Max(_rightAnchorIndex, index);
        bool changed = false;

        for (int i = 0; i < _entries.Count; i++)
        {
            var item = _entries[i];
            if (item.IsParent) continue;

            bool marked = i >= from && i <= to || _rightDragSnapshot.Contains(item);
            if (item.IsMarked == marked) continue;

            item.IsMarked = marked;
            changed = true;
        }

        if (changed) UpdatePanelStatus();
    }

    private void ResetRightPress()
    {
        _rightPressActive = false;
        _rightDragging = false;
        _rightDragSnapshot = null;
        _rightAnchorIndex = -1;
        _longPressReached = false;
        StopLongPress();
    }

    private void OnListPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_rightPressActive) return;

        bool dragging = _rightDragging;
        bool longPress = _longPressReached;
        FileEntry? entry = _contextEntry;
        Point point = _contextPoint;

        ResetRightPress();

        if (dragging) return;

        if (longPress)
        {
            ShowContextMenu(entry, point);
        }
        else if (entry is { IsParent: false })
        {
            // Как в Total Commander: ПКМ переключает пометку, остальные сохраняются.
            entry.IsMarked = !entry.IsMarked;
            UpdatePanelStatus();
        }
    }

    private void OnListPointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        ResetRightPress();
    }

    private void StartLongPress()
    {
        StopLongPress();

        _longPressTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _longPressTimer.Tick += OnLongPressTick;
        _longPressTimer.Start();
    }

    private void StopLongPress()
    {
        if (_longPressTimer is null) return;

        _longPressTimer.Stop();
        _longPressTimer.Tick -= OnLongPressTick;
        _longPressTimer = null;
    }

    private void OnLongPressTick(object? sender, object e)
    {
        StopLongPress();
        if (_rightPressActive) _longPressReached = true;
    }

    /// <summary>Долгое нажатие пальцем/пером — тоже контекстное меню.</summary>
    private void OnListHolding(object sender, HoldingRoutedEventArgs e)
    {
        if (e.HoldingState != HoldingState.Started) return;

        e.Handled = true;

        var entry = FindEntry(e.OriginalSource);
        SelectForContext(entry);
        ShowContextMenu(entry, e.GetPosition(FileListView));
    }

    /// <summary>
    /// Меню с клавиатуры (Shift+F10 / клавиша «Меню»). Для мыши меню открывается
    /// по долгому нажатию, поэтому сам запрос только помечаем обработанным.
    /// </summary>
    private void OnListContextRequested(UIElement sender, ContextRequestedEventArgs args)
    {
        args.Handled = true;

        if (args.TryGetPosition(FileListView, out Point position))
        {
            _contextPoint = position;
            return;
        }

        FileEntry? entry = FocusedItem;
        SelectForContext(entry);
        ShowContextMenu(entry, null);
    }

    /// <summary>Контекстное меню для строки под курсором (Shift+F10).</summary>
    public void ShowContextMenuForCursor()
    {
        FileEntry? entry = FocusedItem;
        SelectForContext(entry);
        ShowContextMenu(entry, null);
    }

    private void ShowContextMenu(FileEntry? entry, Point? position)
    {
        var flyout = (MenuFlyout)Resources[entry switch
        {
            { IsParent: true } => "ParentMenu",
            null => "PanelMenu",
            _ => "ItemMenu"
        }];

        // Правый клик/удержание не меняет пометки. Если элемент под указателем не
        // помечен, команды меню должны относиться именно к нему, а не к курсору
        // или к ранее помеченной группе.
        _contextTargets = entry is { IsParent: false, IsMarked: false } single
            ? new[] { single }
            : null;

        void OnClosed(object? s, object args)
        {
            flyout.Closed -= OnClosed;
            _contextTargets = null;
        }

        flyout.Closed += OnClosed;

        if (position is { } point)
        {
            flyout.ShowAt(FileListView, new FlyoutShowOptions { Position = point });
        }
        else
        {
            flyout.ShowAt(FileListView);
        }
    }

    private void SelectForContext(FileEntry? entry)
    {
        if (entry is null) return;

        int index = _entries.IndexOf(entry);
        if (index >= 0) SetCursor(index, scroll: false);

        if (entry.IsParent || entry.IsMarked) return;

        // пометки других элементов сохраняются
        foreach (var item in _entries) item.IsMarked = false;
        entry.IsMarked = true;
        UpdatePanelStatus();
    }

    /// <summary>Находит элемент списка под указателем (или null для пустого места).</summary>
    private static FileEntry? FindEntry(object? source)
    {
        var current = source as DependencyObject;

        while (current is not null and not ListView)
        {
            if (current is FrameworkElement { DataContext: FileEntry entry }) return entry;
            current = VisualTreeHelper.GetParent(current);
        }

        return null;
    }

    private FileEntry? FindEntryAt(Point hostPoint)
    {
        try
        {
            foreach (var element in VisualTreeHelper.FindElementsInHostCoordinates(hostPoint, FileListView))
            {
                if (element is FrameworkElement { DataContext: FileEntry entry }) return entry;
            }
        }
        catch
        {
            // координаты недоступны — используем запасной путь
        }

        return null;
    }

    /// <summary>Запасной поиск: координаты относительно самой панели.</summary>
    private FileEntry? FindEntryAtPoint(UIElement reference, Point point)
    {
        try
        {
            Point global = reference.TransformToVisual(null).TransformPoint(point);
            return FindEntryAt(global);
        }
        catch
        {
            return null;
        }
    }

    private async void OnPathBoxKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            string text = PathBox.Text.Trim();
            if (text.Length == 0)
            {
                PathBox.Text = CurrentPath;
                return;
            }

            bool ok = await NavigateAsync(text);
            if (!ok)
            {
                PathBox.Text = CurrentPath;
                NavigationFailed?.Invoke(this, F("Каталог не найден:\n{0}", text));
            }
            else
            {
                DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, FocusList);
            }
        }
        else if (e.Key == VirtualKey.Escape)
        {
            e.Handled = true;
            PathBox.Text = CurrentPath;
            FocusList();
        }
    }

    private async void OnFilterBoxKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            _filterMask = FilterBox.Text.Trim();
            await RefreshAsync();
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, FocusList);
        }
        else if (e.Key == VirtualKey.Escape)
        {
            e.Handled = true;
            FilterBox.Text = string.Empty;
            _filterMask = string.Empty;
            await RefreshAsync();
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, FocusList);
        }
    }

    private async void OnDriveComboSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressEvents || !_loaded) return;
        if (DriveCombo.SelectedItem is not FileSystemService.DriveItem drive) return;

        if (drive.IsPortable)
        {
            bool opened = PortableDevices.Open(drive.ShellPath);
            string deviceName = drive.Display
                .Replace(" — портативное устройство", string.Empty)
                .Replace(T(" — портативное устройство"), string.Empty);

            Notice?.Invoke(this,
                F("«{0}» — портативное устройство (MTP).\n\n", deviceName) +
                T("Windows не даёт к таким устройствам доступ как к обычному диску, поэтому оно открыто в Проводнике. ") +
                T("Скопируйте нужные файлы в локальную папку — здесь они сразу станут доступны для работы.\n\n") +
                (opened ? string.Empty : T("Не удалось открыть устройство автоматически.")));

            _suppressEvents = true;
            string? root = Path.GetPathRoot(CurrentPath);
            DriveCombo.SelectedItem = _drives.FirstOrDefault(d =>
                !d.IsPortable && root is not null && FileSystemService.PathsEqual(d.RootPath, root));
            _suppressEvents = false;
            return;
        }

        if (!FileSystemService.PathsEqual(drive.RootPath, CurrentPath))
        {
            await NavigateAsync(drive.RootPath);
        }
    }

    private void OnDriveComboDropDownOpened(object? sender, object e)
    {
        _ = RefreshDrivesIfChangedAsync();
    }

    private async void OnUpClick(object sender, RoutedEventArgs e)
    {
        await GoUpAsync();
    }

    private async void OnRefreshClick(object sender, RoutedEventArgs e)
    {
        await RefreshAsync();
    }

    private void OnNameHeaderClick(object sender, RoutedEventArgs e) => SetSort(SortColumn.Name);

    private void OnSizeHeaderClick(object sender, RoutedEventArgs e) => SetSort(SortColumn.Size);

    private void OnDateHeaderClick(object sender, RoutedEventArgs e) => SetSort(SortColumn.Modified);

    private void OnAttrHeaderClick(object sender, RoutedEventArgs e) => SetSort(SortColumn.Attributes);

    private void OnContextOpen(object sender, RoutedEventArgs e) => CommandRequested?.Invoke(this, PanelCommand.Open);

    private void OnContextView(object sender, RoutedEventArgs e) => CommandRequested?.Invoke(this, PanelCommand.View);

    private void OnContextEdit(object sender, RoutedEventArgs e) => CommandRequested?.Invoke(this, PanelCommand.Edit);

    private void OnContextCopy(object sender, RoutedEventArgs e) => CommandRequested?.Invoke(this, PanelCommand.Copy);

    private void OnContextMove(object sender, RoutedEventArgs e) => CommandRequested?.Invoke(this, PanelCommand.Move);

    private void OnContextRename(object sender, RoutedEventArgs e) => CommandRequested?.Invoke(this, PanelCommand.Rename);

    private void OnContextDelete(object sender, RoutedEventArgs e) => CommandRequested?.Invoke(this, PanelCommand.Delete);

    private void OnContextProperties(object sender, RoutedEventArgs e) => CommandRequested?.Invoke(this, PanelCommand.Properties);

    private void OnContextExplorer(object sender, RoutedEventArgs e) => CommandRequested?.Invoke(this, PanelCommand.Explorer);

    private void OnContextConsole(object sender, RoutedEventArgs e) => CommandRequested?.Invoke(this, PanelCommand.Console);

    private void OnContextRefresh(object sender, RoutedEventArgs e) => CommandRequested?.Invoke(this, PanelCommand.Refresh);

    private void OnContextNewFolder(object sender, RoutedEventArgs e) => CommandRequested?.Invoke(this, PanelCommand.NewFolder);

    private void OnPanelPaste(object sender, RoutedEventArgs e) => CommandRequested?.Invoke(this, PanelCommand.Paste);

    private void OnPanelSelectAll(object sender, RoutedEventArgs e) => SelectAll();

    private void OnParentGoUp(object sender, RoutedEventArgs e) => _ = GoUpAsync();

    // -------------------------------------------------------------- Drag & Drop в/из проводника

    public void EnableExternalDrop()
    {
        AllowDrop = true;
        DragOver += (_, e) =>
        {
            if (e.DataView.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.StorageItems))
            {
                e.AcceptedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Copy;
                e.DragUIOverride.Caption = T("Копировать сюда");
                e.DragUIOverride.IsCaptionVisible = true;
            }
        };

        Drop += async (_, e) =>
        {
            if (!e.DataView.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.StorageItems)) return;

            var deferral = e.GetDeferral();
            try
            {
                var items = await e.DataView.GetStorageItemsAsync();
                var paths = items.Select(i => i.Path).Where(p => !string.IsNullOrEmpty(p)).ToList();
                if (paths.Count > 0)
                {
                    Activated?.Invoke(this, EventArgs.Empty);
                    DropReceived?.Invoke(this, (paths, e.DataView.RequestedOperation == Windows.ApplicationModel.DataTransfer.DataPackageOperation.Move));
                }
            }
            catch
            {
                // игнорируем некорректные данные
            }
            finally
            {
                deferral.Complete();
            }
        };
    }

    public event EventHandler<(IReadOnlyList<string> Paths, bool Move)>? DropReceived;
}
