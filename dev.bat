@echo off
setlocal
REM EntryLens · 开发环境脚本
REM 本机系统 dotnet 只有 6.0/10.0 运行时，无 8.0 运行时；
REM 用便携版 .NET 8 SDK 自带的 runtime 跑，必须设 DOTNET_ROOT。

set "DOTNET_ROOT=D:\DevEnv\03_Tools\dotnet-sdk\dotnet-8.0.413"
set "PATH=%DOTNET_ROOT%;%USERPROFILE%\.dotnet\tools;%PATH%"

if "%1"=="run" goto :run
if "%1"=="build" goto :build
if "%1"=="test" goto :test
if "%1"=="publish" goto :publish
if "%1"=="pack" goto :pack
if "%1"=="release" goto :release
if "%1"=="zip" goto :zip
if "%1"=="wizard" goto :wizard

REM 默认：直接运行已编译产物
dotnet EntryLens\bin\Debug\net8.0-windows10.0.19041.0\EntryLens.dll
goto :eof

:run
dotnet run --project EntryLens
goto :eof

:build
dotnet build EntryLens
goto :eof

REM 单元测试：纯逻辑（配置迁移、厂商表、预览截断、主题 css 解析），几秒跑完。
REM CI 上跑的是同一批用例，本地绿了基本就不会红。
:test
dotnet test EntryLens.Tests\EntryLens.Tests.csproj -c Debug
goto :eof

:publish
call :do_publish
goto :eof

REM ======================================================================
REM 绿色 zip 包（免安装，手动更新）：只按白名单拷贝，绝不整目录压缩。
REM publish\ 里躺着 data\（真实历史）和带 Key 的 config.json，一旦整个压进去就泄了。
REM 成品：dist\EntryLens-<版本>-win64\ + 同名 zip + SHA256SUMS.txt
REM ======================================================================
:zip
call :do_publish
if errorlevel 1 goto :eof

set "VER="
for /f "usebackq delims=" %%v in (`powershell -NoProfile -Command "(Select-Xml -Path 'EntryLens\EntryLens.csproj' -XPath '/Project/PropertyGroup/Version').Node.InnerText.Trim()"`) do set "VER=%%v"
if not defined VER (
  echo [x] 读不到 EntryLens.csproj 里的 Version
  goto :eof
)

set "OUT=dist\EntryLens-%VER%-win64"
set "ZIP=dist\EntryLens-%VER%-win64.zip"

echo.
echo === 组装 %OUT% ===
if exist "%OUT%" rd /s /q "%OUT%"
mkdir "%OUT%"

copy /y "publish\EntryLens.exe" "%OUT%\" >nul || goto :pack_fail
xcopy "publish\wco_data" "%OUT%\wco_data\" /e /i /q /y >nul || goto :pack_fail
xcopy "publish\models" "%OUT%\models\" /e /i /q /y >nul || goto :pack_fail
copy /y "config.sample.json" "%OUT%\config.json" >nul || goto :pack_fail
copy /y "README.md" "%OUT%\" >nul || goto :pack_fail
copy /y "NOTICE.md" "%OUT%\" >nul || goto :pack_fail
copy /y "LICENSE" "%OUT%\" >nul || goto :pack_fail

REM 白名单之外的任何东西都不该出现在包里，出现就是脚本写错了
if exist "%OUT%\data" (
  echo [x] 包里出现了 data\，打包脚本有误
  goto :eof
)

echo === 压缩 ===
if exist "%ZIP%" del /q "%ZIP%"
powershell -NoProfile -Command "Compress-Archive -Path '%OUT%' -DestinationPath '%ZIP%' -Force" || goto :pack_fail

echo === 校验和 ===
powershell -NoProfile -Command "$h=(Get-FileHash -Algorithm SHA256 '%ZIP%').Hash.ToLower(); Set-Content -Path 'dist\SHA256SUMS.txt' -Value ($h + '  ' + (Split-Path -Leaf '%ZIP%')) -Encoding ascii" || goto :pack_fail

for %%f in ("%ZIP%") do echo.
for %%f in ("%ZIP%") do echo 完成：%%~ff  %%~zf 字节
type "dist\SHA256SUMS.txt"
goto :eof

REM ======================================================================
REM 自定义安装向导：把官方安装包内嵌进一个小 exe，让用户能选安装目录。
REM 依赖 releases\EntryLens-win-Setup.exe（先跑 dev.bat pack）。
REM 成品：dist\EntryLens-Setup.exe
REM ======================================================================
:wizard
if not exist "releases\EntryLens-win-Setup.exe" (
  echo [x] 没有 releases\EntryLens-win-Setup.exe，先跑 dev.bat pack
  goto :eof
)

echo.
echo === 内嵌官方安装包 ===
if not exist "EntryLens.Setup\embed" mkdir "EntryLens.Setup\embed"
copy /y "releases\EntryLens-win-Setup.exe" "EntryLens.Setup\embed\EntryLens-win-Setup.exe" >nul || goto :pack_fail

echo === 编译向导 ===
REM 必须 Rebuild：换内嵌安装包后增量编译会把陈旧的资源当"没变"跳过
dotnet build "EntryLens.Setup\EntryLens.Setup.csproj" -c Release -t:Rebuild || goto :pack_fail

