using System.ComponentModel;
using AdbMirrorStudio.App.ViewModels;
using AdbMirrorStudio.Application.Adb;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace AdbMirrorStudio.App;

public sealed record DevicePathChoice(DevicePathEntry Entry)
{
    private string Extension => Path.GetExtension(Entry.Name).TrimStart('.').ToUpperInvariant();
    private bool IsImage => Extension is "PNG" or "JPG" or "JPEG" or "WEBP" or "GIF" or "BMP";
    public string FileGlyph => IsImage ? "\uEB9F" : "\uE8A5";
    public string Kind => Entry.IsDirectory ? "文件夹" : IsImage ? $"{Extension} 图片" : Extension switch
    {
        "TXT" or "LOG" => "文本文件",
        "" => "文件",
        _ => $"{Extension} 文件"
    };
    public string OpenLabel => $"打开 {Entry.Name} 目录";
    public string TransferPath => Entry.IsDirectory ? Entry.FullPath.TrimEnd('/') + "/" : Entry.FullPath;
}

public sealed partial class DevicePathPicker : UserControl
{
    private const string Storage = "/sdcard";
    private static readonly (string Path, string Label, string Glyph)[] Locations =
    [
        (Storage, "内部存储", "\uE8EA"), ("/sdcard/Download", "下载", "\uE896"),
        ("/sdcard/Documents", "文档", "\uE8A5"), ("/sdcard/Pictures", "图片", "\uEB9F"),
        ("/sdcard/DCIM/Camera", "相机", "\uE722"), ("/sdcard/Movies", "视频", "\uE714"),
        ("/sdcard/Music", "音乐", "\uE8D6")
    ];

    private readonly MainViewModel _model;
    private readonly string _serial;
    private readonly bool _includeFiles;
    private readonly StudioDialog _dialog = new();
    private readonly List<string> _history = [];
    private int _historyIndex = -1;
    private CancellationToken _token;
    private Task _listing = Task.CompletedTask;
    private string _directory = Storage;
    private bool _ready;
    private string? _result;

    internal DevicePathPicker(MainViewModel model, string serial, bool includeFiles)
    {
        _model = model;
        _serial = serial;
        _includeFiles = includeFiles;
        InitializeComponent();
        foreach (var (path, label, glyph) in Locations)
        {
            var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
            content.Children.Add(new FontIcon { Glyph = glyph, FontSize = 16 });
            content.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
            var button = LocationButton(path, label);
            button.Content = content;
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            button.HorizontalContentAlignment = HorizontalAlignment.Left;
            button.MinHeight = 34;
            Places.Children.Add(button);
        }
    }

    internal void FitLayout(double windowHeight)
    {
        bool narrow = Width < 540;
        Explorer.Height = Math.Clamp(windowHeight - (narrow ? 310 : 250), narrow ? 200 : 155, 346);
        Grid.SetRowSpan(PlacesHost, narrow ? 1 : 2);
        Grid.SetColumnSpan(PlacesHost, narrow ? 2 : 1);
        PlacesHost.Width = narrow ? double.NaN : 152;
        PlacesHost.BorderThickness = narrow ? new Thickness(0, 0, 0, 1) : new Thickness(0, 0, 1, 0);
        PlacesHost.HorizontalScrollBarVisibility = narrow ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
        PlacesHost.HorizontalScrollMode = narrow ? ScrollMode.Enabled : ScrollMode.Disabled;
        PlacesHost.VerticalScrollBarVisibility = narrow ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
        Places.Orientation = narrow ? Orientation.Horizontal : Orientation.Vertical;
        PlacesHeading.Visibility = ListHint.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
        Grid.SetColumn(FolderPane, narrow ? 0 : 1);
        Grid.SetColumnSpan(FolderPane, narrow ? 2 : 1);
        Grid.SetColumnSpan(Selection, narrow ? 2 : 1);
        Grid.SetRow(Actions, narrow ? 1 : 0);
        Actions.Margin = new Thickness(0, narrow ? 8 : 0, 0, 0);
    }

