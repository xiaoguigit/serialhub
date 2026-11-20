#requires -Version 5.1
# Drive the monitor page through CDP: click quick-command send / sequence run.
param(
    [string]$PageUrl = 'http://127.0.0.1:8080/',
    [int]$DebugPort = 9222
)

$ErrorActionPreference = 'Stop'
$Root = Split-Path -Parent (Split-Path -Parent $PSCommandPath)
$edge = 'C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe'
$profile = Join-Path $Root 'logs\ep-cdp'
Get-Process msedge -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep -Milliseconds 500
$proc = Start-Process $edge -ArgumentList @(
    '--headless=new', '--no-sandbox', '--disable-gpu', '--hide-scrollbars',
    '--window-size=1440,860', "--remote-debugging-port=$DebugPort",
    "--user-data-dir=$profile", $PageUrl) -PassThru -WindowStyle Hidden
Start-Sleep -Seconds 3

$targets = Invoke-RestMethod "http://127.0.0.1:$DebugPort/json/list" -TimeoutSec 10
$page = $targets | Where-Object { $_.type -eq 'page' } | Select-Object -First 1
if (-not $page) { throw 'no page target' }
"target: " + $page.url

$ws = New-Object System.Net.WebSockets.ClientWebSocket
$ws.ConnectAsync([Uri]$page.webSocketDebuggerUrl, [Threading.CancellationToken]::None).Wait()
"ws connected"

$id = 0
function Invoke-Cdp([string]$expr) {
    $script:id++
    $payload = @{ id = $script:id; method = 'Runtime.evaluate'
                  params = @{ expression = $expr; returnByValue = $true; awaitPromise = $true } } | ConvertTo-Json -Depth 6 -Compress
    $bytes = [Text.Encoding]::UTF8.GetBytes($payload)
    $seg = New-Object ArraySegment[byte] -ArgumentList @(,$bytes)
    $ws.SendAsync($seg, [System.Net.WebSockets.WebSocketMessageType]::Text, $true, [Threading.CancellationToken]::None).Wait()

    $buf = New-Object byte[] 65536
    $sb = New-Object Text.StringBuilder
    do {
        $r = $ws.ReceiveAsync((New-Object ArraySegment[byte] -ArgumentList @(,$buf)), [Threading.CancellationToken]::None).Result
        [void]$sb.Append([Text.Encoding]::UTF8.GetString($buf, 0, $r.Count))
    } while (-not $r.EndOfMessage)
    $resp = $sb.ToString() | ConvertFrom-Json
    if ($resp.result.exceptionDetails) { return "JS ERROR: " + $resp.result.exceptionDetails.text }
    return $resp.result.result.value
}

function Get-Tx { (Invoke-RestMethod 'http://127.0.0.1:8080/api/status' -TimeoutSec 5).tx }

Start-Sleep -Seconds 1
$tx0 = Get-Tx
"tx before           : $tx0"

"--- 1) quick command: click first 发送 ---"
$r = Invoke-Cdp "(function(){var b=document.querySelector('#qlist .qitem button[data-act=send]'); if(!b) return 'no button'; b.click(); return 'clicked';})()"
"result: $r"
Start-Sleep -Milliseconds 800
$tx1 = Get-Tx
"tx after 1 send     : $tx1  (delta " + ($tx1 - $tx0) + ")"

"--- 2) add 2 steps to sequence and run 2 loops ---"
$r = Invoke-Cdp @"
(function(){
  var items=document.querySelectorAll('#qlist .qitem');
  if(items.length<2) return 'not enough items';
  items[0].querySelector('button[data-act=seq]').click();
  items[1].querySelector('button[data-act=seq]').click();
  document.getElementById('tabSeq').click();
  document.getElementById('sloop').value='2';
  document.getElementById('sloop').onchange();
  document.getElementById('sstart').click();
  return 'seq started';
})()
"@
"result: $r"
Start-Sleep -Seconds 4
$mid = Invoke-Cdp "document.getElementById('sstatus').textContent"
"seq status         : $mid"
$r = Invoke-Cdp "document.getElementById('sstop').click(); 'stopped'"
"result: $r"
$tx2 = Get-Tx
"tx after sequence   : $tx2  (delta " + ($tx2 - $tx1) + ")"

"--- 3) sequence saved in localStorage? ---"
$r = Invoke-Cdp "localStorage.getItem('sh.seq')"
"seq store: $r"

$ws.Dispose()
Get-Process msedge -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Stop-Process -Id $proc.Id -Force -ErrorAction SilentlyContinue
