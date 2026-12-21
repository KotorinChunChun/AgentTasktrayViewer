#requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Payload,
    [Parameter(Mandatory)][string]$Distribution
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$toolFile = Join-Path $root 'tool.json'
$tool = Get-Content -LiteralPath $toolFile -Raw | ConvertFrom-Json
$props = [xml](Get-Content -LiteralPath (Join-Path $root 'Directory.Build.props') -Raw)
Import-Module (Join-Path $PSScriptRoot 'ReleaseVersion.psm1') -Force
$version = Get-ReleaseVersionInfo $props.Project.PropertyGroup.VersionPrefix
$name = 'AgentTasktrayViewer'
if ($tool.schemaVersion -ne 1 -or $tool.name -cne $name -or $tool.id -cne 'agent-tasktray-viewer' -or
    $tool.appId -cne "KotorinToys.$name" -or $tool.installedExecutable -cne "$name.exe" -or
    $tool.repositoryUrl -cne "https://github.com/KotorinChunChun/$name" -or
    $tool.distributionStatus -cne 'published' -or $tool.version -cne $version.ProductVersion -or
    $tool.version -match '^\d+\.\d+\.\d+\.0$') {
    throw '管理用の製品名、ID、公開先、公開区分または版が一致しません。'
}
foreach ($capability in 'status','show','stop','silent-start') {
    if ($tool.capabilities -cnotcontains $capability) { throw "管理機能の定義が不足しています。$capability" }
}
if ((Get-FileHash -LiteralPath $toolFile).Hash -ne
    (Get-FileHash -LiteralPath (Join-Path $Payload 'tool.json')).Hash) {
    throw '配布内の製品定義が採用ソースと一致しません。'
}
foreach ($file in 'README.md','LICENSE','docs/USERS_GUIDE.md','config/shortcuts.json',
    'maintenance/KotorinToys.Maintenance.exe','maintenance/KotorinToys.Maintenance.dll',
    'maintenance/coreclr.dll','maintenance/hostfxr.dll','maintenance/hostpolicy.dll') {
    if (!(Test-Path -LiteralPath (Join-Path $Payload $file) -PathType Leaf)) { throw "配布入力の不足：$file" }
}
$app = Get-Item -LiteralPath (Join-Path $Payload "$name.exe")
$filename = "$name-$($tool.version)-setup.exe"
$setup = Get-Item -LiteralPath (Join-Path $Distribution $filename)
if ($app.VersionInfo.ProductName -cne $name -or $app.VersionInfo.FileVersion -cne $version.PackageVersion -or
    $setup.Name -cne $filename -or $setup.VersionInfo.ProductVersion.Trim() -cne $tool.version -or
    $setup.Length -le 0 -or $setup.Length -gt 512MB) {
    throw '本体または管理用セットアップの版・名前・容量が不正です。'
}
if ((Get-AuthenticodeSignature -LiteralPath $setup.FullName).Status -ne 'NotSigned') {
    throw '標準Innoの未署名配布の条件と一致しません。署名方式を確認してください。'
}
$manifest = Join-Path $Distribution "$name-packages.json"
$checksums = Join-Path $Distribution "$name-SHA256SUMS.txt"
if ((Test-Path -LiteralPath $manifest) -or (Test-Path -LiteralPath $checksums)) { throw '既存の配布台帳は上書きしません。' }
$sha = (Get-FileHash -LiteralPath $setup.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
$package = [ordered]@{id=$tool.id;name=$name;version=$tool.version;appId=$tool.appId;kind='inno'
    file=$filename;sha256=$sha;signature='unsigned-public-build'}
$catalog = [ordered]@{schemaVersion=1;distributionStatus='published';packages=@($package)}
$catalog | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $manifest -Encoding utf8NoBOM
"$sha  $filename" | Set-Content -LiteralPath $checksums -Encoding utf8NoBOM
Write-Output "管理用台帳を作成しました。$filename ($($setup.Length) bytes) SHA-256 $sha"
