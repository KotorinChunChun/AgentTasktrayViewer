using AgentTasktrayViewer.Core;

namespace AgentTasktrayViewer;

internal sealed class TrayApplicationContext : ApplicationContext
{
    private static readonly TimeSpan InactivityThreshold = TimeSpan.FromMinutes(15);
    private readonly SettingsManager _settingsManager;
    private readonly AppSettings _settings;
    private readonly CodexExecutableLocator _codexExecutableLocator = new();
    private readonly CodexUsageProvider _codexProvider;
    private readonly ClaudeUsageProvider _claudeProvider;
    private readonly AntigravityQuota _antigravity;
    private readonly ClaudeIntegrationManager _antigravityIntegration = new(antigravity: true);
    private readonly QuotaHistory _history;
    private readonly QuotaAlerts _alerts = new();
    private readonly Dictionary<string, UsageWindow> _latest = new();
    private QuotaListForm? _quotaForm;
    private readonly ClaudeCliLocator _claudeCliLocator = new();
    private readonly ClaudeIntegrationManager _claudeIntegration = new();
    private readonly StartupManager _startupManager = new();
    private readonly CodexActivityDetector _activityDetector = new();
    private readonly NamedPipeClaudeUsageServer _ipcServer = new();
    private readonly CancellationTokenSource _shutdown = new();
    private readonly SemaphoreSlim _updateGate = new(1, 1);
    private readonly System.Windows.Forms.Timer _updateTimer;
    private readonly System.Windows.Forms.Timer _activityTimer;
    private readonly TrayIconManager _iconManager;
    private readonly SynchronizationContext _uiContext;
    private readonly ToolStripMenuItem _pauseMenuItem;
    private readonly ToolStripMenuItem _startWithWindowsMenuItem;
    private readonly IReadOnlyList<string> _availableIconFontFamilies;
    private readonly bool _firstRun;
    private ToolStripMenuItem? _codexDiagnosticItem;
    private ToolStripMenuItem? _claudeDiagnosticItem;
    private ToolStripMenuItem? _codexInstallItem;
    private ToolStripMenuItem? _claudeInstallItem;
    private bool _codexDataAvailable;
    private bool _claudeDataAvailable;
    private bool _codexWarningShown;
    private bool _claudeWarningShown;
    private bool _codexDefaultHidden;
    private bool _claudeDefaultHidden;
    private SettingsForm? _settingsForm;
    private bool _wasInactive;
    private bool _isExiting;
    private readonly Control _managementDispatcher = new();
    private readonly KotorinToys.Integration.ManagementEndpoint? _management;
    private readonly bool _isolatedTest;
    internal ContextMenuStrip TestMenu { get; }
    internal SettingsForm? TestSettings => _settingsForm;
    internal TrayIconManager TestIcons => _iconManager;

    public TrayApplicationContext(LaunchOptions options, bool isolatedTest = false)
    {
        if (isolatedTest && (!options.Passive || string.IsNullOrWhiteSpace(options.SettingsDirectory)))
            throw new ArgumentException("隔離試験には専用保存先とpassiveが必要です。");
        _isolatedTest = isolatedTest;
        _settingsManager = new SettingsManager(options.SettingsDirectory);
        _firstRun = !File.Exists(_settingsManager.SettingsPath);
        _settings = _settingsManager.Load();
        _availableIconFontFamilies = IconFactory.GetAvailableRecommendedFontFamilies();
        if (!_isolatedTest) ApplyMissingProviderDefaults();
        _codexProvider = new CodexUsageProvider(_codexExecutableLocator);
        _uiContext = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
        _claudeProvider = new ClaudeUsageProvider(_settingsManager.ApplicationDataDirectory);
        _antigravity = new AntigravityQuota(_settingsManager.ApplicationDataDirectory);
        _history = new QuotaHistory(_settingsManager.ApplicationDataDirectory);
        _iconManager = new TrayIconManager(_settings, publishIcons: !_isolatedTest);
        _iconManager.SettingsIcon.Click += (_, _) => OpenSettings();
        _iconManager.QuotaRequested += OpenQuotas;
        _iconManager.VisibilityChanged += OnVisibilityChanged;

        ContextMenuStrip menu = BuildMenu(out _pauseMenuItem, out _startWithWindowsMenuItem);
        TestMenu = menu;
        if (_isolatedTest)
        {
            foreach (ToolStripItem item in menu.Items)
                if (item.Text is "Windows起動時に開始" or "Claude Code連携" or "Antigravity連携" || item.Text?.EndsWith("を開く") == true)
                    item.Enabled = false;
        }
        _iconManager.AttachMenu(menu);
        _iconManager.ApplyVisibility(_settings);
        _settingsManager.Save(_settings);

        _updateTimer = new System.Windows.Forms.Timer { Interval = (int)_settings.UpdateInterval.TotalMilliseconds };
        _updateTimer.Tick += (_, _) => _ = UpdateCodexIfNeededAsync();
        if (!options.Passive) _updateTimer.Start();

        _activityTimer = new System.Windows.Forms.Timer { Interval = 15_000 };
        _activityTimer.Tick += (_, _) =>
        {
            CheckActivity();
            _iconManager.RefreshFreshness();
            _quotaForm?.Render();
            PruneHistory();
        };
        if (!options.Passive) _activityTimer.Start();

        if (!options.Passive) _ipcServer.Start(OnClaudeUsageNotificationAsync);
        _pauseMenuItem.Checked = _settings.PauseWhenInactive;
        _startWithWindowsMenuItem.Checked = _settings.StartWithWindows;
        if (!_isolatedTest) _management = new KotorinToys.Integration.ManagementEndpoint(
            "agent-tasktray-viewer", _managementDispatcher, OpenSettings, ExitThread,
            () => Application.OpenForms.Cast<Form>().Any(form => form.Visible && form.Modal)
                ? "ダイアログを閉じてから停止してください。" : null);
        if (!options.Hidden) OpenSettings();
        PruneHistory();
        if (!options.Passive) _ = InitializeAsync();
    }

