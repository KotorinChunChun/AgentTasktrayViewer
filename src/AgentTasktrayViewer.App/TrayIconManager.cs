using AgentTasktrayViewer.Core;

namespace AgentTasktrayViewer;

internal enum TrayIconKind
{
    CodexFiveHour,
    CodexWeekly,
    ClaudeFiveHour,
    ClaudeWeekly,
    Antigravity
}

internal sealed class VisibilityStateEventArgs(TrayIconKind kind, bool isVisible) : EventArgs
{
    public TrayIconKind Kind { get; } = kind;
    public bool IsVisible { get; } = isVisible;
}

internal sealed class StatusTextEventArgs(
    string codexFiveHour,
    string codexWeekly,
    string claudeFiveHour,
    string claudeWeekly) : EventArgs
{
    public string CodexFiveHour { get; } = codexFiveHour;
    public string CodexWeekly { get; } = codexWeekly;
    public string ClaudeFiveHour { get; } = claudeFiveHour;
    public string ClaudeWeekly { get; } = claudeWeekly;
}

internal sealed class TrayIconManager : IDisposable
{
    private static readonly IReadOnlyDictionary<TrayIconKind, Color> Colors = new Dictionary<TrayIconKind, Color>
    {
        [TrayIconKind.CodexFiveHour] = Color.FromArgb(37, 99, 235),
        [TrayIconKind.CodexWeekly] = Color.FromArgb(124, 58, 237),
        [TrayIconKind.ClaudeFiveHour] = Color.FromArgb(217, 119, 6),
        [TrayIconKind.ClaudeWeekly] = Color.FromArgb(15, 118, 110),
        [TrayIconKind.Antigravity] = Color.FromArgb(26, 104, 181)
    };

    private readonly Dictionary<TrayIconKind, UsageWindow> _windows = new();
    private TrayIconVisualStyle _visualStyle;
    private string _fontFamilyName;
    private ContextMenuStrip? _menu;
    private bool _disposed;
    private readonly bool _publishIcons;
    private readonly AppSettings _settings;
    private readonly Dictionary<TrayIconKind, bool> _visibility = new();

    public TrayIconManager(AppSettings settings, bool publishIcons = true)
    {
        _publishIcons = publishIcons;
        _settings = settings;
        _visualStyle = settings.IconVisualStyle;
        _fontFamilyName = settings.IconFontFamily;
        CodexFiveHourIcon = CreateIcon(UsageProvider.Codex, UsageWindowType.FiveHour, Colors[TrayIconKind.CodexFiveHour]);
        CodexWeeklyIcon = CreateIcon(UsageProvider.Codex, UsageWindowType.Weekly, Colors[TrayIconKind.CodexWeekly]);
        ClaudeFiveHourIcon = CreateIcon(UsageProvider.Claude, UsageWindowType.FiveHour, Colors[TrayIconKind.ClaudeFiveHour]);
        ClaudeWeeklyIcon = CreateIcon(UsageProvider.Claude, UsageWindowType.Weekly, Colors[TrayIconKind.ClaudeWeekly]);
        AntigravityIcon = CreateIcon(UsageProvider.Antigravity, UsageWindowType.ModelQuota, Colors[TrayIconKind.Antigravity]);
        CombinedIcon = new NotifyIcon { Text = "利用枠一覧" };
        SettingsIcon = new NotifyIcon
        {
            Icon = SystemIcons.Application,
            Text = "AgentTasktrayViewer 設定"
        };

        foreach (TrayIconKind kind in Enum.GetValues<TrayIconKind>())
        {
            _windows[kind] = UsageWindow.Unavailable(ToProvider(kind), ToWindowType(kind));
        }
        ApplyVisibility(settings);
    }

    public NotifyIcon CodexFiveHourIcon { get; }
    public NotifyIcon CodexWeeklyIcon { get; }
    public NotifyIcon ClaudeFiveHourIcon { get; }
    public NotifyIcon ClaudeWeeklyIcon { get; }
    public NotifyIcon AntigravityIcon { get; }
    public NotifyIcon CombinedIcon { get; }
    public NotifyIcon SettingsIcon { get; }

