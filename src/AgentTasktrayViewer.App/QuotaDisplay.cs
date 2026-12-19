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

    private static string Clock(DateTimeOffset time, DateTimeOffset now)
    {
        var local = time.ToLocalTime();
        return local.ToString(local.Date == now.ToLocalTime().Date ? "HH:mm" : "M/d HH:mm");
    }

    internal static string LastUpdate(UsageWindow window, TimeSpan interval, DateTimeOffset now)
    {
        if (!window.IsAvailable)
            return window.UpdateFailed ? "取得失敗" : window.Provider == UsageProvider.Codex ? "取得待ち" : "受信待ち";

        var age = now - window.LastUpdatedAt;
        string status = window.UpdateFailed ? "取得失敗" : window.IsStale(now, interval) ? "古い情報" :
            age < TimeSpan.Zero ? "時刻ずれ" : age.TotalMinutes < 1 ? "1分未満前" : $"{(int)age.TotalMinutes}分前";
        return $"{Clock(window.LastUpdatedAt, now)}（{status}）";
    }

    internal static string Reset(DateTimeOffset? value, DateTimeOffset now)
    {
        if (value is not { } reset) return "—";
        string clock = Clock(reset, now);
        if (reset <= now) return $"{clock}（経過・更新待ち）";
        long minutes = (long)Math.Ceiling((reset - now).TotalMinutes);
        string hours = minutes >= 60 ? $"{minutes / 60}時間" : "";
        string rest = minutes % 60 == 0 ? "" : $"{minutes % 60}分";
        return $"{clock}（あと{hours}{rest}）";
    }
}