    protected override void ExitThreadCore()
    {
        if (_isExiting)
        {
            return;
        }
        _isExiting = true;
        _shutdown.Cancel();
        _management?.Dispose();
        _managementDispatcher.Dispose();
        _settingsForm?.Close();
        _quotaForm?.Close();
        _updateTimer.Stop();
        _activityTimer.Stop();
        _ipcServer.Dispose();
        _iconManager.Dispose();
        _updateTimer.Dispose();
        _activityTimer.Dispose();
        // キャンセル中の更新がfinallyでReleaseするため、ここでは破棄しない。
        _shutdown.Dispose();
        base.ExitThreadCore();
    }

    private ContextMenuStrip BuildMenu(out ToolStripMenuItem pauseMenuItem, out ToolStripMenuItem startWithWindowsMenuItem)
    {
        var menu = new ContextMenuStrip();
        var codexFiveHourStatus = new ToolStripMenuItem { Enabled = false };
        var codexWeeklyStatus = new ToolStripMenuItem { Enabled = false };
        var claudeFiveHourStatus = new ToolStripMenuItem { Enabled = false };
        var claudeWeeklyStatus = new ToolStripMenuItem { Enabled = false };
        _iconManager.StatusTextChanged += (_, e) =>
        {
            codexFiveHourStatus.Text = e.CodexFiveHour;
            codexWeeklyStatus.Text = e.CodexWeekly;
            claudeFiveHourStatus.Text = e.ClaudeFiveHour;
            claudeWeeklyStatus.Text = e.ClaudeWeekly;
        };
        menu.Items.AddRange(new ToolStripItem[]
        {
            new ToolStripMenuItem("Codex") { DropDownItems = { codexFiveHourStatus, codexWeeklyStatus } },
            new ToolStripMenuItem("Claude") { DropDownItems = { claudeFiveHourStatus, claudeWeeklyStatus } },
            new ToolStripSeparator()
        });
        var quotas = new ToolStripMenuItem("利用枠一覧");
        quotas.Click += (_, _) => OpenQuotas();
        menu.Items.Insert(0, quotas);
        var antigravity = new ToolStripMenuItem("Antigravity");
        antigravity.DropDownItems.Add("受信待ち").Enabled = false;
        antigravity.DropDownOpening += (_, _) => RefreshAntigravityMenu(antigravity);
        menu.Items.Insert(3, antigravity);

        menu.Items.Add(BuildDiagnosticsMenu());

        var visibility = new ToolStripMenuItem("表示するアイコン");
        visibility.DropDown.Closing += (_, e) =>
        {
            if (e.CloseReason == ToolStripDropDownCloseReason.ItemClicked)
            {
                e.Cancel = true;
            }
        };
        AddVisibilityItem(visibility, "Codex 5時間", TrayIconKind.CodexFiveHour);
        AddVisibilityItem(visibility, "Codex 週間", TrayIconKind.CodexWeekly);
        AddVisibilityItem(visibility, "Claude 5時間", TrayIconKind.ClaudeFiveHour);
        AddVisibilityItem(visibility, "Claude 週間", TrayIconKind.ClaudeWeekly);
        AddVisibilityItem(visibility, "Antigravity", TrayIconKind.Antigravity);
        menu.Items.Add(visibility);
        var combined = new ToolStripMenuItem("集約アイコンで表示") { CheckOnClick = true, Checked = _settings.CombinedTrayIcon };
        combined.Click += (_, _) =>
        {
            _settings.CombinedTrayIcon = combined.Checked;
            _settingsManager.Save(_settings);
            _iconManager.ApplyVisibility(_settings);
        };
        menu.Items.Add(combined);
        menu.Items.Add(BuildTrackingMenu());

        var visualStyle = new ToolStripMenuItem("アイコンスタイル");
        AddVisualStyleItem(visualStyle, "背景色版", TrayIconVisualStyle.ColoredBackground);
        AddVisualStyleItem(visualStyle, "文字色版（背景なし）", TrayIconVisualStyle.ColoredText);
        menu.Items.Add(visualStyle);

        var iconFont = new ToolStripMenuItem("アイコンフォント");
        foreach (string fontFamily in _availableIconFontFamilies)
        {
            AddFontFamilyItem(iconFont, fontFamily);
        }
        menu.Items.Add(iconFont);

        var interval = new ToolStripMenuItem("更新間隔");
        foreach (int minutes in new[] { 1, 3, 5, 10 })
        {
            var item = new ToolStripMenuItem($"{minutes}分") { Tag = minutes };
            item.Click += (_, _) => SetUpdateInterval(minutes, interval);
            interval.DropDownItems.Add(item);
        }
        menu.Items.Add(interval);

        var pauseItem = new ToolStripMenuItem("使っていない間は更新を止める")
        {
            CheckOnClick = true,
            Checked = _settings.PauseWhenInactive
        };
        pauseMenuItem = pauseItem;
        pauseItem.CheckedChanged += (_, _) =>
        {
            _settings.PauseWhenInactive = pauseItem.Checked;
            _settingsManager.Save(_settings);
        };
        menu.Items.Add(pauseItem);

        var startItem = new ToolStripMenuItem("Windows起動時に開始")
        {
            CheckOnClick = true,
            Checked = _settings.StartWithWindows
        };
        startWithWindowsMenuItem = startItem;
        startItem.Click += async (_, _) =>
        {
            bool requested = startItem.Checked;
            bool applied = await _startupManager.SetEnabledAsync(requested);
            _settings.StartWithWindows = applied && requested;
            startItem.Checked = _settings.StartWithWindows;
            _settingsManager.Save(_settings);
        };
        menu.Items.Add(startItem);
        menu.Items.Add(new ToolStripSeparator());

        var claudeIntegrationStatus = new ToolStripMenuItem { Enabled = false };
        var claudeLastReceived = new ToolStripMenuItem { Enabled = false };
        menu.Items.Add(new ToolStripMenuItem("Claude Code連携")
        {
            DropDownItems =
            {
                claudeIntegrationStatus,
                claudeLastReceived,
                new ToolStripSeparator(),
                CreateClaudeConfigureItem(),
                CreateClaudeUnconfigureItem()
            }
        });
        var antigravityIntegration = new ToolStripMenuItem("Antigravity連携");
        var antigravityStatus = new ToolStripMenuItem { Enabled = false };
        antigravityIntegration.DropDownItems.Add(antigravityStatus);
        var configure = new ToolStripMenuItem("連携を設定");
        configure.Click += (_, _) => ChangeAntigravityIntegration(true);
        var unconfigure = new ToolStripMenuItem("連携を解除");
        unconfigure.Click += (_, _) => ChangeAntigravityIntegration(false);
        antigravityIntegration.DropDownItems.AddRange([configure, unconfigure,
            CreateBrowserItem("Antigravity CLIの連携案内を開く", "https://antigravity.google/docs/cli/statusline/")]);
        antigravityIntegration.DropDownOpening += (_, _) =>
            antigravityStatus.Text = FormatIntegrationStatus(_antigravityIntegration.GetStatus());
        menu.Items.Add(antigravityIntegration);
        menu.Opening += (_, _) =>
        {
            if (_isolatedTest) return;
            claudeIntegrationStatus.Text = $"状態: {FormatIntegrationStatus(_claudeIntegration.GetStatus())}";
            DateTimeOffset? receivedAt = _claudeProvider.GetLastReceivedAt();
            claudeLastReceived.Text = receivedAt is null
                ? "最終受信: なし"
                : $"最終受信: {receivedAt.Value:HH:mm:ss}";
        };

        var updateNow = new ToolStripMenuItem("今すぐ更新");
        updateNow.Click += (_, _) => _ = RefreshAllAsync(true);
        menu.Items.Add(updateNow);
        menu.Items.Add(CreateBrowserItem("Codex 使用量ページを開く", "https://chatgpt.com/codex/settings/usage"));
        menu.Items.Add(CreateBrowserItem("Claude 使用量ページを開く", "https://claude.ai/settings/usage"));
        menu.Items.Add(new ToolStripSeparator());
        var settings = new ToolStripMenuItem("設定...");
        settings.Click += (_, _) => OpenSettings();
        menu.Items.Add(settings);
        var exit = new ToolStripMenuItem("終了");
        exit.Click += (_, _) => ExitThread();
        menu.Items.Add(exit);

        menu.Opening += (_, _) =>
        {
            foreach (ToolStripMenuItem item in interval.DropDownItems)
            {
                item.Checked = (int)item.Tag! == _settings.UpdateIntervalMinutes;
            }
            foreach (ToolStripMenuItem item in visualStyle.DropDownItems)
            {
                item.Checked = (TrayIconVisualStyle)item.Tag! == _settings.IconVisualStyle;
            }
            foreach (ToolStripMenuItem item in iconFont.DropDownItems)
            {
                item.Checked = string.Equals((string)item.Tag!, _settings.IconFontFamily, StringComparison.OrdinalIgnoreCase);
            }
            _iconManager.RefreshStatusText();
        };
        return menu;
    }

