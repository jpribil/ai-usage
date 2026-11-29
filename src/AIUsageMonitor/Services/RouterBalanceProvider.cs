using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using AIUsageMonitor.Infrastructure;

namespace AIUsageMonitor.Services;

internal sealed record RouterBalance(decimal? Usd, bool Failed = false);
internal sealed record RouterBalances(RouterBalance OpenRouter, RouterBalance NanoGpt, RouterBalance Venice)
{
    internal bool HasSuccess => OpenRouter.Usd.HasValue || NanoGpt.Usd.HasValue || Venice.Usd.HasValue;
}

internal sealed class RouterBalanceProvider(HttpClient httpClient, DiagnosticLog diagnosticLog)
{
    internal async Task<RouterBalances> GetAsync(string? openRouterKey, string? nanoGptKey, string? veniceKey, CancellationToken cancellationToken)
    {
        var openTask = GetBalanceAsync("OpenRouter", openRouterKey, HttpMethod.Get, "https://openrouter.ai/api/v1/credits",
            ParseOpenRouterUsd, cancellationToken);
        var nanoTask = GetBalanceAsync("nano-gpt.com", nanoGptKey, HttpMethod.Post, "https://nano-gpt.com/api/check-balance",
            ParseNanoGptUsd, cancellationToken, keyHeader: "x-api-key");
        var veniceTask = GetBalanceAsync("Venice.ai", veniceKey, HttpMethod.Get, "https://api.venice.ai/api/v1/api_keys/rate_limits",
            root => root.GetProperty("data").GetProperty("balances").GetProperty("USD").GetDecimal(), cancellationToken);
        await Task.WhenAll(openTask, nanoTask, veniceTask);
        return new RouterBalances(await openTask, await nanoTask, await veniceTask);
    }

    private async Task<RouterBalance> GetBalanceAsync(string name, string? key, HttpMethod method, string url,
        Func<JsonElement, decimal> parseUsd, CancellationToken cancellationToken, string? keyHeader = null)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return new RouterBalance(null);
        }

        try
        {
            using var request = new HttpRequestMessage(method, url);
            if (keyHeader is null)
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            }
            else
            {
                request.Headers.Add(keyHeader, key);
            }

            using var response = await httpClient.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                diagnosticLog.Write($"{name} balance request returned HTTP {(int)response.StatusCode}.");
                return new RouterBalance(null, Failed: true);
            }

            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            return new RouterBalance(parseUsd(document.RootElement));
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            diagnosticLog.Write($"{name} balance request timed out.");
            return new RouterBalance(null, Failed: true);
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException or KeyNotFoundException
            or InvalidOperationException or FormatException or OverflowException)
        {
            diagnosticLog.Write($"{name} balance request failed ({exception.GetType().Name}).");
            return new RouterBalance(null, Failed: true);
        }
    }

    private static decimal ParseOpenRouterUsd(JsonElement root)
    {
        var data = root.GetProperty("data");
        return data.GetProperty("total_credits").GetDecimal() - data.GetProperty("total_usage").GetDecimal();
    }

    private static decimal ParseNanoGptUsd(JsonElement root)
    {
        var value = root.GetProperty("usd_balance");
        return value.ValueKind == JsonValueKind.Number
            ? value.GetDecimal()
            : decimal.Parse(value.GetString() ?? string.Empty, CultureInfo.InvariantCulture);
    }
}
