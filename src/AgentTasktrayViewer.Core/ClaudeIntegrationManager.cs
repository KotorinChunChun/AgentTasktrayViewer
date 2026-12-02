using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AgentTasktrayViewer.Core;

public enum ClaudeIntegrationStatus
{
    NotConfigured,
    ConfiguredByAgentTasktrayViewer,
    ExistingStatusLinePreserved
}

public sealed class ClaudeIntegrationManager
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly string _settingsPath;
    private readonly bool _antigravity;
    private string BackupPath => _settingsPath + ".agenttasktrayviewer.bak";
    private string Marker => _antigravity ? " --antigravity-statusline" : " --claude-statusline";
    private const string RelayArgument = " --forward-exe ";

    public ClaudeIntegrationManager(string? settingsPath = null, bool antigravity = false)
    {
        _antigravity = antigravity;
        _settingsPath = settingsPath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            antigravity ? ".gemini/antigravity-cli/settings.json" : ".claude/settings.json");
    }

    public ClaudeIntegrationStatus GetStatus()
    {
        try
        {
            var value = ReadRoot()["statusLine"];
            if (value is null) return ClaudeIntegrationStatus.NotConfigured;
            return IsOurStatusLine(value) ? ClaudeIntegrationStatus.ConfiguredByAgentTasktrayViewer :
                ClaudeIntegrationStatus.ExistingStatusLinePreserved;
        }
        catch (Exception) { return ClaudeIntegrationStatus.ExistingStatusLinePreserved; }
    }

    public (string Before, string After)? Preview(string executablePath)
    {
        try
        {
            var value = ReadRoot()["statusLine"];
            var replacement = BuildReplacement(value, executablePath);
            return replacement is null ? null : (value?.ToJsonString(JsonOptions) ?? "未設定", replacement.ToJsonString(JsonOptions));
        }
        catch (Exception) { return null; }
    }

    public bool Configure(string executablePath, string? approvedStatusLine = null)
    {
        try
        {
            JsonObject root = ReadRoot();
            var previous = root["statusLine"];
            if (previous is not null && IsOurStatusLine(previous, executablePath))
                return true;
            if (previous is not null && previous.ToJsonString(JsonOptions) != approvedStatusLine)
                return false;
            var replacement = BuildReplacement(previous, executablePath);
            if (replacement is null || File.Exists(BackupPath)) return false;

            Directory.CreateDirectory(Path.GetDirectoryName(_settingsPath)!);
            if (previous is not null)
                AntigravityQuota.WriteJsonAtomically(BackupPath,
                    new JsonObject { ["statusLine"] = previous.DeepClone() });
            root["statusLine"] = replacement;
            try { AntigravityQuota.WriteJsonAtomically(_settingsPath, root); }
            catch
            {
                if (previous is not null) File.Delete(BackupPath);
                throw;
            }
            return true;
        }
        catch (Exception) { return false; }
    }

    public bool Unconfigure(string executablePath)
    {
        try
        {
            JsonObject root = ReadRoot();
            if (root["statusLine"] is not { } current || !IsOurStatusLine(current, executablePath))
                return false;
            if (File.Exists(BackupPath))
            {
                var original = JsonNode.Parse(File.ReadAllText(BackupPath)) as JsonObject;
                if (original is null) return false;
                if (original["statusLine"] is { } previous) root["statusLine"] = previous.DeepClone();
                else root.Remove("statusLine");
            }
            else
            {
                if (Command(current)?.Contains(RelayArgument, StringComparison.Ordinal) == true) return false;
                root.Remove("statusLine");
            }
            AntigravityQuota.WriteJsonAtomically(_settingsPath, root);
            File.Delete(BackupPath);
            return true;
        }
        catch (Exception) { return false; }
    }

    private JsonObject? BuildReplacement(JsonNode? previous, string executablePath)
    {
        if (!Path.IsPathFullyQualified(executablePath) || executablePath.IndexOfAny(['"', '%', '!', '\r', '\n']) >= 0)
            return null;
        string command = $"\"{executablePath}\"{Marker}";
        var replacement = new JsonObject { ["type"] = "command" };
        if (previous is not null)
        {
            if (_antigravity || IsOurStatusLine(previous) || Command(previous) is not string original) return null;
            string path = original.StartsWith('"') && original.EndsWith('"') ? original[1..^1] : original;
            if (path.IndexOfAny(['"', '%', '!', '&', '|', '<', '>', '^', '\r', '\n']) >= 0 ||
                !IsForwardableExe(path) || (!original.StartsWith('"') && path.Any(char.IsWhiteSpace))) return null;
            command += RelayArgument + Convert.ToBase64String(Encoding.UTF8.GetBytes(path));
            replacement = (JsonObject)previous.DeepClone();
        }
        replacement["command"] = command;
        if (_antigravity) replacement["stack_with_default"] = true;
        return replacement;
    }

    public static bool IsForwardableExe(string path) => Path.IsPathFullyQualified(path) &&
        !path.StartsWith(@"\\", StringComparison.Ordinal) &&
        string.Equals(Path.GetExtension(path), ".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(path);

    private JsonObject ReadRoot() => !File.Exists(_settingsPath) ? new() :
        JsonNode.Parse(File.ReadAllText(_settingsPath)) as JsonObject ?? throw new JsonException();

    private static string? Command(JsonNode value) => value is JsonObject objectValue &&
        objectValue["type"]?.GetValue<string>() == "command" ? objectValue["command"]?.GetValue<string>() : null;

    private bool IsOurStatusLine(JsonNode value, string? executablePath = null)
    {
        if (Command(value) is not string command) return false;
        int boundary = command.IndexOf(Marker, StringComparison.Ordinal);
        if (boundary < 1) return false;
        string trailing = command[(boundary + Marker.Length)..];
        return (trailing.Length == 0 || (!_antigravity && trailing.StartsWith(RelayArgument, StringComparison.Ordinal))) &&
            (executablePath is null || command[..boundary].Equals($"\"{executablePath}\"", StringComparison.OrdinalIgnoreCase));
    }
}