if not exist dist mkdir dist
copy /y "EntryLens.Setup\bin\Release\net48\EntryLens-Setup.exe" "dist\EntryLens-Setup.exe" >nul || goto :pack_fail

echo.
echo 完成：dist\EntryLens-Setup.exe
for %%f in ("dist\EntryLens-Setup.exe") do echo   %%~zf 字节
exit /b 0

REM ======================================================================
REM 发布到 GitHub Release：打 tag、附固定资产、正文取 dist\RELEASE-<版本>.md
REM 前提：pack / wizard / zip 都跑过，源码已提交。不构建、不打包、不传 COS。
REM 可用参数：-DryRun 只检查不上传；-AllowDirty 跳过未提交检查
REM ======================================================================
:release
set "VER="
for /f "usebackq delims=" %%v in (`powershell -NoProfile -Command "(Select-Xml -Path 'EntryLens\EntryLens.csproj' -XPath '/Project/PropertyGroup/Version').Node.InnerText.Trim()"`) do set "VER=%%v"
if not defined VER (
  echo [x] 读不到 EntryLens.csproj 里的 Version
  goto :eof
)
set "EXTRA=%2 %3"
powershell -NoProfile -ExecutionPolicy Bypass -File "tools\release.ps1" -Version %VER% %EXTRA%
goto :eof

:pack_fail
echo [x] 打包中断，检查上面的报错
goto :eof

:do_publish
REM 清理旧版本（改名前的 EntryLens.exe / pdb），避免发布目录里两个 exe
if exist publish\EntryLens.exe del /q publish\EntryLens.exe
if exist publish\EntryLens.pdb del /q publish\EntryLens.pdb
dotnet publish EntryLens -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o publish
if errorlevel 1 (
  echo [x] 发布失败
  exit /b 1
)
echo 已发布到 publish\EntryLens.exe（双击即用，无需 .NET 环境）
goto :eof

REM ======================================================================
REM 安装包 + 自动更新（Velopack）
REM 只拷 exe + wco_data + models 到 packstage\：config.json 与 data\ 绝不能进包。
REM 安装版的数据落在 %LocalAppData%\EntryLens\（current\ 之外），更新不会覆盖。
REM 成品：releases\EntryLens-<版本>-Setup.exe、-Portable.zip、nupkg、releases.win.json
REM ======================================================================
:pack
call :do_publish
if errorlevel 1 goto :eof

set "VER="
for /f "usebackq delims=" %%v in (`powershell -NoProfile -Command "(Select-Xml -Path 'EntryLens\EntryLens.csproj' -XPath '/Project/PropertyGroup/Version').Node.InnerText.Trim()"`) do set "VER=%%v"
if not defined VER (
  echo [x] 读不到 EntryLens.csproj 里的 Version
  goto :eof
)

echo.
echo === 准备干净的打包目录 packstage\ ===
if exist packstage rd /s /q packstage
mkdir packstage
copy /y "publish\EntryLens.exe" "packstage\" >nul || goto :pack_fail
xcopy "publish\wco_data" "packstage\wco_data\" /e /i /q /y >nul || goto :pack_fail
xcopy "publish\models" "packstage\models\" /e /i /q /y >nul || goto :pack_fail

if exist "packstage\config.json" (
  echo [x] packstage 里出现了 config.json（可能带 Key），已中止
  goto :pack_fail
)
if exist "packstage\data" (
  echo [x] packstage 里出现了 data\，打包脚本有误
  goto :pack_fail
)

REM 更新说明：从 CHANGELOG 抽当前版本一节，客户端「发现新版本」弹窗直接显示它
powershell -NoProfile -ExecutionPolicy Bypass -File "tools\release-notes.ps1" -Version %VER%

echo === vpk pack %VER% ===
vpk pack --packId EntryLens --packVersion %VER% --packDir packstage --mainExe EntryLens.exe --runtime win-x64 --shortcuts StartMenuRoot --packTitle EntryLens --packAuthors ZNmer --icon "EntryLens\Assets\app.ico" --releaseNotes "build\release-notes.md" -o releases || goto :pack_fail

echo.
echo 完成，产物在 releases\：
dir /b releases
REM EntryLens-win-Setup.exe 是官方静默安装器，只给向导内嵌用，别挂到 Release 上
REM （它不给选目录，跟向导并列会让用户点错）
for %%f in ("releases\EntryLens-win-Setup.exe") do echo 内嵌源（官方安装器，勿上传）：%%~ff  %%~zf 字节
for %%f in ("releases\EntryLens-win-Portable.zip") do echo 冗余便携包（与绿色包重复，勿上传）：%%~ff  %%~zf 字节
if exist "releases\EntryLens-%VER%-Setup.exe" (
  for %%f in ("releases\EntryLens-%VER%-Setup.exe") do echo 安装包（旧命名）：%%~ff  %%~zf 字节
)

echo.
echo === 上传到 COS 更新源 ===
powershell -NoProfile -ExecutionPolicy Bypass -File "tools\upload-updates.ps1" -Version %VER%
if not "%errorlevel%"=="0" echo [x] 上传没成功，客户端查不到本版

exit /b 0

:pack_fail
echo [x] 打包失败，看上面的错误
exit /b 1
