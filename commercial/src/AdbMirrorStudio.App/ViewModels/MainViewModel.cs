using System.Collections.ObjectModel;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using AdbMirrorStudio.Application.Adb;
using AdbMirrorStudio.Application.Devices;
using AdbMirrorStudio.Application.Diagnostics;
using AdbMirrorStudio.Application.Mirroring;
using AdbMirrorStudio.Application.Settings;
using AdbMirrorStudio.Application.Updates;
using AdbMirrorStudio.Domain.Devices;
using AdbMirrorStudio.Domain.Mirroring;
using AdbMirrorStudio.Domain.Settings;
using AdbMirrorStudio.Infrastructure.Adb;
using Microsoft.UI;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace AdbMirrorStudio.App.ViewModels;

public sealed record ShellPreset(string Command, string Label, string Description);

public sealed partial class MainViewModel : INotifyPropertyChanged, IDisposable
{
    private const int MaximumShellHistoryEntries = 50;
    private static readonly ShellPreset[] DefaultShellPresets =
    [
        new("getprop ro.build.version.release", "Android 版本", "查看设备当前的 Android 版本号。"),
        new("df -h /data", "存储空间", "查看数据分区的总容量、已用和剩余空间。"),
        new("dumpsys activity top", "前台应用", "查看前台任务的 Activity 与运行信息。"),
        new("getprop ro.product.model", "设备型号", "核对当前设备的型号。"),
        new("getprop ro.build.version.sdk", "API 级别", "查看系统 API 级别，判断应用兼容性。"),
        new("wm size", "屏幕分辨率", "查看屏幕的物理分辨率和覆盖设置。"),
        new("wm density", "屏幕密度", "查看显示密度，排查界面缩放问题。"),
        new("dumpsys battery", "电池状态", "查看电量、充电状态和电池温度。"),
        new("dumpsys cpuinfo", "CPU 占用", "查看各进程的 CPU 占用情况。"),
        new("cat /proc/meminfo", "内存概况", "查看总内存、可用内存和缓存。"),
        new("pm list packages -3", "第三方应用", "列出用户安装的应用包名。"),
        new("pm list packages -s", "系统应用", "列出系统应用的包名。"),
        new("uptime", "运行时长", "查看设备自上次启动以来的运行时间。")
    ];

    private readonly IAdbService _adb;
    private readonly IMirrorSessionManager _mirrorSessions;
    private readonly DeviceRefreshCoordinator _refreshCoordinator;
    private readonly IAppSettingsStore _settingsStore;
    private readonly IDiagnosticsService _diagnosticsService;
    private readonly IUpdateService _updates;
    private readonly SynchronizationContext _uiContext;
    private readonly TimeProvider _timeProvider;
    private readonly CancellationTokenSource _lifetimeCancellation = new();
    private readonly CancellationToken _lifetimeToken;
    private readonly ConcurrentDictionary<string, string> _sessionFailures = new(StringComparer.Ordinal);
    private CancellationTokenSource? _refreshCancellation;
    private CancellationTokenSource? _transferCancellation;
    private bool _isDeviceFileDownloadRunning;
    private CancellationTokenSource? _updateDownloadCancellation;
    private CancellationTokenSource? _shellCommandCancellation;
    private CancellationTokenSource? _performanceCancellation;
    private DevicePerformanceWindow _performanceWindow = new(TimeSpan.FromSeconds(30));
    private int _performanceGeneration;
    private double _cpuUsagePercent;
    private double _gpuUsagePercent;
    private double _memoryUsagePercent;
    private double _ddrUsagePercent;
    private string _cpuUsageText = "—";
    private string _cpuAverageText = "—";
    private string _cpuTemperatureText = "—";
    private string _gpuUsageText = "—";
    private string _gpuAverageText = "—";
    private string _gpuTemperatureText = "—";
    private string _memoryUsageText = "—";
    private string _memoryAverageText = "—";
    private string _memoryDetailText = "—";
    private string _ddrUsageText = "—";
    private string _ddrAverageText = "—";
    private string _ddrFrequencyText = "—";
    private string _performanceHint = "性能监测已关闭";
    private int _busyCount;
    private int _transferRunning;
    private bool _disposed;
    private bool _isBusy;
    private bool _applyingDeviceSnapshot;
    private bool _allowAutomaticDeviceSelection = true;
    private bool _settingTransferFiles;
    private bool _diagnosticsRunning;
    private bool _checkingUpdates;
    private long _appsRequestVersion;
    private long _statusVersion;
    private long _statusNotificationVersion;
    private ITimer? _statusDismissTimer;
    private InfoBarSeverity _statusSeverity = InfoBarSeverity.Informational;
    private string _statusText = "正在初始化设备服务…";
    private bool _isStatusOpen = true;
    private string _endpoint = "192.168.1.100:5555";
    private string _pairEndpoint = string.Empty;
    private string _pairingCode = string.Empty;
    private string _transferFilePath = string.Empty;
    private string _apkFilePath = string.Empty;
    private string _selectedMirrorProfileId = MirrorProfile.Balanced.Id;
    private string _recordingPath = string.Empty;
    private string _updateStatusText = "尚未检查更新";
    private bool _updateAvailable;
    private bool _isUpdateDownloading;
    private double _updateDownloadProgress;
    private AppUpdateInfo? _availableUpdate;
    private string _remoteSendDirectory = "/sdcard/Download/";
    private string _remoteFilePath = "/sdcard/Download/";
    private string _localDownloadDirectory = string.Empty;
    private string? _selectedDeviceSerial;
    private string? _selectedAppPackage;
    private string _packageNameInput = string.Empty;
    private string _shellCommand = string.Empty;
    private int _shellHistoryIndex = -1;
    private readonly Dictionary<string, string> _shellOutputs = new(StringComparer.Ordinal);
    private long _shellHistoryRevision;
    private string _shellHistoryDraft = string.Empty;
    private const string EmptyShellOutput = "尚未执行设备命令。";
    private string _shellOutput = EmptyShellOutput;
    private bool _isShellCommandRunning;
    private AppSettings _settings = AppSettings.Default;

    public MainViewModel(AppServices services, TimeProvider? timeProvider = null)
    {
        _adb = services.Adb;
        _mirrorSessions = services.MirrorSessions;
        _settingsStore = services.Settings;
        _diagnosticsService = services.Diagnostics;
        _updates = services.Updates;
        _performanceReports = services.PerformanceReports;
        _lifetimeToken = _lifetimeCancellation.Token;
        _refreshCoordinator = new DeviceRefreshCoordinator(_adb);
        _uiContext = SynchronizationContext.Current
            ?? throw new InvalidOperationException("MainViewModel 必须在 UI 线程创建。");
        _timeProvider = timeProvider ?? TimeProvider.System;
        _mirrorSessions.SessionChanged += OnSessionChanged;
        Sessions.CollectionChanged += (_, _) => NotifyTasksState();
    }

