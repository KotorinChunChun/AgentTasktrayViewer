using System.Globalization;
using System.Text.Json;

namespace AgentTasktrayViewer.Core;

public sealed class AntigravityQuota(string directory)
{
    private string CachePath => Path.Combine(directory, "antigravity-quota.json");

    public static IReadOnlyList<UsageWindow> Parse(string json, DateTimeOffset now)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                !document.RootElement.TryGetProperty("quota", out var quota) ||
                quota.ValueKind != JsonValueKind.Object)
                return [];

            var windows = new Dictionary<string, UsageWindow>(StringComparer.Ordinal);
            foreach (var bucket in quota.EnumerateObject().Take(64))
            {
                if (bucket.Name.Length is < 1 or > 80 || bucket.Name.Any(char.IsControl) ||
                    bucket.Value.ValueKind != JsonValueKind.Object ||
                    (bucket.Value.TryGetProperty("disabled", out var disabled) && disabled.ValueKind == JsonValueKind.True))
                    continue;

                double? fraction = Number(bucket.Value, "remaining_fraction");
                double? amount = Number(bucket.Value, "remaining_amount");
                DateTimeOffset? reset = null;
                if (bucket.Value.TryGetProperty("reset_time", out var time) && time.ValueKind == JsonValueKind.String &&
                    DateTimeOffset.TryParse(time.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var value))
                    reset = value;
                else if (Number(bucket.Value, "reset_in_seconds") is double seconds && seconds is >= 0 and <= 31 * 86400)
                    reset = now.AddSeconds(seconds);

                if (fraction is >= 0 and <= 1)
                    windows[bucket.Name] = new(UsageProvider.Antigravity, UsageWindowType.ModelQuota,
                        100 * (1 - fraction.Value), reset, now, true, Bucket: bucket.Name);
                else if (amount is >= 0)
                    windows[bucket.Name] = new(UsageProvider.Antigravity, UsageWindowType.ModelQuota,
                        0, reset, now, true, Bucket: bucket.Name, RemainingAmount: amount);
            }
            return windows.Values.ToArray();
        }
        catch (JsonException) { return []; }
    }

    public bool Receive(string json)
    {
        var windows = Parse(json, DateTimeOffset.UtcNow);
        if (windows.Count == 0) return false;
        try
        {
            WriteJsonAtomically(CachePath, windows);
            return true;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    public IReadOnlyList<UsageWindow> Load()
    {
        try
        {
            return JsonSerializer.Deserialize<UsageWindow[]>(File.ReadAllText(CachePath)) ?? [];
        }
        catch (IOException) { return []; }
        catch (UnauthorizedAccessException) { return []; }
        catch (JsonException) { return []; }
    }

    internal static void WriteJsonAtomically<T>(string path, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(value));
            File.Move(temporary, path, true);
        }
        finally { File.Delete(temporary); }
    }

    private static double? Number(JsonElement value, string property) =>
        value.TryGetProperty(property, out var element) && element.ValueKind == JsonValueKind.Number &&
        element.TryGetDouble(out double number) && double.IsFinite(number) ? number : null;
}
