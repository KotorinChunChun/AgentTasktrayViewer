using AgentTasktrayViewer.Core;

namespace AgentTasktrayViewer;

internal static class QuotaDisplay
{
    // 残量を基準に一度だけ丸め、わずかな残量や使用量をゼロと表示しない。
    private static (string Remaining, string Used) Percentages(double remaining)
    {
        if (remaining is > 0 and < 1) return ("<1", ">99");
        if (remaining is > 99 and < 100) return (">99", "<1");
        int rounded = (int)Math.Round(remaining, MidpointRounding.AwayFromZero);
        return (rounded.ToString(), (100 - rounded).ToString());
    }

    internal static string IconLabel(UsageWindow window) => window.HasPercentage
        ? Percentages(window.RemainingPercent).Remaining
        : window.RemainingAmount is not null ? "#" : "?";

    internal static string Balance(UsageWindow window)
    {
        if (window.RemainingAmount is double amount) return $"残数 {amount:0.##}";
        if (!window.IsAvailable) return "残り?%（-%使用）";
        var (remaining, used) = Percentages(window.RemainingPercent);
        return $"残り{remaining}%（{used}%使用）";
    }
}