    public ObservableCollection<DeviceCardViewModel> Devices { get; } = [];
    public ObservableCollection<string> RememberedEndpoints { get; } = [];
    public ObservableCollection<string> DiscoveredPairingEndpoints { get; } = [];
    public ObservableCollection<MirrorSessionCardViewModel> Sessions { get; } = [];
    public ObservableCollection<DiagnosticItemViewModel> Diagnostics { get; } = [];
    public ObservableCollection<TransferItemViewModel> TransferQueue { get; } = [];
    public ObservableCollection<InstalledAppViewModel> InstalledApps { get; } = [];
    public ObservableCollection<RecordingItemViewModel> Recordings { get; } = [];
    public IReadOnlyList<MirrorProfile> MirrorProfiles { get; } = MirrorProfile.Presets;
    public event PropertyChangedEventHandler? PropertyChanged;

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetField(ref _isBusy, value))
            {
                OnPropertyChanged(nameof(IsIdle));
                NotifyUpdateActions();
                OnPropertyChanged(nameof(CanUseSelectedDevice));
                OnPropertyChanged(nameof(CanPullRemoteFile));
                OnPropertyChanged(nameof(CanStartSelectedMirror));
                OnPropertyChanged(nameof(CanStopSelectedMirror));
                OnPropertyChanged(nameof(CanInstallApk));
                OnPropertyChanged(nameof(CanPushFiles));
                OnPropertyChanged(nameof(CanRunSelectedAppAction));
                OnPropertyChanged(nameof(CanArrangeMirrorWindows));
            }
        }
    }
    public bool IsIdle => !IsBusy;
    public bool IsTransferRunning => Volatile.Read(ref _transferRunning) != 0;
    public bool IsDeviceFileDownloadRunning
    {
        get => _isDeviceFileDownloadRunning;
        private set => SetField(ref _isDeviceFileDownloadRunning, value);
    }

    public string StatusText
    {
        get => _statusText;
        set => SetStatus(value, GetStatusSeverity(value));
    }

    internal void SetStatus(string text, InfoBarSeverity severity)
    {
        if (_disposed) return;
        var severityChanged = _statusSeverity != severity;
        _statusSeverity = severity;
        if (SetField(ref _statusText, text, nameof(StatusText)) || severityChanged)
        {
            _statusVersion++;
            OnPropertyChanged(nameof(StatusSeverity));
        }
        // An identical result reopens the notification without invalidating a pending refresh.
        IsStatusOpen = true;
        RestartStatusDismissal();
    }

    public bool IsStatusOpen
    {
        get => _isStatusOpen;
        set
        {
            if (SetField(ref _isStatusOpen, value) && !value) CancelStatusDismissal();
        }
    }

    public InfoBarSeverity StatusSeverity => _statusSeverity;

    private void RestartStatusDismissal()
    {
        CancelStatusDismissal();
        if (!IsStatusOpen || StatusSeverity != InfoBarSeverity.Success) return;
        var notificationVersion = _statusNotificationVersion;
        _statusDismissTimer = _timeProvider.CreateTimer(_ =>
        {
            if (_lifetimeToken.IsCancellationRequested) return;
            _uiContext.Post(_ =>
            {
                // A replaced notification or a manual close may happen after
                // the timer fires but before this callback reaches the UI.
                if (_disposed || _lifetimeToken.IsCancellationRequested
                    || notificationVersion != _statusNotificationVersion) return;
                IsStatusOpen = false;
            }, null);
        }, null, TimeSpan.FromSeconds(5), Timeout.InfiniteTimeSpan);
    }

    private void CancelStatusDismissal()
    {
        _statusNotificationVersion++;
        _statusDismissTimer?.Dispose();
        _statusDismissTimer = null;
    }

    public string Endpoint
    {
        get => _endpoint;
        set => SetField(ref _endpoint, value);
    }

    public string PairEndpoint
    {
        get => _pairEndpoint;
        set => SetField(ref _pairEndpoint, value);
    }

    public string PairingCode
    {
        get => _pairingCode;
        set => SetField(ref _pairingCode, value);
    }

    public string TransferFilePath
    {
        get => _transferFilePath;
        set
        {
            if (IsTransferRunning || !SetField(ref _transferFilePath, value)) return;
            if (!_settingTransferFiles) TransferQueue.Clear();
            OnPropertyChanged(nameof(CanPushFiles));
            OnPropertyChanged(nameof(HasNoTransferTasks));
            OnPropertyChanged(nameof(TransferQueueSummary));
            OnPropertyChanged(nameof(PushFilesLabel));
        }
    }

    public string ApkFilePath
    {
        get => _apkFilePath;
        set
        {
            if (SetField(ref _apkFilePath, value)) OnPropertyChanged(nameof(CanInstallApk));
        }
    }

    public string SelectedMirrorProfileId
    {
        get => _selectedMirrorProfileId;
        set => SetField(ref _selectedMirrorProfileId, value);
    }

    public string RecordingPath
    {
        get => _recordingPath;
        set
        {
            if (SetField(ref _recordingPath, value)) OnPropertyChanged(nameof(IsRecordingEnabled));
        }
    }

    public bool IsRecordingEnabled => !string.IsNullOrWhiteSpace(RecordingPath);

    public string OnlineSummary => $"{Devices.Count(device => device.State == DeviceState.Online)} 台在线";
    public string DeviceCountLabel => $"设备 · {Devices.Count} 台";
    public bool HasNoDevices => Devices.Count == 0;
    public bool HasNoSessions => Sessions.Count == 0;
    public bool HasNoTransferTasks => TransferQueue.Count == 0;
    public string TransferQueueSummary => $"{TransferQueue.Count} 个文件 · {TransferItemViewModel.FormatSize(TransferQueue.Sum(item => item.SizeBytes))}";
    public string PushFilesLabel => HasNoTransferTasks ? "发送文件" : $"发送 {TransferQueue.Count} 个文件";
    public bool IsFileUploadRunning => IsTransferRunning && !IsDeviceFileDownloadRunning;
    public bool HasNoRecordings => Recordings.Count == 0;
    public string Theme => _settings.Theme;
    public bool FollowGlassSystem => Theme == "GlassSystem" || (Theme is "Dark" or "Light" && _settings.FollowGlassSystem);
    public bool PreferDarkGlass => Theme == "GlassDark" || (Theme != "Glass" && _settings.PreferDarkGlass);
    public bool AutoRefresh => _settings.AutoRefresh;
    public bool PerformanceMonitoringEnabled => _settings.PerformanceMonitoringEnabled;
    public bool HasRememberedEndpoints => RememberedEndpoints.Count > 0;
    public bool FirstRunCompleted => _settings.FirstRunCompleted;
    public string AppVersion => AppVersionInfo.DisplayVersion;
    public string AppReleaseLabel => $"{AppVersion} · Windows x64";
    public bool IsDiagnosing => _diagnosticsRunning;
    public bool HasDiagnostics => Diagnostics.Count > 0;
    public bool HasUpdateStatus => UpdateStatusText != "尚未检查更新";
    public string DataDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AdbMirrorStudio");
    public string UpdateStatusText
    {
        get => _updateStatusText;
        private set
        {
            if (SetField(ref _updateStatusText, value)) OnPropertyChanged(nameof(HasUpdateStatus));
        }
    }
    public bool UpdateAvailable
    {
        get => _updateAvailable;
        private set
        {
            if (SetField(ref _updateAvailable, value))
            {
                NotifyUpdateActions();
            }
        }
    }
    public bool CanDownloadAndInstallUpdate =>
        UpdateAvailable && _availableUpdate?.Installer is not null && !IsBusy && !IsUpdateDownloading;
    public bool CanDownloadFullUpdate => CanDownloadAndInstallUpdate && _availableUpdate?.IncrementalInstaller is not null;
    public string UpdateReleaseNotes => _availableUpdate?.ReleaseNotes?.Trim() ?? string.Empty;
    public bool HasUpdateReleaseNotes => UpdateAvailable && UpdateReleaseNotes.Length > 0;
    public string LatestUpdateVersion => _availableUpdate?.LatestVersion ?? string.Empty;
    public AppUpdateInfo? AvailableUpdate => _availableUpdate;
    public bool IsUpdateDownloading
    {
        get => _isUpdateDownloading;
        private set
        {
            if (SetField(ref _isUpdateDownloading, value))
            {
                NotifyUpdateActions();
                NotifyTasksState();
            }
        }
    }
    private int _embeddedMirrorCount;

    private HashSet<string> _embeddedTargets = new(StringComparer.Ordinal);

    internal void SetEmbeddedTargets(IEnumerable<string> targets)
    {
        _embeddedTargets = targets.ToHashSet(StringComparer.Ordinal);
        var count = _embeddedTargets.Count;
        if (SetField(ref _embeddedMirrorCount, count)) NotifyTasksState();
    }

    public int ActiveTaskCount
    {
        get
        {
            var count = Sessions.Count + _embeddedMirrorCount;
            count += ScreenDropBatches.Count(batch => batch.IsActive);
            count += TransferQueue.Count(item => item.IsActive);
            if (LatestDownload is { Active: true }) count++;
            if (IsPerformanceTestRunning) count++;
            if (IsUpdateDownloading) count++;
            if (IsShellCommandRunning) count++;
            return count;
        }
    }
    public bool HasActiveTasks => ActiveTaskCount > 0;
    public string ActiveTaskCountLabel => ActiveTaskCount.ToString();

    private void NotifyTasksState()
    {
        OnPropertyChanged(nameof(ActiveTaskCount));
        OnPropertyChanged(nameof(HasActiveTasks));
        OnPropertyChanged(nameof(ActiveTaskCountLabel));
    }
    public double UpdateDownloadProgress
    {
        get => _updateDownloadProgress;
        private set => SetField(ref _updateDownloadProgress, value);
    }
    public string RemoteSendDirectory
    {
        get => _remoteSendDirectory;
        set
        {
            if (SetField(ref _remoteSendDirectory, value)) OnPropertyChanged(nameof(CanPushFiles));
        }
    }
    public string RemoteFilePath
    {
        get => _remoteFilePath;
        set
        {
            if (!SetField(ref _remoteFilePath, value)) return;
            OnPropertyChanged(nameof(RemoteFileName));
            OnPropertyChanged(nameof(RemoteFilePathPreview));
            OnPropertyChanged(nameof(CanPullRemoteFile));
        }
    }
    public string RemoteFilePathPreview => IsAbsoluteDevicePath(RemoteFilePath) ? RemoteFilePath.Trim() : "—";
    internal async Task<IReadOnlyList<DevicePathEntry>> ListDeviceDirectoryAsync(
        string serial, string directory, bool includeFiles, CancellationToken cancellationToken)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetimeToken);
        return await _adb.ListDirectoryAsync(serial, directory, includeFiles, lifetime.Token);
    }

    public string RemoteFileName => IsAbsoluteDevicePath(RemoteFilePath)
        ? RemoteFilePath.Trim().Split('/', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? "/"
        : "等待设备路径";

    private static bool IsAbsoluteDevicePath(string path) =>
        path.TrimStart().StartsWith('/') && !path.Any(char.IsControl);

    internal List<DeviceDownloadTask> DownloadHistory { get; } = [];
    public DeviceDownloadTask? LatestDownload { get; private set; }
    public string LocalDownloadDirectory
    {
        get => _localDownloadDirectory;
        set => SetField(ref _localDownloadDirectory, value);
    }
    public string? SelectedDeviceSerial
    {
        get => _selectedDeviceSerial;
        set
        {
            if (_applyingDeviceSnapshot) return;
            var previousSerial = _selectedDeviceSerial;
            if (!SetField(ref _selectedDeviceSerial, value)) return;
            RecordingPath = string.Empty;
            if (previousSerial is not null)
            {
                _shellOutputs[previousSerial] = ShellOutput;
            }
            ShellCommand = string.Empty;
            ShellOutput = value is null ? EmptyShellOutput : _shellOutputs.GetValueOrDefault(value, EmptyShellOutput);
            OnPropertyChanged(nameof(ShellPresets));
            NotifyShellHistory();
            _ = StopPerformanceTestAsync(value is null ? "目标设备已离线或取消选择" : "切换目标设备");
            PerformanceTestSamples.Clear();
            OnPropertyChanged(nameof(PerformanceTestSamples));
            CancelUiTest();
            UiTestNodes = [];
            _allowAutomaticDeviceSelection = false;
            _appsRequestVersion++;
            ResetPerformance();
            InstalledApps.Clear();
            SelectedAppPackage = null;
            OnPropertyChanged(nameof(SelectedDeviceLabel));
            OnPropertyChanged(nameof(IsSelectedDeviceOnline));
            OnPropertyChanged(nameof(SelectedTransferDevice));
            OnPropertyChanged(nameof(SelectedDeviceShortLabel));
            OnPropertyChanged(nameof(SelectedDeviceContext));
            OnPropertyChanged(nameof(HeaderDevice));
            OnPropertyChanged(nameof(HeaderContext));
            OnPropertyChanged(nameof(HasSelectedDevice));
            OnPropertyChanged(nameof(CanUseSelectedDevice));
            OnPropertyChanged(nameof(CanPullRemoteFile));
            NotifySelectedMirrorState();
            OnPropertyChanged(nameof(CanInstallApk));
            OnPropertyChanged(nameof(CanPushFiles));
            OnPropertyChanged(nameof(CanRunSelectedAppAction));
        }
    }
    public const string NoDeviceConnected = "未连接设备";
    public string DeviceSelectionPrompt => Devices.Count == 0 ? NoDeviceConnected : "未选择设备";
    public string SelectedDeviceLabel => GetDeviceLabel(SelectedDeviceSerial);
    public bool IsSelectedDeviceOnline => SelectedMirrorTargetReady;
    public string SelectedTransferDevice => Devices.FirstOrDefault(device => device.Serial == SelectedDeviceSerial) is { } device
        ? $"{device.DisplayName} · {device.ConnectionLabel}"
        : DeviceSelectionPrompt;
    private readonly Dictionary<string, string> _androidVersions = new(StringComparer.Ordinal);
    public DeviceCardViewModel? HeaderDevice => Devices.FirstOrDefault(device => device.Serial == SelectedDeviceSerial);
    public string HeaderContext
    {
        get
        {
            if (HeaderDevice is not { } device) return SelectedDeviceContext;
            var system = _androidVersions.TryGetValue(device.Serial, out var version) ? $"Android {version} / " : string.Empty;
            var serial = SelectedDeviceShortLabel == device.Serial ? string.Empty : $"  {device.Serial}";
            var state = device.IsOnline ? string.Empty : $" · {device.StateLabel}";
            return $"{SelectedDeviceShortLabel} · {system}{device.ConnectionLabel}{state}{serial}";
        }
    }

    public string SelectedDeviceShortLabel =>
        Devices.FirstOrDefault(device => device.Serial == SelectedDeviceSerial) is { Model.Length: > 0 } device ? device.Model : SelectedDeviceLabel;
    public string SelectedDeviceContext => Devices.FirstOrDefault(device => device.Serial == SelectedDeviceSerial) is { } selectedDevice
        ? $"{selectedDevice.ConnectionLabel} · {selectedDevice.StateLabel}"
        : "连接并选择设备，开始使用工作区";
    public double CpuUsagePercent { get => _cpuUsagePercent; private set => SetField(ref _cpuUsagePercent, value); }
    public double GpuUsagePercent { get => _gpuUsagePercent; private set => SetField(ref _gpuUsagePercent, value); }
    public double MemoryUsagePercent { get => _memoryUsagePercent; private set => SetField(ref _memoryUsagePercent, value); }
    public double DdrUsagePercent { get => _ddrUsagePercent; private set => SetField(ref _ddrUsagePercent, value); }
    public string CpuUsageText { get => _cpuUsageText; private set => SetField(ref _cpuUsageText, value); }
    public string CpuAverageText { get => _cpuAverageText; private set => SetField(ref _cpuAverageText, value); }
    public string CpuTemperatureText { get => _cpuTemperatureText; private set => SetField(ref _cpuTemperatureText, value); }
    public string GpuUsageText { get => _gpuUsageText; private set => SetField(ref _gpuUsageText, value); }
    public string GpuAverageText { get => _gpuAverageText; private set => SetField(ref _gpuAverageText, value); }
    public string GpuTemperatureText { get => _gpuTemperatureText; private set => SetField(ref _gpuTemperatureText, value); }
    public string MemoryUsageText { get => _memoryUsageText; private set => SetField(ref _memoryUsageText, value); }
    public string MemoryAverageText { get => _memoryAverageText; private set => SetField(ref _memoryAverageText, value); }
    public string MemoryDetailText { get => _memoryDetailText; private set => SetField(ref _memoryDetailText, value); }
    public string DdrUsageText { get => _ddrUsageText; private set => SetField(ref _ddrUsageText, value); }
    public string DdrAverageText { get => _ddrAverageText; private set => SetField(ref _ddrAverageText, value); }
    public string DdrFrequencyText { get => _ddrFrequencyText; private set => SetField(ref _ddrFrequencyText, value); }
    public string PerformanceHint { get => _performanceHint; private set => SetField(ref _performanceHint, value); }

    public async Task RefreshPerformanceAsync()
    {
        if (_disposed || !PerformanceMonitoringEnabled || IsPerformanceTestRunning || SelectedDeviceSerial is not { } serial
            || _performanceCancellation is not null) return;
        if (Devices.FirstOrDefault(device => device.Serial == serial)?.State != DeviceState.Online) return;
        var generation = _performanceGeneration;
        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeToken);
        _performanceCancellation = cancellation;
        try
        {
            var counters = await _adb.GetPerformanceCountersAsync(serial, cancellation.Token);
            if (_disposed || !PerformanceMonitoringEnabled || cancellation.IsCancellationRequested || generation != _performanceGeneration
                || !string.Equals(serial, SelectedDeviceSerial, StringComparison.Ordinal)) return;
            PublishPerformanceCounters(counters);
        }
        catch (OperationCanceledException) { }
        catch (Exception)
        {
            if (!_disposed && PerformanceMonitoringEnabled && !cancellation.IsCancellationRequested
                && generation == _performanceGeneration)
            {
                PublishFailedPerformanceSample();
            }
        }
        finally
        {
            if (ReferenceEquals(_performanceCancellation, cancellation)) _performanceCancellation = null;
            cancellation.Dispose();
        }
    }

    private void PublishPerformanceCounters(DevicePerformanceCounters counters)
    {
        var reading = _performanceWindow.Add(counters, _timeProvider.GetUtcNow());
        UpdatePerformancePercentages(reading);
        var cpuFallback = counters.CpuAvailable ? "计算中" : "不可用";
        CpuUsageText = FormatPerformancePercent(reading.CpuUsagePercent, cpuFallback);
        CpuAverageText = FormatPerformancePercent(reading.CpuAveragePercent, cpuFallback);
        CpuTemperatureText = FormatTemperature(counters.CpuTemperatureCelsius, "不可用");
        var gpuFallback = counters.GpuAccessRestricted ? "系统未开放" : "不可用";
        GpuUsageText = FormatPerformancePercent(reading.GpuUsagePercent, gpuFallback);
        GpuAverageText = FormatPerformancePercent(reading.GpuAveragePercent, gpuFallback);
        GpuTemperatureText = FormatTemperature(counters.GpuTemperatureCelsius, "不可用");
        MemoryUsageText = FormatPerformancePercent(reading.MemoryUsagePercent, "不可用");
        MemoryAverageText = FormatPerformancePercent(reading.MemoryAveragePercent, "不可用");
        MemoryDetailText = FormatMemoryUsage(counters.MemoryTotalKilobytes, counters.MemoryAvailableKilobytes);
        var ddrFallback = counters.DdrAccessRestricted ? "系统未开放" : "不可用";
        DdrUsageText = FormatPerformancePercent(reading.DdrUsagePercent, ddrFallback);
        DdrAverageText = FormatPerformancePercent(reading.DdrAveragePercent, ddrFallback);
        DdrFrequencyText = FormatFrequency(counters.DdrFrequencyHertz, ddrFallback);
        var unavailable = new List<string>();
        if (reading.GpuUsagePercent is null) unavailable.Add(counters.GpuAccessRestricted ? "GPU（系统未开放）" : "GPU");
        if (reading.DdrUsagePercent is null) unavailable.Add(counters.DdrAccessRestricted ? "DDR（系统未开放）" : "DDR");
        PerformanceHint = unavailable.Count == 0
            ? "整机 CPU / GPU / 内存 / DDR · 最近 30 秒有效采样均值 · 约每 2 秒更新"
            : $"整机性能 · 最近 30 秒有效采样均值；此设备未提供可读的 {string.Join("、", unavailable)} 占用节点";
    }

    private void PublishFailedPerformanceSample()
    {
        _performanceWindow = new DevicePerformanceWindow(TimeSpan.FromSeconds(30));
        UpdatePerformancePercentages(null);
        CpuUsageText = "暂不可用";
        CpuAverageText = "—";
        CpuTemperatureText = "暂不可用";
        GpuUsageText = "暂不可用";
        GpuAverageText = "—";
        GpuTemperatureText = "暂不可用";
        MemoryUsageText = "暂不可用";
        MemoryAverageText = "—";
        MemoryDetailText = "—";
        DdrUsageText = "暂不可用";
        DdrAverageText = "—";
        DdrFrequencyText = "—";
        PerformanceHint = "设备性能采样失败，下一次刷新将重试";
    }

    private void ResetPerformance()
    {
        _performanceGeneration++;
        var previous = _performanceCancellation;
        _performanceCancellation = null;
        previous?.Cancel();
        _performanceWindow = new DevicePerformanceWindow(TimeSpan.FromSeconds(30));
        UpdatePerformancePercentages(null);
        CpuUsageText = "—";
        CpuAverageText = "—";
        CpuTemperatureText = "—";
        GpuUsageText = "—";
        GpuAverageText = "—";
        GpuTemperatureText = "—";
        MemoryUsageText = "—";
        MemoryAverageText = "—";
        MemoryDetailText = "—";
        DdrUsageText = "—";
        DdrAverageText = "—";
        DdrFrequencyText = "—";
        PerformanceHint = !PerformanceMonitoringEnabled
            ? "性能监测已关闭"
            : SelectedDeviceSerial is null
                ? "选择在线设备后开始采样"
                : Devices.FirstOrDefault(device => device.Serial == SelectedDeviceSerial)?.State == DeviceState.Online
                    ? "正在采集设备性能…"
                    : "当前设备未在线，连接后开始采样";
    }

    private void UpdatePerformancePercentages(DevicePerformanceReading? reading)
    {
        CpuUsagePercent = ProgressPercent(reading?.CpuUsagePercent);
        GpuUsagePercent = ProgressPercent(reading?.GpuUsagePercent);
        MemoryUsagePercent = ProgressPercent(reading?.MemoryUsagePercent);
        DdrUsagePercent = ProgressPercent(reading?.DdrUsagePercent);
    }

    private static double ProgressPercent(double? value) =>
        value is { } percent && double.IsFinite(percent) ? Math.Clamp(percent, 0d, 100d) : 0d;

    private static string FormatPerformancePercent(double? value, string fallback) =>
        value is { } percent ? $"{percent:F1}%" : fallback;
    private static string FormatTemperature(double? value, string fallback) =>
        value is { } celsius ? $"{celsius:F1} °C" : fallback;
    private static string FormatFrequency(long? value, string fallback)
    {
        if (value is not { } hertz || hertz <= 0) return fallback;
        return hertz >= 1_000_000_000
            ? $"频率 {hertz / 1_000_000_000d:F3} GHz"
            : $"频率 {hertz / 1_000_000d:F0} MHz";
    }
    private static string FormatMemoryUsage(long? totalKilobytes, long? availableKilobytes)
    {
        if (totalKilobytes is not { } total || total <= 0 || availableKilobytes is not { } available
            || available < 0 || available > total) return "—";
        const double kilobytesPerGibibyte = 1024d * 1024d;
        var used = total - available;
        return $"已用 {used / kilobytesPerGibibyte:F1} / {total / kilobytesPerGibibyte:F1} GiB";
    }
    public bool HasSelectedDevice => !string.IsNullOrWhiteSpace(SelectedDeviceSerial);
    public bool SelectedDeviceIsMirroring => Devices.FirstOrDefault(device =>
        string.Equals(device.Serial, SelectedDeviceSerial, StringComparison.Ordinal))?.IsMirroring == true;
    private bool SelectedMirrorTargetReady => Devices.FirstOrDefault(device =>
        string.Equals(device.Serial, SelectedDeviceSerial, StringComparison.Ordinal))?.State == DeviceState.Online;
    public string StandaloneActionText => SelectedDeviceIsMirroring ? "停止独立窗口" : "启动独立窗口";
    public string SelectedMirrorActionText => SelectedDeviceIsMirroring ? "停止镜像" : "开始镜像";
    public string SelectedMirrorStatusText => !SelectedMirrorTargetReady ? "等待连接设备"
        : SelectedDeviceIsMirroring ? "镜像运行中" : "设备已就绪";
    public string SelectedMirrorHeadline => !SelectedMirrorTargetReady ? "连接设备，开始镜像"
        : SelectedDeviceIsMirroring ? "镜像正在独立窗口中运行" : "将设备屏幕带到电脑上";
    public string SelectedMirrorDescription => !SelectedMirrorTargetReady
        ? "通过 USB 或无线方式连接并选择设备。镜像会在独立窗口中打开。"
        : SelectedDeviceIsMirroring
            ? "在独立镜像窗口中操作设备；这里可以调整下次启动的画质或停止镜像。"
            : "选择画质后开始镜像，在独立窗口中查看和控制设备。";
    public bool CanUseSelectedDevice => IsIdle && HasSelectedDevice && SelectedMirrorTargetReady;
    public bool CanStartSelectedMirror => CanUseSelectedDevice && !SelectedDeviceIsMirroring;
    public bool CanStopSelectedMirror => CanUseSelectedDevice && SelectedDeviceIsMirroring;
    public bool CanInstallApk => CanUseSelectedDevice && File.Exists(ApkFilePath);
    public bool CanPushFiles => CanUseSelectedDevice && !IsTransferRunning && IsAbsoluteDevicePath(RemoteSendDirectory)
        && (TransferQueue.Count > 0 || File.Exists(TransferFilePath));
    public bool CanPullRemoteFile => CanUseSelectedDevice && !IsTransferRunning && IsAbsoluteDevicePath(RemoteFilePath);
    public bool CanRunSelectedAppAction => CanUseSelectedDevice
        && !string.IsNullOrWhiteSpace(SelectedAppPackage);
    public bool CanArrangeMirrorWindows => IsIdle && Sessions.Count > 1;

    public DeviceState? SelectedDeviceState => Devices.FirstOrDefault(device =>
        string.Equals(device.Serial, SelectedDeviceSerial, StringComparison.Ordinal))?.State;

    public bool HasSelectedDeviceWarning => HasSelectedDevice && SelectedDeviceState switch
    {
        DeviceState.Unauthorized or DeviceState.Offline or DeviceState.Recovery or DeviceState.Bootloader or DeviceState.Error => true,
        _ => false
    };

    public string SelectedDeviceWarningTitle => SelectedDeviceState switch
    {
        DeviceState.Unauthorized => "设备未授权",
        DeviceState.Offline => "设备已离线",
        DeviceState.Recovery => "设备处于 Recovery 模式",
        DeviceState.Bootloader => "设备处于 Bootloader 模式",
        DeviceState.Error => "设备状态异常",
        _ => string.Empty
    };

    public string SelectedDeviceWarningMessage => SelectedDeviceState switch
    {
        DeviceState.Unauthorized => "请解锁手机屏幕，在弹出的“允许 USB 调试吗？”对话框中勾选“一律允许使用这台计算机进行调试”并点击确定。",
        DeviceState.Offline => "设备当前不可访问，请检查 USB 数据线或无线网络连接；也可尝试重新插拔或点击侧边栏刷新。",
        DeviceState.Recovery => "设备当前处于恢复模式，无法执行常规屏幕镜像或应用管理操作。",
        DeviceState.Bootloader => "设备当前处于引导加载模式，无法执行 ADB 调试指令。",
        DeviceState.Error => "设备通信发生错误，请重新连接设备或在设置中运行系统健康诊断。",
        _ => string.Empty
    };

    public InfoBarSeverity SelectedDeviceWarningSeverity => SelectedDeviceState switch
    {
        DeviceState.Unauthorized => InfoBarSeverity.Warning,
        DeviceState.Offline or DeviceState.Error => InfoBarSeverity.Error,
        _ => InfoBarSeverity.Warning
    };

    private void NotifySelectedDeviceWarningState()
    {
        OnPropertyChanged(nameof(SelectedDeviceState));
        OnPropertyChanged(nameof(HasSelectedDeviceWarning));
        OnPropertyChanged(nameof(SelectedDeviceWarningTitle));
        OnPropertyChanged(nameof(SelectedDeviceWarningMessage));
        OnPropertyChanged(nameof(SelectedDeviceWarningSeverity));
    }

    private void NotifySelectedMirrorState()
    {
        OnPropertyChanged(nameof(CanStartPerformanceTest));
        OnPropertyChanged(nameof(SelectedDeviceIsMirroring));
        OnPropertyChanged(nameof(StandaloneActionText));
        OnPropertyChanged(nameof(SelectedMirrorActionText));
        OnPropertyChanged(nameof(SelectedMirrorStatusText));
        OnPropertyChanged(nameof(SelectedMirrorHeadline));
        OnPropertyChanged(nameof(SelectedMirrorDescription));
        OnPropertyChanged(nameof(CanStartSelectedMirror));
        OnPropertyChanged(nameof(CanStopSelectedMirror));
        NotifySelectedDeviceWarningState();
    }
    public string? SelectedAppPackage
    {
        get => _selectedAppPackage;
        set
        {
            if (SetField(ref _selectedAppPackage, value)) OnPropertyChanged(nameof(CanRunSelectedAppAction));
        }
    }
    public string PackageNameInput
    {
        get => _packageNameInput;
        set => SetField(ref _packageNameInput, value);
    }
    public bool CanRunShellCommand => CanUseSelectedDevice && !IsShellCommandRunning && !string.IsNullOrWhiteSpace(ShellCommand);
    public string ShellCommand
    {
        get => _shellCommand;
        set
        {
            if (value == _shellCommand) return;
            _shellHistoryIndex = -1;
            SetField(ref _shellCommand, value);
        }
    }
    public IReadOnlyList<ShellPreset> ShellPresets
    {
        get
        {
            var usage = _settings.ShellPresetUsageByDevice;
            var device = SelectedDeviceSerial is { } serial ? usage?.GetValueOrDefault(serial) : null;
            return DefaultShellPresets
                .OrderByDescending(preset => device?.GetValueOrDefault(preset.Command) ?? 0)
                .ThenByDescending(preset => usage?.Values.Sum(counts => (long)(counts?.GetValueOrDefault(preset.Command) ?? 0)) ?? 0)
                .ToArray();
        }
    }

    public IReadOnlyList<string> ShellCommandHistory => HistoryFor(_settings, SelectedDeviceSerial);
    public bool HasAnyShellHistory => _settings.ShellCommandHistory.Length > 0 ||
        _settings.ShellHistoryByDevice?.Values.Any(commands => commands is { Length: > 0 }) == true;
    public bool HasShellCommandHistory => ShellCommandHistory.Count > 0;

    public string ShellOutput
    {
        get => _shellOutput;
        private set => SetField(ref _shellOutput, value);
    }
    internal string? ShellTargetSerial { get; private set; }
    public bool IsShellCommandRunning
    {
        get => _isShellCommandRunning;
        private set
        {
            if (SetField(ref _isShellCommandRunning, value))
            {
                NotifyTasksState();
            }
        }
    }

    public string GetDeviceLabel(string? serial)
    {
        if (string.IsNullOrWhiteSpace(serial)) return DeviceSelectionPrompt;
        var displayName = Devices.FirstOrDefault(device =>
            string.Equals(device.Serial, serial, StringComparison.Ordinal))?.DisplayName;
        if (string.IsNullOrWhiteSpace(displayName) || string.Equals(displayName, serial, StringComparison.Ordinal))
        {
            return serial;
        }

        return displayName.Contains(serial, StringComparison.Ordinal)
            ? displayName
            : $"{displayName}（{serial}）";
    }

    private static InfoBarSeverity GetStatusSeverity(string status)
    {
        if (status.Contains("没有错误", StringComparison.Ordinal))
        {
            return InfoBarSeverity.Success;
        }

        if (status.Contains("失败", StringComparison.Ordinal)
            || status.Contains("异常", StringComparison.Ordinal)
            || status.Contains("错误", StringComparison.Ordinal)
            || status.Contains("无法", StringComparison.Ordinal))
        {
            return InfoBarSeverity.Error;
        }

        if (status.Contains("取消", StringComparison.Ordinal)
            || status.Contains("请选择", StringComparison.Ordinal)
            || status.Contains("未发现", StringComparison.Ordinal)
            || status.Contains("暂时", StringComparison.Ordinal)
            || status.Contains("没有可", StringComparison.Ordinal))
        {
            return InfoBarSeverity.Warning;
        }

        if (status.Contains("完成", StringComparison.Ordinal)
            || status.StartsWith("已", StringComparison.Ordinal)
            || status.Contains("正常", StringComparison.Ordinal))
        {
            return InfoBarSeverity.Success;
        }

        return InfoBarSeverity.Informational;
    }

    public async Task InitializeAsync()
    {
        if (_disposed) return;
        var loadedSettings = await _settingsStore.LoadAsync(_lifetimeToken);
        var loadWarning = _settingsStore.LastLoadWarning;
        if (_disposed) return;
        _settings = NormalizeRememberedSettings(loadedSettings);
        var loadedHistory = loadedSettings.RememberedEndpoints ?? [];
        ReplaceRememberedEndpoints(_settings.RememberedEndpoints);
        OnPropertyChanged(nameof(ShellPresets));
        NotifyShellHistory();
        Endpoint = string.Empty;
        SelectedMirrorProfileId = MirrorProfile.Presets.Any(profile => profile.Id == _settings.MirrorProfileId)
            ? _settings.MirrorProfileId
            : MirrorProfile.Balanced.Id;
        OnPropertyChanged(nameof(Theme));
        OnPropertyChanged(nameof(AutoRefresh));
        OnPropertyChanged(nameof(PerformanceMonitoringEnabled));
        ResetPerformance();
        if (loadedSettings.SchemaVersion != AppSettings.CurrentSchemaVersion
            || loadedSettings.AutoReconnect
            || loadedSettings.HasConnectedBefore != _settings.HasConnectedBefore
            || !string.Equals(loadedSettings.LastEndpoint, _settings.LastEndpoint, StringComparison.OrdinalIgnoreCase)
            || !loadedHistory.SequenceEqual(_settings.RememberedEndpoints, StringComparer.OrdinalIgnoreCase))
        {
            await UpdateSettingsSafelyAsync(NormalizeRememberedSettings);
        }
        await DiscoverAsync();
        if (_disposed) return;
        await RefreshAsync();
        if (!_disposed && loadWarning is not null) StatusText = loadWarning;
    }

    public async Task SetThemeAsync(string theme)
    {
        if (_disposed) return;
        if (theme is not ("GlassSystem" or "Glass" or "GlassDark" or "Light" or "Dark"))
        {
            throw new ArgumentOutOfRangeException(nameof(theme));
        }

        bool follow = theme == "GlassSystem" || (theme is "Light" or "Dark" && FollowGlassSystem);
        bool preferDark = theme == "GlassDark" || (theme != "Glass" && PreferDarkGlass);
        _settings = _settings with { Theme = theme, FollowGlassSystem = follow, PreferDarkGlass = preferDark };
        OnPropertyChanged(nameof(Theme));
        await UpdateSettingsSafelyAsync(settings => settings with { Theme = theme, FollowGlassSystem = follow, PreferDarkGlass = preferDark });
    }

    public int GlassTransparency => _settings.ReduceGlassTransparency ? 0 : Math.Clamp(_settings.GlassTransparency, 0, 100);

    public async Task SetGlassTransparencyAsync(int value)
    {
        value = Math.Clamp(value, 0, 100);
        if (_disposed || (!_settings.ReduceGlassTransparency && _settings.GlassTransparency == value)) return;
        _settings = _settings with { GlassTransparency = value, ReduceGlassTransparency = false };
        await UpdateSettingsSafelyAsync(settings => settings with { GlassTransparency = value, ReduceGlassTransparency = false });
    }

    internal string SavedMirrorProfileId => _settings.MirrorProfileId;
    public bool MirrorAudioEnabled => _settings.MirrorAudioEnabled;
    public bool UsesUhidForMirror(string serial) =>
        (_settings.MirrorUhidDeviceSerials ?? []).Contains(serial, StringComparer.Ordinal);

    public async Task SetMirrorUhidAsync(string serial, bool enabled)
    {
        if (_disposed || string.IsNullOrWhiteSpace(serial) || UsesUhidForMirror(serial) == enabled) return;

        AppSettings Update(AppSettings settings)
        {
            var devices = (settings.MirrorUhidDeviceSerials ?? [])
                .Where(device => !string.Equals(device, serial, StringComparison.Ordinal));
            if (enabled) devices = devices.Append(serial);
            return settings with { MirrorUhidDeviceSerials = devices.ToArray() };
        }

        _settings = Update(_settings);
        await UpdateSettingsSafelyAsync(Update);
    }

    public async Task SetMirrorAudioEnabledAsync(bool enabled)
    {
        if (_disposed || _settings.MirrorAudioEnabled == enabled) return;
        _settings = _settings with { MirrorAudioEnabled = enabled };
        OnPropertyChanged(nameof(MirrorAudioEnabled));
        await UpdateSettingsSafelyAsync(settings => settings with { MirrorAudioEnabled = enabled });
    }

    internal void AddEmbeddedRecording(string serial, string path, DateTimeOffset startedAt, string? error)
    {
        Recordings.Insert(0, new RecordingItemViewModel(new MirrorSession(Guid.NewGuid().ToString("N"),
            serial, error is null ? MirrorSessionState.Exited : MirrorSessionState.Failed, null, startedAt, Error: error, RecordPath: path)));
        OnPropertyChanged(nameof(HasNoRecordings));
    }

    public async Task SetAutoRefreshAsync(bool enabled)
    {
        if (_disposed) return;
        if (_settings.AutoRefresh == enabled) return;
        _settings = _settings with { AutoRefresh = enabled };
        OnPropertyChanged(nameof(AutoRefresh));
        if (await UpdateSettingsSafelyAsync(settings => settings with { AutoRefresh = enabled }) is not null)
            StatusText = enabled ? "已启用设备自动刷新（每 5 秒）" : "已关闭设备自动刷新";
    }

    public async Task SetPerformanceMonitoringAsync(bool enabled)
    {
        if (_disposed || PerformanceMonitoringEnabled == enabled) return;
        _settings = _settings with { PerformanceMonitoringEnabled = enabled };
        ResetPerformance();
        OnPropertyChanged(nameof(PerformanceMonitoringEnabled));
        await UpdateSettingsSafelyAsync(settings => settings with { PerformanceMonitoringEnabled = enabled });
    }

    public async Task SetMirrorProfileAsync(string profileId)
    {
        if (_disposed) return;
        if (!MirrorProfile.Presets.Any(profile => profile.Id == profileId)) return;
        SelectedMirrorProfileId = profileId;
        _settings = _settings with { MirrorProfileId = profileId };
        if (await UpdateSettingsSafelyAsync(settings => settings with { MirrorProfileId = profileId }) is not null)
            StatusText = $"镜像预设已切换为 {MirrorProfile.Presets.First(profile => profile.Id == profileId).Name}";
    }

    public async Task CompleteFirstRunAsync()
    {
        if (_disposed) return;
        if (_settings.FirstRunCompleted) return;
        _settings = _settings with { FirstRunCompleted = true };
        OnPropertyChanged(nameof(FirstRunCompleted));
        await UpdateSettingsSafelyAsync(settings => settings with { FirstRunCompleted = true });
    }

    public async Task InstallApkAsync(string? serial)
    {
        if (_disposed) return;
        if (string.IsNullOrWhiteSpace(serial))
        {
            SetStatus("请选择一台目标设备", InfoBarSeverity.Warning);
            return;
        }

        if (!_fileOperationGate.Wait(0))
        {
            SetStatus("已有文件任务正在运行，请稍后安装 APK", InfoBarSeverity.Warning);
            return;
        }

        EnterFileBusy();
        SetStatus($"正在向 {serial} 安装 APK…", InfoBarSeverity.Informational);
        try
        {
            var result = await _adb.InstallApkAsync(serial, ApkFilePath, _lifetimeToken);
            SetStatus(string.IsNullOrWhiteSpace(result) ? "APK 安装完成" : $"APK 安装完成：{result}", InfoBarSeverity.Success);
        }
        catch (Exception exception)
        {
            SetStatus($"APK 安装失败：{exception.Message}", InfoBarSeverity.Error);
        }
        finally
        {
            ExitFileBusy();
            _fileOperationGate.Release();
        }
    }

    public async Task PushFileAsync(string? serial)
    {
        if (_disposed || IsTransferRunning) return;
        await PushFilesAsync(serial);
        if (_disposed || IsTransferRunning) return;
        ArchiveCompletedUploads();
        RefreshTransferSelection();
    }

    private void ArchiveCompletedUploads()
    {
        foreach (var item in TransferQueue.Where(item => item.IsComplete).ToArray())
        {
            TransferHistory.Add(item);
            TransferQueue.Remove(item);
        }
    }

    internal List<TransferItemViewModel> TransferHistory { get; } = [];

    internal void AppendTransferFiles(IEnumerable<string> paths)
    {
        if (_disposed || IsTransferRunning) return;
        var additions = paths.Where(File.Exists).Except(
            TransferQueue.Where(item => !item.IsComplete).Select(item => item.Path),
            StringComparer.OrdinalIgnoreCase).ToArray();
        if (additions.Length == 0) return;
        ArchiveCompletedUploads();
        foreach (var path in additions) TransferQueue.Add(new TransferItemViewModel(path));
        RefreshTransferSelection();
    }

    internal void ClearTransferFiles()
    {
        if (_disposed || IsTransferRunning) return;
        TransferHistory.AddRange(TransferQueue.Where(item => item.EndedAt is not null));
        TransferQueue.Clear();
        RefreshTransferSelection();
    }

    public void SetTransferFiles(IEnumerable<string> paths)
    {
        if (_disposed) return;
        if (IsTransferRunning)
        {
            SetStatus("文件传输进行中，完成或取消后才能更改队列", InfoBarSeverity.Warning);
            return;
        }
        var files = paths.Where(File.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        TransferQueue.Clear();
        foreach (var path in files) TransferQueue.Add(new TransferItemViewModel(path));
        _settingTransferFiles = true;
        try { TransferFilePath = files.FirstOrDefault() ?? string.Empty; }
        finally { _settingTransferFiles = false; }
        OnPropertyChanged(nameof(CanPushFiles));
        OnPropertyChanged(nameof(HasNoTransferTasks));
        OnPropertyChanged(nameof(TransferQueueSummary));
        OnPropertyChanged(nameof(PushFilesLabel));
        if (files.Length == 0) SetStatus("未选择有效文件", InfoBarSeverity.Warning);
        else SetStatus($"已加入 {files.Length} 个文件", InfoBarSeverity.Success);
    }

    internal void RemoveTransferFile(TransferItemViewModel item)
    {
        if (IsTransferRunning || !item.CanRemove || !TransferQueue.Contains(item)) return;
        if (item.EndedAt is not null) TransferHistory.Add(item);
        TransferQueue.Remove(item);
        RefreshTransferSelection();
    }

    private void RefreshTransferSelection()
    {
        SetField(ref _transferFilePath, TransferQueue.FirstOrDefault()?.Path ?? string.Empty, nameof(TransferFilePath));
        OnPropertyChanged(nameof(CanPushFiles));
        OnPropertyChanged(nameof(HasNoTransferTasks));
        OnPropertyChanged(nameof(TransferQueueSummary));
        OnPropertyChanged(nameof(PushFilesLabel));
    }

    public async Task PushFilesAsync(string? serial)
    {
        if (_disposed) return;
        if (string.IsNullOrWhiteSpace(serial))
        {
            SetStatus("请选择一台目标设备", InfoBarSeverity.Warning);
            return;
        }

        var targetDirectory = RemoteSendDirectory.Trim();
        if (!IsAbsoluteDevicePath(targetDirectory))
        {
            SetStatus("请输入以 / 开头的设备目标目录", InfoBarSeverity.Warning);
            return;
        }

        if (TransferQueue.Count == 0 && File.Exists(TransferFilePath))
        {
            TransferQueue.Add(new TransferItemViewModel(TransferFilePath));
        }
        if (TransferQueue.Count == 0)
        {
            SetStatus("请选择或拖入至少一个文件", InfoBarSeverity.Warning);
            return;
        }

        if (!_fileOperationGate.Wait(0))
        {
            SetStatus("已有文件传输任务正在运行", InfoBarSeverity.Warning);
            return;
        }
        Interlocked.Exchange(ref _transferRunning, 1);
        OnPropertyChanged(nameof(IsTransferRunning));
        OnPropertyChanged(nameof(IsFileUploadRunning));
        OnPropertyChanged(nameof(CanPullRemoteFile));
        OnPropertyChanged(nameof(CanPushFiles));
        NotifyTasksState();

        var transferCancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeToken);
        _transferCancellation = transferCancellation;
        EnterFileBusy();
        SetStatus($"正在向 {serial} 推送 {TransferQueue.Count} 个文件…", InfoBarSeverity.Informational);
        var completed = 0;
        var failed = 0;
        foreach (var item in TransferQueue)
        {
            item.TargetSerial = serial;
            item.IsComplete = false;
            item.Status = "等待中";
        }
        NotifyTasksState();
        try
        {
            foreach (var item in TransferQueue)
            {
                transferCancellation.Token.ThrowIfCancellationRequested();
                item.Status = "传输中";
                try
                {
                    await _adb.PushFileAsync(serial, item.Path, targetDirectory, transferCancellation.Token);
                    transferCancellation.Token.ThrowIfCancellationRequested();
                    item.Status = "已完成";
                    item.IsComplete = true;
                    completed++;
                    NotifyTasksState();
                }
                catch (OperationCanceledException)
                {
                    item.Status = "已取消";
                    throw;
                }
                catch (Exception exception)
                {
                    item.Status = $"失败：{exception.Message}";
                    failed++;
                    NotifyTasksState();
                }
            }
            if (failed == 0) SetStatus($"文件任务完成：{completed} 个成功", InfoBarSeverity.Success);
            else SetStatus($"文件任务完成：{completed} 个成功，{failed} 个失败", InfoBarSeverity.Error);
        }
        catch (OperationCanceledException)
        {
            foreach (var item in TransferQueue.Where(item => !item.IsComplete && item.Status == "等待中"))
            {
                item.Status = "已取消";
            }
            SetStatus($"传输已取消，已完成 {completed} 个文件", InfoBarSeverity.Warning);
        }
        catch (Exception exception)
        {
            SetStatus($"文件推送失败：{exception.Message}", InfoBarSeverity.Error);
        }
        finally
        {
            if (ReferenceEquals(_transferCancellation, transferCancellation)) _transferCancellation = null;
            transferCancellation.Dispose();
            Interlocked.Exchange(ref _transferRunning, 0);
            OnPropertyChanged(nameof(IsTransferRunning));
            OnPropertyChanged(nameof(IsFileUploadRunning));
            OnPropertyChanged(nameof(CanPullRemoteFile));
            OnPropertyChanged(nameof(CanPushFiles));
            NotifyTasksState();
            ExitFileBusy();
            _fileOperationGate.Release();
        }
    }

    internal object? ActiveTransferIdentity => _transferCancellation;

    public void CancelTransfer()
    {
        if (_transferCancellation is null)
        {
            SetStatus("当前没有文件传输任务", InfoBarSeverity.Informational);
            return;
        }
        _transferCancellation.Cancel();
        SetStatus("正在取消文件传输…", InfoBarSeverity.Informational);
    }

    public async Task DiscoverAsync()
    {
        if (_disposed) return;
        try
        {
            var services = await _adb.DiscoverAsync(_lifetimeToken);
            if (_disposed) return;
            DiscoveredPairingEndpoints.Clear();
            foreach (var endpoint in services
                         .Where(service => service.ServiceType.Contains("pairing", StringComparison.OrdinalIgnoreCase))
                         .Select(service => service.Endpoint)
                         .Distinct(StringComparer.Ordinal))
            {
                DiscoveredPairingEndpoints.Add(endpoint);
            }
            if (string.IsNullOrWhiteSpace(PairEndpoint) && DiscoveredPairingEndpoints.Count > 0)
            {
                PairEndpoint = DiscoveredPairingEndpoints[0];
            }
        }
        catch
        {
            // mDNS is optional; manual pairing remains available.
        }
    }

    public async Task<bool> PairAsync()
    {
        if (_disposed || IsBusy) return false;
        EnterBusy();
        try
        {
            var pairing = AdbEndpoint.Normalize(PairEndpoint);
            var connection = AdbEndpoint.Normalize(Endpoint);
            if (!string.Equals(pairing[..pairing.LastIndexOf(':')], connection[..connection.LastIndexOf(':')], StringComparison.OrdinalIgnoreCase)
                || string.Equals(pairing, connection, StringComparison.OrdinalIgnoreCase))
            {
                SetStatus("请填写同一设备的连接端口和配对端口，两者应不同。", InfoBarSeverity.Warning);
                return false;
            }
            StatusText = $"正在配对 {pairing}…";
            await _adb.PairAsync(pairing, PairingCode, _lifetimeToken);
            Endpoint = connection;
            return !_disposed;
        }
        catch (Exception exception)
        {
            SetStatus($"配对失败：{exception.Message}", InfoBarSeverity.Error);
            return false;
        }
        finally
        {
            PairingCode = string.Empty;
            ExitBusy();
        }
    }

    internal string? DisconnectBlockReason(string serial)
    {
        if (SelectedDeviceSerial != serial) return "当前设备已切换，请重新选择要断开的设备。";
        if (_embeddedTargets.Contains(serial) || _mirrorSessions.ActiveSessions.Any(session => session.DeviceSerial == serial))
            return "请先停止这台设备的镜像和录屏，再断开连接。";
        if (IsFileUploadRunning && TransferQueue.Any(item => item.TargetSerial == serial && item.IsActive)
            || LatestDownload is { Active: true } download && download.Serial == serial
            || ScreenDropBatches.Any(batch => batch.IsActive && batch.PinnedSerial == serial))
            return "请先完成或取消这台设备的文件传输。";
        if (IsBusy || ShellTargetSerial == serial || IsUiTestRunning ||
            IsPerformanceTestRunning && PerformanceTestDeviceSerial == serial)
            return "请先结束当前操作，再断开无线设备。";
        return null;
    }

    public async Task DisconnectAsync(string serial)
    {
        if (_disposed) return;
        if (Devices.FirstOrDefault(device => device.Serial == serial) is not { IsWireless: true, IsOnline: true })
        {
            SetStatus("无线设备已离线或连接状态已改变，请刷新设备列表。", InfoBarSeverity.Warning);
            return;
        }
        if (DisconnectBlockReason(serial) is { } reason)
        {
            SetStatus(reason, InfoBarSeverity.Warning);
            return;
        }
        EnterBusy();
        StatusText = $"正在断开 {serial}…";
        try
        {
            await _adb.DisconnectAsync(serial, _lifetimeToken);
            StatusText = $"已断开 {serial}";
            await RefreshAsync();
        }
        catch (Exception exception)
        {
            StatusText = $"断开失败：{exception.Message}";
        }
        finally
        {
            ExitBusy();
        }
    }

    public async Task RebootAsync(string serial)
    {
        if (_disposed) return;
        EnterBusy();
        StatusText = $"正在重启 {serial}…";
        try
        {
            await _adb.RebootAsync(serial, _lifetimeToken);
            StatusText = $"已向 {serial} 发送重启命令，设备重新上线可能需要约一分钟";
        }
        catch (Exception exception)
        {
            StatusText = $"重启失败：{exception.Message}";
        }
        finally
        {
            ExitBusy();
        }
    }

    public async Task EnableTcpIpAsync(string serial, int port)
    {
        if (_disposed) return;
        EnterBusy();
        StatusText = $"正在让 {serial} 监听 TCP/IP 端口 {port}…";
        try
        {
            var result = await _adb.EnableTcpIpAsync(serial, port, _lifetimeToken);
            StatusText = string.IsNullOrWhiteSpace(result)
                ? $"设备已切换到 TCP/IP 端口 {port}"
                : result;
        }
        catch (Exception exception)
        {
            StatusText = $"TCP/IP 切换失败：{exception.Message}";
        }
        finally
        {
            ExitBusy();
        }
    }

    public async Task RefreshAsync(bool silent = false)
    {
        if (_disposed || (silent && (IsBusy || _refreshCancellation is not null))) return;
        var refreshCancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeToken);
        var previousCancellation = Interlocked.Exchange(ref _refreshCancellation, refreshCancellation);
        previousCancellation?.Cancel();
        if (!silent)
        {
            EnterBusy();
            StatusText = "正在刷新设备…";
        }
        var statusVersion = _statusVersion;

        try
        {
            var snapshot = await _refreshCoordinator.RefreshAsync(refreshCancellation.Token);
            if (snapshot is null || _disposed || refreshCancellation.IsCancellationRequested
                || !ReferenceEquals(_refreshCancellation, refreshCancellation)) return;

            var activeSessions = _mirrorSessions.ActiveSessions
                .OrderByDescending(session => session.StartedAt)
                .ToArray();
            var running = activeSessions.Where(session => session.State == MirrorSessionState.Running)
                .Select(session => session.DeviceSerial).ToHashSet(StringComparer.Ordinal);
            var selectedDevice = SelectedDeviceSerial;
            _applyingDeviceSnapshot = true;
            try
            {
                for (var index = 0; index < snapshot.Devices.Count; index++)
                {
                    var device = snapshot.Devices[index];
                    var card = Devices.FirstOrDefault(item => item.Represents(device))
                        ?? new DeviceCardViewModel(device, running.Contains(device.Serial));
                    card.IsMirroring = running.Contains(device.Serial);
                    var previousIndex = Devices.IndexOf(card);
                    if (previousIndex < 0) Devices.Insert(index, card);
                    else if (previousIndex != index) Devices.Move(previousIndex, index);
                }
                while (Devices.Count > snapshot.Devices.Count) Devices.RemoveAt(Devices.Count - 1);
            }
            finally { _applyingDeviceSnapshot = false; }

            Sessions.Clear();
            foreach (var session in activeSessions.Where(session => session.State is MirrorSessionState.Starting or MirrorSessionState.Running or MirrorSessionState.Stopping))
            {
                var displayName = Devices.FirstOrDefault(device => device.Serial == session.DeviceSerial)?.DisplayName;
                Sessions.Add(new MirrorSessionCardViewModel(session, displayName));
            }
            OnPropertyChanged(nameof(HasNoSessions));
            OnPropertyChanged(nameof(CanArrangeMirrorWindows));

            foreach (var recordingSession in activeSessions.Where(session => !string.IsNullOrWhiteSpace(session.RecordPath)))
            {
                var existing = Recordings.FirstOrDefault(item => item.SessionId == recordingSession.Id);
                if (existing is null)
                {
                    Recordings.Insert(0, new RecordingItemViewModel(recordingSession));
                }
                else
                {
                    existing.Update(recordingSession);
                }
            }
            OnPropertyChanged(nameof(HasNoRecordings));

            OnPropertyChanged(nameof(DeviceSelectionPrompt));
            var resolvedDevice = DeviceTargetSelection.Resolve(selectedDevice, snapshot.Devices, _allowAutomaticDeviceSelection);
            var targetLost = selectedDevice is not null && resolvedDevice is null;
            SelectedDeviceSerial = resolvedDevice;
            OnPropertyChanged(nameof(SelectedDeviceSerial));
            OnPropertyChanged(nameof(SelectedDeviceLabel));
            OnPropertyChanged(nameof(IsSelectedDeviceOnline));
            OnPropertyChanged(nameof(SelectedTransferDevice));
            OnPropertyChanged(nameof(SelectedDeviceShortLabel));
            OnPropertyChanged(nameof(SelectedDeviceContext));
            OnPropertyChanged(nameof(HeaderDevice));
            OnPropertyChanged(nameof(HeaderContext));
            OnPropertyChanged(nameof(HasSelectedDevice));
            OnPropertyChanged(nameof(CanUseSelectedDevice));
            OnPropertyChanged(nameof(CanPullRemoteFile));
            NotifySelectedMirrorState();
            OnPropertyChanged(nameof(CanInstallApk));
            OnPropertyChanged(nameof(CanPushFiles));
            OnPropertyChanged(nameof(CanRunSelectedAppAction));

            if (targetLost)
                StatusText = "当前目标设备已离线，请重新选择设备";
            else if (!silent && statusVersion == _statusVersion)
                StatusText = snapshot.Devices.Count == 0
                    ? "未发现设备，可通过 USB 或无线地址连接"
                    : $"已发现 {snapshot.Devices.Count} 台设备";
            OnPropertyChanged(nameof(OnlineSummary));
            OnPropertyChanged(nameof(DeviceCountLabel));
            OnPropertyChanged(nameof(HasNoDevices));
        }
        catch (OperationCanceledException)
        {
            if (!_disposed && !silent && statusVersion == _statusVersion
                && ReferenceEquals(Volatile.Read(ref _refreshCancellation), refreshCancellation))
            {
                StatusText = "刷新已取消";
            }
        }
        catch (Exception exception)
        {
            if (!_disposed && statusVersion == _statusVersion
                && ReferenceEquals(Volatile.Read(ref _refreshCancellation), refreshCancellation))
            {
                StatusText = $"刷新失败：{exception.Message}";
            }
        }
        finally
        {
            Interlocked.CompareExchange(ref _refreshCancellation, null, refreshCancellation);
            refreshCancellation.Dispose();
            if (!silent) ExitBusy();
        }
    }

    public async Task<bool> ConnectAsync()
    {
        if (_disposed) return false;
        var endpoint = Endpoint.Trim();
        if (string.IsNullOrWhiteSpace(endpoint))
        {
            StatusText = "请输入设备 IP 地址和端口";
            return false;
        }

        EnterBusy();
        try
        {
            var normalizedEndpoint = AdbEndpoint.Normalize(endpoint);
            Endpoint = normalizedEndpoint;
            StatusText = $"正在连接 {normalizedEndpoint}…";
            var result = await _adb.ConnectAsync(normalizedEndpoint, _lifetimeToken);
            _lifetimeToken.ThrowIfCancellationRequested();
            StatusText = result;
            await RefreshAsync();
            if (_disposed || StatusSeverity == InfoBarSeverity.Error) return false;
            var connected = Devices.FirstOrDefault(device => device.IsOnline &&
                string.Equals(device.Serial, normalizedEndpoint, StringComparison.OrdinalIgnoreCase));
            if (connected is null)
            {
                SetStatus("ADB 已接受连接，请在设备上授权并刷新设备列表。", InfoBarSeverity.Warning);
            }
            else
            {
                SelectedDeviceSerial = connected.Serial;
                SetStatus($"已连接 {connected.DisplayName}", InfoBarSeverity.Success);
            }
            await RememberEndpointsAsync([normalizedEndpoint]);
            return connected is not null;
        }
        catch (Exception exception)
        {
            SetStatus($"连接失败：{exception.Message}", InfoBarSeverity.Error);
            return false;
        }
        finally
        {
            ExitBusy();
        }
    }

    public async Task ClearRememberedEndpointsAsync()
    {
        if (_disposed) return;
        _settings = WithRememberedEndpoints(_settings, []);
        ReplaceRememberedEndpoints([]);
        Endpoint = string.Empty;
        if (await UpdateSettingsSafelyAsync(settings => WithRememberedEndpoints(settings, [])) is not null)
            StatusText = "已清除连接历史；当前在线设备不会断开";
    }

    public async Task StartMirrorAsync(string serial)
    {
        if (_disposed) return;
        EnterBusy();
        StatusText = $"正在启动 {serial} 的镜像…";
        try
        {
            var card = Devices.FirstOrDefault(device => device.Serial == serial);
            var profile = MirrorProfile.Presets.FirstOrDefault(item => item.Id == SelectedMirrorProfileId)
                ?? MirrorProfile.Balanced;
            profile = profile with { AudioEnabled = MirrorAudioEnabled };
            if (IsRecordingEnabled && serial == SelectedDeviceSerial)
            {
                profile = profile with
                {
                    RecordPath = RecordingPath,
                    Fullscreen = false,
                    AlwaysOnTop = false
                };
            }
            var session = await _mirrorSessions.StartAsync(serial, profile, card?.DisplayName, _lifetimeToken);
            StatusText = !string.IsNullOrWhiteSpace(session.RecordPath)
                ? $"已启动 {serial} 的镜像并录制到 {session.RecordPath}"
                : $"已使用“{session.ProfileName}”预设启动 {serial} 的镜像";
            StatusText += AudioPlaybackNotice(session);
        }
        catch (Exception exception)
        {
            StatusText = $"镜像启动失败：{exception.Message}";
        }
        finally
        {
            ExitBusy();
        }
    }

    public async Task StopMirrorAsync(string serial)
    {
        if (_disposed) return;
        var stopping = _mirrorSessions.ActiveSessions.FirstOrDefault(session => session.DeviceSerial == serial);
        EnterBusy();
        StatusText = $"正在停止 {serial} 的镜像…";
        try
        {
            await _mirrorSessions.StopAsync(serial, _lifetimeToken);
            StatusText = stopping is not null && _sessionFailures.TryRemove(stopping.Id, out var failure)
                ? $"镜像已停止，录屏异常结束：{failure}"
                : $"已停止 {serial} 的镜像";
        }
        catch (Exception exception)
        {
            StatusText = $"停止镜像失败：{exception.Message}";
        }
        finally
        {
            ExitBusy();
        }
    }

    public async Task ToggleMirrorRecordingAsync(string serial, string? recordPath = null)
    {
        if (_disposed) return;
        var current = _mirrorSessions.ActiveSessions.FirstOrDefault(session =>
            session.DeviceSerial == serial && session.State == MirrorSessionState.Running);
        if (current is null)
        {
            StatusText = $"设备 {serial} 没有正在运行的镜像";
            return;
        }

        var isStoppingRecording = !string.IsNullOrWhiteSpace(current.RecordPath);
        if (!isStoppingRecording && string.IsNullOrWhiteSpace(recordPath))
        {
            StatusText = "请选择录屏文件";
            return;
        }

        EnterBusy();
        var completedPath = current.RecordPath;
        StatusText = isStoppingRecording
            ? $"正在停止 {serial} 的录制并恢复普通镜像…"
            : $"正在为 {serial} 开始录制，镜像会短暂重启…";
        try
        {
            var profile = MirrorRecordingProfile.Create(current, isStoppingRecording ? null : recordPath);
            var restarted = await _mirrorSessions.RestartAsync(serial, profile, _lifetimeToken);
            if (_sessionFailures.TryRemove(current.Id, out var failure))
            {
                StatusText = $"镜像已重启，上一段录屏异常结束：{failure}";
            }
            else if (isStoppingRecording)
            {
                if (!string.IsNullOrWhiteSpace(completedPath)
                    && string.Equals(RecordingPath, completedPath, StringComparison.OrdinalIgnoreCase))
                {
                    RecordingPath = string.Empty;
                }
                StatusText = $"{serial} 的录制已停止并保存到 {completedPath}";
            }
            else
            {
                StatusText = $"{serial} 已开始录制到 {restarted.RecordPath}";
            }
            StatusText += AudioPlaybackNotice(restarted);
        }
        catch (Exception exception)
        {
            StatusText = $"切换录制状态失败：{exception.Message}";
        }
        finally
        {
            ExitBusy();
        }
    }

    private static string AudioPlaybackNotice(MirrorSession session) =>
        session.Profile?.AudioEnabled == true && !session.AudioPlaybackEnabled
            ? "；本机无默认音频输出，已关闭本机声音播放"
            : string.Empty;

    public async Task RunDiagnosticsAsync()
    {
        if (_disposed || _diagnosticsRunning) return;
        _diagnosticsRunning = true;
        OnPropertyChanged(nameof(IsDiagnosing));
        Diagnostics.Clear();
        OnPropertyChanged(nameof(HasDiagnostics));
        EnterBusy();
        StatusText = "正在运行环境诊断…";
        try
        {
            var results = await _diagnosticsService.RunAsync(_lifetimeToken);
            if (_disposed) return;
            foreach (var result in results)
            {
                Diagnostics.Add(new DiagnosticItemViewModel(result));
            }
            OnPropertyChanged(nameof(HasDiagnostics));

            var errors = results.Count(item => item.Severity == DiagnosticSeverity.Error);
            var warnings = results.Count(item => item.Severity == DiagnosticSeverity.Warning);
            if (results.Count == 0)
                SetStatus("未取得诊断结果，请重试。", InfoBarSeverity.Warning);
            else if (errors > 0 || warnings > 0)
                SetStatus($"诊断完成：{errors} 项错误，{warnings} 项警告", errors > 0 ? InfoBarSeverity.Error : InfoBarSeverity.Warning);
            else SetStatus($"诊断完成，{results.Count} 项检查均正常", InfoBarSeverity.Success);
        }
        catch (OperationCanceledException)
        {
            StatusText = "诊断已取消";
        }
        catch (Exception exception)
        {
            if (!_disposed) SetStatus($"诊断失败：{exception.Message}", InfoBarSeverity.Error);
        }
        finally
        {
            _diagnosticsRunning = false;
            OnPropertyChanged(nameof(IsDiagnosing));
            ExitBusy();
        }
    }

    public async Task CheckForUpdatesAsync()
    {
        if (_disposed || _checkingUpdates || IsUpdateDownloading) return;
        _checkingUpdates = true;
        _availableUpdate = null;
        UpdateAvailable = false;
        OnPropertyChanged(nameof(HasUpdateReleaseNotes));
        EnterBusy();
        UpdateStatusText = "正在检查 GitHub Release…";
        try
        {
            var update = await _updates.CheckAsync(_lifetimeToken);
            if (_disposed) return;
            _availableUpdate = update;
            UpdateAvailable = update.IsUpdateAvailable;
            OnPropertyChanged(nameof(LatestUpdateVersion));
            NotifyUpdateActions();
            UpdateStatusText = update.IsUpdateAvailable
                ? update.Installer is not null
                    ? update.IncrementalInstaller is { } incremental
                        ? $"发现新版本 {update.LatestVersion}，可下载增量包（{TransferItemViewModel.FormatSize(incremental.Size)}）"
                        : $"发现新版本 {update.LatestVersion}，可直接下载并安装"
                    : $"发现新版本 {update.LatestVersion}，但没有可验证的 Windows 安装包"
                : $"当前已是最新版本 {update.CurrentVersion}";
        }
        catch (Exception exception)
        {
            _availableUpdate = null;
            UpdateAvailable = false;
            OnPropertyChanged(nameof(LatestUpdateVersion));
            NotifyUpdateActions();
            UpdateStatusText = $"检查更新失败：{exception.Message}";
        }
        finally
        {
            OnPropertyChanged(nameof(UpdateReleaseNotes));
            OnPropertyChanged(nameof(HasUpdateReleaseNotes));
            _checkingUpdates = false;
            ExitBusy();
        }
    }

    private void NotifyUpdateActions()
    {
        OnPropertyChanged(nameof(CanDownloadAndInstallUpdate));
        OnPropertyChanged(nameof(CanDownloadFullUpdate));
    }

    public async Task<string?> DownloadAndVerifyUpdateAsync(AppUpdateInfo update, bool useFullInstaller = false)
    {
        if (_disposed || update.Installer is null || !update.IsUpdateAvailable || IsBusy || IsUpdateDownloading) return null;

        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeToken);
        _updateDownloadCancellation = cancellation;
        IsUpdateDownloading = true;
        UpdateDownloadProgress = 0;
        EnterBusy();
        UpdateStatusText = $"正在下载 {update.LatestVersion} 安装包…";
        try
        {
            long totalBytes = 0;
            var progress = new Progress<UpdateDownloadProgress>(item =>
            {
                if (_disposed || cancellation.IsCancellationRequested || !ReferenceEquals(_updateDownloadCancellation, cancellation)) return;
                // A byte count of 100% is not a successful package verification.
                var percent = Math.Floor(item.Percentage);
                if (totalBytes == item.TotalBytes && percent == UpdateDownloadProgress) return;
                totalBytes = item.TotalBytes;
                UpdateDownloadProgress = percent;
                UpdateStatusText = percent >= 100
                    ? "下载完成，正在校验安装包…"
                    : $"正在下载 {percent:F0}% · {TransferItemViewModel.FormatSize(item.BytesReceived)} / {TransferItemViewModel.FormatSize(item.TotalBytes)}";
            });
            var directory = Path.Combine(DataDirectory, "Updates", update.LatestVersion);
            var offer = useFullInstaller ? update with { IncrementalInstaller = null } : update;
            var path = await _updates.DownloadInstallerAsync(offer, directory, progress, cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            UpdateDownloadProgress = 100;
            UpdateStatusText = $"{update.LatestVersion} 下载完成，大小和 SHA256 校验通过";
            return path;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            UpdateStatusText = "更新下载已取消";
            return null;
        }
        catch (Exception exception)
        {
            UpdateStatusText = $"更新下载失败：{exception.Message}";
            return null;
        }
        finally
        {
            if (ReferenceEquals(_updateDownloadCancellation, cancellation))
            {
                _updateDownloadCancellation = null;
            }
            cancellation.Dispose();
            IsUpdateDownloading = false;
            ExitBusy();
        }
    }

    public void CancelUpdateDownload()
    {
        if (_updateDownloadCancellation is not { IsCancellationRequested: false } cancellation) return;
        UpdateStatusText = "正在取消下载…";
        cancellation.Cancel();
    }

    public Task<IDisposable> AcquireVerifiedInstallerAsync(AppUpdateInfo update, string path) =>
        _updates.AcquireVerifiedInstallerAsync(update, path, _lifetimeToken);

    public async Task<DeviceDetails?> GetDeviceDetailsAsync(string? serial)
    {
        if (_disposed) return null;
        if (string.IsNullOrWhiteSpace(serial))
        {
            StatusText = "请选择一台目标设备";
            return null;
        }
        EnterBusy();
        StatusText = $"正在读取 {serial} 的设备信息…";
        try
        {
            var details = await _adb.GetDeviceDetailsAsync(serial, _lifetimeToken);
            if (_disposed) return null;
            if (!string.IsNullOrWhiteSpace(details.AndroidVersion))
            {
                _androidVersions[serial] = details.AndroidVersion;
                if (SelectedDeviceSerial == serial) OnPropertyChanged(nameof(HeaderContext));
            }
            StatusText = $"已读取 {serial} 的设备信息";
            return details;
        }
        catch (Exception exception)
        {
            StatusText = $"读取设备信息失败：{exception.Message}";
            return null;
        }
        finally
        {
            ExitBusy();
        }
    }

    public async Task CaptureScreenshotAsync(string? serial, string localPath)
    {
        if (_disposed) return;
        if (string.IsNullOrWhiteSpace(serial))
        {
            SetStatus("请选择一台目标设备", InfoBarSeverity.Warning);
            return;
        }
        EnterBusy();
        SetStatus($"正在截取 {serial} 的屏幕…", InfoBarSeverity.Informational);
        try
        {
            var result = await _adb.CaptureScreenshotAsync(serial, localPath, _lifetimeToken);
            SetStatus($"截图已保存到 {result}", InfoBarSeverity.Success);
        }
        catch (Exception exception)
        {
            SetStatus($"截图失败：{exception.Message}", InfoBarSeverity.Error);
        }
        finally
        {
            ExitBusy();
        }
    }

    public async Task ExportLogcatAsync(string? serial, string localPath)
    {
        if (_disposed) return;
        if (string.IsNullOrWhiteSpace(serial))
        {
            StatusText = "请选择一台目标设备";
            return;
        }
        EnterBusy();
        StatusText = $"正在导出 {serial} 的 Logcat…";
        try
        {
            var content = await _adb.GetLogcatSnapshotAsync(serial, 2000, _lifetimeToken);
            await File.WriteAllTextAsync(localPath, content, System.Text.Encoding.UTF8, _lifetimeToken);
            StatusText = $"Logcat 已保存到 {localPath}";
        }
        catch (Exception exception)
        {
            StatusText = $"Logcat 导出失败：{exception.Message}";
        }
        finally
        {
            ExitBusy();
        }
    }

    internal Task RetryDownloadAsync(DeviceDownloadTask task)
    {
        if (task.Active || task.Status is not ("失败" or "已取消") || string.IsNullOrWhiteSpace(task.DirectoryPath))
            return Task.CompletedTask;
        if (!Devices.Any(device => device.IsOnline && device.Serial == task.Serial))
        {
            SetStatus("请重新连接原设备后重试", InfoBarSeverity.Warning);
            return Task.CompletedTask;
        }
        return PullRemoteFileAsync(task.Serial, task.RemotePath, task.DirectoryPath);
    }

    public async Task PullRemoteFileAsync(string? serial, string? requestedPath = null, string? requestedDirectory = null)
    {
        if (_disposed) return;
        if (string.IsNullOrWhiteSpace(serial))
        {
            SetStatus("请选择一台目标设备", InfoBarSeverity.Warning);
            return;
        }
        if (!_fileOperationGate.Wait(0))
        {
            SetStatus("已有文件传输任务正在运行", InfoBarSeverity.Warning);
            return;
        }
        var remotePath = requestedPath ?? RemoteFilePath;
        var localDirectory = requestedDirectory ?? LocalDownloadDirectory;
        var download = new DeviceDownloadTask(serial, remotePath, "下载中", true, DirectoryPath: localDirectory);
        if (LatestDownload is { Active: false } previous) DownloadHistory.Add(previous);
        LatestDownload = download;
        OnPropertyChanged(nameof(LatestDownload));
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeToken);
        _transferCancellation = cancellation;
        Interlocked.Exchange(ref _transferRunning, 1);
        EnterFileBusy();
        IsDeviceFileDownloadRunning = true;
        OnPropertyChanged(nameof(IsTransferRunning));
        OnPropertyChanged(nameof(IsFileUploadRunning));
        OnPropertyChanged(nameof(CanPullRemoteFile));
        OnPropertyChanged(nameof(CanPushFiles));
        NotifyTasksState();
        SetStatus($"正在从 {serial} 下载 {remotePath}…", InfoBarSeverity.Informational);
        try
        {
            var result = await _adb.PullFileAsync(serial, remotePath, localDirectory, cancellation.Token);
            LatestDownload = download with { Status = "已完成", Active = false, Destination = localDirectory, EndedAt = DateTimeOffset.Now };
            SetStatus(string.IsNullOrWhiteSpace(result) ? "设备文件下载完成" : $"下载完成：{result}", InfoBarSeverity.Success);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            LatestDownload = download with { Status = "已取消", Active = false, EndedAt = DateTimeOffset.Now };
            SetStatus("设备文件下载已取消", InfoBarSeverity.Warning);
        }
        catch (Exception exception)
        {
            LatestDownload = download with { Status = "失败", Error = exception.Message, Active = false, EndedAt = DateTimeOffset.Now };
            SetStatus($"设备文件下载失败：{exception.Message}", InfoBarSeverity.Error);
        }
        finally
        {
            _transferCancellation = null;
            Interlocked.Exchange(ref _transferRunning, 0);
            IsDeviceFileDownloadRunning = false;
            OnPropertyChanged(nameof(LatestDownload));
            OnPropertyChanged(nameof(IsTransferRunning));
            OnPropertyChanged(nameof(IsFileUploadRunning));
            OnPropertyChanged(nameof(CanPullRemoteFile));
            OnPropertyChanged(nameof(CanPushFiles));
            NotifyTasksState();
            ExitFileBusy();
            _fileOperationGate.Release();
        }
    }

    public Task SendDeviceKeyAsync(int keyCode) => SendDeviceKeyAsync(SelectedDeviceSerial, keyCode);

    internal bool CanUseMirrorSession(MirrorSession target, bool requiresControl = false) =>
        !_disposed && _mirrorSessions.ActiveSessions.Any(active => active.Id == target.Id
            && active.DeviceSerial == target.DeviceSerial && active.State == MirrorSessionState.Running
            && (!requiresControl || active.Profile?.ReadOnly != true));

    internal Task SendMirrorKeyAsync(MirrorSession session, int keyCode) =>
        CanUseMirrorSession(session, requiresControl: true)
            ? SendDeviceKeyAsync(session.DeviceSerial, keyCode) : Task.CompletedTask;

    internal Task CaptureMirrorScreenshotAsync(MirrorSession session, string localPath) =>
        CanUseMirrorSession(session) ? CaptureScreenshotAsync(session.DeviceSerial, localPath) : Task.CompletedTask;

    private async Task SendDeviceKeyAsync(string? serial, int keyCode)
    {
        if (_disposed) return;
        if (string.IsNullOrWhiteSpace(serial))
        {
            StatusText = "请选择一台目标设备";
            return;
        }
        try
        {
            await _adb.SendKeyEventAsync(serial, keyCode, _lifetimeToken);
            StatusText = "设备控制指令已发送";
        }
        catch (Exception exception)
        {
            StatusText = $"设备控制失败：{exception.Message}";
        }
    }

    private bool _includeSystemApps;

    public Task RefreshInstalledAppsAsync(bool includeSystemApps) =>
        RefreshInstalledAppsCoreAsync(includeSystemApps);

    private async Task RefreshInstalledAppsCoreAsync(bool includeSystemApps, string? completedOperation = null)
    {
        if (_disposed) return;
        _includeSystemApps = includeSystemApps;
        var version = ++_appsRequestVersion;
        var serial = SelectedDeviceSerial;
        if (string.IsNullOrWhiteSpace(serial))
        {
            StatusText = "请选择一台目标设备";
            return;
        }
        EnterBusy();
        try
        {
            var apps = await _adb.GetInstalledAppsAsync(serial, includeSystemApps, _lifetimeToken);
            if (_disposed || version != _appsRequestVersion) return;
            if (!string.Equals(serial, SelectedDeviceSerial, StringComparison.Ordinal))
            {
                StatusText = $"{serial} 的应用列表读取完成；当前目标设备已切换，结果未显示";
                return;
            }
            InstalledApps.Clear();
            foreach (var app in apps) InstalledApps.Add(new InstalledAppViewModel(app));
            SelectedAppPackage = InstalledApps.FirstOrDefault()?.PackageName;
            StatusText = completedOperation ?? $"已读取 {apps.Count} 个应用";
        }
        catch (Exception exception)
        {
            if (!_disposed && version == _appsRequestVersion)
                SetStatus(completedOperation is null
                    ? $"读取应用失败：{exception.Message}"
                    : $"{completedOperation}；但刷新应用列表失败：{exception.Message}。请重新读取应用列表", InfoBarSeverity.Error);
        }
        finally
        {
            ExitBusy();
        }
    }

    public async Task RunAppActionAsync(string action, string? serial, string? packageName)
    {
        if (_disposed) return;
        if (string.IsNullOrWhiteSpace(serial) || string.IsNullOrWhiteSpace(packageName))
        {
            StatusText = "请选择设备和应用";
            return;
        }
        EnterBusy();
        try
        {
            switch (action)
            {
                case "launch": await _adb.LaunchAppAsync(serial, packageName, _lifetimeToken); break;
                case "stop": await _adb.ForceStopAppAsync(serial, packageName, _lifetimeToken); break;
                case "uninstall": await _adb.UninstallAppAsync(serial, packageName, _lifetimeToken); break;
                default: throw new ArgumentOutOfRangeException(nameof(action));
            }
            if (action == "uninstall" && string.Equals(serial, SelectedDeviceSerial, StringComparison.Ordinal))
            {
                await RefreshAppsAfterUninstallAsync(packageName, $"已从 {serial} 卸载 {packageName}");
                return;
            }
            StatusText = $"已在 {serial} 完成应用操作：{packageName}";
        }
        catch (Exception exception)
        {
            StatusText = $"应用操作失败：{exception.Message}";
        }
        finally
        {
            ExitBusy();
        }
    }

    public async Task UninstallPackageByNameAsync(string? serial, string packageName)
    {
        if (_disposed) return;
        packageName = packageName.Trim();
        if (string.IsNullOrWhiteSpace(serial))
        {
            StatusText = "请选择一台目标设备";
            return;
        }
        if (string.IsNullOrWhiteSpace(packageName))
        {
            StatusText = "请输入需要卸载的应用包名";
            return;
        }

        EnterBusy();
        try
        {
            await _adb.UninstallAppAsync(serial, packageName, _lifetimeToken);
            if (string.Equals(PackageNameInput.Trim(), packageName, StringComparison.Ordinal)) PackageNameInput = string.Empty;
            if (string.Equals(serial, SelectedDeviceSerial, StringComparison.Ordinal))
            {
                await RefreshAppsAfterUninstallAsync(packageName, $"已从 {serial} 卸载 {packageName}");
                return;
            }
            StatusText = $"已从 {serial} 卸载 {packageName}";
        }
        catch (Exception exception)
        {
            StatusText = $"按包名卸载失败：{exception.Message}";
        }
        finally
        {
            ExitBusy();
        }
    }

    private async Task RefreshAppsAfterUninstallAsync(string packageName, string completedOperation)
    {
        foreach (var app in InstalledApps.Where(app => app.PackageName == packageName).ToArray())
            InstalledApps.Remove(app);
        if (SelectedAppPackage == packageName) SelectedAppPackage = null;
        await RefreshInstalledAppsCoreAsync(includeSystemApps: _includeSystemApps, completedOperation: completedOperation);
    }

    public bool TryValidateDeviceShellCommand(string command)
    {
        if (_disposed) return false;
        try
        {
            DeviceShellCommand.Validate(command);
            return true;
        }
        catch (ArgumentException exception)
        {
            ShellOutput = $"$ {command.Trim()}{Environment.NewLine}[输入提示] {exception.Message}";
            StatusText = $"设备命令输入错误，未执行：{exception.Message}";
            return false;
        }
    }

    public async Task SelectShellPresetAsync(ShellPreset preset)
    {
        if (_disposed || !DefaultShellPresets.Contains(preset)) return;
        ShellCommand = preset.Command;
        if (SelectedDeviceSerial is not { } serial) return;

        AppSettings Increment(AppSettings settings)
        {
            var usage = new Dictionary<string, Dictionary<string, int>>(settings.ShellPresetUsageByDevice ?? [], StringComparer.Ordinal);
            var counts = new Dictionary<string, int>(usage.GetValueOrDefault(serial) ?? [], StringComparer.Ordinal);
            var count = counts.GetValueOrDefault(preset.Command);
            counts[preset.Command] = count == int.MaxValue ? count : count + 1;
            usage[serial] = counts;
            return settings with { ShellPresetUsageByDevice = usage };
        }

        _settings = Increment(_settings);
        var pending = _settings.ShellPresetUsageByDevice;
        OnPropertyChanged(nameof(ShellPresets));
        var saved = await UpdateSettingsSafelyAsync(Increment);
        if (!_disposed && saved is not null && ReferenceEquals(pending, _settings.ShellPresetUsageByDevice))
        {
            _settings = _settings with { ShellPresetUsageByDevice = saved.ShellPresetUsageByDevice };
            OnPropertyChanged(nameof(ShellPresets));
        }
    }

    public async Task RunDeviceShellCommandAsync(string? serial, string command)
    {
        if (_disposed) return;
        command = command.Trim();
        if (string.IsNullOrWhiteSpace(serial))
        {
            StatusText = "请选择一台目标设备";
            return;
        }
        if (string.IsNullOrWhiteSpace(command))
        {
            StatusText = "请输入需要在设备上执行的命令";
            return;
        }
        if (_shellCommandCancellation is not null || IsBusy) return;
        if (!TryValidateDeviceShellCommand(command)) return;

        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeToken);
        _shellCommandCancellation = cancellation;
        ShellTargetSerial = serial;
        IsShellCommandRunning = true;
        EnterBusy();
        StatusText = $"正在 {serial} 上执行 ADB Shell 命令…";
        SetShellOutput(serial, $"$ {command}{Environment.NewLine}正在执行…");
        var saveHistory = RecordShellCommandAsync(serial, command);
        try
        {
            var output = await _adb.RunShellCommandAsync(serial, command, cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            SetShellOutput(serial, $"$ {command}{Environment.NewLine}{output}");
            StatusText = $"{serial} 的设备命令执行完成";
        }
        catch (OperationCanceledException)
        {
            SetShellOutput(serial, $"$ {command}{Environment.NewLine}（命令已取消）");
            StatusText = "设备命令已取消";
        }
        catch (Exception exception)
        {
            SetShellOutput(serial, $"$ {command}{Environment.NewLine}[错误] {exception.Message}");
            StatusText = $"设备命令失败：{exception.Message}";
        }
        finally
        {
            if (ReferenceEquals(_shellCommandCancellation, cancellation))
            {
                _shellCommandCancellation = null;
            }
            cancellation.Dispose();
            ShellTargetSerial = null;
            IsShellCommandRunning = false;
            ExitBusy();
            await saveHistory;
        }
    }

    public void CancelDeviceShellCommand() => _shellCommandCancellation?.Cancel();

    private void SetShellOutput(string serial, string output)
    {
        _shellOutputs[serial] = output;
        if (SelectedDeviceSerial == serial)
            ShellOutput = output;
    }

    public void ClearShellOutput() => ShellOutput = EmptyShellOutput;

    public bool BrowseShellCommandHistory(bool older)
    {
        if (!HasShellCommandHistory) return false;
        var nextIndex = Math.Clamp(_shellHistoryIndex + (older ? 1 : -1), -1, ShellCommandHistory.Count - 1);
        if (nextIndex == _shellHistoryIndex) return nextIndex >= 0;

        if (_shellHistoryIndex == -1) _shellHistoryDraft = ShellCommand;
        _shellHistoryIndex = nextIndex;
        SetField(ref _shellCommand, nextIndex == -1 ? _shellHistoryDraft : ShellCommandHistory[nextIndex], nameof(ShellCommand));
        return true;
    }

    private static string[] HistoryFor(AppSettings settings, string? serial) =>
        serial is not null && settings.ShellHistoryByDevice?.GetValueOrDefault(serial) is { } commands
            ? NormalizeShellCommandHistory(commands) : [];

    private static AppSettings WithHistory(AppSettings settings, string serial, string[] commands)
    {
        var histories = new Dictionary<string, string[]>(settings.ShellHistoryByDevice ?? [], StringComparer.Ordinal);
        if (commands.Length == 0) histories.Remove(serial);
        else histories[serial] = commands;
        return settings with { ShellHistoryByDevice = histories };
    }

    public async Task ClearShellCommandHistoryAsync(bool allDevices = false)
    {
        var serial = SelectedDeviceSerial;
        if (_disposed || (allDevices ? !HasAnyShellHistory : serial is null || !HasShellCommandHistory)) return;
        AppSettings Clear(AppSettings settings) => allDevices
            ? settings with { ShellCommandHistory = [], ShellHistoryByDevice = null }
            : WithHistory(settings, serial!, []);
        var previous = _settings;
        _settings = Clear(_settings);
        var revision = ++_shellHistoryRevision;
        NotifyShellHistory();
        var saved = await UpdateSettingsSafelyAsync(Clear);
        if (_disposed || revision != _shellHistoryRevision) return;
        if (saved is null)
        {
            _settings = _settings with
            {
                ShellCommandHistory = previous.ShellCommandHistory,
                ShellHistoryByDevice = previous.ShellHistoryByDevice
            };
            NotifyShellHistory();
        }
        else StatusText = allDevices ? "已清除全部设备的命令历史" : $"已清除 {serial} 的命令历史";
    }

    private async Task RecordShellCommandAsync(string serial, string command)
    {
        AppSettings Add(AppSettings settings) => WithHistory(settings, serial,
            NormalizeShellCommandHistory(HistoryFor(settings, serial).Prepend(command)));
        _settings = Add(_settings);
        var revision = ++_shellHistoryRevision;
        if (SelectedDeviceSerial == serial) NotifyShellHistory();
        else OnPropertyChanged(nameof(HasAnyShellHistory));
        var saved = await UpdateSettingsSafelyAsync(Add);
        if (_disposed || saved is null || revision != _shellHistoryRevision) return;
        _settings = _settings with { ShellHistoryByDevice = saved.ShellHistoryByDevice };
        if (SelectedDeviceSerial == serial) NotifyShellHistory();
    }

    private void NotifyShellHistory()
    {
        OnPropertyChanged(nameof(HasAnyShellHistory));
        _shellHistoryIndex = -1;
        _shellHistoryDraft = string.Empty;
        OnPropertyChanged(nameof(ShellCommandHistory));
        OnPropertyChanged(nameof(HasShellCommandHistory));
    }

    private static string[] NormalizeShellCommandHistory(IEnumerable<string> commands) =>
        commands.Where(command => !string.IsNullOrWhiteSpace(command))
            .Select(command => command.Trim())
            .Distinct(StringComparer.Ordinal)
            .Take(MaximumShellHistoryEntries)
            .ToArray();

    public async Task ArrangeMirrorWindowsAsync(MirrorWindowLayout layout)
    {
        if (_disposed) return;
        try
        {
            var count = await _mirrorSessions.ArrangeWindowsAsync(layout, _lifetimeToken);
            StatusText = count == 0 ? "没有可排列的镜像窗口" : $"已排列 {count} 个镜像窗口";
        }
        catch (Exception exception)
        {
            StatusText = $"窗口排列失败：{exception.Message}";
        }
    }

    private async Task<AppSettings?> UpdateSettingsSafelyAsync(Func<AppSettings, AppSettings> update)
    {
        try
        {
            return await _settingsStore.UpdateAsync(update, _lifetimeToken);
        }
        catch (OperationCanceledException) when (_disposed) { }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            StatusText = $"设置暂时无法保存：{exception.Message}";
        }
        return null;
    }

    private async Task RememberEndpointsAsync(IEnumerable<string> endpoints)
    {
        if (_disposed) return;
        var additions = NormalizeConnectionEndpoints(endpoints);
        if (additions.Length == 0) return;
        AppSettings AddEndpoints(AppSettings settings) => WithRememberedEndpoints(settings, ConnectionHistory.Normalize(
            additions.Reverse().Concat(NormalizeRememberedSettings(settings).RememberedEndpoints)));

        _settings = AddEndpoints(_settings);
        var updated = _settings.RememberedEndpoints;
        ReplaceRememberedEndpoints(updated);
        var persisted = await UpdateSettingsSafelyAsync(AddEndpoints);
        if (!_disposed && persisted is not null && ReferenceEquals(_settings.RememberedEndpoints, updated)
            && !updated.SequenceEqual(persisted.RememberedEndpoints, StringComparer.OrdinalIgnoreCase))
        {
            _settings = WithRememberedEndpoints(_settings, persisted.RememberedEndpoints);
            ReplaceRememberedEndpoints(persisted.RememberedEndpoints);
        }
    }

    private static AppSettings NormalizeRememberedSettings(AppSettings settings) => WithRememberedEndpoints(settings,
        NormalizeConnectionEndpoints(settings.UpgradeConnectionHistory().RememberedEndpoints));

    private static AppSettings WithRememberedEndpoints(AppSettings settings, string[] endpoints) => settings with
    {
        SchemaVersion = AppSettings.CurrentSchemaVersion,
        LastEndpoint = endpoints.FirstOrDefault() ?? string.Empty,
        AutoReconnect = false,
        HasConnectedBefore = endpoints.Length > 0,
        RememberedEndpoints = endpoints
    };

    private void ReplaceRememberedEndpoints(IEnumerable<string> endpoints)
    {
        RememberedEndpoints.Clear();
        foreach (var endpoint in endpoints) RememberedEndpoints.Add(endpoint);
        OnPropertyChanged(nameof(HasRememberedEndpoints));
    }

    private static string[] NormalizeConnectionEndpoints(IEnumerable<string> endpoints)
    {
        var normalized = new List<string>();
        foreach (var endpoint in endpoints)
        {
            try
            {
                normalized.Add(AdbEndpoint.Normalize(endpoint));
            }
            catch (ArgumentException)
            {
                // Ignore invalid entries left by older settings files.
            }
        }
        return ConnectionHistory.Normalize(normalized);
    }

    private void EnterBusy()
    {
        if (Interlocked.Increment(ref _busyCount) == 1) IsBusy = true;
    }

    private void ExitBusy()
    {
        var remaining = Interlocked.Decrement(ref _busyCount);
        if (remaining <= 0)
        {
            Interlocked.Exchange(ref _busyCount, 0);
            IsBusy = false;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        CancelStatusDismissal();
        _mirrorSessions.SessionChanged -= OnSessionChanged;
        var refreshCancellation = Interlocked.Exchange(ref _refreshCancellation, null);
        refreshCancellation?.Cancel();
        _transferCancellation?.Cancel();
        _updateDownloadCancellation?.Cancel();
        _shellCommandCancellation?.Cancel();
        _performanceCancellation?.Cancel();
        _performanceTestCancellation?.Cancel();
        _refreshCoordinator.InvalidatePendingRefreshes();
        _lifetimeCancellation.Cancel();
        _lifetimeCancellation.Dispose();
    }

    private void OnSessionChanged(object? sender, MirrorSession session)
    {
        if (_disposed) return;
        if (session.State == MirrorSessionState.Failed)
            _sessionFailures[session.Id] = session.Error ?? "镜像或录屏异常退出";
        _uiContext.Post(_ =>
        {
            if (_disposed) return;
            var card = Devices.FirstOrDefault(device => device.Serial == session.DeviceSerial);
            var existing = Sessions.FirstOrDefault(item => item.DeviceSerial == session.DeviceSerial);
            var isActiveState = session.State is MirrorSessionState.Starting or MirrorSessionState.Running or MirrorSessionState.Stopping;
            var currentSession = _mirrorSessions.ActiveSessions.FirstOrDefault(item => item.DeviceSerial == session.DeviceSerial);
            if (isActiveState && (currentSession is null || currentSession.Id != session.Id || currentSession.State != session.State)) return;
            var isStaleTerminalEvent = !isActiveState
                && ((existing is not null && existing.Session.Id != session.Id)
                    || (currentSession is not null && currentSession.Id != session.Id));
            if (!isStaleTerminalEvent)
            {
                if (card is not null) card.IsMirroring = session.State == MirrorSessionState.Running;
                if (existing is not null) Sessions.Remove(existing);
                if (isActiveState) Sessions.Add(new MirrorSessionCardViewModel(session, card?.DisplayName));
                OnPropertyChanged(nameof(HasNoSessions));
                OnPropertyChanged(nameof(CanArrangeMirrorWindows));
                NotifySelectedMirrorState();
            }
            if (!string.IsNullOrWhiteSpace(session.RecordPath))
            {
                var recording = Recordings.FirstOrDefault(item => item.SessionId == session.Id);
                if (recording is null)
                {
                    recording = new RecordingItemViewModel(session);
                    Recordings.Insert(0, recording);
                }
                else
                {
                    recording.Update(session);
                }
                OnPropertyChanged(nameof(HasNoRecordings));
            }
            if (session.State == MirrorSessionState.Failed && !isStaleTerminalEvent)
            {
                StatusText = string.IsNullOrWhiteSpace(session.Error)
                    ? $"{session.DeviceSerial} 的镜像或录屏异常退出"
                    : $"镜像或录屏失败：{session.Error}";
            }
        }, null);
    }

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (_disposed || EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        if (_disposed) return;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        if (propertyName is nameof(CanUseSelectedDevice) or nameof(ShellCommand) or nameof(IsShellCommandRunning))
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CanRunShellCommand)));
    }
}

