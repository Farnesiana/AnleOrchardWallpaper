#Requires -Version 5.1
param(
    [switch]$SelfContained,
    [switch]$SingleFile
)

$ErrorActionPreference = "Stop"
Set-Location $PSScriptRoot

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    Write-Error "未检测到 .NET 8 SDK。请先安装 .NET 8 Desktop SDK: https://dotnet.microsoft.com/download/dotnet/8.0"
    exit 1
}

$sdks = (& dotnet --list-sdks 2>$null)
if (-not ($sdks | Select-String -Pattern '^8\.')) {
    Write-Error "未检测到 .NET 8 SDK（当前已安装 SDK：$($sdks -join ', ')）。请先安装 .NET 8 SDK。"
    exit 1
}

$outDir = Join-Path $PSScriptRoot "publish"
if (Test-Path $outDir) { Remove-Item -Recurse -Force $outDir }

$scFlag = if ($SelfContained) { "true" } else { "false" }
$sfFlag = if ($SingleFile) { "true" } else { "false" }

Write-Host "正在构建安乐果园独立壁纸宿主程序 (win-x64, SelfContained=$scFlag, SingleFile=$sfFlag)..." -ForegroundColor Cyan

$publishArgs = @(
    "publish", "WallpaperHost.csproj",
    "-c", "Release",
    "-r", "win-x64",
    "--self-contained", $scFlag,
    "-p:PublishSingleFile=$sfFlag",
    "-p:DebugType=None",
    "-p:DebugSymbols=false",
    "-o", $outDir
)
if ($SingleFile) {
    $publishArgs += "-p:IncludeNativeLibrariesForSelfExtract=true"
    $publishArgs += "-p:EnableCompressionInSingleFile=true"
}

& dotnet @publishArgs

if ($LASTEXITCODE -ne 0) {
    Write-Error "dotnet publish 失败，退出码：$LASTEXITCODE"
    exit $LASTEXITCODE
}

Write-Host ""
Write-Host "构建完成！输出目录: $outDir" -ForegroundColor Green
Write-Host "运行 $outDir\AnleOrchardWallpaper.exe，拖入官方网页版 ZIP 或本地离线 HTML 即可启动。" -ForegroundColor Green
