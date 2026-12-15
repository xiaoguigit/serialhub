#requires -Version 5.1
<#
    One-command regression suite for SerialHub.

        .\tests\run-all.ps1              # build + unit + smoke (needs a free COM port)
        .\tests\run-all.ps1 -NoBuild     # skip the build step

    Steps:
      1. build.ps1                       (compiles panel + gateway)
      2. ansi vectors                    (C# terminal buffer vs tests\ansi-vectors.txt)
      3. mcp protocol smoke              (tools/list, status, expect, write)
      4. serialctl smoke                 (status / write / read against a fake board)
      5. package sanity                  (installer + portable zip exist and contain tools\)
#>
param([switch]$NoBuild, [string]$HostName = '127.0.0.1')

$ErrorActionPreference = 'Stop'
$Root = Split-Path -Parent (Split-Path -Parent $PSCommandPath)
$csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$py = 'C:\Program Files\Python312\python.exe'
if (-not (Test-Path $py)) { $py = 'python' }
$failed = @()

function Step($name, [scriptblock]$body) {
    Write-Host ("`n=== " + $name + " ===") -ForegroundColor Cyan
    try { & $body; if ($LASTEXITCODE -ne 0 -and $null -ne $LASTEXITCODE) { throw "exit $LASTEXITCODE" } }
    catch { Write-Host ("  FAILED: " + $_.Exception.Message) -ForegroundColor Red; $script:failed += $name }
}

if (-not $NoBuild) {
    Step 'build' { powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $Root 'build.ps1') }
}

Step 'ansi vectors' {
    $out = Join-Path $env:TEMP 'ansi_check.exe'
    & $csc /nologo /target:exe "/out:$out" (Join-Path $Root 'tests\ansi_check.cs') (Join-Path $Root 'ui\TermScreen.cs') | Out-Null
    & $out (Join-Path $Root 'tests\ansi-vectors.txt')
    if ($LASTEXITCODE -ne 0) { throw 'ansi vectors failed' }
}

Step 'sgr vectors' {
    $out = Join-Path $env:TEMP 'sgr_check.exe'
    & $csc /nologo /target:exe "/out:$out" (Join-Path $Root 'tests\sgr_check.cs') (Join-Path $Root 'ui\TermScreen.cs') | Out-Null
    & $out (Join-Path $Root 'tests\sgr-vectors.txt')
    if ($LASTEXITCODE -ne 0) { throw 'sgr vectors failed' }
}

# make sure the proxy is up (start it if nobody is listening)
$started = $false
if (-not (Get-NetTCPConnection -LocalPort 2101 -State Listen -ErrorAction SilentlyContinue)) {
    Write-Host 'starting SerialHub profiles ...' -ForegroundColor Yellow
    # launch via Start-Process: piping a GUI exe would keep the pipeline open
    Start-Process -FilePath (Join-Path $Root 'SerialHub.exe') -ArgumentList '--start' -WindowStyle Hidden | Out-Null
    $started = $true
    Start-Sleep -Seconds 3
}

# a fake board so the serial side has something to talk to
$fake = $null
try { $fake = Start-Process $py -ArgumentList @((Join-Path $Root 'tests\fakeboard.py'), '127.0.0.1', '2101') -PassThru -WindowStyle Hidden } catch { }
Start-Sleep -Milliseconds 800

$token = ''
try {
    $ini = Join-Path $Root 'etc\serialhub.ini'
    if (Test-Path $ini) {
        $m = Select-String -Path $ini -Pattern '^token\s*=\s*(\S+)' | Select-Object -First 1
        if ($m) { $token = $m.Matches[0].Groups[1].Value }
    }
} catch { }

Step 'mcp smoke' {
    if ($token) { $env:MCP_ARGS = "--ports com1=2101:8080 --token $token" }
    else { $env:MCP_ARGS = '--ports com1=2101:8080' }
    & $py (Join-Path $Root 'tests\mcp_smoke.py')
    Remove-Item Env:\MCP_ARGS -ErrorAction SilentlyContinue
    if ($LASTEXITCODE -ne 0) { throw 'mcp smoke failed' }
}

Step 'cli smoke' {
    $common = @('--host', $HostName)
    if ($token) { $common += @('--token', $token) }
    & $py (Join-Path $Root 'tools\serialctl.py') @common status | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'serialctl status failed' }
    & $py (Join-Path $Root 'tools\serialctl.py') @common write 'AT' | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'serialctl write failed' }
}

