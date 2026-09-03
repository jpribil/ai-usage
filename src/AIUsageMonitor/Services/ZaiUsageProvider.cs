using System.Net;
using System.Text.Json;
using AIUsageMonitor.Core;
using AIUsageMonitor.Infrastructure;

namespace AIUsageMonitor.Services;

internal sealed class ZaiUsageProvider(HttpClient httpClient, DiagnosticLog diagnosticLog)
{
    private const string QuotaEndpoint = "https://api.z.ai/api/monitor/usage/quota/limit";

    internal async Task<ServicePollResult> GetAsync(string? apiKey, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return ServicePollResult.Failure(PollError.NotConfigured);
        }

        var result = await GetWithAuthorizationAsync(apiKey, bearer: false, cancellationToken);
        return result.Error == PollError.AuthRequired
            ? await GetWithAuthorizationAsync(apiKey, bearer: true, cancellationToken)
            : result;
    }

    private async Task<ServicePollResult> GetWithAuthorizationAsync(string apiKey, bool bearer, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, QuotaEndpoint);
        request.Headers.TryAddWithoutValidation("Authorization", bearer ? $"Bearer {apiKey}" : apiKey);
        request.Headers.TryAddWithoutValidation("Accept-Language", "en-US,en");
        try
        {
            using var response = await httpClient.SendAsync(request, cancellationToken);
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                return ServicePollResult.Failure(PollError.AuthRequired);
            }
            if (!response.IsSuccessStatusCode)
            {
                diagnosticLog.Write($"Z.ai usage request returned HTTP {(int)response.StatusCode}.");
                return ServicePollResult.Failure(PollError.RequestFailed);
            }

            var data = Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            return data is null ? ServicePollResult.Failure(PollError.RequestFailed) : ServicePollResult.Success(data);
        }
        catch (HttpRequestException exception)
        {
            diagnosticLog.Write($"Z.ai usage request failed: {exception.Message}");
            return ServicePollResult.Failure(PollError.RequestFailed);
        }
        catch (JsonException exception)
        {
            diagnosticLog.Write($"Z.ai usage response was invalid: {exception.Message}");
            return ServicePollResult.Failure(PollError.RequestFailed);
        }
    }

    internal static UsageData? Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (!root.TryGetProperty("success", out var success) || success.ValueKind != JsonValueKind.True ||
            !root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object ||
            !data.TryGetProperty("limits", out var limits) || limits.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var session = UsageSection.Unavailable;
        var weekly = UsageSection.Unavailable;
        foreach (var limit in limits.EnumerateArray())
        {
            if (!limit.TryGetProperty("type", out var type) ||
                type.GetString() is not ("TOKENS_LIMIT" or "CREDIT_LIMIT") ||
                !limit.TryGetProperty("unit", out var unit) || !unit.TryGetInt32(out var unitValue))
            {
                continue;
            }

            var section = ParseSection(limit);
            if (unitValue == 3) session = section;
            else if (unitValue == 6) weekly = section;
        }

        return session.Available || weekly.Available ? new UsageData(session, weekly) : null;
    }

    private static UsageSection ParseSection(JsonElement limit)
    {
        if (!limit.TryGetProperty("percentage", out var percentage) || !percentage.TryGetDouble(out var usedPercentage))
        {
            return UsageSection.Unavailable;
        }

        DateTimeOffset? resetsAt = null;
        if (limit.TryGetProperty("nextResetTime", out var reset) && reset.ValueKind == JsonValueKind.Number && reset.TryGetInt64(out var milliseconds))
        {
            resetsAt = DateTimeOffset.FromUnixTimeMilliseconds(milliseconds);
        }
        return new UsageSection(Math.Clamp(usedPercentage, 0, 100), resetsAt, true);
    }
}
