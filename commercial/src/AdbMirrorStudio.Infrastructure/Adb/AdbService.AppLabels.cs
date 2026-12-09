using System.ComponentModel;
using System.Text;
using AdbMirrorStudio.Application.Adb;

namespace AdbMirrorStudio.Infrastructure.Adb;

public sealed partial class AdbService
{
    private async Task<Dictionary<string, string>> ReadAppLabelsAsync(
        string serial, bool includeSystemApps, CancellationToken cancellationToken)
    {
        var labels = new Dictionary<string, string>(StringComparer.Ordinal);
        var tools = Path.GetDirectoryName(adbPath) ?? string.Empty;
        var scrcpy = Path.Combine(tools, "scrcpy-server");
        var helper = Path.Combine(tools, "app-labels.jar");
        if (!File.Exists(scrcpy) || !File.Exists(helper)) return labels;

        var remote = $"/data/local/tmp/mirror-studio-app-labels-{Guid.NewGuid():N}";
        var remoteHelper = remote + ".jar";
        var remoteScrcpy = remote + "-scrcpy.jar";
        try
        {
            await ExecuteAsync(["-s", serial, "push", helper, remoteHelper], TimeSpan.FromSeconds(10), cancellationToken);
            await ExecuteAsync(["-s", serial, "push", scrcpy, remoteScrcpy], TimeSpan.FromSeconds(10), cancellationToken);
            var result = await ExecuteAsync(
                ["-s", serial, "shell", $"CLASSPATH={remoteHelper}:{remoteScrcpy}", "app_process", "/",
                    "studio.adb.labels.AppLabels", includeSystemApps ? "all" : "user"],
                TimeSpan.FromSeconds(15), cancellationToken);
            foreach (string line in result.StandardOutput.Split('\n'))
            {
                if (!line.StartsWith("label\t", StringComparison.Ordinal)) continue;
                string[] fields = line.TrimEnd('\r').Split('\t', 3);
                if (fields.Length != 3 || fields[1].Length == 0) continue;
                try
                {
                    string decoded = Encoding.UTF8.GetString(Convert.FromBase64String(fields[2]));
                    string label = string.Join(" ", decoded.Split(['\r', '\n', '\t'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
                    if (label.Length > 0) labels[fields[1]] = label;
                }
                catch (FormatException) { }
            }
        }
        catch (Exception error) when (error is AdbCommandException or IOException or Win32Exception)
        {
            // The package list and Android's system classification remain available without labels.
        }
        finally
        {
            try
            {
                await ExecuteAsync(["-s", serial, "shell", "rm", "-f", remoteHelper, remoteScrcpy],
                    TimeSpan.FromSeconds(4), CancellationToken.None);
            }
            catch (Exception error) when (error is AdbCommandException or IOException or Win32Exception) { }
        }
        return labels;
    }
}
