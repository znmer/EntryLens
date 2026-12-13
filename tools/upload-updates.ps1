# 把本版更新包传到 COS 静态源（客户端「检查更新」读的就是它）。
#
# 密钥不放仓库：从 %USERPROFILE%\.entrylens\cos.env 读，两行
#     COS_SECRET_ID=AKID...
#     COS_SECRET_KEY=...
# 文件不存在就跳过并返回 0，别人 clone 下来跑 pack 不会因为缺密钥中断。
#
# 依赖 uv（PyPI 镜像装 COS SDK）；没有 uv 就提示手动上传，同样不算失败。

param(
    [Parameter(Mandatory = $true)][string]$Version,
    [string]$ReleasesDir = "releases",
    [string]$EnvFile = (Join-Path $env:USERPROFILE ".entrylens\cos.env")
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

if (-not (Test-Path $EnvFile)) {
    Write-Host "跳过上传：没有 $EnvFile（客户端仍可从已上传的旧包更新）"
    exit 0
}

$saved = @{}
foreach ($line in [IO.File]::ReadAllLines($EnvFile)) {
    $line = $line.Trim()
    if (-not $line -or $line.StartsWith("#")) { continue }
    $idx = $line.IndexOf("=")
    if ($idx -lt 1) { continue }
    $name = $line.Substring(0, $idx).Trim()
    $value = $line.Substring($idx + 1).Trim().Trim('"')
    $saved[$name] = $value
    Set-Item -Path "Env:$name" -Value $value
}

if (-not $env:COS_SECRET_ID -or -not $env:COS_SECRET_KEY) {
    Write-Warning "$EnvFile 里缺 COS_SECRET_ID / COS_SECRET_KEY，跳过上传"
    exit 0
}

$uv = (Get-Command uv -ErrorAction SilentlyContinue).Source
if (-not $uv -and (Test-Path "D:\DevEnv\03_Tools\uv\uv.exe")) {
    $uv = "D:\DevEnv\03_Tools\uv\uv.exe"
}
if (-not $uv) {
    Write-Warning "找不到 uv，无法自动上传。请手动把 releases 里的 releases.win.json 与 *.nupkg 传到桶的 win/ 目录"
    exit 0
}

# 顺序有意义：先传两个包，清单最后传。
# 反过来的话，上行一慢就会出现「客户端看到有新版本、点更新却 404」——清单在，包不在。
$files = @(
    (Join-Path $ReleasesDir "EntryLens-$Version-delta.nupkg"),
    (Join-Path $ReleasesDir "EntryLens-$Version-full.nupkg"),
    (Join-Path $ReleasesDir "releases.win.json")
)

Write-Host "=== 上传到 COS ==="
& $uv run --with cos-python-sdk-v5 --quiet python "tools\cos_upload.py" @files
$code = $LASTEXITCODE

# 用完即清，免得子进程/日志里残留
foreach ($name in $saved.Keys) {
    Remove-Item -Path "Env:$name" -ErrorAction SilentlyContinue
}

if ($code -ne 0) {
    Write-Warning "上传没全成功（退出码 $code），客户端可能查不到 $Version"
    exit $code
}

Write-Host "上传完成：1.1.x 客户端下次启动即可查到 $Version"
exit 0