    private void RefreshAntigravityMenu(ToolStripMenuItem menu)
    {
        foreach (ToolStripItem item in menu.DropDownItems.Cast<ToolStripItem>().ToArray()) item.Dispose();
        var windows = _latest.Values.Where(window => window.Provider == UsageProvider.Antigravity).ToArray();
        if (windows.Length == 0) menu.DropDownItems.Add("受信待ち").Enabled = false;
        foreach (var window in windows)
            menu.DropDownItems.Add(TrayIconManager.Describe(window, _settings.UpdateInterval)).Enabled = false;
    }

    private void ChangeAntigravityIntegration(bool enable)
    {
        string path = Environment.ProcessPath!;
        bool applied = enable ? _antigravityIntegration.Configure(path) : _antigravityIntegration.Unconfigure(path);
        string message = applied
            ? enable ? "Antigravity CLIを起動し、必要に応じて /usage で更新してください。" : "Antigravityの連携を解除しました。"
            : "設定を変更できませんでした。既存のstatusLineがある場合は、連携案内を参照してください。";
        MessageBox.Show(message, WindowTitle.Create("Antigravity連携"));
    }

    private ToolStripMenuItem BuildTrackingMenu()
    {
        var menu = new ToolStripMenuItem("通知・履歴");
        var threshold = new ToolStripMenuItem("使用率の通知");
        foreach (int? percent in new int?[] { null, 70, 80, 90, 95 })
        {
            var item = new ToolStripMenuItem(percent is null ? "OFF" : $"{percent}%") { Tag = percent };
            item.Click += (_, _) =>
            {
                _settings.NotifyUsedPercent = percent;
                _alerts.Reset();
                _settingsManager.Save(_settings);
            };
            threshold.DropDownItems.Add(item);
        }
        threshold.DropDownOpening += (_, _) =>
        {
            foreach (ToolStripMenuItem item in threshold.DropDownItems)
                item.Checked = (int?)item.Tag == _settings.NotifyUsedPercent;
        };
        var reset = new ToolStripMenuItem("リセットの通知") { CheckOnClick = true, Checked = _settings.NotifyReset };
        reset.Click += (_, _) =>
        {
            _settings.NotifyReset = reset.Checked;
            _alerts.Reset();
            _settingsManager.Save(_settings);
        };
        var history = new ToolStripMenuItem("残量履歴を保存（14日間）")
            { CheckOnClick = true, Checked = _settings.KeepQuotaHistory };
        history.Click += (_, _) =>
        {
            _settings.KeepQuotaHistory = history.Checked;
            _settingsManager.Save(_settings);
            _quotaForm?.Render();
        };
        var clear = new ToolStripMenuItem("履歴を削除");
        clear.Click += (_, _) =>
        {
            if (MessageBox.Show("保存した残量履歴を削除しますか？", WindowTitle.Create("履歴"),
                    MessageBoxButtons.YesNo) != DialogResult.Yes) return;
            try { _history.Clear(); _quotaForm?.Render(); }
            catch (IOException) { MessageBox.Show("履歴を削除できませんでした。", WindowTitle.Create("履歴")); }
            catch (UnauthorizedAccessException) { MessageBox.Show("履歴を削除できませんでした。", WindowTitle.Create("履歴")); }
        };
        menu.DropDownItems.AddRange([threshold, reset, history, clear]);
        return menu;
    }

