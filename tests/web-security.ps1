#requires -Version 5.1
# Verify the gateway rejects path traversal and still serves normal pages.
param([int]$WebPort = 18088)

$ErrorActionPreference = 'Stop'
$Root = Split-Path -Parent (Split-Path -Parent $PSCommandPath)
$web = $null

function Send-Raw([string]$Request) {
    $c = New-Object Net.Sockets.TcpClient
    try {
        $c.Connect('127.0.0.1', $WebPort)
        $b = [Text.Encoding]::ASCII.GetBytes($Request)
        $s = $c.GetStream()
        $s.Write($b, 0, $b.Length); $s.Flush()
        $s.ReadTimeout = 3000
        $buf = New-Object byte[] 65536
        $n = $s.Read($buf, 0, $buf.Length)
        return [Text.Encoding]::ASCII.GetString($buf, 0, $n)
    }
    finally { $c.Close() }
}

try {
    if (Get-NetTCPConnection -LocalPort $WebPort -State Listen -ErrorAction SilentlyContinue) {
        throw "port $WebPort is already in use"
    }
    $web = Start-Process (Join-Path $Root 'bin\serialweb.exe') -ArgumentList @(
        '--listen', "127.0.0.1:$WebPort", '--upstream', '127.0.0.1:22999',
        '--webroot', (Join-Path $Root 'web'), '--serial', 'TEST 115200 8n1'
    ) -PassThru -WindowStyle Hidden
    Start-Sleep -Milliseconds 800

    $ok = Send-Raw "GET / HTTP/1.1`r`nHost: 127.0.0.1`r`nConnection: close`r`n`r`n"
    if ($ok -notmatch '^HTTP/1\.1 200') { throw "normal page failed: $($ok.Split("`r`n")[0])" }
    Write-Host '  [PASS] normal page still served'

    $trav = Send-Raw "GET /../README.md HTTP/1.1`r`nHost: 127.0.0.1`r`nConnection: close`r`n`r`n"
    if ($trav -notmatch '^HTTP/1\.1 404') { throw "path traversal not blocked: $($trav.Split("`r`n")[0])" }
    Write-Host '  [PASS] /../README.md rejected with 404'

    $enc = Send-Raw "GET /..%2fREADME.md HTTP/1.1`r`nHost: 127.0.0.1`r`nConnection: close`r`n`r`n"
    if ($enc -notmatch '^HTTP/1\.1 404') { throw "encoded traversal not blocked: $($enc.Split("`r`n")[0])" }
    Write-Host '  [PASS] encoded traversal rejected with 404'
    Write-Host 'WEB SECURITY TEST: OK' -ForegroundColor Green
}
finally {
    if ($web) { Stop-Process -Id $web.Id -Force -ErrorAction SilentlyContinue }
}
