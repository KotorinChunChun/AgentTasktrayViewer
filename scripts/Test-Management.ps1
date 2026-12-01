#requires -Version 7.0
[CmdletBinding()]
param([string]$Output, [string]$ExecutablePath, [string]$ExpectedVersion, [switch]$PreserveFixture,
    [ValidateRange(20, 300)][int]$StartupTimeoutSeconds = 120)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
if (!$Output) { $Output = Join-Path $root ('dev/history/v0.0.1/logs/management-' + [guid]::NewGuid().ToString('N')) }
$Output = [IO.Path]::GetFullPath($Output)
if (Test-Path -LiteralPath $Output) { throw '新しい専用出力先を指定してください。' }
if (@(Get-Process -Name AgentTasktrayViewer -ErrorAction SilentlyContinue).Count) {
    throw '既存アプリが起動中です。試験は開始せず、既存プロセスを保持します。'
}
$executable = if ($ExecutablePath) { [IO.Path]::GetFullPath($ExecutablePath) } else { Join-Path $root 'src/AgentTasktrayViewer.App/bin/Debug/net10.0-windows10.0.19041.0/AgentTasktrayViewer.exe' }
if (!$ExpectedVersion) { $ExpectedVersion = (Get-Content (Join-Path $root 'tool.json') -Raw | ConvertFrom-Json).version }
if (!(Test-Path -LiteralPath $executable)) { throw '先にDebugビルドを実行してください。' }
New-Item -ItemType Directory -Path $Output | Out-Null
$settings = Join-Path $Output 'settings'
if ($PreserveFixture) {
    New-Item -ItemType Directory -Path $settings | Out-Null
    @{ ShowCodexFiveHour=$false; ShowCodexWeekly=$false; ShowClaudeFiveHour=$false; ShowClaudeWeekly=$false;
       UpdateIntervalMinutes=3; IconFontFamily='Arial'; PauseWhenInactive=$false; StartWithWindows=$false } |
        ConvertTo-Json | Set-Content (Join-Path $settings 'settings.json') -Encoding utf8
    Set-Content (Join-Path $settings 'history-fixture.txt') '隔離試験の既存データ' -Encoding utf8
    $historyHash = (Get-FileHash (Join-Path $settings 'history-fixture.txt')).Hash
    @{ FiveHour=@{ UsedPercentage=25; ResetsAt=1700000000 }; SevenDay=@{ UsedPercentage=40; ResetsAt=1700100000 };
       ReceivedAt='2026-12-01T00:00:00+00:00' } | ConvertTo-Json -Depth 5 |
        Set-Content (Join-Path $settings 'claude-usage-cache.json') -Encoding utf8
    $cacheHash = (Get-FileHash (Join-Path $settings 'claude-usage-cache.json')).Hash
}
$normalSettings = Join-Path ([Environment]::GetFolderPath('ApplicationData')) 'AgentTasktrayViewer/settings.json'
function SettingsHash {
    if (Test-Path -LiteralPath $normalSettings) { return (Get-FileHash -LiteralPath $normalSettings -Algorithm SHA256).Hash }
    return 'absent'
}
$before = SettingsHash
$pipeName = 'KotorinToys.' + [Security.Principal.WindowsIdentity]::GetCurrent().User.Value + '.agent-tasktray-viewer'
function RequestOnce([string]$command, [int]$expectedPid = 0) {
    $pipe = [IO.Pipes.NamedPipeClientStream]::new('.', $pipeName, [IO.Pipes.PipeDirection]::InOut,
        [IO.Pipes.PipeOptions]::Asynchronous -bor [IO.Pipes.PipeOptions]::CurrentUserOnly)
    try {
        $pipe.Connect(2000)
        $reader = [IO.StreamReader]::new($pipe, [Text.UTF8Encoding]::new($false), $false, 1024, $true)
        $writer = [IO.StreamWriter]::new($pipe, [Text.UTF8Encoding]::new($false), 1024, $true)
        try {
            $writer.AutoFlush = $true
            $writer.WriteLine((@{ command = $command; expectedPid = $expectedPid; requestId = [guid]::NewGuid().ToString('N') } | ConvertTo-Json -Compress))
            $line = $reader.ReadLineAsync().WaitAsync([TimeSpan]::FromSeconds(3)).GetAwaiter().GetResult()
            if (!$line) { throw [IO.IOException]::new('管理窓口が応答期限までに結果を返しませんでした。') }
            return $line | ConvertFrom-Json
        }
        finally { $writer.Dispose(); $reader.Dispose() }
    }
    finally { $pipe.Dispose() }
}
function Request([string]$command, [int]$expectedPid = 0) {
    # 再実行しても状態を重複変更しない照会・表示だけを再試行する。終了要求は再送しない。
    $attempts = if ($command -in @('status','show')) { 4 } else { 1 }
    for ($attempt = 1; $attempt -le $attempts; $attempt++) {
        try { return RequestOnce $command $expectedPid }
        catch {
            if ($attempt -eq $attempts) { throw }
            Write-Warning "管理要求 $command の応答待ちを再試行します ($attempt/$attempts)。"
            Start-Sleep -Milliseconds 100
        }
    }
}
$script:checks = 0
function Check([bool]$value, [string]$message) {
    if (!$value) { throw $message }
    $script:checks++
    Write-Host ('PASS: ' + $message)
}
function Start-TestProcess {
    $start = [Diagnostics.ProcessStartInfo]::new($executable)
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.WorkingDirectory = $root
    foreach ($argument in @('--startup', '--launch-origin', 'host_manual', '--settings-dir', $settings, '--passive')) {
        $start.ArgumentList.Add($argument)
    }
    return [Diagnostics.Process]::Start($start)
}
$owned = Start-TestProcess
try {
    $reply = $null
    $deadline = [DateTime]::UtcNow.AddSeconds($StartupTimeoutSeconds)
    while ([DateTime]::UtcNow -lt $deadline -and !$owned.HasExited) {
        try { $reply = Request status $owned.Id; if ($reply.ready) { break } } catch { }
        Start-Sleep -Milliseconds 100
    }
    Check ($null -ne $reply -and $reply.ready -and $reply.pid -eq $owned.Id) '起動したPIDから準備完了を取得'
    $owned.Refresh()
    Check ([string]::Equals($owned.MainModule.FileName, $executable, [StringComparison]::OrdinalIgnoreCase)) '実行ファイルの配置が一致'
    Check ($owned.SessionId -eq [Diagnostics.Process]::GetCurrentProcess().SessionId) '対話セッションが一致'
    Check ($reply.protocolVersion -eq 2 -and $reply.version -ceq $ExpectedVersion -and $reply.launchOrigin -eq 'host_manual') '管理契約・製品版・起動経路が一致'
    $pe = [Diagnostics.FileVersionInfo]::GetVersionInfo($executable)
    Check ($pe.ProductVersion.Split('+')[0] -ceq $ExpectedVersion) 'EXE製品版がIPCと一致'
    $numericVersion = if ($ExpectedVersion.Split('.').Count -eq 3) { "$ExpectedVersion.0" } else { $ExpectedVersion }
    Check ($pe.FileVersion -ceq $numericVersion) 'EXEファイル版の第4成分を保持'
    Check (($reply.capabilities -join ',') -eq 'status,show,stop') '状態取得・表示・停止に対応'
    Check ($owned.MainWindowHandle -eq [IntPtr]::Zero) 'startupでは設定画面を表示しない'
    Check ((Request show ($owned.Id + 1)).result -eq 'refused') '誤PIDの表示を拒否'
    Check ((Request stop ($owned.Id + 1)).result -eq 'refused') '誤PIDの停止を拒否'
    $duplicate = Start-TestProcess
    try {
        Check ($duplicate.WaitForExit(10000) -and $duplicate.ExitCode -eq 0) '無表示の二重起動は正常終了'
    }
    finally { $duplicate.Dispose() }
    Check ((Request status $owned.Id).pid -eq $owned.Id) '既存PIDを維持'
    Check ((Request show $owned.Id).result -eq 'completed') '設定画面表示を完了'
    $shownDeadline = [DateTime]::UtcNow.AddSeconds(3)
    do { $owned.Refresh(); if ($owned.MainWindowHandle -ne [IntPtr]::Zero) { break }; Start-Sleep -Milliseconds 50 }
    while ([DateTime]::UtcNow -lt $shownDeadline)
    Check ($owned.MainWindowHandle -ne [IntPtr]::Zero -and $owned.MainWindowTitle -ceq "設定 - AgentTasktrayViewer - ver $ExpectedVersion") '設定画面のハンドルとタイトルを確認'
    Check ((Request stop $owned.Id).result -eq 'accepted') '正常終了要求を受理'
    Check ($owned.WaitForExit(10000) -and $owned.ExitCode -eq 0) '正常終了をプロセスで確認'
    Check (Test-Path -LiteralPath (Join-Path $settings 'settings.json')) '隔離設定を保存'
    Check (!(Get-Content (Join-Path $settings 'settings.json') -Raw | ConvertFrom-Json).StartWithWindows) '新規自動起動はOFF'
    Check ((SettingsHash) -eq $before) '通常利用者の設定を保持'
    Check (!(Test-Path -LiteralPath (Join-Path $settings 'app.log'))) 'クラッシュログなし'
    if ($PreserveFixture) {
        $saved = Get-Content (Join-Path $settings 'settings.json') -Raw | ConvertFrom-Json
        Check ($saved.UpdateIntervalMinutes -eq 3 -and $saved.IconFontFamily -ceq 'Arial' -and !$saved.PauseWhenInactive) '既存の隔離設定を保持'
        Check ((Get-FileHash (Join-Path $settings 'history-fixture.txt')).Hash -ceq $historyHash) '既存の隔離履歴を保持'
        Check ((Get-FileHash (Join-Path $settings 'claude-usage-cache.json')).Hash -ceq $cacheHash) '既存の使用量キャッシュを保持'
    }
    @{ passed = $true; checks = $script:checks; isolated = $true } | ConvertTo-Json |
        Out-File -LiteralPath (Join-Path $Output 'result.json') -Encoding utf8
}
finally {
    if (!$owned.HasExited) {
        try { $null = Request stop $owned.Id; $null = $owned.WaitForExit(10000) }
        catch { Write-Warning '試験用プロセスの正常終了を確認できませんでした。' }
    }
    $owned.Dispose()
}