    private void OpenQuotas(string? key = null)
    {
        if (_quotaForm is null || _quotaForm.IsDisposed)
        {
            _quotaForm = new QuotaListForm(() => _latest.Values.ToArray(),
                () => _settings.KeepQuotaHistory ? _history.Read(DateTimeOffset.Now) : [], _settings);
            _quotaForm.FormClosed += (_, _) => _quotaForm = null;
            _quotaForm.Show();
        }
        if (_quotaForm.WindowState == FormWindowState.Minimized)
            _quotaForm.WindowState = FormWindowState.Normal;
        _quotaForm.Render(key);
        _quotaForm.Activate();
    }

    private void AddVisualStyleItem(ToolStripMenuItem parent, string text, TrayIconVisualStyle visualStyle)
    {
        var item = new ToolStripMenuItem(text) { Tag = visualStyle };
        item.Click += (_, _) => SetIconAppearance(visualStyle, _settings.IconFontFamily);
        parent.DropDownItems.Add(item);
    }

    private void AddFontFamilyItem(ToolStripMenuItem parent, string fontFamily)
    {
        var item = new ToolStripMenuItem(fontFamily)
        {
            Tag = fontFamily,
            Font = new Font(fontFamily, SystemFonts.MenuFont?.Size ?? 9f)
        };
        item.Click += (_, _) => SetIconAppearance(_settings.IconVisualStyle, fontFamily);
        parent.DropDownItems.Add(item);
    }

