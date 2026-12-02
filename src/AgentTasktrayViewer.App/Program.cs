using AgentTasktrayViewer.Core;
using System.Diagnostics;
using System.Text;

namespace AgentTasktrayViewer;

internal static class Program
{
    private static string? _settingsDirectory;
    [STAThread]
    private static void Main(string[] args)
    {
        if (args.FirstOrDefault() is "--claude-statusline" or "--antigravity-statusline" or "--configure-antigravity")
        {
            try { Environment.ExitCode = RunIntegrationAsync(args).GetAwaiter().GetResult(); }
            catch (Exception) { Environment.ExitCode = 1; }
            return;
        }
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            WriteCrashLog("AppDomain.UnhandledException", e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            WriteCrashLog("TaskScheduler.UnobservedTaskException", e.Exception);
            e.SetObserved();
        };

        try
        {
            Run(args);
        }
        catch (Exception exception)
        {
            WriteCrashLog("Program.Main", exception);
            MessageBox.Show(
                $"起動中にエラーが発生しました。詳細を次のログへ記録しました。\n\n{GetLogPath()}\n\n{exception.Message}",
                WindowTitle.Create("エラー"),
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
    }

    private static void Run(string[] args)
    {
        var options = LaunchOptions.Parse(args);
        _settingsDirectory = options.SettingsDirectory;
        using var mutex = new Mutex(true, "AgentTasktrayViewer.NormalMode", out bool createdNew);
        if (!createdNew)
        {
            if (!options.Hidden)
                KotorinToys.Integration.ManagementEndpoint.ShowExisting("agent-tasktray-viewer");
            return;
        }

        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
        ApplicationConfiguration.Initialize();
        try
        {
            Application.Run(new TrayApplicationContext(options));
        }
        finally { mutex.ReleaseMutex(); }
    }

    private static async Task<int> RunIntegrationAsync(string[] args)
    {
        if (args[0] == "--configure-antigravity")
            return args.Length == 1 && new ClaudeIntegrationManager(antigravity: true).Configure(Environment.ProcessPath!) ? 0 : 1;

        bool antigravity = args[0] == "--antigravity-statusline";
        string? directory = null;
        string? forwardExe = null;
        for (int i = 1; i < args.Length; i += 2)
        {
            if (i + 1 == args.Length) return 2;
            if (args[i] == "--settings-dir") directory = Path.GetFullPath(args[i + 1]);
            else if (!antigravity && args[i] == "--forward-exe")
                forwardExe = Encoding.UTF8.GetString(Convert.FromBase64String(args[i + 1]));
            else return 2;
        }

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        using var input = new StreamReader(Console.OpenStandardInput(), Encoding.UTF8);
        char[] buffer = new char[1_048_577];
        int count = await input.ReadBlockAsync(buffer.AsMemory(), timeout.Token);
        if (count == buffer.Length) return 2;
        string json = new(buffer, 0, count);
        var settings = new SettingsManager(directory);
        var notifier = directory is null ? new NamedPipeClaudeUsageNotifier() : null;
        Task receive = antigravity
            ? ReceiveAntigravityAsync(settings.ApplicationDataDirectory, json, notifier)
            : new ClaudeStatusLineReceiver(settings.ApplicationDataDirectory, notifier).ReceiveAsync(new StringReader(json));

        if (forwardExe is null)
        {
            await receive;
            return 0;
        }

        // 既存コマンドをシェルで再解釈せず、入力・出力・終了コードを引き継ぐ。
        if (!ClaudeIntegrationManager.IsForwardableExe(forwardExe)) return 2;
        using var process = Process.Start(new ProcessStartInfo(forwardExe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            StandardInputEncoding = new UTF8Encoding(false)
        }) ?? throw new InvalidOperationException();
        try
        {
            try { await process.StandardInput.WriteAsync(json.AsMemory(), timeout.Token); }
            catch (IOException) { }
            try { process.StandardInput.Close(); }
            catch (IOException) { }
            await process.WaitForExitAsync(timeout.Token);
            try { await receive; }
            catch (Exception) { /* 受信の失敗で元の終了コードを上書きしない。 */ }
            return process.ExitCode;
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            return 1;
        }
    }

    private static async Task ReceiveAntigravityAsync(string directory, string json, IClaudeUsageUpdateNotifier? notifier)
    {
        if (new AntigravityQuota(directory).Receive(json) && notifier is not null)
            await notifier.NotifyAsync();
    }

    private static void WriteCrashLog(string source, Exception? exception)
    {
        try
        {
            string path = GetLogPath();
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.AppendAllText(path,
                $"{DateTimeOffset.Now:O} [ERROR] {source}{Environment.NewLine}" +
                $"{exception?.ToString() ?? "Unknown exception"}{Environment.NewLine}");
        }
        catch
        {
            // 障害記録の失敗によって二次障害を起こさない。
        }
    }

    private static string GetLogPath() => Path.Combine(
        _settingsDirectory ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AgentTasktrayViewer"),
        "app.log");
}