    internal async Task<string?> PickAsync(XamlRoot root, string initialPath)
    {
        using var lifetime = new CancellationTokenSource();
        _token = lifetime.Token;
        string input = initialPath.Trim();
        string? preferred = null;
        if (input.StartsWith('/') && !input.Any(char.IsControl))
        {
            _directory = "/" + string.Join('/', input.Split('/', StringSplitOptions.RemoveEmptyEntries));
            if (_includeFiles && !input.EndsWith('/') && _directory is not (Storage or "/"))
            {
                preferred = _directory;
                _directory = ParentDirectory(_directory);
            }
        }
        _dialog.XamlRoot = root;
        PickerTitle.Text = _includeFiles ? "选择设备文件或目录" : "选择设备目标目录";
        AutomationProperties.SetName(_dialog, PickerTitle.Text);
        _dialog.Content = this;
        DeviceLabel.Text = _model.HeaderContext;
        ToolTipService.SetToolTip(DeviceLabel, DeviceLabel.Text);
        _dialog.Opened += (_, _) =>
        {
            if (_token.IsCancellationRequested) _dialog.Hide();
            else Navigate(_directory, preferred);
        };
        _dialog.Closed += (_, _) => lifetime.Cancel();
        void DeviceChanged(object? sender, PropertyChangedEventArgs args)
        {
            if (args.PropertyName is not (nameof(MainViewModel.SelectedDeviceSerial) or nameof(MainViewModel.IsSelectedDeviceOnline))) return;
            if (_model.SelectedDeviceSerial == _serial && _model.IsSelectedDeviceOnline) return;
            _result = null;
            lifetime.Cancel();
            _dialog.Hide();
        }
        _model.PropertyChanged += DeviceChanged;
        try
        {
            await _dialog.ShowAsync();
            return _result;
        }
        finally
        {
            _model.PropertyChanged -= DeviceChanged;
            lifetime.Cancel();
            await _listing;
            _dialog.Content = null;
        }
    }

    private static string ParentDirectory(string path)
    {
        int separator = path.LastIndexOf('/');
        return separator > 0 ? path[..separator] : "/";
    }

    private Button LocationButton(string path, string label)
    {
        var button = new Button { Content = label, Tag = path, Style = LocationStyle(false) };
        AutomationProperties.SetName(button, label);
        ToolTipService.SetToolTip(button, path);
        button.Click += (_, _) => Navigate(path);
        return button;
    }

    private static Style LocationStyle(bool active) =>
        (Style)Microsoft.UI.Xaml.Application.Current.Resources[active ? "StudioSelectedSegmentStyle" : "StudioSegmentStyle"];

    private void UpdateLocation()
    {
        foreach (var place in Places.Children.OfType<Button>())
        {
            var path = (string)place.Tag;
            place.Style = LocationStyle(_directory == path ||
                (path != Storage && _directory.StartsWith(path + "/", StringComparison.Ordinal)));
        }
        Breadcrumbs.Children.Clear();
        bool storage = _directory == Storage || _directory.StartsWith(Storage + "/", StringComparison.Ordinal);
        var current = storage ? Storage : "/";
        Breadcrumbs.Children.Add(LocationButton(current, storage ? "内部存储" : "/"));
        foreach (var segment in _directory[current.Length..].Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            current = current.TrimEnd('/') + "/" + segment;
            Breadcrumbs.Children.Add(new FontIcon { Glyph = "\uE76C", FontSize = 10 });
            Breadcrumbs.Children.Add(LocationButton(current, segment));
        }
        ((Button)Breadcrumbs.Children.Last()).Style = LocationStyle(true);
        ToolTipService.SetToolTip(PathScroll, _directory);
        ScrollToCurrent();
    }

    private void Breadcrumbs_SizeChanged(object sender, SizeChangedEventArgs args) => ScrollToCurrent();

    private void ScrollToCurrent() => DispatcherQueue.TryEnqueue(() =>
    {
        if (!_token.IsCancellationRequested) PathScroll.ChangeView(PathScroll.ScrollableWidth, null, null, true);
    });

    private void Navigate(string directory, string? preferred = null, int offset = 0)
    {
        if (!_listing.IsCompleted || _token.IsCancellationRequested) return;
        if (offset != 0)
        {
            int next = _historyIndex + offset;
            if (next < 0 || next >= _history.Count) return;
            _historyIndex = next;
            directory = _history[next];
        }
        else if (_historyIndex < 0 || directory != _directory)
        {
            _historyIndex++;
            _history.RemoveRange(_historyIndex, _history.Count - _historyIndex);
            _history.Add(directory);
        }
        else if (_ready)
        {
            Entries.SelectedItem = null;
            return;
        }
        _directory = directory;
        _listing = LoadAsync(directory, preferred);
    }