    public event EventHandler? VisibilityChanged;
    public event EventHandler<VisibilityStateEventArgs>? VisibilityStateChanged;
    public event EventHandler<StatusTextEventArgs>? StatusTextChanged;

    public bool IsVisible(TrayIconKind kind) => _visibility.GetValueOrDefault(kind);

    public bool IsProviderVisible(UsageProvider provider) => provider switch
    {
        UsageProvider.Codex => IsVisible(TrayIconKind.CodexFiveHour) || IsVisible(TrayIconKind.CodexWeekly),
        UsageProvider.Claude => IsVisible(TrayIconKind.ClaudeFiveHour) || IsVisible(TrayIconKind.ClaudeWeekly),
        _ => false
    };

    public void ShowWarning(UsageProvider provider, string title, string message)
    {
        NotifyIcon? icon = provider switch
        {
            UsageProvider.Codex when CodexFiveHourIcon.Visible => CodexFiveHourIcon,
            UsageProvider.Codex when CodexWeeklyIcon.Visible => CodexWeeklyIcon,
            UsageProvider.Claude when ClaudeFiveHourIcon.Visible => ClaudeFiveHourIcon,
            UsageProvider.Claude when ClaudeWeeklyIcon.Visible => ClaudeWeeklyIcon,
            UsageProvider.Antigravity when AntigravityIcon.Visible => AntigravityIcon,
            _ => null
        };
        (icon ?? (CombinedIcon.Visible ? CombinedIcon : SettingsIcon.Visible ? SettingsIcon : null))
            ?.ShowBalloonTip(10000, title, message, ToolTipIcon.Warning);
    }

    public void CopyVisibilityTo(AppSettings settings)
    {
        settings.ShowCodexFiveHour = IsVisible(TrayIconKind.CodexFiveHour);
        settings.ShowCodexWeekly = IsVisible(TrayIconKind.CodexWeekly);
        settings.ShowClaudeFiveHour = IsVisible(TrayIconKind.ClaudeFiveHour);
        settings.ShowClaudeWeekly = IsVisible(TrayIconKind.ClaudeWeekly);
        settings.ShowAntigravity = IsVisible(TrayIconKind.Antigravity);
    }

    public void AttachMenu(ContextMenuStrip menu)
    {
        _menu = menu;
        foreach (NotifyIcon icon in AllIcons())
        {
            icon.ContextMenuStrip = menu;
        }
        SettingsIcon.ContextMenuStrip = menu;
    }

    public void ApplyVisibility(AppSettings settings)
    {
        SetVisible(TrayIconKind.CodexFiveHour, settings.ShowCodexFiveHour);
        SetVisible(TrayIconKind.CodexWeekly, settings.ShowCodexWeekly);
        SetVisible(TrayIconKind.ClaudeFiveHour, settings.ShowClaudeFiveHour);
        SetVisible(TrayIconKind.ClaudeWeekly, settings.ShowClaudeWeekly);
        SetVisible(TrayIconKind.Antigravity, settings.ShowAntigravity);
        UpdateSettingsIconVisibility();
    }

