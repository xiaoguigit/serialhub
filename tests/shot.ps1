#requires -Version 5.1
# Reliable page screenshot through CDP (waits, optionally runs JS, then captures).
param(
    [string]$Url = 'http://127.0.0.1:8080/',
    [string]$Out = '',
    [int]$Width = 1440,
    [int]$Height = 860,
    [int]$WaitMs = 3500,
    [string]$Eval = '',
    [string]$SendData = '',
    [int]$Port = 9333
)

$ErrorActionPreference = 'Stop'
$Root = Split-Path -Parent (Split-Path -Parent $PSCommandPath)
if (-not $Out) { $Out = Join-Path $Root 'docs\shot.png' }
$edge = 'C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe'
$profile = Join-Path $Root "logs\ep-shot-$Port"
$proc = Start-Process $edge -ArgumentList @(
    '--headless=new', '--no-sandbox', '--disable-gpu', '--hide-scrollbars',
    "--window-size=$Width,$Height", "--remote-debugging-port=$Port",
    "--user-data-dir=$profile", $Url) -PassThru -WindowStyle Hidden

Start-Sleep -Seconds 3
$targets = Invoke-RestMethod "http://127.0.0.1:$Port/json/list" -TimeoutSec 10
$page = $targets | Where-Object { $_.type -eq 'page' } | Select-Object -First 1
if (-not $page) { throw 'no page target' }

$ws = New-Object System.Net.WebSockets.ClientWebSocket
$ws.ConnectAsync([Uri]$page.webSocketDebuggerUrl, [Threading.CancellationToken]::None).Wait()

function Invoke-Cdp([string]$method, $params) {
    $payload = @{ id = [guid]::NewGuid().GetHashCode(); method = $method; params = $params } |
        ConvertTo-Json -Depth 8 -Compress
    $bytes = [Text.Encoding]::UTF8.GetBytes($payload)
    $ws.SendAsync((New-Object ArraySegment[byte] -ArgumentList @(,$bytes)),
        [System.Net.WebSockets.WebSocketMessageType]::Text, $true, [Threading.CancellationToken]::None).Wait()
    $buf = New-Object byte[] 10485760
    $sb = New-Object Text.StringBuilder
    do {
        $r = $ws.ReceiveAsync((New-Object ArraySegment[byte] -ArgumentList @(,$buf)), [Threading.CancellationToken]::None).Result
        [void]$sb.Append([Text.Encoding]::UTF8.GetString($buf, 0, $r.Count))
    } while (-not $r.EndOfMessage)
    return $sb.ToString() | ConvertFrom-Json
}

[void](Invoke-Cdp 'Page.enable' @{})
Start-Sleep -Milliseconds $WaitMs
if ($SendData) {
    $body = @{ data = $SendData; encoding = 'ascii' } | ConvertTo-Json -Compress
    $null = Invoke-RestMethod 'http://127.0.0.1:8080/api/send' -Method POST -ContentType 'application/json' -Body $body
    Start-Sleep -Milliseconds 1200
}
if ($Eval) {
    [void](Invoke-Cdp 'Runtime.evaluate' @{ expression = $Eval; returnByValue = $true })
    Start-Sleep -Milliseconds 1500
}
$shot = Invoke-Cdp 'Page.captureScreenshot' @{ format = 'png'; fromSurface = $true }
[IO.File]::WriteAllBytes($Out, [Convert]::FromBase64String($shot.result.data))
"wrote $Out $((Get-Item $Out).Length) bytes"

$ws.Dispose()
Stop-Process -Id $proc.Id -Force -ErrorAction SilentlyContinue
Get-Process msedge -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
