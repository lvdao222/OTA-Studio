$ErrorActionPreference = "Stop"
$Root = Split-Path -Parent $MyInvocation.MyCommand.Path
$AppProject = Join-Path $Root "src\OtaStudio.App\OtaStudio.App.csproj"
$AppExe = Join-Path $Root "src\OtaStudio.App\bin\Release\net48\OTAStudio.exe"
$LauncherDir = Join-Path $Root "src\OtaStudio.Launcher"
$PayloadDir = Join-Path $LauncherDir "payload"
$Dist = Join-Path $Root "dist"

& dotnet build $AppProject -c Release
if ($LASTEXITCODE -ne 0) { throw "WPF 主程序编译失败" }

New-Item -ItemType Directory -Force -Path $PayloadDir, $Dist | Out-Null
Copy-Item -LiteralPath $AppExe -Destination (Join-Path $PayloadDir "OTAStudio.exe") -Force

$VsWhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
if (-not (Test-Path -LiteralPath $VsWhere)) { throw "找不到 vswhere.exe，请安装 Visual Studio Build Tools C++ 工具链" }
$VsRoot = & $VsWhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (-not $VsRoot) { throw "找不到 MSVC C++ 编译工具" }
$VsDevCmd = Join-Path $VsRoot "Common7\Tools\VsDevCmd.bat"

Push-Location $LauncherDir
try {
    & cmd.exe /d /s /c "call `"$VsDevCmd`" -arch=x64 -host_arch=x64 >nul && rc.exe /nologo /fo launcher.res launcher.rc && cl.exe /nologo /O2 /EHsc /MT /utf-8 /DUNICODE /D_UNICODE launcher.cpp launcher.res /Fe:OTA-Studio.exe /link /SUBSYSTEM:WINDOWS /ENTRY:wWinMainCRTStartup"
    if ($LASTEXITCODE -ne 0) { throw "原生启动器编译失败" }
} finally {
    Pop-Location
}

Copy-Item -LiteralPath (Join-Path $LauncherDir "OTA-Studio.exe") -Destination (Join-Path $Dist "OTA-Studio.exe") -Force
$File = Get-Item -LiteralPath (Join-Path $Dist "OTA-Studio.exe")
Write-Host ""
Write-Host "Built: $($File.FullName)"
Write-Host "Size:  $([math]::Round($File.Length / 1MB, 2)) MB"
