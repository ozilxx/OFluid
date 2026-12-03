# Removes OFluid from this computer (per-user and all-users locations). Close AutoCAD first.
$ErrorActionPreference = 'Stop'
if (Get-Process acad -ErrorAction SilentlyContinue) { Write-Warning 'Close AutoCAD first.'; exit 1 }
foreach ($base in @((Join-Path $env:APPDATA 'Autodesk\ApplicationPlugins'), (Join-Path $env:ProgramData 'Autodesk\ApplicationPlugins'))) {
    $dst = Join-Path $base 'OFluid.bundle'
    if (Test-Path $dst) { Remove-Item $dst -Recurse -Force; Write-Host "Removed $dst" }
}
