# Installs OFluid for every AutoCAD 2020-2027 on this computer.
# Run: install.bat   (or: powershell -ExecutionPolicy Bypass -File install.ps1 [-AllUsers] [-WaitSeconds 120])
param([switch]$AllUsers, [int]$WaitSeconds = 120)
$ErrorActionPreference = 'Stop'

function Stop-WithError([string]$msg) {
    Write-Host ''
    Write-Host '  OFluid was NOT installed.' -ForegroundColor Red
    Write-Host "  $msg" -ForegroundColor Red
    Write-Host ''
    exit 1
}

# AutoCAD remembers each plugin it loaded (Applications, AssemblyMap, Loaded keys). Entries left by an
# earlier OFluid build point at a DLL that no longer exists, so remove them and let AutoCAD register this one.
# .NET registry calls are used because the Loaded key names contain '/', which PowerShell's registry drive mangles.
function Clear-OldAutoCADRegistration {
    $hk = [Microsoft.Win32.Registry]::CurrentUser
    $acad = $hk.OpenSubKey('Software\Autodesk\AutoCAD')
    if (-not $acad) { return }
    foreach ($rel in $acad.GetSubKeyNames()) {
        $relKey = $acad.OpenSubKey($rel)
        if (-not $relKey) { continue }
        foreach ($prod in @($relKey.GetSubKeyNames() | Where-Object { $_ -like 'ACAD-*' })) {
            $path = "Software\Autodesk\AutoCAD\$rel\$prod"
            $k = $hk.OpenSubKey("$path\Applications", $true)
            if ($k) {
                $o = $k.OpenSubKey('OFluid')
                if ($o) {
                    $loader = "$($o.GetValue('LOADER'))"; $o.Close()
                    if ($loader -like '*OFluid.bundle*') { $k.DeleteSubKeyTree('OFluid'); Write-Host "  Cleared old OFluid registration ($rel)" }
                }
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

try {
    $src = Join-Path $PSScriptRoot 'dist\OFluid.bundle'
    if (-not (Test-Path (Join-Path $src 'PackageContents.xml'))) {
        if ($PSScriptRoot -like "$env:TEMP*") { Stop-WithError 'install.bat was run from inside the ZIP. Right-click the ZIP > Extract All, then run install.bat from the extracted folder.' }
        Stop-WithError "Bundle not found: $src"
    }
    foreach ($relDll in @('Contents\net48\OFluid.dll', 'Contents\net8\OFluid.dll', 'Contents\net10\OFluid.dll')) {
        if (-not (Test-Path (Join-Path $src $relDll))) {
            Stop-WithError "Incomplete bundle: missing $relDll under $src"
        }
    }
    $src = (Get-Item $src).FullName

    # acad.exe keeps running for up to a minute after its window closes (saving profile, cloud sync).
    # Wait for it instead of giving up straight away.
    $names = 'acad', 'accoreconsole'
    if (Get-Process -Name $names -ErrorAction SilentlyContinue) {
        Write-Host "AutoCAD is still running. Close every AutoCAD window; waiting up to $WaitSeconds seconds for it to exit..." -ForegroundColor Yellow
        $deadline = (Get-Date).AddSeconds($WaitSeconds)
        while ((Get-Process -Name $names -ErrorAction SilentlyContinue) -and (Get-Date) -lt $deadline) { Start-Sleep -Seconds 1 }
        if (Get-Process -Name $names -ErrorAction SilentlyContinue) {
            Stop-WithError 'AutoCAD is still running. Close every AutoCAD window (check Task Manager for acad.exe), then run install.bat again.'
        }
        Start-Sleep -Seconds 2   # give Windows a moment to release file locks
    }

    $base = if ($AllUsers) { Join-Path $env:ProgramData 'Autodesk\ApplicationPlugins' } else { Join-Path $env:APPDATA 'Autodesk\ApplicationPlugins' }
    $dst = Join-Path $base 'OFluid.bundle'
    New-Item -ItemType Directory -Force $base | Out-Null

    for ($try = 1; Test-Path $dst; $try++) {
        try { Remove-Item $dst -Recurse -Force -ErrorAction Stop }
        catch {
            if ($try -ge 10) { Stop-WithError "Could not remove the previous version in $dst ($($_.Exception.Message)). Restart Windows, then run install.bat again." }
            Start-Sleep -Seconds 1
        }
    }
    Copy-Item $src $dst -Recurse

    # Files downloaded from the internet are marked as blocked; AutoCAD will not load a blocked DLL.
    Get-ChildItem $dst -Recurse -File | Unblock-File

    $missing = @(Get-ChildItem $src -Recurse -File | Where-Object {
        $d = Join-Path $dst $_.FullName.Substring($src.Length)
        -not (Test-Path $d) -or (Get-FileHash $_.FullName).Hash -ne (Get-FileHash $d).Hash
    })
    if ($missing.Count) { Stop-WithError ("Copy incomplete, check: " + (($missing | ForEach-Object Name) -join ', ')) }

    Clear-OldAutoCADRegistration

    $other = if ($AllUsers) { Join-Path $env:APPDATA 'Autodesk\ApplicationPlugins\OFluid.bundle' } else { Join-Path $env:ProgramData 'Autodesk\ApplicationPlugins\OFluid.bundle' }
    if (Test-Path $other) { Write-Host "Note: a second copy exists in $other. Run uninstall.bat, then install.bat, if AutoCAD reports duplicate commands." -ForegroundColor Yellow }

    $found = @(Get-ChildItem 'HKLM:\SOFTWARE\Autodesk\AutoCAD' -ErrorAction SilentlyContinue | ForEach-Object {
        Get-ChildItem $_.PSPath -ErrorAction SilentlyContinue | ForEach-Object { (Get-ItemProperty $_.PSPath -ErrorAction SilentlyContinue).ProductName }
    } | Where-Object { $_ } | Sort-Object -Unique)

    $ver = ([xml](Get-Content (Join-Path $dst 'PackageContents.xml'))).ApplicationPackage.AppVersion
    Write-Host ''
    Write-Host "  OFluid $ver installed to $dst" -ForegroundColor Green
    if ($found.Count) { Write-Host ("  AutoCAD found: " + ($found -join ', ')) }
    Write-Host '  Start AutoCAD. If it asks whether to load OFluid.dll, choose "Always Load".'
    Write-Host '  The OFluid ribbon tab appears; type OFLUID to open the palette.'
    Write-Host ''
}
catch {
    Stop-WithError $_.Exception.Message
}
