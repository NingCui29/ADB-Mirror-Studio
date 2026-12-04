using System.Globalization;
using AdbMirrorStudio.Application.Devices;

namespace AdbMirrorStudio.Infrastructure.Adb;

public sealed partial class AdbService
{
    public async Task<PerformanceFrameCounter> GetPerformanceFrameCounterAsync(string serial, CancellationToken cancellationToken = default)
    {
        ValidateSerial(serial);
        const string command = """
            activity=$(dumpsys -t 2 activity activities | awk '
              $1 ~ /^(topResumedActivity|mResumedActivity|ResumedActivity)[:=]/ {
                for (i=2; i<=NF; i++) if ($i ~ /^[A-Za-z0-9_.]+\/[A-Za-z0-9_.$]+$/) {
                  if ($1 ~ /^topResumedActivity/) { if (top == "") top=$i }
                  else if (fallback == "") fallback=$i
                  break
                }
              }
              END { print (top == "" ? fallback : top) }')
            [ -n "$activity" ] || exit 0
            package=${activity%%/*}
            case "$package" in ''|*[!A-Za-z0-9_.]*) exit 0 ;; esac
            printf 'FOREGROUND=%s\n' "$activity"
            dumpsys -t 2 gfxinfo "$package" framestats | awk '
              /^[[:space:]]*(\*\* Graphics info for pid |Window:|Stats since:|Total frames rendered:)/ { print }
              /DUMP TIMEOUT/ { print "FPS_DUMP_TIMEOUT" }'
            """;
        var result = await ExecuteAsync(["-s", serial.Trim(), "shell", command], TimeSpan.FromSeconds(5), cancellationToken).ConfigureAwait(false);
        if (result.StandardOutput.Contains("FPS_DUMP_TIMEOUT", StringComparison.Ordinal)
            || result.StandardError.Contains("DUMP TIMEOUT", StringComparison.OrdinalIgnoreCase))
        {
            throw new Application.Adb.AdbCommandException("FPS 采样超时。", timedOut: true);
        }
        return ParsePerformanceFrameCounter(result.StandardOutput);
    }

    internal static PerformanceFrameCounter ParsePerformanceFrameCounter(string output)
    {
        string? package = null, activity = null;
        int? pid = null;
        long? start = null;
        var matchingWindow = false;
        foreach (var line in output.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            if (line.StartsWith("FOREGROUND=", StringComparison.Ordinal))
            {
                var component = line[11..];
                var slash = component.IndexOf('/');
                if (slash > 0 && slash < component.Length - 1)
                {
                    package = component[..slash];
                    activity = ExpandActivity(component);
                }
            }
            else if (line.StartsWith("** Graphics info for pid ", StringComparison.Ordinal))
            {
                matchingWindow = false;
                pid = int.TryParse(line[25..].Split(' ', 2)[0], NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : null;
            }
            else if (line.StartsWith("Window:", StringComparison.Ordinal))
            {
                matchingWindow = activity is not null && ExpandActivity(line[7..].Trim()) == activity;
                start = null;
            }
            else if (matchingWindow && line.StartsWith("Stats since:", StringComparison.Ordinal))
            {
                var value = line[12..].Trim();
                start = value.EndsWith("ns", StringComparison.Ordinal)
                    && long.TryParse(value.AsSpan(0, value.Length - 2), NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) && parsed > 0
                    ? parsed : null;
            }
            else if (matchingWindow && pid is not null && start is not null && line.StartsWith("Total frames rendered:", StringComparison.Ordinal)
                && long.TryParse(line[22..].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var total))
            {
                return new(package, activity, pid, start, total);
            }
        }
        return new(package, activity, null, null, null);

        static string ExpandActivity(string component)
        {
            var slash = component.IndexOf("/.", StringComparison.Ordinal);
            return slash > 0 ? component[..(slash + 1)] + component[..slash] + component[(slash + 1)..] : component;
        }
    }

    public async Task<PerformancePlatform?> GetPerformancePlatformAsync(string serial, CancellationToken cancellationToken = default)
    {
        ValidateSerial(serial);
        var result = await ExecuteAsync(["-s", serial.Trim(), "shell", "getprop ro.build.version.release; getprop ro.build.version.sdk"],
            TimeSpan.FromSeconds(3), cancellationToken).ConfigureAwait(false);
        var lines = result.StandardOutput.Split('\n', StringSplitOptions.TrimEntries);
        return new(EmptyFallback(lines[0]), EmptyFallback(lines.ElementAtOrDefault(1) ?? string.Empty));
    }

    public async Task<string?> GetPerformanceAppVersionAsync(string serial, string package, CancellationToken cancellationToken = default)
    {
        ValidateSerial(serial);
        ValidatePackageName(package);
        var command = $"dumpsys -t 2 package {QuoteRemoteShellArgument(package.Trim())} | awk '/^[[:space:]]*versionName=/ && !found {{ sub(/^[[:space:]]*versionName=/, \"\"); print; found=1 }}'";
        var result = await ExecuteAsync(["-s", serial.Trim(), "shell", command], TimeSpan.FromSeconds(3), cancellationToken).ConfigureAwait(false);
        var version = result.StandardOutput.Trim();
        return version is "" or "null" ? null : version;
    }
}
