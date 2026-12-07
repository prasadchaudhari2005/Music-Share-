param(
    [switch]$RunTests
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$msbuild = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\MSBuild.exe"
$csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"

if (-not (Test-Path $msbuild)) {
    throw "MSBuild.exe not found at $msbuild"
}

Write-Host "Building UniversalAudioShare (Release)..." -ForegroundColor Cyan
& $msbuild "$root\src\UniversalAudioShare\UniversalAudioShare.csproj" /p:Configuration=Release /p:Platform=x64 /nologo /verbosity:minimal
if ($LASTEXITCODE -ne 0) { throw "Build failed." }

$exePath = "$root\src\UniversalAudioShare\bin\Release\UniversalAudioShare.exe"
$distDir = "$root\dist"
New-Item -ItemType Directory -Force -Path $distDir | Out-Null
Copy-Item $exePath "$distDir\UniversalAudioShare.exe" -Force

$exeSizeKb = [math]::Round((Get-Item "$distDir\UniversalAudioShare.exe").Length / 1KB, 1)
Write-Host "Built: $distDir\UniversalAudioShare.exe ($exeSizeKb KB)" -ForegroundColor Green

if ($RunTests) {
    Write-Host "Building and running EngineTests..." -ForegroundColor Cyan
    New-Item -ItemType Directory -Force -Path "$root\bin" | Out-Null
    & $csc /nologo /target:exe /out:"$root\bin\EngineTests.exe" `
        "$root\tests\EngineTests.cs" `
        "$root\src\UniversalAudioShare\Models\AudioDeviceInfo.cs" `
        "$root\src\UniversalAudioShare\Interop\CoreAudioInterop.cs" `
        "$root\src\UniversalAudioShare\Interop\BluetoothInterop.cs" `
        "$root\src\UniversalAudioShare\Engine\FloatRingBuffer.cs" `
        "$root\src\UniversalAudioShare\Engine\LinearResampler.cs" `
        "$root\src\UniversalAudioShare\Engine\BassBoostFilter.cs" `
        "$root\src\UniversalAudioShare\Engine\AudioDeviceManager.cs" `
        "$root\src\UniversalAudioShare\Engine\OutputStreamWorker.cs" `
        "$root\src\UniversalAudioShare\Engine\AudioSharingEngine.cs"
    if ($LASTEXITCODE -ne 0) { throw "Test compilation failed." }

    & "$root\bin\EngineTests.exe"
    if ($LASTEXITCODE -ne 0) { throw "EngineTests failed." }
}