    private void SetIconAppearance(TrayIconVisualStyle visualStyle, string fontFamily)
    {
        _settings.IconVisualStyle = visualStyle;
        _settings.IconFontFamily = fontFamily;
        _settings.Normalize();
        _settingsManager.Save(_settings);
        _iconManager.ApplyAppearance(_settings.IconVisualStyle, _settings.IconFontFamily);
    }

    private void AddVisibilityItem(ToolStripMenuItem parent, string text, TrayIconKind kind)
    {
        var item = new ToolStripMenuItem(text) { CheckOnClick = true, Checked = _iconManager.IsVisible(kind), Tag = kind };
        item.Click += (_, _) =>
        {
            if (_iconManager.TrySetVisibility(kind, item.Checked))
            {
                UpdateProviderDiagnostics(true);
            }
        };
        _iconManager.VisibilityStateChanged += (_, e) =>
        {
            if (e.Kind == kind)
            {
                item.Checked = e.IsVisible;
            }
        };
        parent.DropDownItems.Add(item);
    }

    private ToolStripMenuItem BuildDiagnosticsMenu()
    {
        var menu = new ToolStripMenuItem("接続状態");
        _codexDiagnosticItem = new ToolStripMenuItem("Codex: 確認中") { Enabled = false };
        _claudeDiagnosticItem = new ToolStripMenuItem("Claude Code: 確認中") { Enabled = false };
        _codexInstallItem = CreateBrowserItem("Codex CLIの導入案内を開く", "https://developers.openai.com/codex/");
        _claudeInstallItem = CreateBrowserItem("Claude Codeの導入案内を開く", "https://docs.anthropic.com/en/docs/claude-code/getting-started");
        _codexInstallItem.Visible = false;
        _claudeInstallItem.Visible = false;

        var refresh = new ToolStripMenuItem("再確認");
        refresh.Click += (_, _) => _ = RefreshAllAsync(true);
        menu.DropDownItems.Add(_codexDiagnosticItem);
        menu.DropDownItems.Add(_claudeDiagnosticItem);
        menu.DropDownItems.Add(new ToolStripSeparator());
        menu.DropDownItems.Add(_codexInstallItem);
        menu.DropDownItems.Add(_claudeInstallItem);
        menu.DropDownItems.Add(refresh);
        return menu;
    }