    private async Task LoadAsync(string directory, string? preferred)
    {
        _ready = false;
        BackButton.IsEnabled = ForwardButton.IsEnabled = UpButton.IsEnabled = false;
        PlacesHost.IsEnabled = PathScroll.IsEnabled = false;
        Entries.ItemsSource = null;
        UpdateSelection();
        UpdateLocation();
        ItemCount.Text = "—";
        SetStatus("正在读取目录…");
        try
        {
            var children = await _model.ListDeviceDirectoryAsync(_serial, directory, _includeFiles, _token);
            if (_token.IsCancellationRequested) return;
            var rows = children.Select(child => new DevicePathChoice(child)).ToArray();
            Entries.ItemsSource = rows;
            Entries.SelectedItem = rows.FirstOrDefault(row => row.Entry.FullPath == preferred);
            if (rows.Length > 0) Entries.ScrollIntoView(Entries.SelectedItem ?? rows[0]);
            ItemCount.Text = $"{rows.Length} 项";
            SetStatus(rows.Length > 0 ? "" : _includeFiles ? "目录为空" : "没有子目录", rows.Length == 0);
            _ready = true;
            UpdateSelection();
            if (rows.Length > 0) Entries.Focus(FocusState.Programmatic);
            else AcceptButton.Focus(FocusState.Programmatic);
        }
        catch (OperationCanceledException) when (_token.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (!_token.IsCancellationRequested) SetStatus($"无法读取目录：{error.Message}");
        }
        finally
        {
            if (!_token.IsCancellationRequested)
            {
                BackButton.IsEnabled = _historyIndex > 0;
                ForwardButton.IsEnabled = _historyIndex + 1 < _history.Count;
                UpButton.IsEnabled = directory is not ("/" or Storage);
                PlacesHost.IsEnabled = PathScroll.IsEnabled = true;
            }
        }
    }

    private void SetStatus(string message, bool empty = false)
    {
        Status.Text = message;
        Notice.Visibility = message.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        EmptyHint.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateSelection()
    {
        var choice = Entries.SelectedItem as DevicePathChoice;
        SelectedPath.Text = _ready ? choice?.TransferPath ?? _directory.TrimEnd('/') + "/" : "—";
        ToolTipService.SetToolTip(SelectedPath, SelectedPath.Text);
        AcceptButton.Content = choice is null ? "选择此目录" : choice.Entry.IsDirectory ? "选择目录" : "选择文件";
        AcceptButton.IsEnabled = _ready;
    }

    private void Entries_SelectionChanged(object sender, SelectionChangedEventArgs args) => UpdateSelection();

    private void Entries_Tapped(object sender, TappedRoutedEventArgs args)
    {
        // Clicking the blank part of the list returns the selection to the open directory.
        var source = args.OriginalSource as DependencyObject;
        while (source != null && source != Entries)
        {
            if (source is ListViewItem or ScrollBar) return;
            source = VisualTreeHelper.GetParent(source);
        }
        if (source == Entries) Entries.SelectedItem = null;
    }

    private void History_Click(object sender, RoutedEventArgs args) =>
        Navigate(_directory, offset: ReferenceEquals(sender, BackButton) ? -1 : 1);

    private void Up_Click(object sender, RoutedEventArgs args) => Navigate(ParentDirectory(_directory));

    private void Open_Click(object sender, RoutedEventArgs args)
    {
        if (sender is FrameworkElement { DataContext: DevicePathChoice { Entry.IsDirectory: true } choice })
            Navigate(choice.Entry.FullPath);
    }

    private void Path_DoubleTapped(object sender, DoubleTappedRoutedEventArgs args)
    {
        if (sender is not FrameworkElement { DataContext: DevicePathChoice { Entry.IsDirectory: true } choice }) return;
        args.Handled = true;
        Navigate(choice.Entry.FullPath);
    }

    private void Picker_PreviewKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.KeyStatus.IsMenuKeyDown)
        {
            if (args.Key == VirtualKey.Left && BackButton.IsEnabled) Navigate(_directory, offset: -1);
            else if (args.Key == VirtualKey.Right && ForwardButton.IsEnabled) Navigate(_directory, offset: 1);
            else if (args.Key == VirtualKey.Up && UpButton.IsEnabled) Navigate(ParentDirectory(_directory));
            else return;
            args.Handled = true;
        }
        else if (args.Key == VirtualKey.Enter && FocusManager.GetFocusedElement(XamlRoot) is ListViewItem { Content: DevicePathChoice choice })
        {
            args.Handled = true;
            if (choice.Entry.IsDirectory) Navigate(choice.Entry.FullPath);
            else { Entries.SelectedItem = choice; Confirm(); }
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs args) => _dialog.Hide();
    private void Accept_Click(object sender, RoutedEventArgs args) => Confirm();

    private void Confirm()
    {
        if (!_ready || _token.IsCancellationRequested) return;
        _result = SelectedPath.Text;
        _dialog.Hide();
    }
}
