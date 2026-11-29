using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using AIUsageMonitor.Core;
using AIUsageMonitor.Infrastructure;

namespace AIUsageMonitor.Services;

internal sealed class AntigravityUsageProvider(DiagnosticLog diagnosticLog) : IUsageProvider
{
    internal bool IsInstalled => FindExecutable() is not null;

    public async Task<ServicePollResult> PollAsync(CancellationToken cancellationToken)
    {
        var executable = FindExecutable();
        if (executable is null)
        {
            return ServicePollResult.Failure(PollError.ToolMissing);
        }

        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = Path.GetTempPath()
        };
        start.ArgumentList.Add("-p");
        start.ArgumentList.Add("/usage");
        start.ArgumentList.Add("--output-format");
        start.ArgumentList.Add("json");

        using var process = new Process { StartInfo = start };
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            process.Start();
            process.StandardInput.Close();
            var stdout = process.StandardOutput.ReadToEndAsync(deadline.Token);
            var stderr = process.StandardError.ReadToEndAsync(deadline.Token);
            await Task.WhenAll(stdout, stderr, process.WaitForExitAsync(deadline.Token))
                .WaitAsync(deadline.Token).ConfigureAwait(false);

            var json = await stdout.ConfigureAwait(false);
            if (process.ExitCode == 0 && Parse(json) is { } usage)
            {
                return ServicePollResult.Success(usage);
            }

            if (RequiresSignIn(await stderr.ConfigureAwait(false)) || RequiresSignIn(json))
            {
                return ServicePollResult.Failure(PollError.AuthRequired);
            }

            diagnosticLog.Write($"Antigravity CLI returned no Gemini quota data (exit code {process.ExitCode}).");
        }
        catch (OperationCanceledException)
        {
            try
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
            }
            catch (Exception exception) when (exception is InvalidOperationException or Win32Exception)
            {
                // The CLI may have exited before the cancellation was handled.
            }

            cancellationToken.ThrowIfCancellationRequested();
            diagnosticLog.Write("Antigravity quota request timed out.");
        }
        catch (Exception exception) when (exception is Win32Exception or IOException or InvalidOperationException)
        {
            diagnosticLog.Write($"Antigravity quota request failed ({exception.GetType().Name}).");
        }

        return ServicePollResult.Failure(PollError.RequestFailed);
    }

    internal static UsageData? Parse(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            if (!TryGetProperty(document.RootElement, "command", out var command) ||
                !TryGetProperty(command, "data", out var data) ||
                !TryGetProperty(data, "groups", out var groups) || groups.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var session = UsageSection.Unavailable;
            var weekly = UsageSection.Unavailable;
            foreach (var group in groups.EnumerateArray())
            {
                if (!TryGetProperty(group, "buckets", out var buckets) || buckets.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                foreach (var bucket in buckets.EnumerateArray())
                {
                    if (!TryGetProperty(bucket, "id", out var id) || id.ValueKind != JsonValueKind.String)
                    {
                        continue;
                    }

                    switch (id.GetString())
                    {
                        case "gemini-5h":
                            session = ParseBucket(bucket);
                            break;
                        case "gemini-weekly":
                            weekly = ParseBucket(bucket);
                            break;
                    }
                }
            }

            return session.Available || weekly.Available ? new UsageData(session, weekly) : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static UsageSection ParseBucket(JsonElement bucket)
    {
        if ((bucket.TryGetProperty("disabled", out var disabled) && disabled.ValueKind == JsonValueKind.True) ||
            !bucket.TryGetProperty("remaining_fraction", out var fraction) || fraction.ValueKind != JsonValueKind.Number ||
            !fraction.TryGetDouble(out var remaining) || !double.IsFinite(remaining) || remaining < 0 || remaining > 1)
        {
            return UsageSection.Unavailable;
        }

        DateTimeOffset? resetAt = bucket.TryGetProperty("reset_time", out var reset) &&
            reset.ValueKind == JsonValueKind.String && reset.TryGetDateTimeOffset(out var timestamp)
            ? timestamp : null;
        return new UsageSection((1 - remaining) * 100, resetAt, true);
    }

    private static bool TryGetProperty(JsonElement element, string name, out JsonElement value)
    {
        value = default;
        return element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out value);
    }

    private static bool RequiresSignIn(string text) =>
        text.Contains("authentication required", StringComparison.OrdinalIgnoreCase) ||
        text.Contains("not authenticated", StringComparison.OrdinalIgnoreCase) ||
        text.Contains("not logged in", StringComparison.OrdinalIgnoreCase);

    private static string? FindExecutable()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var directories = new[]
        {
            Path.Combine(localAppData, "agy", "bin"),
            Path.Combine(programFiles, "Google", "antigravity-cli")
        };
        var searchPath = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var entry in directories.Concat(searchPath.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)))
        {
            var directory = entry.Trim().Trim('"');
            if (!Path.IsPathFullyQualified(directory)) continue;
            var path = Path.Combine(directory, "agy.exe");
            if (File.Exists(path)) return path;
        }

        return null;
    }
}