public sealed class DeviceCardViewModel(DeviceInfo device, bool isMirroring) : INotifyPropertyChanged
{
    private bool _isMirroring = isMirroring;
    public string Serial => device.Serial;
    public string DisplayName => device.DisplayName;
    public string Model => device.Model;
    internal bool Represents(DeviceInfo other) => device.Serial == other.Serial && device.Model == other.Model
        && device.Product == other.Product && device.State == other.State && device.ConnectionKind == other.ConnectionKind;
    public DeviceState State => device.State;
    public string StateLabel => device.State switch
    {
        DeviceState.Online => "在线",
        DeviceState.Offline => "离线",
        DeviceState.Unauthorized => "未授权",
        _ => device.State.ToString()
    };
    public bool IsWireless => device.ConnectionKind == ConnectionKind.TcpIp;
    public string ConnectionLabel => IsWireless ? "Wi-Fi" : "USB";
    public Brush StateIndicatorBrush => new SolidColorBrush(device.State switch
    {
        DeviceState.Online => ColorHelper.FromArgb(255, 48, 200, 117),
        DeviceState.Unauthorized => ColorHelper.FromArgb(255, 234, 163, 0),
        DeviceState.Error => ColorHelper.FromArgb(255, 232, 93, 93),
        _ => ColorHelper.FromArgb(255, 138, 138, 138)
    });
    public bool IsOnline => device.State == DeviceState.Online;
    public bool CanDisconnect => device.ConnectionKind == ConnectionKind.TcpIp;
    public string MirrorButtonText => IsMirroring ? "运行中" : "打开镜像";

