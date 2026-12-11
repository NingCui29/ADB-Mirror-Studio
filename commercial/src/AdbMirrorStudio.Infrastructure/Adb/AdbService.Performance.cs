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
            printf 'FOREGROUND=%s\n' "$activity"
            printf 'SF_PID=%s\n' "$(pidof surfaceflinger 2>/dev/null)"
            dumpsys -t 2 SurfaceFlinger | awk '
              /^[[:space:]]*\+ DisplayDevice\{/ { print; next }
              /[[:space:]]flips=/ { for (i=1; i<=NF; i++) if ($i ~ /^flips=/) print $i }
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
        ulong? primaryId = null;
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
            else if (line.StartsWith("SF_PID=", StringComparison.Ordinal))
            {
                pid = int.TryParse(line.AsSpan(7), NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : null;
            }
            else if (line.StartsWith("+ DisplayDevice{", StringComparison.Ordinal))
            {
                // A mirror can have its own flips counter. Require the primary flag on this display.
                var fields = line["+ DisplayDevice{".Length..].TrimEnd('}').Split(',', 4, StringSplitOptions.TrimEntries);
                primaryId = fields is [_, not "virtual", "primary", ..]
                    && ulong.TryParse(fields[0], NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : null;
            }
            else if (primaryId is not null && line.StartsWith("flips=", StringComparison.Ordinal)
                && long.TryParse(line.AsSpan(6), NumberStyles.None, CultureInfo.InvariantCulture, out var total))
            {
                return new(package, activity, pid, primaryId, total);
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
