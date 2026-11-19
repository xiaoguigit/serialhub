#requires -Version 5.1
<#
    Build SerialHub from source.
    - extracts hub4com.exe from the vendored com0com package if bin\hub4com.exe is missing
    - compiles web\SerialWeb.cs      -> bin\serialweb.exe
    - compiles ui\SerialHubUi.cs     -> SerialHub.exe
    Uses the .NET Framework csc.exe that ships with Windows (no SDK required).
#>
param([switch]$Force)

$ErrorActionPreference = 'Stop'
$Root = Split-Path -Parent $PSCommandPath
$csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) { throw "csc.exe not found: $csc" }

# --- third party engine -------------------------------------------------
$hubExe = Join-Path $Root 'bin\hub4com.exe'
if ($Force -or -not (Test-Path $hubExe)) {
    $zip = Join-Path $Root 'vendor\hub4com-386.zip'
    if (-not (Test-Path $zip)) { throw "missing vendor package: $zip" }
    $tmp = Join-Path $env:TEMP ('sh-build-' + [guid]::NewGuid().ToString('N'))
    Expand-Archive -Path $zip -DestinationPath $tmp -Force
    $found = Get-ChildItem $tmp -Recurse -Filter hub4com.exe | Select-Object -First 1
    if (-not $found) { throw 'hub4com.exe not found inside vendor zip' }
    New-Item -ItemType Directory -Force -Path (Join-Path $Root 'bin') | Out-Null
    Copy-Item $found.FullName $hubExe -Force
    foreach ($bat in @('com2tcp.bat', 'com2tcp-rfc2217.bat')) {
        $b = Get-ChildItem $tmp -Recurse -Filter $bat | Select-Object -First 1
        if ($b) { Copy-Item $b.FullName (Join-Path $Root "bin\$bat") -Force }
    }
    Remove-Item $tmp -Recurse -Force
    Write-Host "hub4com.exe restored from vendor package" -ForegroundColor Green
}

# --- web gateway --------------------------------------------------------
Write-Host 'compiling bin\serialweb.exe ...'
& $csc /nologo /target:exe /optimize+ "/out:$(Join-Path $Root 'bin\serialweb.exe')" (Join-Path $Root 'web\SerialWeb.cs')
if ($LASTEXITCODE -ne 0) { throw 'serialweb build failed' }

# --- control panel ------------------------------------------------------
Write-Host 'compiling SerialHub.exe ...'
& $csc /nologo /target:winexe /codepage:65001 /optimize+ /r:System.Windows.Forms.dll /r:System.Drawing.dll `
    "/win32icon:$(Join-Path $Root 'assets\serialhub.ico')" `
    "/out:$(Join-Path $Root 'SerialHub.exe')" (Join-Path $Root 'ui\SerialHubUi.cs') (Join-Path $Root 'ui\Profiles.cs') (Join-Path $Root 'ui\TermScreen.cs')
if ($LASTEXITCODE -ne 0) { throw 'control panel build failed' }

Write-Host 'build OK' -ForegroundColor Green
