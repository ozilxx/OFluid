# Removes OFluid from this computer (per-user and all-users locations) and AutoCAD's records of it.
param([int]$WaitSeconds = 120)
$ErrorActionPreference = 'Stop'

$names = 'acad', 'accoreconsole'
if (Get-Process -Name $names -ErrorAction SilentlyContinue) {
    Write-Host "AutoCAD is still running. Close every AutoCAD window; waiting up to $WaitSeconds seconds for it to exit..." -ForegroundColor Yellow
    $deadline = (Get-Date).AddSeconds($WaitSeconds)
    while ((Get-Process -Name $names -ErrorAction SilentlyContinue) -and (Get-Date) -lt $deadline) { Start-Sleep -Seconds 1 }
    if (Get-Process -Name $names -ErrorAction SilentlyContinue) { Write-Host 'AutoCAD is still running. Close it, then run uninstall.bat again.' -ForegroundColor Red; exit 1 }
    Start-Sleep -Seconds 2
}

foreach ($base in @((Join-Path $env:APPDATA 'Autodesk\ApplicationPlugins'), (Join-Path $env:ProgramData 'Autodesk\ApplicationPlugins'))) {
    $dst = Join-Path $base 'OFluid.bundle'
    if (Test-Path $dst) { Remove-Item $dst -Recurse -Force; Write-Host "Removed $dst" }
}

# Same clean-up as install.ps1: AutoCAD's Applications / AssemblyMap / Loaded entries for OFluid.
$hk = [Microsoft.Win32.Registry]::CurrentUser
$acad = $hk.OpenSubKey('Software\Autodesk\AutoCAD')
if ($acad) {
    foreach ($rel in $acad.GetSubKeyNames()) {
        $relKey = $acad.OpenSubKey($rel)
        if (-not $relKey) { continue }
        foreach ($prod in @($relKey.GetSubKeyNames() | Where-Object { $_ -like 'ACAD-*' })) {
            $path = "Software\Autodesk\AutoCAD\$rel\$prod"
            $k = $hk.OpenSubKey("$path\Applications", $true)
            if ($k) {
                $o = $k.OpenSubKey('OFluid')
                if ($o) { $loader = "$($o.GetValue('LOADER'))"; $o.Close(); if ($loader -like '*OFluid.bundle*') { $k.DeleteSubKeyTree('OFluid') } }
                $k.Close()
            }
            $k = $hk.OpenSubKey("$path\AssemblyMap", $true)
            if ($k) { if ("$($k.GetValue('OFluid'))" -like '*OFluid.bundle*') { $k.DeleteValue('OFluid') }; $k.Close() }
            $k = $hk.OpenSubKey("$path\Loaded", $true)
            if ($k) { foreach ($n in $k.GetSubKeyNames()) { if ($n -like '*/OFluid.bundle') { $k.DeleteSubKeyTree($n) } }; $k.Close() }
        }
        $relKey.Close()
    }
    $acad.Close()
}
Write-Host 'OFluid removed.'
