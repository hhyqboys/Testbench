param(
    [Parameter(Mandatory = $true)][string]$ExePath,
    [string]$ShortcutName = "Testbench 滚筒试验台"
)

# 确保 exe 存在，避免在桌面上留一个指向空目标的快捷方式
if (-not (Test-Path -LiteralPath $ExePath)) {
    Write-Output "skip: exe not found -> $ExePath"
    exit 0
}

$exe = (Resolve-Path -LiteralPath $ExePath).Path
$desktop = [Environment]::GetFolderPath('Desktop')
if ([string]::IsNullOrWhiteSpace($desktop)) {
    $desktop = Join-Path $env:USERPROFILE 'Desktop'
}

$lnk = Join-Path $desktop "$ShortcutName.lnk"
$shell = New-Object -ComObject WScript.Shell
$sc = $shell.CreateShortcut($lnk)
$sc.TargetPath = $exe
$sc.WorkingDirectory = Split-Path $exe
$sc.IconLocation = "$exe,0"
$sc.Description = "Testbench 滚筒试验台（$((Get-Item $exe).LastWriteTime.ToString('MM-dd HH:mm')) 构建）"
$sc.Save()

Write-Output "shortcut -> $lnk"
Write-Output "target   -> $exe"
