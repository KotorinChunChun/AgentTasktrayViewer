#requires -Version 7.0
function Get-ReleaseVersionInfo {
    param([Parameter(Mandatory)][string]$Version)
    if ($Version -cnotmatch '^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)(\.(0|[1-9]\d*))?$') {
        throw '製品版は数値3成分または4成分で指定してください。'
    }
    $parts = $Version.Split('.')
    foreach ($part in $parts) {
        $number = 0
        if (![int]::TryParse($part, [ref]$number) -or $number -gt 65535) { throw 'MSIXの各成分は0～65535です。' }
    }
    $base = $parts[0..2] -join '.'
    [pscustomobject]@{
        ProductVersion = $Version
        PackageVersion = if ($parts.Count -eq 3) { "$Version.0" } else { $Version }
        BaseVersion = $base
        ReleaseBranch = "v$base"
        Tag = "v$Version"
        PackageFileName = "AgentTasktrayViewer_v$Version.msix"
    }
}

function Get-NextCorrectionVersion {
    param([Parameter(Mandatory)][string]$Version)
    $info = Get-ReleaseVersionInfo $Version
    $parts = $Version.Split('.')
    $revision = if ($parts.Count -eq 3) { 1 } else { [int]$parts[3] + 1 }
    if ($revision -gt 65535) { throw '第4成分の上限に達しています。通常の次版へ進めてください。' }
    "$($info.BaseVersion).$revision"
}

Export-ModuleMember -Function Get-ReleaseVersionInfo, Get-NextCorrectionVersion
