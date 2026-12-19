using System.Text.Json;
using AgentTasktrayViewer;
using AgentTasktrayViewer.Core;

internal static class Program
{
    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern nint SendMessage(nint handle, int message, nint wParam, nint lParam);

    // 専用プロセスが所有する通知アイコンに限り、Explorerと同じマウス通知を送る。
    private static void ClickPublishedIcon(NotifyIcon icon)
    {
        var type = typeof(NotifyIcon);
        const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.NonPublic |
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static;
        icon.Visible = true;
        try
        {
            Application.DoEvents();
            var window = (NativeWindow)type.GetField("_window", flags)!.GetValue(icon)!;
            var id = (uint)type.GetField("_id", flags)!.GetValue(icon)!;
            var message = (int)type.GetField("WM_TRAYMOUSEMESSAGE", flags)!.GetValue(null)!;
            if (window.Handle == 0) throw new Exception("試験用アイコンの通知先がありません。");
            SendMessage(window.Handle, message, (nint)id, 0x0201);
            SendMessage(window.Handle, message, (nint)id, 0x0202);
            Application.DoEvents();
        }
        finally { icon.Visible = false; }
    }

    [STAThread]
    static int Main(string[] args)
    {
        var outputIndex = Array.IndexOf(args, "--output");
        if (outputIndex < 0 || outputIndex + 1 >= args.Length) return 2;
        var root = Path.GetFullPath(args[outputIndex + 1]);
        if (Directory.Exists(root)) { Console.Error.WriteLine("新しい専用出力先を指定してください。"); return 2; }
        var showIndex = Array.IndexOf(args, "--show");
        var scene = showIndex >= 0 && showIndex + 1 < args.Length ? args[showIndex + 1] : null;
        if (scene is not (null or "menu" or "codex" or "diagnostics" or "settings" or "icons")) return 2;
        Directory.CreateDirectory(root);
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        int checks = 0;
        void Check(bool ok, string why) { if (!ok) throw new Exception(why); checks++; }
        try
        {
            foreach (var (remaining, label, used) in new[]
            {
                (0d, "0", "100"), (0.1, "<1", ">99"), (0.5, "<1", ">99"), (1d, "1", "99"),
                (74.5, "75", "25"), (99d, "99", "1"), (99.9, ">99", "<1"), (100d, "100", "0")
            })
            {
                var window = UsageWindow.Available(UsageProvider.Codex, UsageWindowType.FiveHour, 100 - remaining, null);
                Check(QuotaDisplay.IconLabel(window) == label &&
                    TrayIconManager.Describe(window, TimeSpan.FromMinutes(1)).Contains($"残り{label}%（{used}%使用）"),
                    $"残量 {remaining}% のアイコンと使用率");
                using var icon = IconFactory.Create(window, Color.Blue, TrayIconVisualStyle.ColoredBackground, "Segoe UI");
            }
            var unknown = UsageWindow.Unavailable(UsageProvider.Antigravity, UsageWindowType.ModelQuota);
            var count = unknown with { IsAvailable = true, RemainingAmount = 7 };
            Check(QuotaDisplay.IconLabel(unknown) == "?" && QuotaDisplay.IconLabel(count) == "#" &&
                QuotaDisplay.Balance(count) == "残数 7", "未受信と残数を割合に変換しない");
            var now = new DateTimeOffset(new DateTime(2026, 12, 15, 0, 2, 0, DateTimeKind.Local));
            var interval = TimeSpan.FromMinutes(3);
            var recent = UsageWindow.Available(UsageProvider.Codex, UsageWindowType.FiveHour, 28, now.AddMinutes(145), now.AddMinutes(-3));
            Check(QuotaDisplay.LastUpdate(recent, interval, now) == "12/14 23:59（3分前）" &&
                QuotaDisplay.Reset(recent.ResetsAt, now) == "02:27（あと2時間25分）", "日付をまたぐ最終取得とリセット予定");
            Check(QuotaDisplay.Reset(now.AddSeconds(1), now) == "00:02（あと1分）" &&
                QuotaDisplay.Reset(now, now) == "00:02（経過・更新待ち）" &&
                QuotaDisplay.Reset(now.AddDays(1), now) == "12/16 00:02（あと24時間）", "予定直前・経過・翌日");
            Check(QuotaDisplay.LastUpdate(recent with { UpdateFailed = true }, interval, now) == "12/14 23:59（取得失敗）" &&
                QuotaDisplay.LastUpdate(unknown with { UpdateFailed = true }, interval, now) == "取得失敗",
                "失敗時は最後の成功時刻のみ表示");
            var old = recent with { Provider = UsageProvider.Claude, LastUpdatedAt = now.AddMinutes(-31) };
            Check(QuotaDisplay.LastUpdate(old, interval, now) == "12/14 23:31（古い情報）", "長時間受信なし");
            using (var staleForm = new QuotaListForm(() => [recent with { UpdateFailed = true }], () => [], new AppSettings()))
            {
                staleForm.Show();
                staleForm.Render();
                var row = staleForm.Controls.OfType<SplitContainer>().Single().Panel1.Controls.OfType<ListView>()
                    .Single().Items.Cast<ListViewItem>().Single(item => item.Name == recent.Key);
                Check(row.SubItems[1].Text == "前回値 72%" && row.SubItems[2].Text.Contains("取得失敗") &&
                    row.SubItems[4].Text == "—", "取得失敗時は前回値と明記しペースを隠す");
            }
            using var context = new TrayApplicationContext(new(true, root, true), isolatedTest: true);
            var menu = context.TestMenu;
            ToolStripMenuItem Item(string name) => menu.Items.OfType<ToolStripMenuItem>().Single(i => i.Text == name);
            var manager = new SettingsManager(root);
            Check(!Item("Windows起動時に開始").Enabled && !Item("Claude Code連携").Enabled, "外部設定操作を無効化");
            Check(!Item("Codex 使用量ページを開く").Enabled, "外部ページを開かない");
            Item("今すぐ更新").PerformClick();
            // 使用量と診断は架空の固定応答。CLIやネットワークを呼ばない。
            var visibility = Item("表示するアイコン").DropDownItems.OfType<ToolStripMenuItem>().ToArray();
            Check(visibility.Length == 5, "従来の4枠とAntigravityの表示切替");
            Item("集約アイコンで表示").PerformClick();
            Check(manager.Load().CombinedTrayIcon, "集約アイコンへの切替");
            Item("利用枠一覧").PerformClick();
            var quotas = Application.OpenForms.Cast<Form>().Single(form => form.Text.Contains("利用枠一覧"));
            var list = quotas.Controls.OfType<SplitContainer>().Single().Panel1.Controls.OfType<ListView>().Single();
            Check(list.Items.Cast<ListViewItem>().Any(row => row.Text.Contains("gemini-weekly") &&
                row.SubItems[1].Text.Contains("15%") && row.SubItems[2].Text.Contains("前") &&
                row.SubItems[3].Text.Contains("あと")), "Geminiの残量・最終受信とリセットまでの時間");
            Check(list.Items.Cast<ListViewItem>().Any(row => row.Text == "Claude 5時間" &&
                row.SubItems[1].Text == "—" && row.SubItems[2].Text == "受信待ち" && row.SubItems[3].Text == "—"),
                "未受信時は架空の残量・時刻を表示しない");
            var icons = context.TestIcons;
            bool tray = args.Contains("--tray");
            void ClickIcon(NotifyIcon icon, MouseButtons button = MouseButtons.Left)
            {
                if (tray && button == MouseButtons.Left) ClickPublishedIcon(icon);
                else icons.OnQuotaMouseClick(icon, new MouseEventArgs(button, 1, 0, 0, 0));
            }
            bool Selected(string name) => list.SelectedItems.Count == 1 && list.SelectedItems[0].Text == name &&
                list.FocusedItem == list.SelectedItems[0];
            var history = quotas.Controls.OfType<SplitContainer>().Single().Panel2.Controls.OfType<ListView>().Single();
            var keepHistory = menu.Items.OfType<ToolStripMenuItem>().SelectMany(item =>
                item.DropDownItems.OfType<ToolStripMenuItem>()).Single(item => item.Text == "残量履歴を保存（14日間）");
            keepHistory.PerformClick();
            Item("今すぐ更新").PerformClick();
            ClickIcon(icons.CombinedIcon);
            Check(Selected("Antigravity gemini-weekly") && history.Items.Count == 1 &&
                history.Items[0].SubItems[1].Text == "15%", "集約アイコンから代表枠の履歴へ");
            if (tray)
            {
                using var image = new Bitmap(quotas.Width, quotas.Height);
                quotas.DrawToBitmap(image, quotas.Bounds with { X = 0, Y = 0 });
                image.Save(Path.Combine(root, "quotas.png"));
                SendMessage(list.Handle, 0x0100, (nint)Keys.Home, 0);
                SendMessage(list.Handle, 0x0100, (nint)Keys.Down, 0);
                Check(list.Focused && Selected("Codex 週間") && history.Items[0].SubItems[1].Text == "40%",
                    "キーボードで枠と履歴を切り替え");
            }
            visibility[4].PerformClick();
            ClickIcon(icons.CombinedIcon);
            Check(Selected("Codex 週間") && history.Items[0].SubItems[1].Text == "40%", "集約対象の切替を反映");
            visibility[4].PerformClick();
            Item("集約アイコンで表示").PerformClick();
            string historyFile = Path.Combine(manager.ApplicationDataDirectory, "quota-history.json");
            var beforeHistory = File.ReadAllBytes(historyFile);
            var beforeSettings = File.ReadAllBytes(manager.SettingsPath);
            foreach (var (icon, name) in new[]
            {
                (icons.ClaudeWeeklyIcon, "Claude 週間"), (icons.ClaudeFiveHourIcon, "Claude 5時間"),
                (icons.CodexWeeklyIcon, "Codex 週間"), (icons.CodexFiveHourIcon, "Codex 5時間"),
                (icons.AntigravityIcon, "Antigravity gemini-weekly")
            })
            {
                ClickIcon(icon);
                Check(Selected(name) && icon.ContextMenuStrip == menu, $"{name} の行へ直接移動しメニューを維持");
            }
            Check(beforeHistory.SequenceEqual(File.ReadAllBytes(historyFile)) &&
                beforeSettings.SequenceEqual(File.ReadAllBytes(manager.SettingsPath)), "左クリックで設定・履歴の内容を変更しない");
            Item("今すぐ更新").PerformClick();
            ClickIcon(icons.CodexFiveHourIcon, MouseButtons.Right);
            Check(Selected("Antigravity gemini-weekly") && history.Items[0].SubItems[1].Text == "15%",
                "定期描画相当の更新や右クリックで別枠に移らない");
            quotas.Close();
            ClickIcon(icons.CodexWeeklyIcon);
            using (var reopened = Application.OpenForms.OfType<QuotaListForm>().Single())
            {
                var split = reopened.Controls.OfType<SplitContainer>().Single();
                list = split.Panel1.Controls.OfType<ListView>().Single();
                history = split.Panel2.Controls.OfType<ListView>().Single();
                Check(Selected("Codex 週間"), "閉じた一覧を指定枠で再表示");
                reopened.Render("Antigravity/ModelQuota/removed");
                reopened.Render();
                Check(list.SelectedItems.Count == 0 && history.Items.Count == 0, "消えた枠の履歴を別枠で置き換えない");
                reopened.Close();
            }
            keepHistory.PerformClick();
            Item("集約アイコンで表示").PerformClick();
            visibility[0].PerformClick();
            Check(!manager.Load().ShowCodexFiveHour, "表示OFFの専用設定保存");
            visibility[0].PerformClick();
            Check(manager.Load().ShowCodexFiveHour, "表示ONの専用設定保存");
            Item("更新間隔").DropDownItems.OfType<ToolStripMenuItem>().Single(i => i.Text == "3分").PerformClick();
            Check(manager.Load().UpdateIntervalMinutes == 3, "更新間隔の保存");
            Item("アイコンスタイル").DropDownItems.OfType<ToolStripMenuItem>().First().PerformClick();
            Check(manager.Load().IconVisualStyle == TrayIconVisualStyle.ColoredBackground, "表示形式の保存");
            Item("設定...").PerformClick();
            Check(context.TestSettings?.Visible == true, "実設定画面を開く");
            context.TestSettings!.Close();
            using var owner = new Form { Text = WindowTitle.Create("操作確認"), Size = new Size(740, 600), StartPosition = FormStartPosition.CenterScreen };
            context.ThreadExit += (_, _) => owner.Close();
            owner.Show();
            menu.Show(owner, new Point(20, 45));
            Application.DoEvents();
            Check(Item("Codex").DropDownItems[0].Text!.Contains("残り75%"), "使用率を残量へ変換");
            Check(Item("Claude").DropDownItems[0].Text!.Contains("残り?%"), "未受信を未知として表示");
            Check(Item("更新間隔").DropDownItems.OfType<ToolStripMenuItem>().Single(i => i.Text == "3分").Checked, "メニュー再表示時の選択保持");
            menu.Close(); owner.Hide();
            File.WriteAllText(Path.Combine(root, "result.json"), JsonSerializer.Serialize(new { passed = true, checks, tray, isolated = true, liveProviderCalled = false, osStartupChanged = false }, new JsonSerializerOptions { WriteIndented = true }));
            Console.WriteLine($"PASS {checks}");
            if (scene == "settings") { Item("設定...").PerformClick(); Application.Run(context.TestSettings!); }
            else if (scene == "icons")
            {
                using var preview = new Form { Text = WindowTitle.Create("アイコン表示例"), ClientSize = new Size(580, 260), StartPosition = FormStartPosition.CenterScreen };
                var table = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 5, RowCount = 3, Padding = new Padding(16) };
                table.Controls.Add(new Label { Text = "残量", AutoSize = true }, 0, 0);
                var values = new double?[] { 25, 75, 95, null };
                for (int i = 0; i < 4; i++) table.Controls.Add(new Label { Text = values[i] is double v ? $"{100-v}%" : "取得前", AutoSize = true }, i+1, 0);
                var bitmaps = new List<Bitmap>();
                foreach (var style in Enum.GetValues<TrayIconVisualStyle>())
                {
                    int row = style == TrayIconVisualStyle.ColoredBackground ? 1 : 2;
                    table.Controls.Add(new Label { Text = row == 1 ? "背景色版" : "文字色版", AutoSize = true }, 0, row);
                    for (int i = 0; i < 4; i++)
                    {
                        var window = values[i] is double value ? UsageWindow.Available(UsageProvider.Codex, UsageWindowType.FiveHour, value, null) : UsageWindow.Unavailable(UsageProvider.Codex, UsageWindowType.FiveHour);
                        using var icon = IconFactory.Create(window, Color.FromArgb(37,99,235), style, "Segoe UI");
                        var bitmap = icon.ToBitmap(); bitmaps.Add(bitmap);
                        table.Controls.Add(new PictureBox { Image = bitmap, Size = new Size(64,64), SizeMode = PictureBoxSizeMode.CenterImage }, i+1, row);
                    }
                }
                preview.Controls.Add(table); Application.Run(preview); foreach (var bitmap in bitmaps) bitmap.Dispose();
            }
            else if (scene != null)
            {
                // 初回Show後なので、再表示はVisibleChangedで一度だけ行う。
                owner.VisibleChanged += (_, _) => { if (!owner.Visible) return; menu.AutoClose=false; menu.Show(owner,new Point(20,45)); if(scene!="menu") Item(scene=="codex"?"Codex":"接続状態").ShowDropDown(); };
                Application.Run(owner);
            }
            context.ExitThread();
            return 0;
        }
        catch(Exception error) { Console.Error.WriteLine(error.Message); return 1; }
    }
}