    private static ToolStripMenuItem CreateBrowserItem(string text, string url)
    {
        var item = new ToolStripMenuItem(text);
        item.Click += (_, _) =>
        {
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); }
            catch (Exception) { }
        };
        return item;
    }

    private ToolStripMenuItem CreateClaudeConfigureItem()
    {
        var item = new ToolStripMenuItem("連携を設定");
        item.Click += (_, _) =>
        {
            string executablePath = Environment.ProcessPath ?? "AgentTasktrayViewer.exe";
            string? approved = null;
            if (_claudeIntegration.GetStatus() == ClaudeIntegrationStatus.ExistingStatusLinePreserved)
            {
                var preview = _claudeIntegration.Preview(executablePath);
                if (preview is null)
                {
                    MessageBox.Show("引数のない単一EXEのみ、このメニューで併用できます。利用者ガイドの手動連携を参照してください。",
                        WindowTitle.Create("Claude Code連携"));
                    return;
                }
                if (MessageBox.Show($"変更前\n{preview.Value.Before}\n\n変更後\n{preview.Value.After}",
                        WindowTitle.Create("Claude Code連携の確認"), MessageBoxButtons.OKCancel) != DialogResult.OK) return;
                approved = preview.Value.Before;
            }
            if (_claudeIntegration.Configure(executablePath, approved))
            {
                _settings.ClaudeIntegrationEnabled = true;
                _settingsManager.Save(_settings);
            }
            else MessageBox.Show("連携設定を変更できませんでした。", WindowTitle.Create("Claude Code連携"));
        };
        return item;
    }

    private ToolStripMenuItem CreateClaudeUnconfigureItem()
    {
        var item = new ToolStripMenuItem("連携を解除");
        item.Click += (_, _) =>
        {
            string executablePath = Environment.ProcessPath ?? "AgentTasktrayViewer.exe";
            if (_claudeIntegration.Unconfigure(executablePath))
            {
                _settings.ClaudeIntegrationEnabled = false;
                _settingsManager.Save(_settings);
            }
        };
        return item;
    }

    private static string FormatIntegrationStatus(ClaudeIntegrationStatus status) => status switch
    {
        ClaudeIntegrationStatus.ConfiguredByAgentTasktrayViewer => "連携済み",
        ClaudeIntegrationStatus.ExistingStatusLinePreserved => "既存設定を維持中",
        _ => "未設定"
    };

    private void SetUpdateInterval(int minutes, ToolStripMenuItem intervalMenu)
    {
        _settings.UpdateIntervalMinutes = minutes;
        _settingsManager.Save(_settings);
        _updateTimer.Interval = (int)_settings.UpdateInterval.TotalMilliseconds;
        foreach (ToolStripMenuItem item in intervalMenu.DropDownItems)
        {
            item.Checked = (int)item.Tag! == minutes;
        }
    }

    private void OnVisibilityChanged(object? sender, EventArgs e)
    {
        _iconManager.CopyVisibilityTo(_settings);
        _settingsManager.Save(_settings);
    }

    private async Task InitializeAsync()
    {
        await RefreshAllAsync(true);
    }

    private async Task RefreshAllAsync(bool notify)
    {
        await UpdateAllAsync();
        UpdateProviderDiagnostics(notify);
    }

    private void UpdateProviderDiagnostics(bool notify)
    {
        if (_isolatedTest)
        {
            SetDiagnostic(_codexDiagnosticItem, "Codex CLI: 検出・更新済み", _codexInstallItem, false);
            SetDiagnostic(_claudeDiagnosticItem, "Claude Code: データ未受信", _claudeInstallItem, false);
            return;
        }
        UpdateCodexDiagnostics(notify);
        UpdateClaudeDiagnostics(notify);
    }

    private void UpdateCodexDiagnostics(bool notify)
    {
        if (!_iconManager.IsProviderVisible(UsageProvider.Codex))
        {
            if (_firstRun && _codexDefaultHidden && _codexExecutableLocator.Find() is null)
            {
                SetDiagnostic(_codexDiagnosticItem, "Codex CLI: 未検出（既定で非表示）", _codexInstallItem, true);
                if (notify && !_codexWarningShown)
                {
                    _codexWarningShown = true;
                    _iconManager.ShowWarning(UsageProvider.Codex, "Codex CLIが見つかりません", "Codexのアイコンは非表示にしました。接続状態メニューから導入案内を開けます。");
                }
                return;
            }
            SetDiagnostic(_codexDiagnosticItem, "Codex: アイコン非表示（確認対象外）", _codexInstallItem, false);
            return;
        }

        string? executablePath = _codexExecutableLocator.Find();
        if (executablePath is null)
        {
            SetDiagnostic(_codexDiagnosticItem, "Codex CLI: 未検出", _codexInstallItem, true);
            if (notify && !_codexWarningShown)
            {
                _codexWarningShown = true;
                _iconManager.ShowWarning(UsageProvider.Codex, "Codex CLIが見つかりません", "Codexの使用量を取得できません。接続状態メニューから導入案内を開けます。");
            }
            return;
        }

        if (!_codexDataAvailable)
        {
            SetDiagnostic(_codexDiagnosticItem, "Codex CLI: 検出済み・取得失敗", _codexInstallItem, true);
            if (notify && !_codexWarningShown)
            {
                _codexWarningShown = true;
                _iconManager.ShowWarning(UsageProvider.Codex, "Codexの使用量を取得できません", "Codex CLIは見つかりましたが、使用量情報を取得できませんでした。ログイン状態やCLIの更新を確認してください。");
            }
            return;
        }

        SetDiagnostic(_codexDiagnosticItem, "Codex CLI: 検出・更新済み", _codexInstallItem, false);
    }

    private void UpdateClaudeDiagnostics(bool notify)
    {
        if (!_iconManager.IsProviderVisible(UsageProvider.Claude))
        {
            if (_firstRun && _claudeDefaultHidden && _claudeCliLocator.Find() is null)
            {
                SetDiagnostic(_claudeDiagnosticItem, "Claude Code: CLI未検出（既定で非表示）", _claudeInstallItem, true);
                if (notify && !_claudeWarningShown)
                {
                    _claudeWarningShown = true;
                    _iconManager.ShowWarning(UsageProvider.Claude, "Claude Codeが見つかりません", "Claude Codeのアイコンは非表示にしました。接続状態メニューから導入案内を開けます。");
                }
                return;
            }
            SetDiagnostic(_claudeDiagnosticItem, "Claude Code: アイコン非表示（確認対象外）", _claudeInstallItem, false);
            return;
        }

        string? executablePath = _claudeCliLocator.Find();
        ClaudeIntegrationStatus integrationStatus = _claudeIntegration.GetStatus();
        if (executablePath is null && integrationStatus == ClaudeIntegrationStatus.NotConfigured)
        {
            SetDiagnostic(_claudeDiagnosticItem, "Claude Code: CLI未検出・未連携", _claudeInstallItem, true);
            if (notify && !_claudeWarningShown)
            {
                _claudeWarningShown = true;
                _iconManager.ShowWarning(UsageProvider.Claude, "Claude Codeが見つかりません", "Claude Codeを導入し、接続状態メニューから導入案内または連携設定を確認してください。");
            }
            return;
        }

        if (integrationStatus == ClaudeIntegrationStatus.NotConfigured)
        {
            SetDiagnostic(_claudeDiagnosticItem, "Claude Code: 連携未設定", _claudeInstallItem, true);
            if (notify && !_claudeWarningShown)
            {
                _claudeWarningShown = true;
                _iconManager.ShowWarning(UsageProvider.Claude, "Claude Code連携が未設定です", "Claude Code連携メニューからstatusLine連携を設定してください。");
            }
            return;
        }

        if (!_claudeDataAvailable)
        {
            SetDiagnostic(_claudeDiagnosticItem, "Claude Code: データ未受信", _claudeInstallItem, true);
            if (notify && !_claudeWarningShown)
            {
                _claudeWarningShown = true;
                _iconManager.ShowWarning(UsageProvider.Claude, "Claude Codeからデータを受信していません", "Claude Codeを起動してstatusLine連携を確認してください。");
            }
            return;
        }

        SetDiagnostic(_claudeDiagnosticItem, "Claude Code: 連携・更新済み", _claudeInstallItem, false);
    }

    private static void SetDiagnostic(ToolStripMenuItem? statusItem, string text, ToolStripMenuItem? installItem, bool showInstallItem)
    {
        if (statusItem is not null)
        {
            statusItem.Text = text;
        }
        if (installItem is not null)
        {
            installItem.Visible = showInstallItem;
        }
    }

    private void ApplyMissingProviderDefaults()
    {
        if (!_firstRun)
        {
            return;
        }

        if (_codexExecutableLocator.Find() is null)
        {
            _settings.ShowCodexFiveHour = false;
            _settings.ShowCodexWeekly = false;
            _codexDefaultHidden = true;
        }

        if (_claudeCliLocator.Find() is null)
        {
            _settings.ShowClaudeFiveHour = false;
            _settings.ShowClaudeWeekly = false;
            _claudeDefaultHidden = true;
        }
    }

    private void OpenSettings()
    {
        if (_settingsForm is not null && !_settingsForm.IsDisposed)
        {
            _settingsForm.WindowState = FormWindowState.Normal;
            _settingsForm.Activate();
            return;
        }

        _settingsForm = new SettingsForm(
            kind => _iconManager.IsVisible(kind),
            (kind, isVisible) =>
            {
                bool changed = _iconManager.TrySetVisibility(kind, isVisible);
                if (changed)
                {
                    UpdateProviderDiagnostics(true);
                }
                return changed;
            },
            () => _ = RefreshAllAsync(true),
            _settings.IconVisualStyle,
            _settings.IconFontFamily,
            _availableIconFontFamilies,
            visualStyle => SetIconAppearance(visualStyle, _settings.IconFontFamily),
            fontFamily => SetIconAppearance(_settings.IconVisualStyle, fontFamily));
        _settingsForm.FormClosed += (_, _) => _settingsForm = null;
        _settingsForm.Show();
        _settingsForm.BringToFront();
        _settingsForm.Activate();
    }

    private async Task UpdateAllAsync()
    {
        if (_isolatedTest)
        {
            var stamp = DateTimeOffset.Now;
            ApplyWindows(new[] {
                UsageWindow.Available(UsageProvider.Codex, UsageWindowType.FiveHour, 25, stamp.AddHours(5), stamp),
                UsageWindow.Available(UsageProvider.Codex, UsageWindowType.Weekly, 60, stamp.AddDays(7), stamp),
                UsageWindow.Unavailable(UsageProvider.Claude, UsageWindowType.FiveHour, stamp),
                UsageWindow.Unavailable(UsageProvider.Claude, UsageWindowType.Weekly, stamp),
                new UsageWindow(UsageProvider.Antigravity, UsageWindowType.ModelQuota,
                    10, stamp.AddHours(2), stamp, true, Bucket: "gemini-daily"),
                new UsageWindow(UsageProvider.Antigravity, UsageWindowType.ModelQuota,
                    85, stamp.AddHours(12), stamp, true, Bucket: "gemini-weekly") });
            return;
        }
        if (!await _updateGate.WaitAsync(0, _shutdown.Token))
        {
            return;
        }
        try
        {
            IReadOnlyList<UsageWindow> codex = await _codexProvider.GetUsageAsync(_shutdown.Token);
            _codexDataAvailable = codex.Any(window => window.IsAvailable);
            if (_isExiting) return;
            ApplyWindows(new[] { UsageWindowType.FiveHour, UsageWindowType.Weekly }.Select(type =>
                codex.FirstOrDefault(window => window.WindowType == type && window.IsAvailable) ??
                ((_latest.GetValueOrDefault($"Codex/{type}/") ?? UsageWindow.Unavailable(UsageProvider.Codex, type))
                    with { UpdateFailed = true })));
            RefreshReceivedQuotas();
        }
        catch (OperationCanceledException) when (_shutdown.IsCancellationRequested)
        {
        }
        finally
        {
            _updateGate.Release();
        }
    }

    private async Task UpdateCodexIfNeededAsync()
    {
        ActivityStatus status = _activityDetector.GetStatus(InactivityThreshold);
        if (_settings.PauseWhenInactive && status == ActivityStatus.Inactive)
        {
            _wasInactive = true;
            return;
        }
        await UpdateAllAsync();
        if (!_isExiting) UpdateProviderDiagnostics(false);
    }

    private void CheckActivity()
    {
        ActivityStatus status = _activityDetector.GetStatus(InactivityThreshold);
        if (status == ActivityStatus.Inactive)
        {
            _wasInactive = true;
        }
        else if (_wasInactive && status == ActivityStatus.Active)
        {
            _wasInactive = false;
            _ = UpdateCodexIfNeededAsync();
        }
    }

    private async Task OnClaudeUsageNotificationAsync()
    {
        if (_isExiting)
        {
            return;
        }
        _uiContext.Post(_ =>
        {
            if (!_isExiting)
            {
                RefreshReceivedQuotas();
                UpdateProviderDiagnostics(false);
            }
        }, null);
        await Task.CompletedTask;
    }

    private void ApplyWindows(IEnumerable<UsageWindow> windows)
    {
        var batch = windows.ToArray();
        var now = DateTimeOffset.Now;
        foreach (UsageWindow window in batch)
        {
            _latest[window.Key] = window;
            if (window.Provider != UsageProvider.Antigravity) _iconManager.Update(window);
            if ((_settings.NotifyUsedPercent is not null || _settings.NotifyReset) && !_isolatedTest &&
                _alerts.Observe(window, _settings, now) is { } notice)
                _iconManager.ShowWarning(window.Provider, TrayIconManager.NameOf(window), notice);
        }
        if (_settings.KeepQuotaHistory)
        {
            try { _history.Record(batch.Where(window => !window.IsStale(now, _settings.UpdateInterval)), now); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        var antigravity = _latest.Values.Where(window => window.Provider == UsageProvider.Antigravity)
            .OrderByDescending(window => window.HasPercentage && !window.IsStale(now, _settings.UpdateInterval))
            .ThenByDescending(window => window.HasPercentage).ThenByDescending(window => window.UsedPercent).FirstOrDefault();
        _iconManager.Update(antigravity ?? UsageWindow.Unavailable(UsageProvider.Antigravity, UsageWindowType.ModelQuota));
        _iconManager.RefreshFreshness();
        _iconManager.RefreshStatusText();
        _quotaForm?.Render();
    }

    private void RefreshReceivedQuotas()
    {
        var claude = _claudeProvider.LoadCachedUsage();
        _claudeDataAvailable = claude.Any(window => window.IsAvailable);
        var antigravity = _antigravity.Load();
        if (antigravity.Count > 0)
            foreach (string key in _latest.Values.Where(window => window.Provider == UsageProvider.Antigravity)
                         .Select(window => window.Key).ToArray())
                _latest.Remove(key);
        ApplyWindows(claude.Concat(antigravity));
    }

    private DateTimeOffset _lastHistoryPrune;
    private void PruneHistory()
    {
        var now = DateTimeOffset.Now;
        if (now - _lastHistoryPrune < TimeSpan.FromHours(1)) return;
        _lastHistoryPrune = now;
        try { _history.Prune(now); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        catch (System.Text.Json.JsonException) { }
    }
}
