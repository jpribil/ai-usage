using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AIUsageMonitor.Core;
using AIUsageMonitor.Infrastructure;

namespace AIUsageMonitor.Services;

/// <summary>
/// Reads Alibaba Cloud Model Studio Token Plan (Personal) quota through the official Model Studio CLI
/// (`bl usage token-plan --output json`). The CLI authenticates with the user's console OAuth session
/// (`bl auth login --oauth`), never with the plan's sk-sp- model key.
/// </summary>
internal sealed partial class AlibabaTokenPlanProvider(DiagnosticLog diagnosticLog) : IUsageProvider
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    public async Task<ServicePollResult> PollAsync(CancellationToken cancellationToken)
    {
        if (FindCli() is not { } cli)
        {
            return ServicePollResult.Failure(PollError.NotConfigured);
        }

        try
        {
            var (exitCode, output, error) = await RunAsync(cli.FileName, [.. cli.Arguments, "usage", "token-plan", "--output", "json", "--quiet"], cancellationToken);
            if (Parse(output) is { } usage)
            {
                return ServicePollResult.Success(usage);
            }

            if (RequiresSignIn(output) || RequiresSignIn(error))
            {
                return ServicePollResult.Failure(PollError.AuthRequired);
            }

            diagnosticLog.Write($"Alibaba Token Plan CLI returned no quota data (exit code {exitCode}): {Truncate(error.Length > 0 ? error : output)}");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            diagnosticLog.Write("Alibaba Token Plan quota request timed out.");
        }
        catch (Exception exception) when (exception is Win32Exception or IOException or InvalidOperationException)
        {
            diagnosticLog.Write($"Alibaba Token Plan quota request failed ({exception.GetType().Name}).");
        }

        return ServicePollResult.Failure(PollError.RequestFailed);
    }

    /// <summary>
    /// The CLI reports each quota window as per{N}{Hour|Day|Week|Month}Percentage (fraction 0–1) and
    /// per{N}{unit}ResetTime (Unix milliseconds). Today Token Plan has only the monthly window.
    /// </summary>
    internal static UsageData? Parse(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            if (FindQuotaObject(document.RootElement) is not { } quota)
            {
                return null;
            }

            UsageSection? monthly = null;
            var longestHours = 0;
            foreach (var property in quota.EnumerateObject())
            {
                var match = QuotaKey().Match(property.Name);
                if (!match.Success || match.Groups[3].Value != "Percentage" || !property.Value.TryGetDouble(out var fraction) ||
                    !double.IsFinite(fraction) || fraction < 0)
                {
                    continue;
                }

                var hours = int.Parse(match.Groups[1].Value) * match.Groups[2].Value switch
                {
                    "Hour" => 1, "Day" => 24, "Week" => 168, _ => 720
                };
                if (hours <= longestHours)
                {
                    continue;
                }

                DateTimeOffset? resetAt = quota.TryGetProperty($"per{match.Groups[1].Value}{match.Groups[2].Value}ResetTime", out var reset) &&
                    reset.TryGetInt64(out var milliseconds) && milliseconds > 0
                    ? DateTimeOffset.FromUnixTimeMilliseconds(milliseconds) : null;
                monthly = new UsageSection(Math.Min(fraction, 1) * 100, resetAt, true);
                longestHours = hours;
            }

            return monthly is null ? null : new UsageData(UsageSection.Unavailable, monthly);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static JsonElement? FindQuotaObject(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            if (element.EnumerateObject().Any(property => QuotaKey().IsMatch(property.Name)))
            {
                return element;
            }
            foreach (var property in element.EnumerateObject())
            {
                if (FindQuotaObject(property.Value) is { } found) return found;
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
            {
                if (FindQuotaObject(item) is { } found) return found;
            }
        }
        return null;
    }

    private static bool RequiresSignIn(string text) =>
        text.Contains("auth login", StringComparison.OrdinalIgnoreCase) ||
        text.Contains("not logged in", StringComparison.OrdinalIgnoreCase) ||
        text.Contains("not authenticated", StringComparison.OrdinalIgnoreCase) ||
        text.Contains("login required", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Prefers a standalone bl.exe on PATH; otherwise runs the npm package's entry script with node.exe
    /// directly, so no cmd.exe shim (and no console) is involved.
    /// </summary>
    internal static (string FileName, string[] Arguments)? FindCli()
    {
        var path = (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(entry => entry.Trim().Trim('"'))
            .Where(Path.IsPathFullyQualified)
            .ToList();
        if (path.Select(directory => Path.Combine(directory, "bl.exe")).FirstOrDefault(File.Exists) is { } binary)
        {
            return (binary, []);
        }

        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var script = Path.Combine(appData, "npm", "node_modules", "bailian-cli", "dist", "bailian.mjs");
        if (!File.Exists(script))
        {
            return null;
        }

        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var node = path.Append(Path.Combine(programFiles, "nodejs"))
            .Select(directory => Path.Combine(directory, "node.exe"))
            .FirstOrDefault(File.Exists);
        return node is null ? null : (node, [script]);
    }

    internal static bool IsInstalled => FindCli() is not null;

    private static async Task<(int ExitCode, string Output, string Error)> RunAsync(string fileName, IReadOnlyList<string> arguments,
        CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(fileName)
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
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }
        start.Environment["NO_COLOR"] = "1";
        // Background polls should not report CLI usage telemetry to Alibaba.
        start.Environment["DO_NOT_TRACK"] = "1";
        // The CLI checks its OAuth session ACLs with Windows PowerShell 5.1; a PSModulePath inherited from
        // PowerShell 7 (e.g. when the widget was started from pwsh) makes Get-Acl fail to load.
        start.Environment.Remove("PSModulePath");

        using var process = Process.Start(start) ?? throw new InvalidOperationException("Unable to start the Model Studio CLI.");
        process.StandardInput.Close();
        var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var error = process.StandardError.ReadToEndAsync(cancellationToken);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(Timeout);
        try
        {
            await process.WaitForExitAsync(deadline.Token);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            throw;
        }
        return (process.ExitCode, await output, await error);
    }

    private static string Truncate(string text)
    {
        var line = text.ReplaceLineEndings(" ").Trim();
        return line.Length <= 300 ? line : line[..300] + "…";
    }

    [GeneratedRegex(@"^per(\d+)(Hour|Day|Week|Month)(Percentage|ResetTime)$")]
    private static partial Regex QuotaKey();
}
