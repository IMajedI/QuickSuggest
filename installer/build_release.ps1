param(
    [string]$Version = "1.0.0"
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

Write-Host "==> Building & running self-tests..."
dotnet build -c Release
Start-Process -FilePath "bin\Release\net8.0-windows\QuickSuggest.exe" -ArgumentList "--test" -Wait
Get-Content "bin\Release\net8.0-windows\selftest_output.txt" -Encoding UTF8 | Select-String '^\[(DATASETS|TYPO|PASTE|COMBO|RANK|MEM|SEC)\]'
Remove-Item "bin\Release\net8.0-windows\selftest_output.txt" -Force -ErrorAction SilentlyContinue

Write-Host "==> Publishing self-contained win-x64..."
dotnet publish -c Release -r win-x64 --self-contained true -o publish\win-x64

Write-Host "==> Building Windows installer (QuickSuggest-Setup-$Version.exe)..."
$iscc = (Get-Command iscc -ErrorAction SilentlyContinue)?.Source
if (-not $iscc) { $iscc = "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe" }
if (-not (Test-Path $iscc)) { $iscc = "C:\Program Files (x86)\Inno Setup 6\ISCC.exe" }
if (-not (Test-Path $iscc)) { throw "Inno Setup 6 (ISCC.exe) not found. Install via: winget install JRSoftware.InnoSetup" }

& $iscc "/DMyAppVersion=$Version" installer\QuickSuggest.iss

Write-Host "==> Creating portable ZIP..."
Compress-Archive -Path "publish\win-x64\*" -DestinationPath "installer\output\QuickSuggest-Portable-$Version-win-x64.zip" -Force

Write-Host "==> Done! Release artifacts:"
Get-ChildItem "installer\output" | Select-Object Name, @{N='SizeMB';E={[math]::Round($_.Length/1MB,2)}}
