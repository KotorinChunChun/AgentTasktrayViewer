using AgentTasktrayViewer.Core;

namespace AgentTasktrayViewer.Core.Tests;

[TestClass]
public sealed class QuotaTests
{
    [TestMethod]
    public void AntigravityParsesPercentAndAbsoluteBucketsWithoutSessionData()
    {
        var now = DateTimeOffset.UtcNow;
        var windows = AntigravityQuota.Parse("""
            {"email":"fixture@example.invalid","quota":{
              "gemini-weekly":{"remaining_fraction":0.25,"reset_in_seconds":3600},
              "gemini-flash":{"remaining_amount":500},
              "disabled":{"remaining_fraction":0.5,"disabled":true},
              "invalid":{"remaining_fraction":"none"}}}
            """, now);
        Assert.AreEqual(2, windows.Count);
        Assert.AreEqual(25d, windows[0].RemainingPercent);
        Assert.AreEqual(now.AddHours(1), windows[0].ResetsAt);
        Assert.AreEqual(500d, windows[1].RemainingAmount);
        Assert.IsFalse(windows[1].HasPercentage);
    }

    [TestMethod]
    public void AlertsRequireNewObservationsAndIgnoreStaleSamples()
    {
        var settings = new AppSettings { NotifyUsedPercent = 80, NotifyReset = true };
        var alerts = new QuotaAlerts();
        var now = DateTimeOffset.UtcNow;
        var first = UsageWindow.Available(UsageProvider.Codex, UsageWindowType.FiveHour, 60, now.AddMinutes(4), now);
        var crossing = first with { UsedPercent = 85, LastUpdatedAt = now.AddMinutes(1) };
        Assert.IsNull(alerts.Observe(first, settings, now));
        Assert.IsTrue((crossing with { UpdateFailed = true }).IsStale(now, settings.UpdateInterval));
        Assert.IsNotNull(alerts.Observe(crossing, settings, now.AddMinutes(1)));
        Assert.IsNull(alerts.Observe(crossing, settings, now.AddMinutes(2)));
        var reset = first with { UsedPercent = 5, LastUpdatedAt = now.AddMinutes(5), ResetsAt = now.AddHours(5) };
        StringAssert.Contains(alerts.Observe(reset, settings, now.AddMinutes(5)), "リセット");
    }

    [TestMethod]
    public void PaceComparesSamplesFromTheSameResetWindow()
    {
        var now = DateTimeOffset.UtcNow;
        var window = UsageWindow.Available(UsageProvider.Claude, UsageWindowType.FiveHour, 60, now.AddHours(4), now);
        var sample = new QuotaSample(window.Key, now.AddHours(-2), window.ResetsAt, 20);
        Assert.AreEqual(20d, QuotaHistory.Pace(window, [sample]));
        Assert.IsNull(QuotaHistory.Pace(window, [sample with { Reset = now }]));
    }

    [TestMethod]
    public void ClaudeRelayRequiresPreviewAndRestoresOnlyTheOriginalStatusLine()
    {
        var directory = Directory.CreateTempSubdirectory("agent-tasktray-");
        try
        {
            string settingsPath = Path.Combine(directory.FullName, "settings.json");
            string forwardExe = Path.Combine(directory.FullName, "Existing.exe");
            string viewerExe = Path.Combine(directory.FullName, "AgentTasktrayViewer.exe");
            File.WriteAllBytes(forwardExe, []);
            var settings = new System.Text.Json.Nodes.JsonObject
            {
                ["statusLine"] = new System.Text.Json.Nodes.JsonObject
                    { ["type"] = "command", ["command"] = $"\"{forwardExe}\"", ["padding"] = 2 },
                ["other"] = 1
            };
            File.WriteAllText(settingsPath, settings.ToJsonString());
            var manager = new ClaudeIntegrationManager(settingsPath);
            Assert.IsFalse(manager.Configure(viewerExe));
            var preview = manager.Preview(viewerExe);
            Assert.IsNotNull(preview);
            Assert.IsTrue(manager.Configure(viewerExe, preview.Value.Before));
            var updated = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(settingsPath))!;
            StringAssert.Contains(updated["statusLine"]!["command"]!.GetValue<string>(), "--forward-exe");
            updated["other"] = 10;
            File.WriteAllText(settingsPath, updated.ToJsonString());
            Assert.IsTrue(manager.Unconfigure(viewerExe));
            var restored = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(settingsPath))!;
            Assert.IsTrue(System.Text.Json.Nodes.JsonNode.DeepEquals(settings["statusLine"], restored["statusLine"]));
            Assert.AreEqual(10, restored["other"]!.GetValue<int>());
        }
        finally
        {
            File.Delete(Path.Combine(directory.FullName, "settings.json"));
            File.Delete(Path.Combine(directory.FullName, "Existing.exe"));
            File.Delete(Path.Combine(directory.FullName, "settings.json.agenttasktrayviewer.bak"));
            directory.Delete();
        }
    }
}
