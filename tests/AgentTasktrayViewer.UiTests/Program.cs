using System.Text.Json;
using AgentTasktrayViewer;
using AgentTasktrayViewer.Core;

internal static class Program
{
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
            quotas.Close();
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
            File.WriteAllText(Path.Combine(root, "result.json"), JsonSerializer.Serialize(new { passed = true, checks, isolated = true, liveProviderCalled = false, osStartupChanged = false }, new JsonSerializerOptions { WriteIndented = true }));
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
