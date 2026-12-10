using System.ComponentModel;
using AdbMirrorStudio.App.ViewModels;
using AdbMirrorStudio.Application.Adb;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace AdbMirrorStudio.App;

public sealed record DevicePathChoice(DevicePathEntry Entry, bool IsCurrent = false)
{
    public string Label => IsCurrent ? "当前目录" : Entry.Name;
    public string Glyph => Entry.IsDirectory ? "\uE8B7" : "\uE8A5";
    public bool CanOpen => Entry.IsDirectory && !IsCurrent;
    public string OpenLabel => $"打开 {Entry.Name} 目录";
    public string TransferPath => Entry.IsDirectory && Entry.FullPath != "/" ? Entry.FullPath + "/" : Entry.FullPath;
}

public sealed partial class DevicePathPicker : UserControl
{
    private readonly MainViewModel _model;
    private readonly string _serial;
    private readonly bool _includeFiles;
    private readonly StudioDialog _dialog = new();
    private CancellationToken _token;
    private Task _listing = Task.CompletedTask;
    private string _directory = "/sdcard";

    internal DevicePathPicker(MainViewModel model, string serial, bool includeFiles)
    {
        _model = model;
        _serial = serial;
        _includeFiles = includeFiles;
        InitializeComponent();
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
            if (_includeFiles && !input.EndsWith('/') && _directory is not ("/sdcard" or "/"))
            {
                preferred = _directory;
                _directory = ParentDirectory(_directory);
            }
        }
        _dialog.XamlRoot = root;
        _dialog.Title = _includeFiles ? "选择设备文件或目录" : "选择设备目标目录";
        _dialog.Content = this;
        _dialog.CloseButtonText = "取消";
        _dialog.PrimaryButtonText = "选择";
        _dialog.IsPrimaryButtonEnabled = false;
        DeviceLabel.Text = _model.SelectedTransferDevice;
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
            lifetime.Cancel();
            _dialog.Hide();
        }
        _model.PropertyChanged += DeviceChanged;
        try
        {
            var result = await _dialog.ShowAsync();
            return result == ContentDialogResult.Primary && Entries.SelectedItem is DevicePathChoice choice ? choice.TransferPath : null;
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

    private void Navigate(string directory, string? preferred = null)
    {
        if (_listing.IsCompleted && !_token.IsCancellationRequested) _listing = LoadAsync(directory, preferred);
    }

    private async Task LoadAsync(string directory, string? preferred)
    {
        _directory = directory;
        CurrentPath.Text = directory == "/" ? "/" : directory + "/";
        UpButton.IsEnabled = _dialog.IsPrimaryButtonEnabled = false;
        Entries.ItemsSource = null;
        SetStatus("正在读取目录…");
        try
        {
            var children = await _model.ListDeviceDirectoryAsync(_serial, directory, _includeFiles, _token);
            if (_token.IsCancellationRequested) return;
            var current = new DevicePathChoice(new DevicePathEntry(directory, true), IsCurrent: true);
            var rows = children.Select(child => new DevicePathChoice(child)).Prepend(current).ToArray();
            Entries.ItemsSource = rows;
            Entries.SelectedItem = rows.FirstOrDefault(row => row.Entry.FullPath == preferred) ?? current;
            Entries.ScrollIntoView(Entries.SelectedItem);
            SetStatus(children.Count > 0 ? "" : _includeFiles ? "目录为空" : "没有子目录");
            Entries.Focus(FocusState.Programmatic);
        }
        catch (OperationCanceledException) when (_token.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (!_token.IsCancellationRequested) SetStatus($"无法读取目录：{error.Message}");
        }
        finally
        {
            if (!_token.IsCancellationRequested) UpButton.IsEnabled = directory is not ("/" or "/sdcard");
        }
    }

    private void SetStatus(string message)
    {
        Status.Text = message;
        Status.Visibility = message.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Entries_SelectionChanged(object sender, SelectionChangedEventArgs args)
    {
        var choice = Entries.SelectedItem as DevicePathChoice;
        _dialog.IsPrimaryButtonEnabled = choice is not null;
        _dialog.PrimaryButtonText = choice is null ? "选择" : $"选择 {choice.Entry.Name}{(choice.Entry.IsDirectory ? " 目录" : "")}";
    }

    private void Up_Click(object sender, RoutedEventArgs args) => Navigate(ParentDirectory(_directory), _directory);

    private void Open_Click(object sender, RoutedEventArgs args)
    {
        if (sender is FrameworkElement { DataContext: DevicePathChoice { CanOpen: true } choice }) Navigate(choice.Entry.FullPath);
    }

    private void Path_DoubleTapped(object sender, DoubleTappedRoutedEventArgs args)
    {
        if (sender is not FrameworkElement { DataContext: DevicePathChoice { CanOpen: true } choice }) return;
        args.Handled = true;
        Navigate(choice.Entry.FullPath);
    }
}