    public bool TrySetVisibility(TrayIconKind kind, bool isVisible)
    {
        SetVisible(kind, isVisible);
        UpdateSettingsIconVisibility();
        VisibilityChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public void Update(UsageWindow window)
    {
        TrayIconKind kind = ToKind(window.Provider, window.WindowType);
        _windows[kind] = window;
        Render(kind, window);
    }

    private void Render(TrayIconKind kind, UsageWindow window)
    {
        NotifyIcon icon = GetIcon(kind);
        RenderIcon(icon, window, Colors[kind], BuildToolTip(window));
    }

    private void RenderIcon(NotifyIcon icon, UsageWindow window, Color color, string tip)
    {
        var previous = icon.Icon;
        var stale = window.IsStale(DateTimeOffset.Now, _settings.UpdateInterval);
        icon.Icon = IconFactory.Create(window, stale ? Color.DimGray : color, _visualStyle, _fontFamilyName, stale);
        previous?.Dispose();
        icon.Text = tip.Length <= 63 ? tip : tip[..60] + "...";
    }

    public void RefreshFreshness()
    {
        foreach (var (kind, window) in _windows) Render(kind, window);
        UpdateSettingsIconVisibility();
    }

    public void ApplyAppearance(TrayIconVisualStyle visualStyle, string fontFamilyName)
    {
        _visualStyle = visualStyle;
        _fontFamilyName = fontFamilyName;
        RefreshFreshness();
    }

    public void RefreshStatusText()
    {
        StatusTextChanged?.Invoke(this, new StatusTextEventArgs(
            BuildStatusText(TrayIconKind.CodexFiveHour),
            BuildStatusText(TrayIconKind.CodexWeekly),
            BuildStatusText(TrayIconKind.ClaudeFiveHour),
            BuildStatusText(TrayIconKind.ClaudeWeekly)));
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        foreach (NotifyIcon icon in AllIcons())
        {
            icon.Visible = false;
            Icon? current = icon.Icon;
            icon.Icon = null;
            current?.Dispose();
            icon.Dispose();
        }
        SettingsIcon.Visible = false;
        SettingsIcon.Dispose();
        _menu?.Dispose();
    }

    private void SetVisible(TrayIconKind kind, bool isVisible)
    {
        _visibility[kind] = isVisible;
        GetIcon(kind).Visible = _publishIcons && !_settings.CombinedTrayIcon && isVisible;
        VisibilityStateChanged?.Invoke(this, new VisibilityStateEventArgs(kind, isVisible));
    }

    private void UpdateSettingsIconVisibility()
    {
        var candidates = _windows.Where(pair => IsVisible(pair.Key)).ToArray();
        SettingsIcon.Visible = _publishIcons && candidates.Length == 0;
        CombinedIcon.Visible = _publishIcons && _settings.CombinedTrayIcon && candidates.Length > 0;
        if (CombinedIcon.Visible)
        {
            var now = DateTimeOffset.Now;
            var chosen = candidates.OrderByDescending(x => x.Value.HasPercentage && !x.Value.IsStale(now, _settings.UpdateInterval))
                .ThenByDescending(x => x.Value.HasPercentage).ThenByDescending(x => x.Value.UsedPercent).First();
            RenderIcon(CombinedIcon, chosen.Value, Colors[chosen.Key], BuildToolTip(chosen.Value));
        }
    }

    private NotifyIcon CreateIcon(UsageProvider provider, UsageWindowType windowType, Color color)
    {
        UsageWindow window = UsageWindow.Unavailable(provider, windowType);
        var icon = new NotifyIcon
        {
            Icon = IconFactory.Create(window, color, _visualStyle, _fontFamilyName),
            Text = BuildToolTip(window)
        };
        icon.Click += (_, _) => { };
        return icon;
    }

    private NotifyIcon GetIcon(TrayIconKind kind) => kind switch
    {
        TrayIconKind.CodexFiveHour => CodexFiveHourIcon,
        TrayIconKind.CodexWeekly => CodexWeeklyIcon,
        TrayIconKind.ClaudeFiveHour => ClaudeFiveHourIcon,
        TrayIconKind.ClaudeWeekly => ClaudeWeeklyIcon,
        TrayIconKind.Antigravity => AntigravityIcon,
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    private IEnumerable<NotifyIcon> AllIcons()
    {
        yield return CodexFiveHourIcon;
        yield return CodexWeeklyIcon;
        yield return ClaudeFiveHourIcon;
        yield return ClaudeWeeklyIcon;
        yield return AntigravityIcon;
        yield return CombinedIcon;
    }

    private string BuildStatusText(TrayIconKind kind)
    {
        UsageWindow window = _windows[kind];
        return Describe(window, _settings.UpdateInterval);
    }

    private string BuildToolTip(UsageWindow window) =>
        $"{Freshness(window, _settings.UpdateInterval)} / {NameOf(window)} / {Balance(window)}";

    internal static string Describe(UsageWindow window, TimeSpan interval) =>
        $"{NameOf(window)}  {Balance(window)}  {FormatReset(window.ResetsAt)}  {Freshness(window, interval)}";

    internal static string NameOf(UsageWindow window) => DisplayName(ToKind(window.Provider, window.WindowType), window);

    internal static string Balance(UsageWindow window) => window.RemainingAmount is double amount
        ? $"残数 {amount:0.##}" : $"残り{DisplayPercent(window)}%（{DisplayUsed(window)}%使用）";

    internal static string Freshness(UsageWindow window, TimeSpan interval)
    {
        if (!window.IsAvailable)
            return window.UpdateFailed ? "取得失敗" : window.Provider == UsageProvider.Codex ? "取得待ち" : "受信待ち";
        var now = DateTimeOffset.Now;
        var age = Math.Max(0, (int)(now - window.LastUpdatedAt).TotalMinutes);
        string last = age == 0 ? "1分未満前" : $"{age}分前";
        string prefix = window.UpdateFailed ? "取得失敗・前回値 " : window.IsStale(now, interval) ? "古い情報 " : "";
        return $"{prefix}最終{(window.Provider == UsageProvider.Codex ? "取得" : "受信")} {last}";
    }

    private static string DisplayPercent(UsageWindow window) => window.IsAvailable ? $"{Math.Round(window.RemainingPercent, MidpointRounding.AwayFromZero):0}" : "?";
    private static string DisplayUsed(UsageWindow window) => window.IsAvailable ? $"{Math.Round(window.UsedPercent, MidpointRounding.AwayFromZero):0}" : "-";
    internal static string FormatReset(DateTimeOffset? value)
    {
        if (value is null) return "リセット不明";
        var remaining = value.Value - DateTimeOffset.Now;
        return remaining <= TimeSpan.Zero ? "リセット時刻経過・次の更新待ち"
            : $"あと {(int)remaining.TotalHours}時間{remaining.Minutes}分（{value.Value.ToLocalTime():M/d HH:mm}）";
    }
    private static string DisplayName(TrayIconKind kind, UsageWindow? window = null) => kind switch
    {
        TrayIconKind.CodexFiveHour => "Codex 5時間",
        TrayIconKind.CodexWeekly when window?.WindowDurationMinutes is > 10080 => $"Codex {FormatWindowDuration(window.WindowDurationMinutes.Value)}",
        TrayIconKind.CodexWeekly => "Codex 週間",
        TrayIconKind.ClaudeFiveHour => "Claude 5時間",
        TrayIconKind.ClaudeWeekly => "Claude 週間",
        TrayIconKind.Antigravity => window?.Bucket is { } bucket ? $"Antigravity {bucket}" : "Antigravity",
        _ => "使用量"
    };

    private static string FormatWindowDuration(int minutes)
    {
        if (minutes % (24 * 60) == 0)
        {
            return $"{minutes / (24 * 60)}日";
        }
        if (minutes % 60 == 0)
        {
            return $"{minutes / 60}時間";
        }
        return $"{minutes}分";
    }
    private static UsageProvider ToProvider(TrayIconKind kind) => kind is TrayIconKind.CodexFiveHour or TrayIconKind.CodexWeekly
        ? UsageProvider.Codex : kind == TrayIconKind.Antigravity ? UsageProvider.Antigravity : UsageProvider.Claude;
    private static UsageWindowType ToWindowType(TrayIconKind kind) => kind is TrayIconKind.CodexFiveHour or TrayIconKind.ClaudeFiveHour
        ? UsageWindowType.FiveHour : kind == TrayIconKind.Antigravity ? UsageWindowType.ModelQuota : UsageWindowType.Weekly;
    private static TrayIconKind ToKind(UsageProvider provider, UsageWindowType type) => (provider, type) switch
    {
        (UsageProvider.Codex, UsageWindowType.FiveHour) => TrayIconKind.CodexFiveHour,
        (UsageProvider.Codex, UsageWindowType.Weekly) => TrayIconKind.CodexWeekly,
        (UsageProvider.Claude, UsageWindowType.FiveHour) => TrayIconKind.ClaudeFiveHour,
        (UsageProvider.Claude, UsageWindowType.Weekly) => TrayIconKind.ClaudeWeekly,
        (UsageProvider.Antigravity, UsageWindowType.ModelQuota) => TrayIconKind.Antigravity,
        _ => throw new ArgumentOutOfRangeException()
    };
}
