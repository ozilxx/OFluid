# Builds OFluid for every supported AutoCAD (2020-2027) and assembles dist/OFluid.bundle
# Usage:  powershell -ExecutionPolicy Bypass -File tools\build-bundle.ps1
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Push-Location $root
try {
    dotnet build OFluid.csproj -c Release -p:EnableWindowsTargeting=true
    if ($LASTEXITCODE -ne 0) { throw "Build failed" }

    $bundle = Join-Path (Join-Path $root 'dist') 'OFluid.bundle'
    if (Test-Path $bundle) { Remove-Item $bundle -Recurse -Force }
    New-Item -ItemType Directory -Force (Join-Path $bundle 'Contents') | Out-Null
    Copy-Item (Join-Path (Join-Path $root 'bundle') 'PackageContents.xml') $bundle

    $map = @{ 'net48' = 'net48'; 'net8.0-windows' = 'net8'; 'net10.0-windows' = 'net10' }
    foreach ($tfm in $map.Keys) {
        $src = Join-Path (Join-Path (Join-Path $root 'bin') 'Release') $tfm
        $dst = Join-Path (Join-Path $bundle 'Contents') $map[$tfm]
        New-Item -ItemType Directory -Force $dst | Out-Null
        Get-ChildItem $src -File | Where-Object { $_.Extension -ne '.pdb' } | Copy-Item -Destination $dst
        Copy-Item (Join-Path $src 'Catalogs') $dst -Recurse
    }
    Write-Host "Bundle ready: $bundle"
}
finally { Pop-Location }
