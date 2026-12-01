#requires -Version 7.0
[CmdletBinding()]
param([string]$Output, [string]$BuildRoot,
    [ValidateSet('0.0.1','0.0.1.1','0.0.1.2')][string[]]$Versions = @('0.0.1','0.0.1.1','0.0.1.2'))

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
if (!$Output) { $Output = Join-Path $root ('dev/history/v0.0.1/logs/corrected-release-' + [guid]::NewGuid().ToString('N')) }
$Output = [IO.Path]::GetFullPath($Output)
if (Test-Path -LiteralPath $Output) { throw '新しい専用出力先を指定してください。' }
if (@(Get-Process AgentTasktrayViewer -ErrorAction SilentlyContinue).Count) { throw '既存アプリが起動中です。設定とプロセスを保持して中止します。' }
New-Item -ItemType Directory -Path $Output | Out-Null
Import-Module (Join-Path $PSScriptRoot 'ReleaseVersion.psm1') -Force
$checks = 0
function Check([bool]$value, [string]$message) {
    if (!$value) { throw $message }
    $script:checks++
    Write-Host "PASS: $message"
}
$definitionFile = Join-Path $root 'tool.json'
$propertiesFile = Join-Path $root 'Directory.Build.props'
$definitionHash = (Get-FileHash $definitionFile).Hash
$propertiesHash = (Get-FileHash $propertiesFile).Hash
Check ((Get-NextCorrectionVersion '0.0.1') -ceq '0.0.1.1') '3成分の初回訂正は第4成分1'
Check ((Get-NextCorrectionVersion '0.0.1.7') -ceq '0.0.1.8') '既存の第4成分を1増やす'
foreach ($invalid in @('0.1','v0.0.1','0.0.1-beta','0.0.1.1.2','0.0.1.65536','01.2.3','1.2.999999999999')) {
    $rejected = $false
    try { $null = Get-ReleaseVersionInfo $invalid } catch { $rejected = $true }
    Check $rejected "不正な製品版を拒否: $invalid"
}
$overflow = $false
try { $null = Get-NextCorrectionVersion '0.0.1.65535' } catch { $overflow = $true }
Check $overflow 'MSIXの第4成分上限を超える訂正は拒否'
$initial = & (Join-Path $PSScriptRoot 'publish-msix.ps1') -PlanOnly -Version '0.0.1'
[xml]$initialManifest = $initial.Manifest
$configuration = Get-Content (Join-Path $root 'packaging/msix/development.json') -Raw | ConvertFrom-Json
foreach ($version in $Versions) {
    $run = Join-Path $Output $version
    New-Item -ItemType Directory -Path $run | Out-Null
    $plan = & (Join-Path $PSScriptRoot 'publish-msix.ps1') -PlanOnly -Version $version
    [xml]$manifest = $plan.Manifest
    $expected = if ($version -ceq '0.0.1') { '0.0.1.0' } else { $version }
    Check ($plan.Version.ProductVersion -ceq $version -and $plan.Version.PackageVersion -ceq $expected -and $manifest.Package.Identity.Version -ceq $expected) "$version の製品版とMSIX版を保持"
    Check ($plan.Tool.version -ceq $version -and $plan.Version.Tag -ceq "v$version" -and $plan.Version.PackageFileName -ceq "AgentTasktrayViewer_v$version.msix") "$version の管理定義・タグ・配布物名が一致"
    Check ($plan.Tool.appId -ceq $initial.Tool.appId -and $manifest.Package.Identity.Name -ceq $configuration.IdentityName -and $manifest.Package.Identity.Publisher -ceq $configuration.Publisher) "$version のAppId・Identity・Publisherを保持"
    Check ($manifest.Package.Applications.Application.Id -ceq $initialManifest.Package.Applications.Application.Id -and $plan.Version.ReleaseBranch -ceq 'v0.0.1') "$version のApplicationIdと修正ブランチを保持"
    $build = if ($BuildRoot) { Join-Path ([IO.Path]::GetFullPath($BuildRoot)) "$version/build" } else { Join-Path $run 'build' }
    dotnet build (Join-Path $root 'AgentTasktrayViewer.sln') -c Debug --artifacts-path $build "-p:VersionPrefix=$version" -m:1 -nr:false -p:UseSharedCompilation=false
    if ($LASTEXITCODE) { throw "ビルド失敗: $version" }
    dotnet test (Join-Path $root 'tests/AgentTasktrayViewer.Core.Tests/AgentTasktrayViewer.Core.Tests.csproj') -c Debug --artifacts-path $build "-p:VersionPrefix=$version" --no-build
    if ($LASTEXITCODE) { throw "単体試験失敗: $version" }
    $executable = Join-Path $build 'bin/AgentTasktrayViewer.App/debug/AgentTasktrayViewer.exe'
    & (Join-Path $PSScriptRoot 'Test-Management.ps1') -ExecutablePath $executable -ExpectedVersion $version -PreserveFixture -Output (Join-Path $run 'management')
    if ($LASTEXITCODE) { throw "管理試験失敗: $version" }
    dotnet build (Join-Path $root 'tests/AgentTasktrayViewer.UiTests/AgentTasktrayViewer.UiTests.csproj') -c Debug --artifacts-path $build "-p:VersionPrefix=$version" -m:1 -nr:false -p:UseSharedCompilation=false
    if ($LASTEXITCODE) { throw "UI試験のビルド失敗: $version" }
    & (Join-Path $build 'bin/AgentTasktrayViewer.UiTests/debug/AgentTasktrayViewer.UiTests.exe') --output (Join-Path $run 'ui')
    if ($LASTEXITCODE) { throw "隔離UI試験失敗: $version" }
    $plan | ConvertTo-Json -Depth 20 | Set-Content (Join-Path $run 'plan.json') -Encoding utf8
}
Check ((Get-FileHash $definitionFile).Hash -ceq $definitionHash -and (Get-FileHash $propertiesFile).Hash -ceq $propertiesHash) '現行の製品定義と版番号は変更しない'
@{ passed=$true; checks=$checks; versions=$Versions; osInstallationChanged=$false } |
    ConvertTo-Json | Set-Content (Join-Path $Output 'result.json') -Encoding utf8
