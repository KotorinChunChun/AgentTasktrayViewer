namespace AgentTasktrayViewer;

internal static class WindowTitle
{
    public static string Create(string? screen = null)
    {
        var version = Core.ProductVersion.Current;
        return (string.IsNullOrEmpty(screen) ? "" : screen + " - ") + "AgentTasktrayViewer - ver " + version;
    }
}
