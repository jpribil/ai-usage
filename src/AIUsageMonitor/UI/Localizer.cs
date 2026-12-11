using System.Globalization;
using AIUsageMonitor.Core;

namespace AIUsageMonitor.UI;

internal static class Localizer
{
    internal static bool IsCzech(AppSettings settings) => settings.Language switch
    {
        "cs" => true,
        "en" => false,
        _ => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("cs", StringComparison.OrdinalIgnoreCase)
    };

    internal static string Text(AppSettings settings, string key) => IsCzech(settings) ? Czech[key] : English[key];

    private static readonly IReadOnlyDictionary<string, string> English = new Dictionary<string, string>
    {
        ["refresh"] = "Refresh", ["frequency"] = "Update Frequency", ["appearance"] = "Appearance",
        ["system"] = "System Default", ["light"] = "Light", ["dark"] = "Dark", ["language"] = "Language",
        ["show"] = "Show Widget", ["topmost"] = "Always on Top", ["position"] = "Reset Position",
        ["autostart"] = "Start with Windows", ["channel"] = "Notification channel…",
        ["apiKeysMenu"] = "API keys…", ["apiKeysTitle"] = "API keys", ["apiKey"] = "API key",
        ["openRouterKey"] = "OpenRouter (management)", ["nanoGptKey"] = "nano-gpt.com", ["veniceKey"] = "Venice.ai",
        ["showApiKeys"] = "Show keys", ["clearKeyHint"] = "To remove a key, clear its field and save.", ["save"] = "Save", ["cancel"] = "Cancel",
        ["updates"] = "Check for Updates", ["exit"] = "Exit", ["minute1"] = "1 Minute", ["minute5"] = "5 Minutes",
        ["minute15"] = "15 Minutes", ["hour1"] = "1 Hour", ["now"] = "now", ["resets"] = "Resets",
        ["routers"] = "Routers", ["zai"] = "Z.ai / GLM Coding", ["month"] = "1mo", ["nightUntil"] = "Night Mode until {0}", ["nightFrom"] = "Night Mode from {0}",
        ["alibabaInstall"] = "Install the Model Studio CLI: npm i -g bailian-cli", ["alibabaSignIn"] = "Sign in: bl auth login --oauth --console-site international",
        ["topicPrompt"] = "Enter your ntfy.sh channel (topic) name:", ["sendTest"] = "Send test", ["testSent"] = "Test sent.", ["testFailed"] = "Test failed:"
    };

    private static readonly IReadOnlyDictionary<string, string> Czech = new Dictionary<string, string>
    {
        ["refresh"] = "Obnovit", ["frequency"] = "Frekvence aktualizace", ["appearance"] = "Vzhled",
        ["system"] = "Výchozí systémové", ["light"] = "Světlý", ["dark"] = "Tmavý", ["language"] = "Jazyk",
        ["show"] = "Zobrazit widget", ["topmost"] = "Vždy nahoře", ["position"] = "Obnovit pozici",
        ["autostart"] = "Spustit s Windows", ["channel"] = "Notifikační kanál…",
        ["apiKeysMenu"] = "API klíče…", ["apiKeysTitle"] = "API klíče", ["apiKey"] = "API klíč",
        ["openRouterKey"] = "OpenRouter (management)", ["nanoGptKey"] = "nano-gpt.com", ["veniceKey"] = "Venice.ai",
        ["showApiKeys"] = "Zobrazit klíče", ["clearKeyHint"] = "Klíč odebereš vymazáním pole a uložením.", ["save"] = "Uložit", ["cancel"] = "Zrušit",
        ["updates"] = "Zkontrolovat aktualizace", ["exit"] = "Ukončit", ["minute1"] = "1 minuta", ["minute5"] = "5 minut",
        ["minute15"] = "15 minut", ["hour1"] = "1 hodina", ["now"] = "teď", ["resets"] = "Resety",
        ["routers"] = "Routery", ["zai"] = "Z.ai / GLM Coding", ["month"] = "1m", ["nightUntil"] = "Night Mode do {0}", ["nightFrom"] = "Night Mode od {0}",
        ["alibabaInstall"] = "Nainstaluj Model Studio CLI: npm i -g bailian-cli", ["alibabaSignIn"] = "Přihlas se: bl auth login --oauth --console-site international",
        ["topicPrompt"] = "Zadejte název kanálu (topic) pro ntfy.sh:", ["sendTest"] = "Odeslat test", ["testSent"] = "Testovací zpráva odeslána.", ["testFailed"] = "Test se nepodařilo odeslat:"
    };
}
