namespace AIUsageMonitor.Core;

/// <summary>
/// Token Plan (Personal Edition) "limited-time night discount": Credits for selected models are discounted
/// every night 22:00–08:00 Beijing time (UTC+8, no daylight saving) — up to 60 % off (qwen3.8-max,
/// qwen3.8-flash), 50 % off for the listed DeepSeek models. Alibaba publishes no end date, so this is a
/// fixed schedule that must be revisited when the promotion changes.
/// </summary>
internal static class AlibabaNightDiscount
{
    private static readonly TimeSpan BeijingOffset = TimeSpan.FromHours(8);
    private const int StartHour = 22;
    private const int EndHour = 8;

    /// <summary>Whether the discount runs at <paramref name="now"/>, and when it next ends (if running) or starts.</summary>
    internal static (bool Active, DateTimeOffset Boundary) Status(DateTimeOffset now)
    {
        var beijing = now.ToOffset(BeijingOffset);
        var today = new DateTimeOffset(beijing.Date, BeijingOffset);
        if (beijing.Hour >= StartHour)
        {
            return (true, today.AddDays(1).AddHours(EndHour));
        }
        if (beijing.Hour < EndHour)
        {
            return (true, today.AddHours(EndHour));
        }
        return (false, today.AddHours(StartHour));
    }
}
