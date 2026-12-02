using System.Text.Json;

namespace AgentTasktrayViewer.Core;

public sealed record QuotaSample(string Key, DateTimeOffset ObservedAt, DateTimeOffset? Reset, double Used);

public sealed class QuotaHistory(string directory)
{
    private string PathName => Path.Combine(directory, "quota-history.json");
    private static readonly TimeSpan Retention = TimeSpan.FromDays(14);

    public IReadOnlyList<QuotaSample> Read(DateTimeOffset now)
    {
        try
        {
            return (JsonSerializer.Deserialize<QuotaSample[]>(File.ReadAllText(PathName)) ?? [])
                .Where(sample => sample.ObservedAt >= now - Retention).ToArray();
        }
        catch (IOException) { return []; }
        catch (UnauthorizedAccessException) { return []; }
        catch (JsonException) { return []; }
    }

    public void Record(IEnumerable<UsageWindow> windows, DateTimeOffset now)
    {
        var samples = Read(now).ToList();
        bool changed = false;
        foreach (var window in windows.Where(value => value.HasPercentage && !value.UpdateFailed &&
                     value.LastUpdatedAt >= now - Retention && value.ResetsAt > now))
        {
            var last = samples.LastOrDefault(sample => sample.Key == window.Key);
            if (last is not null && (last.ObservedAt >= window.LastUpdatedAt ||
                (last.Reset == window.ResetsAt && window.LastUpdatedAt - last.ObservedAt < TimeSpan.FromMinutes(5))))
                continue;
            samples.Add(new(window.Key, window.LastUpdatedAt, window.ResetsAt, window.UsedPercent));
            changed = true;
        }
        if (changed) AntigravityQuota.WriteJsonAtomically(PathName, samples.TakeLast(20_000).ToArray());
    }

    public void Clear() => File.Delete(PathName);

    public void Prune(DateTimeOffset now)
    {
        if (!File.Exists(PathName)) return;
        var stored = JsonSerializer.Deserialize<QuotaSample[]>(File.ReadAllText(PathName)) ?? [];
        var retained = stored.Where(sample => sample.ObservedAt >= now - Retention).ToArray();
        if (retained.Length == 0) Clear();
        else if (retained.Length != stored.Length) AntigravityQuota.WriteJsonAtomically(PathName, retained);
    }

    public static double? Pace(UsageWindow window, IEnumerable<QuotaSample> samples)
    {
        if (!window.HasPercentage || window.ResetsAt is null) return null;
        var previous = samples.Where(sample => sample.Key == window.Key && sample.Reset == window.ResetsAt &&
                        window.LastUpdatedAt - sample.ObservedAt >= TimeSpan.FromMinutes(5) &&
                        window.LastUpdatedAt - sample.ObservedAt <= TimeSpan.FromHours(6))
            .OrderBy(sample => sample.ObservedAt).FirstOrDefault();
        if (previous is null || previous.Used > window.UsedPercent) return null;
        return (window.UsedPercent - previous.Used) / (window.LastUpdatedAt - previous.ObservedAt).TotalHours;
    }
}

public sealed class QuotaAlerts
{
    private readonly Dictionary<string, UsageWindow> _previous = new();
    private readonly Dictionary<string, DateTimeOffset> _thresholdAlerts = new();

    public void Reset()
    {
        _previous.Clear();
        _thresholdAlerts.Clear();
    }

    public string? Observe(UsageWindow window, AppSettings settings, DateTimeOffset now)
    {
        if (!window.IsAvailable || window.IsStale(now, settings.UpdateInterval)) return null;
        var previous = _previous.GetValueOrDefault(window.Key);
        if (previous is not null && previous.LastUpdatedAt >= window.LastUpdatedAt) return null;
        _previous[window.Key] = window;
        if (previous is null) return null;

        bool reset = previous.ResetsAt is { } oldReset && oldReset <= window.LastUpdatedAt &&
                     window.ResetsAt is { } newReset && newReset > oldReset;
        if (reset) _thresholdAlerts.Remove(window.Key);
        if (settings.NotifyReset && reset) return "利用枠のリセットを確認しました";
        if (!reset && previous.HasPercentage && window.HasPercentage && settings.NotifyUsedPercent is int threshold &&
            previous.UsedPercent < threshold && window.UsedPercent >= threshold &&
            now - _thresholdAlerts.GetValueOrDefault(window.Key) >= TimeSpan.FromMinutes(15))
        {
            _thresholdAlerts[window.Key] = now;
            return $"使用率が {threshold}% に達しました";
        }
        return null;
    }
}
