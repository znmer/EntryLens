# 从 CHANGELOG.md 抽出当前版本那一节，写成 Velopack 认识的 release notes。
#
# vpk pack --releaseNotes 会把文件内容塞进 releases.win.json，
# 客户端读 update.TargetFullRelease.NotesMarkdown 就能显示「更新内容」。
#
# 找不到对应版本不报错：写空文件、退出码 0，打包照常进行，客户端显示兜底文案。

param(
    [Parameter(Mandatory = $true)][string]$Version,
    [string]$Changelog = "CHANGELOG.md",
    [string]$Output = "build\release-notes.md"
)

$ErrorActionPreference = "Stop"

$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

$utf8 = New-Object System.Text.UTF8Encoding $false

# 发布说明只有一份：dist\RELEASE-<版本>.md 同时供 GitHub Release 与程序内弹窗使用。
# 再从 CHANGELOG 抽一遍，两处迟早走偏。没有该文件时才退回 CHANGELOG 抽节。
$releaseFile = Join-Path $root ("dist\RELEASE-" + $Version + ".md")
if (Test-Path $releaseFile) {
    $body = [IO.File]::ReadAllText($releaseFile, [Text.Encoding]::UTF8).Trim()
    if ($body.Length -gt 0) {
        $outPath0 = Join-Path $root $Output
        $dir0 = Split-Path -Parent $outPath0
        if (-not (Test-Path $dir0)) {
            New-Item -ItemType Directory -Path $dir0 -Force | Out-Null
        }
        [IO.File]::WriteAllText($outPath0, $body + "`n", $utf8)
        Write-Host "更新说明取自 dist\RELEASE-$Version.md（$($body.Length) 字）"
        exit 0
    }
}

if (-not (Test-Path $Changelog)) {
    Write-Warning "找不到 $Changelog，更新说明留空"
    [IO.File]::WriteAllText((Join-Path $root $Output), "", $utf8)
    exit 0
}

$lines = [IO.File]::ReadAllLines((Join-Path $root $Changelog), [Text.Encoding]::UTF8)
$notes = New-Object System.Collections.Generic.List[string]
$capturing = $false

foreach ($line in $lines) {
    if (-not $capturing) {
        # 版本标题形如 "## 1.1.8 (2026-12-09)"
        if ($line -match '^##\s+([0-9]+\.[0-9]+\.[0-9]+)') {
            if ($matches[1] -eq $Version) { $capturing = $true }
        }
        continue
    }

    # 碰到下一个版本标题，本节结束
    if ($line -match '^##\s+[0-9]+\.[0-9]+\.[0-9]+') { break }

    $notes.Add($line)
}

$outPath = Join-Path $root $Output
$dir = Split-Path -Parent $outPath
if (-not (Test-Path $dir)) {
    New-Item -ItemType Directory -Path $dir -Force | Out-Null
}

if ($notes.Count -eq 0) {
    [IO.File]::WriteAllText($outPath, "", $utf8)
    Write-Warning "CHANGELOG 里没有 $Version 这一节，更新说明留空"
    exit 0
}

$text = ($notes -join "`n").Trim()
[IO.File]::WriteAllText($outPath, $text, $utf8)
Write-Host "更新说明已生成：$Output（$($text.Length) 字）"