    public bool IsMirroring
    {
        get => _isMirroring;
        set
        {
            if (_isMirroring == value) return;
            _isMirroring = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsMirroring)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(MirrorButtonText)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

public sealed record MirrorSessionCardViewModel(MirrorSession Session, string? DisplayName = null)
{
    public string DeviceSerial => Session.DeviceSerial;
    public string DeviceDisplayName => string.IsNullOrWhiteSpace(DisplayName) ? DeviceSerial : DisplayName;
    public string StateLabel => Session.State switch
    {
        MirrorSessionState.Starting => "正在启动",
        MirrorSessionState.Running => "运行中",
        MirrorSessionState.Stopping => "正在停止",
        _ => Session.State.ToString()
    };
    public string StartedAtLabel => Session.StartedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
    public string PerformanceLabel => $"{Session.ProfileName} · {Session.VideoCodec.ToUpperInvariant()} · {Session.MaxSize}px · {Session.MaxFps} FPS · {Session.VideoBitRateMbps} Mbps";
    public string RecordingLabel => string.IsNullOrWhiteSpace(Session.RecordPath) ? "未录制" : $"录制：{System.IO.Path.GetFileName(Session.RecordPath)}";
    public bool IsRecording => !string.IsNullOrWhiteSpace(Session.RecordPath);
    public string RecordingButtonText => IsRecording ? "停止录制" : "开始录制";
}

public sealed record DiagnosticItemViewModel(DiagnosticItem Item)
{
    public string Title => Item.Title;
    public string Detail => Item.Detail;
    public bool NeedsAttention => Item.Severity != DiagnosticSeverity.Success;
    public string StateLabel => Item.Severity switch
    {
        DiagnosticSeverity.Success => "正常",
        DiagnosticSeverity.Warning => "警告",
        DiagnosticSeverity.Error => "错误",
        _ => "未知"
    };
    public string Glyph => Item.Severity switch
    {
        DiagnosticSeverity.Success => "\uE930",
        DiagnosticSeverity.Warning => "\uE7BA",
        DiagnosticSeverity.Error => "\uEA39",
        _ => "\uE946"
    };
    public Brush SeverityBrush => new SolidColorBrush(Item.Severity switch
    {
        DiagnosticSeverity.Success => ColorHelper.FromArgb(255, 48, 200, 117),
        DiagnosticSeverity.Warning => ColorHelper.FromArgb(255, 234, 163, 0),
        DiagnosticSeverity.Error => ColorHelper.FromArgb(255, 232, 93, 93),
        _ => ColorHelper.FromArgb(255, 138, 138, 138)
    });
}

public sealed record InstalledAppViewModel(InstalledApp App)
{
    public string PackageName => App.PackageName;
    public string DisplayName => App.Label ?? App.PackageName;
    public bool HasDisplayName => !string.Equals(DisplayName, PackageName, StringComparison.Ordinal);
    public bool IsSystemApp => App.IsSystemApp;
}

public sealed class RecordingItemViewModel : INotifyPropertyChanged
{
    private string _status;
    private string _sizeLabel = "—";
    public RecordingItemViewModel(MirrorSession session)
    {
        SessionId = session.Id;
        DeviceSerial = session.DeviceSerial;
        Path = session.RecordPath ?? string.Empty;
        StartedAt = session.StartedAt;
        _status = StateLabel(session.State);
        Update(session);
    }
    public string SessionId { get; }
    public string DeviceSerial { get; }
    public string Path { get; }
    public DateTimeOffset StartedAt { get; }
    public string FileName => System.IO.Path.GetFileName(Path);
    public DateTimeOffset? EndedAt { get; private set; }
    public string StartedAtLabel => StartedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
    public string SizeLabel { get => _sizeLabel; private set { if (_sizeLabel == value) return; _sizeLabel = value; PropertyChanged?.Invoke(this, new(nameof(SizeLabel))); } }
    public string Status { get => _status; private set { if (_status == value) return; _status = value; PropertyChanged?.Invoke(this, new(nameof(Status))); } }
    public void Update(MirrorSession session)
    {
        if (session.State is MirrorSessionState.Exited or MirrorSessionState.Failed) EndedAt ??= DateTimeOffset.Now;
        Status = StateLabel(session.State);
        if (session.State == MirrorSessionState.Failed && !string.IsNullOrWhiteSpace(session.Error))
        {
            Status = $"失败：{session.Error}";
        }
        if (session.State == MirrorSessionState.Exited)
        {
            try
            {
                if (!File.Exists(Path))
                {
                    Status = "文件未生成";
                    return;
                }
                var bytes = new FileInfo(Path).Length;
                SizeLabel = bytes < 1024 * 1024 ? $"{bytes / 1024d:F1} KB" : $"{bytes / 1024d / 1024d:F1} MB";
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                SizeLabel = "暂不可用";
            }
        }
    }
    private static string StateLabel(MirrorSessionState state) => state switch
    {
        MirrorSessionState.Running => "录制中",
        MirrorSessionState.Stopping => "正在结束",
        MirrorSessionState.Exited => "已完成",
        MirrorSessionState.Failed => "失败",
        _ => "准备中"
    };
    public event PropertyChangedEventHandler? PropertyChanged;
}

public sealed class TransferItemViewModel : INotifyPropertyChanged
{
    private string _status = "等待中";
    private bool _isComplete;
    public TransferItemViewModel(string path)
    {
        Path = path;
        FileName = System.IO.Path.GetFileName(path);
        SizeBytes = new FileInfo(path).Length;
    }
    public string Path { get; }
    internal string? TargetSerial { get; set; }
    public string FileName { get; }
    public long SizeBytes { get; }
    public string SizeLabel => FormatSize(SizeBytes);
    public bool IsActive => TargetSerial is not null && Status is "等待中" or "传输中";
    public bool CanRemove => !IsComplete && Status != "传输中";
    public DateTimeOffset? EndedAt { get; private set; }
    internal static string FormatSize(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024d:F1} KB",
        < 1024L * 1024 * 1024 => $"{bytes / 1024d / 1024d:F1} MB",
        _ => $"{bytes / 1024d / 1024d / 1024d:F1} GB"
    };
    public string Status
    {
        get => _status;
        set
        {
            if (_status == value) return;
            _status = value;
            EndedAt = value is "等待中" or "传输中" ? null : DateTimeOffset.Now;
            PropertyChanged?.Invoke(this, new(nameof(CanRemove)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Status)));
        }
    }
    public bool IsComplete
    {
        get => _isComplete;
        set => _isComplete = value;
    }
    public event PropertyChangedEventHandler? PropertyChanged;
}

public sealed record DeviceDownloadTask(string Serial, string RemotePath, string Status, bool Active, string? Destination = null, DateTimeOffset? EndedAt = null, string? DirectoryPath = null, string? Error = null);
