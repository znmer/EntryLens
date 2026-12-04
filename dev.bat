@echo off
REM EntryLens · 开发环境脚本
REM 本机系统 dotnet 只有 6.0/10.0 运行时，无 8.0 运行时；
REM 用便携版 .NET 8 SDK 自带的 runtime 跑，必须设 DOTNET_ROOT。

set "DOTNET_ROOT=D:\DevEnv\03_Tools\dotnet-sdk\dotnet-8.0.413"
set "PATH=%DOTNET_ROOT%;%PATH%"

if "%1"=="run" (
  dotnet run --project TermQueryTool
  goto :eof
)

if "%1"=="build" (
  dotnet build TermQueryTool
  goto :eof
)

if "%1"=="publish" (
  REM 清理旧版本（改名前的 TermQueryTool.exe / pdb），避免发布目录里两个 exe
  if exist publish\TermQueryTool.exe del /q publish\TermQueryTool.exe
  if exist publish\TermQueryTool.pdb del /q publish\TermQueryTool.pdb
  dotnet publish TermQueryTool -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o publish
  echo.
  echo 已发布到 publish\EntryLens.exe（双击即用，无需 .NET 环境）
  goto :eof
)

REM 默认：直接运行已编译产物
dotnet TermQueryTool\bin\Debug\net8.0-windows10.0.19041.0\EntryLens.dll
