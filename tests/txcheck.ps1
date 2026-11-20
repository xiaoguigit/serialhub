#requires -Version 5.1
# Verify that a POST /api/send is echoed as a TX event to EVERY browser (SSE viewer).
# Viewer A = raw curl SSE stream, Viewer B = a real page driven through CDP.
param(
    [string]$PageUrl = 'http://127.0.0.1:8080/',
    [int]$DebugPort = 9444
)

$ErrorActionPreference = 'Stop'
$Root = Split-Path -Parent (Split-Path -Parent $PSCommandPath)
$sseOut = Join-Path $Root 'logs\tx-sse.txt'
$profile = Join-Path $Root 'logs\ep-tx'
Remove-Item $sseOut -ErrorAction SilentlyContinue

$curl = Start-Process curl.exe -ArgumentList @('-sN','--max-time','25', ($PageUrl + 'api/stream')) `
    -RedirectStandardOutput $sseOut -PassThru -WindowStyle Hidden
Start-Sleep -Seconds 1

$edge = 'C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe'
$proc = Start-Process $edge -ArgumentList @(
    '--headless=new', '--no-sandbox', '--disable-gpu', "--window-size=1200,800",
    "--remote-debugging-port=$DebugPort", "--user-data-dir=$profile", $PageUrl) `
    -PassThru -WindowStyle Hidden
Start-Sleep -Seconds 3

$targets = Invoke-RestMethod "http://127.0.0.1:$DebugPort/json/list" -TimeoutSec 10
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
"viewer B ready"

# clear page log, then click the first quick command
[void](Invoke-Cdp "document.getElementById('clear').click(); 'cleared'")
$r = Invoke-Cdp "(function(){var b=document.querySelector('#qlist .qitem button[data-act=send]'); if(!b) return 'no button'; b.click(); return 'clicked';})()"
"click: $r"
Start-Sleep -Seconds 2

"--- viewer B (page) ---"
$txCount = Invoke-Cdp "document.querySelectorAll('.chunk.tx').length"
$txText  = Invoke-Cdp "(function(){var e=document.querySelector('.chunk.tx .ascii'); return e?e.textContent:'(none)';})()"
"tx chunks in page : $txCount"
"tx ascii in page  : [" + $txText + "]"

"--- viewer A (raw SSE) ---"
$lines = Get-Content $sseOut -ErrorAction SilentlyContinue
$txEvents = @($lines | Where-Object { $_ -eq 'event: tx' }).Count
"event: tx count   : $txEvents"
$b64 = ($lines | Select-String -Pattern '^data: ' | Select-Object -Last 1)
if ($b64) {
    $s = $b64.Line.Substring(6)
    try { "last tx payload   : [" + [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($s)) + "]" } catch {}
}

[void](Invoke-Cdp "document.getElementById('sendbox').value='HELLO-B'; document.getElementById('send').click(); 'sent'")
Start-Sleep -Seconds 2
$txCount2 = Invoke-Cdp "document.querySelectorAll('.chunk.tx').length"
"after 2nd send, tx chunks: $txCount2 (expect 2)"
$txEvents2 = @((Get-Content $sseOut) | Where-Object { $_ -eq 'event: tx' }).Count
"viewer A tx events       : $txEvents2 (expect 2)"

$ws.Dispose()
Stop-Process -Id $curl.Id -Force -ErrorAction SilentlyContinue
Stop-Process -Id $proc.Id -Force -ErrorAction SilentlyContinue
Get-Process msedge -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
