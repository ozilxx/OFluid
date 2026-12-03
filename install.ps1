# Installs OFluid for every AutoCAD 2020-2027 on this computer.
# Close AutoCAD first. Run:  install.bat   (or: powershell -ExecutionPolicy Bypass -File install.ps1 [-AllUsers])
param([switch]$AllUsers)
$ErrorActionPreference = 'Stop'

$src = Join-Path $PSScriptRoot 'dist\OFluid.bundle'
if (-not (Test-Path (Join-Path $src 'PackageContents.xml'))) { throw "Bundle not found: $src  (run tools\build-bundle.ps1 first)" }

if (Get-Process acad -ErrorAction SilentlyContinue) {
    Write-Warning 'AutoCAD is running. Close every AutoCAD window, then run the installer again.'
    exit 1
}

$base = if ($AllUsers) { Join-Path $env:ProgramData 'Autodesk\ApplicationPlugins' } else { Join-Path $env:APPDATA 'Autodesk\ApplicationPlugins' }
$dst = Join-Path $base 'OFluid.bundle'
New-Item -ItemType Directory -Force $base | Out-Null
if (Test-Path $dst) { Remove-Item $dst -Recurse -Force }
Copy-Item $src $dst -Recurse

# Files downloaded from the internet are marked as blocked; AutoCAD will not load a blocked DLL.
Get-ChildItem $dst -Recurse -File | Unblock-File

Write-Host "OFluid installed to $dst"
Write-Host 'Start AutoCAD (2020-2027). If AutoCAD asks whether to load OFluid.dll, choose "Always Load".'
