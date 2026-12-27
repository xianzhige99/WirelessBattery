param(
    [Parameter(Mandatory = $true)][string]$Version,
    [string]$OutFile = ""
)

# 从 CHANGELOG.md 摘出某个版本的发布说明，供 CI 在推 v* 标签时生成 GitHub Release notes。
# 用法：powershell -NoProfile -ExecutionPolicy Bypass -File tools\release-notes.ps1 -Version v1.4.5 -OutFile dist\notes.md
# 版本写法兼容：v1.4.5 / 1.4.5 / 1.4.5.0（都取 CHANGELOG 的 1.4.5 小节）。
# 找不到对应小节时不编造说明，写一行提示并让发布继续（发布人补 CHANGELOG 后重新编辑 Release 即可）。

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$changelog = Join-Path $root 'CHANGELOG.md'
if (-not (Test-Path -LiteralPath $changelog)) { throw "CHANGELOG.md not found: $changelog" }

$v = $Version.Trim()
if ($v.StartsWith('v', [System.StringComparison]::OrdinalIgnoreCase)) { $v = $v.Substring(1) }
# 1.4.5.0 -> 1.4.5（CHANGELOG 的标题只写三段版本号）
if ($v -match '^(\d+\.\d+\.\d+)\.0$') { $v = $Matches[1] }

$lines = [System.IO.File]::ReadAllLines($changelog, [System.Text.Encoding]::UTF8)

$start = -1
$heading = '^##\s+' + [regex]::Escape($v) + '(\s|$)'
for ($i = 0; $i -lt $lines.Length; $i++) {
    if ($lines[$i] -match $heading) { $start = $i; break }
}

if ($start -lt 0) {
    $text = "版本 $v`r`n`r`n（CHANGELOG.md 里没有 $v 的小节，请补上后再重新编辑本 Release。）`r`n"
    Write-Host ("WARNING: no CHANGELOG section for " + $v)
} else {
    $end = $lines.Length
    for ($i = $start + 1; $i -lt $lines.Length; $i++) {
        if ($lines[$i] -match '^##\s') { $end = $i; break }
    }
    $slice = $lines[$start..($end - 1)]
    # 去掉小节末尾多余的空行，避免 notes 尾部拖一串空行
    $last = $slice.Length - 1
    while ($last -ge 0 -and [string]::IsNullOrWhiteSpace($slice[$last])) { $last-- }
    if ($last -lt 0) { $last = 0 }
    $text = ($slice[0..$last] -join "`r`n").Trim() + "`r`n"
}

if ($OutFile) {
    $dir = Split-Path -Parent $OutFile
    if ($dir -and -not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
    [System.IO.File]::WriteAllText($OutFile, $text, (New-Object System.Text.UTF8Encoding($false)))
    Write-Host ("Release notes for " + $v + " -> " + $OutFile)
} else {
    Write-Output $text
}
