using AgentTasktrayViewer.Core;

namespace AgentTasktrayViewer;

internal sealed class QuotaListForm : Form
{
    private readonly Func<IReadOnlyList<UsageWindow>> _windows;
    private readonly Func<IReadOnlyList<QuotaSample>> _history;
    private readonly AppSettings _settings;
    private readonly ListView _list = new()
    {
        Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HideSelection = false, MultiSelect = false
    };
    private readonly ListView _samples = new()
    {
        Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true
    };
    private IReadOnlyList<QuotaSample> _currentSamples = [];

    public QuotaListForm(Func<IReadOnlyList<UsageWindow>> windows,
        Func<IReadOnlyList<QuotaSample>> history, AppSettings settings)
    {
        _windows = windows;
        _history = history;
        _settings = settings;
        Text = WindowTitle.Create("利用枠一覧");
        ClientSize = new Size(1000, 460);
        MinimumSize = new Size(540, 220);
        StartPosition = FormStartPosition.CenterScreen;
        _list.Columns.Add("利用枠", 235);
        _list.Columns.Add("残量", 175);
        _list.Columns.Add("最終取得・受信", 180);
        _list.Columns.Add("リセット予定", 220);
        _list.Columns.Add("消費ペース（参考）", 170);
        _samples.Columns.Add("選択した枠の履歴（新しい順）", 240);
        _samples.Columns.Add("残量", 145);
        _samples.Columns.Add("当時のリセット予定", 210);
        var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal };
        split.Panel1.Controls.Add(_list);
        split.Panel2.Controls.Add(_samples);
        Controls.Add(split);
        Shown += (_, _) => split.SplitterDistance = split.Height / 2;
        _list.SelectedIndexChanged += (_, _) => RenderSamples();
    }

    public void Render(string? requestedKey = null)
    {
        var samples = _history();
        _currentSamples = samples;
        var now = DateTimeOffset.Now;
        var windows = _windows().ToList();
        foreach (var provider in new[] { UsageProvider.Codex, UsageProvider.Claude })
            foreach (var type in new[] { UsageWindowType.FiveHour, UsageWindowType.Weekly })
                if (!windows.Any(window => window.Provider == provider && window.WindowType == type))
                    windows.Add(UsageWindow.Unavailable(provider, type));
        if (!windows.Any(window => window.Provider == UsageProvider.Antigravity))
            windows.Add(UsageWindow.Unavailable(UsageProvider.Antigravity, UsageWindowType.ModelQuota));

        bool firstOpen = _list.Items.Count == 0 && requestedKey is null;
        string? selected = requestedKey ?? (_list.SelectedItems.Count > 0 ? _list.SelectedItems[0].Name : null);
        ListViewItem? target = null;
        _list.BeginUpdate();
        try
        {
            _list.Items.Clear();
            foreach (var window in windows.OrderBy(x => x.Provider).ThenBy(x => x.WindowType).ThenBy(x => x.Bucket))
            {
                bool stale = window.IsStale(now, _settings.UpdateInterval);
                var pace = stale ? null : QuotaHistory.Pace(window, samples);
                string balance = !window.IsAvailable ? "—" : !stale ? QuotaDisplay.Balance(window) :
                    window.HasPercentage ? $"前回値 {QuotaDisplay.IconLabel(window)}%" : $"前回値 {QuotaDisplay.Balance(window)}";
                var row = new ListViewItem([
                    TrayIconManager.NameOf(window), balance,
                    QuotaDisplay.LastUpdate(window, _settings.UpdateInterval, now),
                    QuotaDisplay.Reset(window.ResetsAt, now),
                    pace is double rate ? $"1時間に {rate:0.#} ポイント" : "—"
                ]) { Name = window.Key };
                _list.Items.Add(row);
                if (row.Name == selected || (firstOpen && target is null)) target = row;
            }
        }
        finally { _list.EndUpdate(); }
        if (target is not null)
        {
            target.Selected = true;
            target.Focused = true;
            if (requestedKey is not null) _list.Focus();
            target.EnsureVisible();
        }
        else RenderSamples();
    }

    private void RenderSamples()
    {
        string? key = _list.SelectedItems.Count > 0 ? _list.SelectedItems[0].Name : null;
        _samples.BeginUpdate();
        try
        {
            _samples.Items.Clear();
            foreach (var sample in _currentSamples.Where(sample => sample.Key == key)
                         .OrderByDescending(sample => sample.ObservedAt).Take(1000))
                _samples.Items.Add(new ListViewItem([
                    $"{sample.ObservedAt.ToLocalTime():M/d HH:mm}",
                    $"{100 - sample.Used:0.#}%",
                    sample.Reset?.ToLocalTime().ToString("M/d HH:mm") ?? "不明"
                ]));
        }
        finally { _samples.EndUpdate(); }
    }
}
