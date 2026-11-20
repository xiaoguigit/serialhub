#requires -Version 5.1
# Verify the page renders a TX event coming from the server (broadcast), exactly once.
param(
    [string]$PageUrl = 'http://127.0.0.1:8080/',
    [int]$Port = 9555
)

$ErrorActionPreference = 'Stop'
$Root = Split-Path -Parent (Split-Path -Parent $PSCommandPath)
$edge = 'C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe'
$profile = Join-Path $Root 'logs\ep-txpage'
$uniq = 'TXCHK' + (Get-Random)
$proc = Start-Process $edge -ArgumentList @(
    '--headless=new','--no-sandbox','--disable-gpu','--window-size=1200,800',
    "--remote-debugging-port=$Port","--user-data-dir=$profile",$PageUrl) `
    -PassThru -WindowStyle Hidden
Start-Sleep -Seconds 3

$targets = Invoke-RestMethod "http://127.0.0.1:$Port/json/list" -TimeoutSec 10
$page = $targets | Where-Object { $_.type -eq 'page' } | Select-Object -First 1
$ws = New-Object System.Net.WebSockets.ClientWebSocket
$ws.ConnectAsync([Uri]$page.webSocketDebuggerUrl, [Threading.CancellationToken]::None).Wait()

function Invoke-Cdp([string]$expr) {
    $payload = @{ id = [guid]::NewGuid().GetHashCode(); method = 'Runtime.evaluate'
                  params = @{ expression = $expr; returnByValue = $true; awaitPromise = $true } } |
        ConvertTo-Json -Depth 6 -Compress
    $bytes = [Text.Encoding]::UTF8.GetBytes($payload)
    $ws.SendAsync((New-Object ArraySegment[byte] -ArgumentList @(,$bytes)),
        [System.Net.WebSockets.WebSocketMessageType]::Text, $true, [Threading.CancellationToken]::None).Wait()
    $buf = New-Object byte[] 1048576
    $sb = New-Object Text.StringBuilder
    do {
        $r = $ws.ReceiveAsync((New-Object ArraySegment[byte] -ArgumentList @(,$buf)), [Threading.CancellationToken]::None).Result
        [void]$sb.Append([Text.Encoding]::UTF8.GetString($buf, 0, $r.Count))
    } while (-not $r.EndOfMessage)
    $resp = $sb.ToString() | ConvertFrom-Json
    if ($resp.result.exceptionDetails) { return "JS ERROR: " + $resp.result.exceptionDetails.text }
    return $resp.result.result.value
}

Start-Sleep -Seconds 1
"page ready, live=" + (Invoke-Cdp "document.getElementById('conn').textContent")

$body = (@{ data = $uniq; encoding = 'ascii' } | ConvertTo-Json -Compress)
$null = Invoke-RestMethod 'http://127.0.0.1:8080/api/send' -Method POST -ContentType 'application/json' -Body $body
Start-Sleep -Seconds 2

$hits = Invoke-Cdp "Array.prototype.filter.call(document.querySelectorAll('.chunk'), function(e){ return e.textContent.indexOf('$uniq') >= 0; }).length"
"chunks containing $uniq : $hits (expect 1)"

$cls = Invoke-Cdp "(function(){var a=Array.prototype.filter.call(document.querySelectorAll('.chunk'), function(e){ return e.textContent.indexOf('$uniq') >= 0; }); return a.length? a[0].className : '(none)';})()"
"chunk class              : $cls (expect '* tx')"

$ws.Dispose()
Stop-Process -Id $proc.Id -Force -ErrorAction SilentlyContinue
Get-Process msedge -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