Step 'local terminal scrollback' {
    $out = Join-Path $env:TEMP 'local_scroll_check.exe'
    & $csc /nologo /target:exe /r:System.Windows.Forms.dll /r:System.Drawing.dll "/out:$out" `
        (Join-Path $Root 'tests\local_scroll_check.cs') (Join-Path $Root 'ui\TermScreen.cs') | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'local terminal scrollback compile failed' }
    & $out
    if ($LASTEXITCODE -ne 0) { throw 'local terminal scrollback test failed' }
}

Step 'profile recovery' {
    $dir = Join-Path $env:TEMP ('prec-' + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $dir | Out-Null
    $out = Join-Path $dir 'profile_recover.exe'
    & $csc /nologo /target:exe "/out:$out" (Join-Path $Root 'tests\profile_recover.cs') (Join-Path $Root 'ui\Profiles.cs') | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'profile recovery test compile failed' }
    & $out
    $code = $LASTEXITCODE
    Remove-Item $dir -Recurse -Force -ErrorAction SilentlyContinue
    if ($code -ne 0) { throw 'profile recovery test failed' }
}

Step 'port conflict + COM presence' {
    $dir = Join-Path $env:TEMP ('pcc-' + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $dir | Out-Null
    $out = Join-Path $dir 'pcc.exe'
    & $csc /nologo /target:exe /main:PortConflictCheck /r:System.Windows.Forms.dll /r:System.Drawing.dll "/out:$out" `
        (Join-Path $Root 'tests\port_conflict_check.cs') (Join-Path $Root 'ui\SerialHubUi.cs') `
        (Join-Path $Root 'ui\Profiles.cs') (Join-Path $Root 'ui\TermScreen.cs') (Join-Path $Root 'ui\PortEditor.cs') | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'port conflict test compile failed' }
    & $out
    $code = $LASTEXITCODE
    Remove-Item $dir -Recurse -Force -ErrorAction SilentlyContinue
    if ($code -ne 0) { throw 'port conflict test failed' }
}

Step 'web security' {
    powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $Root 'tests\web-security.ps1')
    if ($LASTEXITCODE -ne 0) { throw 'web security test failed' }
}

Step 'web terminal scrollback + clipboard' {
    powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $Root 'tests\term-scroll.ps1')
    if ($LASTEXITCODE -ne 0) { throw 'terminal scrollback browser test failed' }
}

Step 'docs + mcp sync' {
    $ver = (Get-Content (Join-Path $Root 'VERSION') -Raw).Trim()
    $problems = @()

    # 1. tool versions must match VERSION
    foreach ($tool in @('tools\serialhub_mcp.py', 'tools\serialctl.py')) {
        $path = Join-Path $Root $tool
        $m = Select-String -Path $path -Pattern '^VERSION = "([^"]+)"' | Select-Object -First 1
        if (-not $m) { $problems += ($tool + " has no VERSION constant") }
        elseif ($m.Matches[0].Groups[1].Value -ne $ver) { $problems += ($tool + " VERSION=" + $m.Matches[0].Groups[1].Value + " but VERSION=" + $ver) }
    }

    # 2. docs must not mention buttons that no longer exist
    $stale = @('启动代理', '停止代理', '保存设置', '还原按钮')
    foreach ($doc in @('README.md', '使用说明.txt', 'tools\MCP接入说明.md', 'tools\skills\serial\SKILL.md')) {
        $path = Join-Path $Root $doc
        if (-not (Test-Path $path)) { continue }
        foreach ($word in $stale) {
            $hit = Select-String -Path $path -Pattern $word -SimpleMatch | Select-Object -First 1
            if ($hit) { $problems += ($doc + ":" + $hit.LineNumber + " 提到已不存在的「" + $word + "」") }
        }
    }

    # 3. MCP/CLI must expose the port catalogue
    $mcp = Get-Content (Join-Path $Root 'tools\serialhub_mcp.py') -Raw
    if ($mcp -notmatch 'serial_ports') { $problems += 'serialhub_mcp.py 缺少 serial_ports 工具' }
    $cli = Get-Content (Join-Path $Root 'tools\serialctl.py') -Raw
    if ($cli -notmatch 'def cmd_ports') { $problems += 'serialctl.py 缺少 ports 子命令' }
    if ($mcp -notmatch '/api/ports') { $problems += 'serialhub_mcp.py 未使用 /api/ports' }

    if ($problems.Count -gt 0) {
        $problems | ForEach-Object { Write-Host ("  ! " + $_) -ForegroundColor Yellow }
        throw ($problems.Count.ToString() + ' 处文档/工具与实现不一致')
    }
    Write-Host ("  VERSION=$ver, tools/doc/MCP 一致") -ForegroundColor Green
}
Step 'package sanity' {
    $setup = Get-ChildItem (Join-Path $Root 'dist') -Filter 'SerialHub-Setup-*.exe' -ErrorAction SilentlyContinue | Select-Object -First 1
    $zip = Get-ChildItem (Join-Path $Root 'dist') -Filter 'SerialHub-*-portable.zip' -ErrorAction SilentlyContinue | Select-Object -First 1
    if (-not $setup) { throw 'installer missing (run release.ps1)' }
    if (-not $zip) { throw 'portable zip missing (run release.ps1)' }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $z = [System.IO.Compression.ZipFile]::OpenRead($zip.FullName)
    $names = $z.Entries | ForEach-Object { $_.FullName }
    if (-not ($names -like 'tools\serialhub_mcp.py')) { $z.Dispose(); throw 'zip lacks tools\serialhub_mcp.py' }
    if (-not ($names -like 'web\hub.html')) { $z.Dispose(); throw 'zip lacks web\hub.html' }
    if (-not ($names -contains 'LICENSE')) { $z.Dispose(); throw 'zip lacks MIT LICENSE' }
    if (-not ($names -contains 'THIRD_PARTY_NOTICES.md')) { $z.Dispose(); throw 'zip lacks third-party notices' }
    if (-not ($names -like 'licenses\GPL-2.0.txt')) { $z.Dispose(); throw 'zip lacks GPL-2.0 text' }
    if (-not ($names -like 'licenses\hub4com-2.1.0.0-source.zip')) { $z.Dispose(); throw 'zip lacks matching hub4com source' }
    $z.Dispose()
    Write-Host ("  installer {0:N0} KB, portable {1:N0} KB" -f ($setup.Length / 1kb), ($zip.Length / 1kb))
}

if ($fake) { Stop-Process -Id $fake.Id -Force -ErrorAction SilentlyContinue }
if ($started) { Write-Host ' (SerialHub was started for this run and left running)' -ForegroundColor DarkGray }

Write-Host ''
if ($failed.Count -eq 0) { Write-Host 'RESULT: ALL PASS' -ForegroundColor Green; exit 0 }
Write-Host ('RESULT: FAILED -> ' + ($failed -join ', ')) -ForegroundColor Red
exit 1
