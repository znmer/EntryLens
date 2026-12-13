# 把一版产物挂到 GitHub Release：打 tag、附固定资产、正文取 dist\RELEASE-<版本>.md。
#
# 这一步不构建、不打包。跑之前 pack / wizard / zip 都该跑完，否则挂上去的是旧包。
# 也不替用户提交代码：工作区有未提交改动时直接中止，避免 tag 指到没进仓库的代码。
#
# 用法：dev.bat release   或   powershell -File tools\release.ps1 -Version 1.2.5 [-DryRun] [-AllowDirty]

param(
    [Parameter(Mandatory = $true)][string]$Version,
    [switch]$DryRun,
    [switch]$AllowDirty
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

function Fail([string]$msg) {
    Write-Host "[x] $msg" -ForegroundColor Red
    exit 1
}

# git 用系统安装的 2.52：Bash 里那个 PortableGit 没有系统 CA，连 GitHub 会报吊销检查失败。
$git = "D:\Code\Git\cmd\git.exe"
if (-not (Test-Path $git)) {
    $found = Get-Command git -ErrorAction SilentlyContinue
    if (-not $found) { Fail "找不到 git。" }
    $git = $found.Source
}

$gh = (Get-Command gh -ErrorAction SilentlyContinue).Source
if (-not $gh) {
    $fallback = "C:\Program Files\GitHub CLI\gh.exe"
    if (-not (Test-Path $fallback)) { Fail "找不到 gh（GitHub CLI）。" }
    $gh = $fallback
}

# git 的 443 经代理时常回 502（CONNECT tunnel failed），gh 走 API 却一直是通的。
# 原生命令的 stderr 在 $ErrorActionPreference=Stop 下会被当成致命错误抛出，
# 所以调用 gh 时临时放宽，自己看退出码。
function Invoke-Gh([string[]]$ghArgs) {
    $saved = $ErrorActionPreference
    $ErrorActionPreference = "Continue"
    $output = & $gh @ghArgs 2>&1
    $code = $LASTEXITCODE
    $ErrorActionPreference = $saved
    return [pscustomobject]@{ Code = $code; Output = ($output -join "`n") }
}

# owner/repo 从 remote 读，不写死
$repo = (& $git config --get remote.origin.url) -replace '.*github\.com[:/]', '' -replace '\.git$', ''
if (-not $repo.Trim()) { Fail "读不出 GitHub 仓库地址（remote.origin.url）。" }
$repo = $repo.Trim()

# ---- 1. 版本号与发布说明 ----

$actual = (Select-Xml -Path "EntryLens\EntryLens.csproj" -XPath "/Project/PropertyGroup/Version").Node.InnerText.Trim()
if ($actual -ne $Version) {
    Fail "版本号不一致：csproj 是 $actual，这次要发 $Version。先改 csproj。"
}

$notes = "dist\RELEASE-$Version.md"
if (-not (Test-Path $notes)) {
    Fail "缺少 $notes。GitHub 正文与程序内弹窗共用这一份，先写它。"
}
if ((Get-Item $notes).Length -eq 0) {
    Fail "$notes 是空的。"
}

# 正文首行是「## 1.2.5 (日期)」，写错版本号是最容易漏的一处，提前对出来。
$firstLine = (Get-Content $notes -Encoding UTF8 -TotalCount 1).Trim()
if ($firstLine -notmatch [regex]::Escape($Version)) {
    Write-Host ("[!] 正文首行是「{0}」，不含 {1}，确认是不是贴错了版本" -f $firstLine, $Version) -ForegroundColor Yellow
}

# ---- 2. 资产 ----

# 固定 7 个。delta 允许缺席（本地没有上一版基线时 vpk 生不出来），此时客户端下全量包。
$required = @(
    @{ Path = "dist\EntryLens-Setup.exe";                  Hint = "dev.bat wizard" },
    @{ Path = "dist\EntryLens-$Version-win64.zip";         Hint = "dev.bat zip" },
    @{ Path = "releases\EntryLens-$Version-full.nupkg";     Hint = "dev.bat pack" },
    @{ Path = "releases\releases.win.json";                 Hint = "dev.bat pack" },
    @{ Path = "releases\RELEASES";                          Hint = "dev.bat pack" },
    @{ Path = "dist\SHA256SUMS.txt";                        Hint = "dev.bat zip" }
)
$optional = @(
    @{ Path = "releases\EntryLens-$Version-delta.nupkg"; Hint = "dev.bat pack" }
)

$present = @()
$missing = @()
foreach ($item in $required) {
    if (Test-Path $item.Path) { $present += $item.Path } else { $missing += $item }
}
foreach ($item in $optional) {
    if (Test-Path $item.Path) {
        $present += $item.Path
    } else {
        Write-Host "[!] 没有增量包，客户端这次会下全量（约 143MB）" -ForegroundColor Yellow
    }
}

if ($missing.Count -gt 0) {
    Write-Host "[x] 缺这些产物：" -ForegroundColor Red
    foreach ($item in $missing) {
        Write-Host ("    {0}  ← 先跑 {1}" -f $item.Path, $item.Hint)
    }
    exit 1
}

# ---- 3. 提交状态与 tag ----

$dirty = & $git status --porcelain
if ($dirty -and -not $AllowDirty) {
    Fail "工作区有未提交改动，tag 会指到没进仓库的代码。先提交，或加 -AllowDirty。"
}
if ($dirty) { Write-Host "[!] 工作区有未提交改动，按 -AllowDirty 继续" -ForegroundColor Yellow }

& $git rev-parse -q --verify "refs/tags/v$Version" | Out-Null
if ($LASTEXITCODE -eq 0) {
    Fail "tag v$Version 已存在。要重发得换版本号；真要重来先 git tag -d v$Version。"
}

$remoteRef = Invoke-Gh @("api", "repos/$repo/git/ref/tags/v$Version")
if ($remoteRef.Code -eq 0) {
    Fail "远端已有 tag v$Version。"
} elseif ($remoteRef.Output -notmatch "404|Not Found") {
    # 查不到远端不影响判断，推送那一步还会再连一次；这里只提醒，不拦。
    Write-Host "[!] 没查到远端 tag 状态，跳过冲突预检" -ForegroundColor Yellow
}

$title = "EntryLens $Version"

Write-Host ""
Write-Host "=== 发布计划 ==="
Write-Host "  版本    $Version"
Write-Host "  标题    $title"
Write-Host "  正文    $notes（$((Get-Item $notes).Length) 字节）"
Write-Host "  资产    $($present.Count) 个"
foreach ($path in $present) {
    Write-Host ("          {0}  {1:N1} MB" -f $path, ((Get-Item $path).Length / 1MB))
}

if ($DryRun) {
    Write-Host ""
    Write-Host "DryRun：只检查，没打 tag、没上传。" -ForegroundColor Cyan
    exit 0
}

# ---- 4. 打 tag 并推送 ----

Write-Host ""
Write-Host "=== 打 tag v$Version ==="
& $git tag "v$Version"
if ($LASTEXITCODE -ne 0) { Fail "打 tag 失败。" }

& $git push origin "v$Version"
if ($LASTEXITCODE -ne 0) {
    # 代理挡 git 协议时改走 API 建 tag，指向同一个提交，跟 push 上去的没有区别
    Write-Host "[!] git push 不通，改用 GitHub API 建 tag" -ForegroundColor Yellow
    $sha = (& $git rev-parse HEAD).Trim()
    $created = Invoke-Gh @("api", "--method", "POST", "repos/$repo/git/refs",
        "-f", "ref=refs/tags/v$Version", "-f", "sha=$sha")
    if ($created.Code -ne 0) {
        Fail "git 与 API 都没建成远端 tag。本地 tag 已在，重跑前先 git tag -d v$Version。"
    }
}

# ---- 5. 建 Release 并挂资产 ----

Write-Host "=== 建 Release ==="
& $gh release create "v$Version" --title $title --notes-file $notes @present
if ($LASTEXITCODE -ne 0) { Fail "gh release create 失败。tag 已推送，修好之后可重跑到这一步。" }

# ---- 6. 回验 ----

Write-Host ""
Write-Host "=== 回验 ==="

$uploaded = (& $gh release view "v$Version" --json assets | ConvertFrom-Json).assets
Write-Host ("  GitHub 资产 {0} 个" -f $uploaded.Count)
if ($uploaded.Count -lt $present.Count) {
    Write-Host "  [!] 资产数少于本地，用 gh release view v$Version 核对" -ForegroundColor Yellow
}

# 客户端认的是 COS 那份清单，GitHub 挂得再全，清单不更新就等于没发。
$feedUrl = "https://entrylens-1553053251.cos.ap-guangzhou.myqcloud.com/win/releases.win.json"
try {
    $feed = Invoke-RestMethod $feedUrl -TimeoutSec 10
    $versions = $feed.Assets | ForEach-Object { $_.Version } | Sort-Object -Unique
    if ($versions -contains $Version) {
        Write-Host "  COS 更新源已含 $Version"
    } else {
        Write-Host ("  [!] COS 更新源里没有 $Version（现有 {0}），老用户收不到这版。补跑 tools\upload-updates.ps1。" -f ($versions -join ", ")) -ForegroundColor Yellow
    }
} catch {
    Write-Host ("  [!] 读不到更新源：{0}" -f $_.Exception.Message) -ForegroundColor Yellow
}

Write-Host ""
Write-Host "已发布：https://github.com/znmer/EntryLens/releases/tag/v$Version"
exit 0
