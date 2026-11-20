#requires -Version 5.1
<#
    Build the portable (green) package:  dist\SerialHub-<version>-portable.zip
    The zip contains a self-contained folder; unzip anywhere and run SerialHub.exe.
#>
param(
    [string]$Version = '',
    [switch]$SkipBuild
)

$ErrorActionPreference = 'Stop'
$Root = Split-Path -Parent $PSCommandPath
if (-not $Version) {
    $vf = Join-Path $Root 'VERSION'
    $Version = if (Test-Path $vf) { (Get-Content $vf -Raw).Trim() } else { '0.0.0' }
}

# stop a running instance, otherwise the exe is locked and the build fails
$wasRunning = [bool](Get-Process hub4com, serialweb -ErrorAction SilentlyContinue)
if ($wasRunning) {
    Write-Host 'stopping the running SerialHub before build ...' -ForegroundColor Yellow
    Get-Process SerialHub -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
    $starter = Join-Path $Root 'SerialHub.exe'
    if (Test-Path $starter) { & $starter --stop | Out-Null }
    Start-Sleep -Seconds 2
}

if (-not $SkipBuild) { & (Join-Path $Root 'build.ps1') }   # build.ps1 throws on failure

$dist = Join-Path $Root 'dist'
$stage = Join-Path $dist "SerialHub-$Version"
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
New-Item -ItemType Directory -Force -Path $stage | Out-Null

Copy-Item (Join-Path $Root 'SerialHub.exe') $stage -Force
Copy-Item (Join-Path $Root 'VERSION') $stage -Force -ErrorAction SilentlyContinue
Copy-Item (Join-Path $Root 'README.md') $stage -Force
Copy-Item (Join-Path $Root 'CHANGELOG.md') $stage -Force -ErrorAction SilentlyContinue
Copy-Item (Join-Path $Root 'serialhub.ps1') $stage -Force
Copy-Item (Join-Path $Root '使用说明.txt') $stage -Force -ErrorAction SilentlyContinue
foreach ($f in @('安装.cmd', 'install.ps1', '卸载.cmd', 'uninstall.ps1')) {
    $src = Join-Path $Root $f
    if (Test-Path $src) { Copy-Item $src $stage -Force }
}

# stamp the repo tools first so source and package always agree
foreach ($tool in @('serialhub_mcp.py', 'serialctl.py')) {
    $src = Join-Path $Root ("tools\" + $tool)
    if (Test-Path $src) {
        $txt = [IO.File]::ReadAllText($src)
        $txt = [regex]::Replace($txt, '(?m)^VERSION = "[^"]*"', ('VERSION = "' + $Version + '"'))
        [IO.File]::WriteAllText($src, $txt, (New-Object Text.UTF8Encoding($false)))
    }
}

foreach ($d in @('bin', 'web', 'clients', 'etc', 'docs', 'tools')) {
    $src = Join-Path $Root $d
    if (Test-Path $src) {
        Copy-Item $src (Join-Path $stage $d) -Recurse -Force
    }
}
New-Item -ItemType Directory -Force -Path (Join-Path $stage 'logs') | Out-Null

# keep only what a user needs from bin (drop build leftovers)
Get-ChildItem (Join-Path $stage 'bin') -File |
    Where-Object { $_.Extension -notin '.exe', '.bat' } |
    Remove-Item -Force
Get-ChildItem (Join-Path $stage 'web') -Filter *.cs -ErrorAction SilentlyContinue | Remove-Item -Force
# ports.json is generated at runtime; ship an empty one
Remove-Item (Join-Path $stage 'web\ports.json') -Force -ErrorAction SilentlyContinue
# stamp the shipped tools with the release version (keeps docs/MCP in sync)
foreach ($tool in @('serialhub_mcp.py', 'serialctl.py')) {
    $f = Join-Path $stage ("tools\" + $tool)
    if (Test-Path $f) {
        $txt = [IO.File]::ReadAllText($f)
        $txt = [regex]::Replace($txt, '(?m)^VERSION = "[^"]*"', ('VERSION = "' + $Version + '"'))
        [IO.File]::WriteAllText($f, $txt, (New-Object Text.UTF8Encoding($false)))
        Write-Host ("  stamped " + $tool + " -> " + $Version) -ForegroundColor DarkGray
    }
}
Get-ChildItem (Join-Path $stage 'tools') -Filter '__pycache__' -Recurse -ErrorAction SilentlyContinue | Remove-Item -Recurse -Force

$zip = Join-Path $dist "SerialHub-$Version-portable.zip"
if (Test-Path $zip) { Remove-Item $zip -Force }
Compress-Archive -Path (Join-Path $stage '*') -DestinationPath $zip -CompressionLevel Optimal

$size = [math]::Round((Get-Item $zip).Length / 1KB)
Write-Host ("portable package: $zip  ({0:N0} KB, version {1})" -f $size, $Version) -ForegroundColor Green

# --- Inno Setup installer (optional, only if ISCC.exe is available) ---
$iscc = 'C:\Program Files (x86)\Inno Setup 6\ISCC.exe'
$iss = Join-Path $Root 'packaging\serialhub.iss'
if ((Test-Path $iscc) -and (Test-Path $iss)) {
    Write-Host 'building installer (Inno Setup) ...'
    & $iscc "/DAppVer=$Version" $iss | Out-Null
    if ($LASTEXITCODE -ne 0) { Write-Host 'installer build FAILED' -ForegroundColor Red }
    else {
        $setup = Join-Path $dist "SerialHub-Setup-$Version.exe"
        if (Test-Path $setup) {
            Write-Host ("installer: $setup  ({0:N0} KB)" -f ((Get-Item $setup).Length / 1KB)) -ForegroundColor Green
        }
    }
}
else { Write-Host 'Inno Setup not found - installer skipped (portable zip is enough)' -ForegroundColor DarkYellow }

# bring the proxy back if it was running before the build
if ($wasRunning) {
    $starter = Join-Path $Root 'SerialHub.exe'
    if (Test-Path $starter) {
        Start-Process -FilePath $starter -ArgumentList '--start' -WindowStyle Hidden | Out-Null
        Write-Host 'proxy restarted' -ForegroundColor Green
    }
}
