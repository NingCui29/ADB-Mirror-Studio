namespace AdbMirrorStudio.Domain.Settings;

public sealed record AppSettings(
    int SchemaVersion,
    string Theme,
    string Language,
    string LastEndpoint,
    bool AutoRefresh,
    string MirrorProfileId = "balanced",
    bool FirstRunCompleted = false,
    bool AutoReconnect = false,
    bool HasConnectedBefore = false,
    int GlassTransparency = 50)
{
    public string Theme { get; init; } = string.IsNullOrWhiteSpace(Theme) ? "GlassSystem" : Theme;

    public const int CurrentSchemaVersion = 2;

    private string[] _shellCommandHistory = [];

    public string[] RememberedEndpoints { get; init; } = [];
    // Older releases did not record a target. Never guess which device owns those commands.
    public Dictionary<string, string[]>? ShellHistoryByDevice { get; init; }
    public Dictionary<string, Dictionary<string, int>>? ShellPresetUsageByDevice { get; init; }
    public string[] ShellCommandHistory
    {
        get => _shellCommandHistory;
        init => _shellCommandHistory = value ?? [];
    }
    public bool PerformanceMonitoringEnabled { get; init; }
    public bool FollowGlassSystem { get; init; }
    public bool PreferDarkGlass { get; init; }
    public bool ReduceGlassTransparency { get; init; }
    public bool MirrorAudioEnabled { get; init; } = true;
    public string[] MirrorUhidDeviceSerials { get; init; } = [];

    public AppSettings UpgradeConnectionHistory()
    {
        var history = ConnectionHistory.Normalize(RememberedEndpoints);
        if (HasConnectedBefore && !string.IsNullOrWhiteSpace(LastEndpoint))
        {
            history = ConnectionHistory.Add(history, LastEndpoint);
        }

        return this with
        {
            SchemaVersion = CurrentSchemaVersion,
            LastEndpoint = history.FirstOrDefault() ?? string.Empty,
            AutoReconnect = false,
            HasConnectedBefore = history.Length > 0,
            RememberedEndpoints = history
        };
    }

    public static AppSettings Default { get; } = new(
        CurrentSchemaVersion,
        "GlassSystem",
        "zh-CN",
        string.Empty,
        true);
}
