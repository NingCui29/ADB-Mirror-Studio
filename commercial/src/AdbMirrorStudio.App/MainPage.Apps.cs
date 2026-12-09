using System.Collections.Specialized;
using AdbMirrorStudio.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AdbMirrorStudio.App;

public sealed partial class MainPage
{
    private bool _appsRefreshQueued;
    private bool _showingAppQa;

    private void ShowAppList_Click(object sender, RoutedEventArgs args) => ShowAppView(false);
    private void ShowAppQa_Click(object sender, RoutedEventArgs args) => ShowAppView(true);

    private void ShowAppView(bool qa)
    {
        _showingAppQa = qa;
        AppsQaSheet.Visibility = qa ? Visibility.Visible : Visibility.Collapsed;
        AppsListSheet.Visibility = qa ? Visibility.Collapsed : Visibility.Visible;
        AppsListTab.Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources[qa ? "StudioSegmentStyle" : "StudioSelectedSegmentStyle"];
        AppsQaTab.Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources[qa ? "StudioSelectedSegmentStyle" : "StudioSegmentStyle"];
        RefreshAppRows();
    }

    private void AppSearch_Changed(object sender, TextChangedEventArgs args) => RefreshAppRows();

    private void InstalledApps_Changed(object? sender, NotifyCollectionChangedEventArgs args)
    {
        if (_appsRefreshQueued || _shutdown) return;
        _appsRefreshQueued = DispatcherQueue.TryEnqueue(() =>
        {
            _appsRefreshQueued = false;
            RefreshAppRows();
        });
    }

    private void AppDeviceChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (_shutdown || _selectedSection != "apps" ||
            args.PropertyName is not (nameof(MainViewModel.SelectedDeviceSerial) or nameof(MainViewModel.IsSelectedDeviceOnline))) return;
        RefreshAppRows();
        if (args.PropertyName == nameof(MainViewModel.SelectedDeviceSerial))
            DispatcherQueue.TryEnqueue(() =>
            {
                if (!_shutdown && _selectedSection == "apps" && !_showingAppQa && ViewModel is { CanUseSelectedDevice: true } model)
                    Guard(() => model.RefreshInstalledAppsAsync(IncludeSystemApps.IsChecked == true));
            });
    }

    private void RefreshAppRows()
    {
        if (_shutdown || _selectedSection != "apps" || _showingAppQa
            || AppSearchResults is null || ViewModel is not { } model) return;
        string query = AppSearchBox.Text.Trim();
        var matches = model.InstalledApps.Where(app => model.IsSelectedDeviceOnline
            && (IncludeSystemApps.IsChecked == true || !app.IsSystemApp)
            && (app.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase)
                || app.PackageName.Contains(query, StringComparison.OrdinalIgnoreCase))).ToArray();
        AppSearchResults.ItemsSource = matches;
        AppSearchEmpty.Visibility = matches.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        AppSearchEmpty.Text = !model.IsSelectedDeviceOnline ? "请连接在线设备以查看应用" : query.Length == 0 ? "暂无应用" : "没有匹配的应用";
    }
}
