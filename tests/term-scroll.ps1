#requires -Version 5.1
# Verify terminal scrollback and auto-follow behavior through a real browser.
param(
    [int]$TcpPort = 22901,
    [int]$WebPort = 18081,
    [int]$DebugPort = 9666
)

$ErrorActionPreference = 'Stop'
$Root = Split-Path -Parent (Split-Path -Parent $PSCommandPath)
$edge = 'C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe'
$profile = Join-Path $Root "logs\ep-term-scroll-$DebugPort"
$hub = $null
$web = $null
$browser = $null
$writer = $null
$ws = $null

function Wait-Url([string]$Url, [int]$Seconds = 10) {
    $end = (Get-Date).AddSeconds($Seconds)
    do {
        try { return Invoke-WebRequest $Url -UseBasicParsing -TimeoutSec 1 }
        catch { Start-Sleep -Milliseconds 200 }
    } while ((Get-Date) -lt $end)
    throw "timeout waiting for $Url"
}

function Invoke-Cdp([string]$Expression) {
    $script:cdpId++
    $id = $script:cdpId
    $payload = @{ id = $id; method = 'Runtime.evaluate'; params = @{
        expression = $Expression; returnByValue = $true; awaitPromise = $true
    }} | ConvertTo-Json -Depth 6 -Compress
    $bytes = [Text.Encoding]::UTF8.GetBytes($payload)
    $ws.SendAsync((New-Object ArraySegment[byte] -ArgumentList @(,$bytes)),
        [Net.WebSockets.WebSocketMessageType]::Text, $true,
        [Threading.CancellationToken]::None).Wait()

    do {
        $buf = New-Object byte[] 1048576
        $sb = New-Object Text.StringBuilder
        do {
            $r = $ws.ReceiveAsync((New-Object ArraySegment[byte] -ArgumentList @(,$buf)),
                [Threading.CancellationToken]::None).Result
            [void]$sb.Append([Text.Encoding]::UTF8.GetString($buf, 0, $r.Count))
        } while (-not $r.EndOfMessage)
        $resp = $sb.ToString() | ConvertFrom-Json
    } while ($resp.id -ne $id)

    if ($resp.result.exceptionDetails) { throw "CDP expression failed [$Expression]: $($resp.result.exceptionDetails.text)" }
    if (-not $resp.result.result) { throw "CDP returned no result [$Expression]: $($sb.ToString())" }
    return $resp.result.result.value
}

function Read-Writer([int]$TimeoutMs = 3000) {
    $stream = $writer.GetStream()
    $end = (Get-Date).AddMilliseconds($TimeoutMs)
    $bytes = New-Object Collections.Generic.List[byte]
    do {
        while ($stream.DataAvailable) {
            $b = $stream.ReadByte()
            if ($b -ge 0) { $bytes.Add([byte]$b) }
        }
        if ($bytes.Count -gt 0) { Start-Sleep -Milliseconds 100; if (-not $stream.DataAvailable) { break } }
        Start-Sleep -Milliseconds 20
    } while ((Get-Date) -lt $end)
    return [Text.Encoding]::UTF8.GetString($bytes.ToArray())
}

function Send-Lines([int]$Start, [int]$Count) {
    $sb = New-Object Text.StringBuilder
    for ($i = $Start; $i -lt ($Start + $Count); $i++) {
        [void]$sb.AppendFormat("scrollback line {0:D4} abcdefghijklmnopqrstuvwxyz`r`n", $i)
    }
    $bytes = [Text.Encoding]::ASCII.GetBytes($sb.ToString())
    $stream = $writer.GetStream()
    $stream.Write($bytes, 0, $bytes.Length)
    $stream.Flush()
}

try {
    foreach ($port in @($TcpPort, $WebPort, $DebugPort)) {
        if (Get-NetTCPConnection -LocalPort $port -State Listen -ErrorAction SilentlyContinue) {
            throw "port $port is already in use"
        }
    }

    $hub = Start-Process (Join-Path $Root 'bin\hub4com.exe') -ArgumentList @(
        '--route=All:All', '--use-driver=tcp', "*$TcpPort", "*$TcpPort"
    ) -PassThru -WindowStyle Hidden
    Start-Sleep -Milliseconds 500
    $web = Start-Process (Join-Path $Root 'bin\serialweb.exe') -ArgumentList @(
        '--listen', "127.0.0.1:$WebPort", '--upstream', "127.0.0.1:$TcpPort",
        '--webroot', (Join-Path $Root 'web'), '--serial', 'TEST 115200 8N1'
    ) -PassThru -WindowStyle Hidden
    $null = Wait-Url "http://127.0.0.1:$WebPort/api/status"

    Remove-Item $profile -Recurse -Force -ErrorAction SilentlyContinue
    $browser = Start-Process $edge -ArgumentList @(
        '--headless=new', '--no-sandbox', '--disable-gpu', '--window-size=1100,700',
        "--remote-debugging-port=$DebugPort", "--user-data-dir=$profile", 'about:blank'
    ) -PassThru -WindowStyle Hidden
    $null = Wait-Url "http://127.0.0.1:$DebugPort/json/list"
    $page = Invoke-RestMethod "http://127.0.0.1:$DebugPort/json/new" -Method Put -TimeoutSec 5
    if (-not $page -or -not $page.webSocketDebuggerUrl) { throw 'could not create terminal page target' }
    $ws = New-Object Net.WebSockets.ClientWebSocket
    $ws.ConnectAsync([Uri]$page.webSocketDebuggerUrl, [Threading.CancellationToken]::None).Wait()
    $script:cdpId = 0
    $null = Invoke-Cdp "location.replace('http://127.0.0.1:$WebPort/');true"
    Start-Sleep -Seconds 2
    $pageInfo = Invoke-Cdp "JSON.stringify({href:location.href,title:document.title,ready:document.readyState,body:document.body?document.body.innerText.slice(0,120):''})"
    Write-Host "  page: $pageInfo"
    $viewReady = Invoke-Cdp "(function(){var v=document.getElementById('view');return !!v&&v.value==='term'&&!!document.getElementById('termPre');})()"
    if (-not $viewReady) { throw "terminal view is not the default: $pageInfo" }
    Write-Host '  [PASS] a fresh browser defaults to terminal view'
    Start-Sleep -Milliseconds 300

    $writer = New-Object Net.Sockets.TcpClient
    $writer.Connect('127.0.0.1', $TcpPort)
    Send-Lines 0 300
    Start-Sleep -Seconds 2

    $metrics = Invoke-Cdp "(function(){var l=document.getElementById('log'),p=document.getElementById('termPre');return JSON.stringify({top:l.scrollTop,height:l.scrollHeight,client:l.clientHeight,lines:p.textContent.split('\n').length});})()"
    $m = $metrics | ConvertFrom-Json
    if ($m.height -le $m.client -or $m.lines -lt 100) { throw "no scrollback: $metrics" }
    Write-Host "  [PASS] terminal has scrollback: $($m.lines) lines, $($m.height) > $($m.client) px"

    $null = Invoke-Cdp "(function(){var l=document.getElementById('log');l.scrollTop=0;return l.scrollTop;})()"
    Send-Lines 300 30
    Start-Sleep -Seconds 1
    $held = [int](Invoke-Cdp "document.getElementById('log').scrollTop")
    if ($held -ne 0) { throw "new data stole scroll position: $held" }
    Write-Host '  [PASS] new data does not pull an upward-scrolled view to the bottom'

    $null = Invoke-Cdp "(function(){var l=document.getElementById('log');l.scrollTop=l.scrollHeight;return l.scrollTop;})()"
    Send-Lines 330 30
    Start-Sleep -Seconds 1
    $gap = [int](Invoke-Cdp "(function(){var l=document.getElementById('log');return l.scrollHeight-l.scrollTop-l.clientHeight;})()")
    if ($gap -gt 2) { throw "auto-follow did not resume: bottom gap $gap" }
    Write-Host '  [PASS] auto-follow resumes after returning to the bottom'

    $copy = Invoke-Cdp @"
(function(){
  window.__copied='';
  try { Object.defineProperty(navigator,'clipboard',{configurable:true,value:{writeText:function(t){window.__copied=t;return Promise.resolve();},readText:function(){return Promise.resolve('PASTE-LINE\nNEXT');}}}); } catch(e){}
  var p=document.getElementById('termPre'),n=p.firstChild,r=document.createRange();
  r.setStart(n,0);r.setEnd(n,Math.min(18,n.length));
  var s=getSelection();s.removeAllRanges();s.addRange(r);
  document.getElementById('termCopy').click();
  return new Promise(function(ok){setTimeout(function(){ok(window.__copied);},100);});
})()
"@
    if (-not $copy -or $copy.Length -lt 5) { throw "terminal copy failed: '$copy'" }
    Write-Host "  [PASS] copy button copied selected terminal text: '$copy'"

    $kept = Invoke-Cdp @"
(function(){
  var b=document.getElementById('termCopy');
  var ev=new MouseEvent('mousedown',{bubbles:true,cancelable:true});
  b.dispatchEvent(ev);
  return JSON.stringify({prevented:ev.defaultPrevented,sel:String(getSelection()).length>0});
})()
"@
    $k = $kept | ConvertFrom-Json
    if (-not $k.prevented -or -not $k.sel) { throw "copy button steals the terminal selection: $kept" }
    Write-Host '  [PASS] copy button keeps the text selection alive on mousedown'

    $null = Read-Writer 200
    $pasteClicked = Invoke-Cdp "document.getElementById('termPaste').click();true"
    Start-Sleep -Milliseconds 500
    $pasted = Read-Writer 3000
    if ($pasted -ne "PASTE-LINE`rNEXT") { throw "terminal paste mismatch: '$($pasted.Replace("`r",'<CR>').Replace("`n",'<LF>'))'" }
    Write-Host '  [PASS] paste button sent clipboard text to TCP with newline converted to CR'

    $shiftV = Invoke-Cdp @"
(function(){
  var w=document.querySelector('.term-wrap');
  w.focus();
  var ev=new KeyboardEvent('keydown',{key:'v',ctrlKey:true,shiftKey:true,bubbles:true,cancelable:true});
  w.dispatchEvent(ev);
  return JSON.stringify({prevented:ev.defaultPrevented,focus:document.activeElement&&document.activeElement.id,active:document.getElementById('termPasteBox').classList.contains('active')});
})()
"@
    $sv = $shiftV | ConvertFrom-Json
    if ($sv.prevented -or $sv.focus -ne 'termPasteBox' -or -not $sv.active) { throw "Ctrl+Shift+V did not hand over to native paste: $shiftV" }
    Write-Host '  [PASS] Ctrl+Shift+V is left to native paste and enters paste mode'

    $null = Read-Writer 200
    $null = Invoke-Cdp @"
(function(){
  var box=document.getElementById('termPasteBox');
  var dt=new DataTransfer(); dt.setData('text/plain','PASTE2\nNEXT2');
  box.dispatchEvent(new ClipboardEvent('paste',{clipboardData:dt,bubbles:true,cancelable:true}));
  return true;
})()
"@
    Start-Sleep -Milliseconds 500
    $nativePaste = Read-Writer 3000
    if ($nativePaste -ne "PASTE2`rNEXT2") { throw "native paste mismatch: '$($nativePaste.Replace("`r",'<CR>').Replace("`n",'<LF>'))'" }
    Write-Host '  [PASS] native paste event sent clipboard text to TCP with CR conversion'

    $denied = Invoke-Cdp @"
(function(){
  try { Object.defineProperty(navigator,'clipboard',{configurable:true,value:{writeText:function(){return Promise.resolve();},readText:function(){return Promise.reject(new Error('denied'));}}}); } catch(e){}
  document.getElementById('termPaste').click();
  return new Promise(function(ok){setTimeout(function(){ok(document.activeElement&&document.activeElement.id);},200);});
})()
"@
    if ($denied -ne 'termPasteBox') { throw "paste permission fallback did not focus paste box: '$denied'" }
    $activeAfterDenied = Invoke-Cdp "(function(){var b=document.getElementById('termPasteBox'),h=document.getElementById('termPasteHint');return JSON.stringify({active:b.classList.contains('active'),hint:h&&h.classList.contains('show')});})()"
    $ad = $activeAfterDenied | ConvertFrom-Json
    if (-not $ad.active -or -not $ad.hint) { throw "paste mode overlay/banner missing: $activeAfterDenied" }
    Write-Host '  [PASS] denied clipboard permission enters paste mode with visible banner'

    $insecure = Invoke-Cdp @"
(function(){
  try { Object.defineProperty(window,'isSecureContext',{configurable:true,value:false}); } catch(e){}
  document.getElementById('termPaste').click();
  var b=document.getElementById('termPasteBox'),h=document.getElementById('termPasteHint');
  var out=JSON.stringify({active:b.classList.contains('active'),hint:h&&h.classList.contains('show')});
  try { Object.defineProperty(window,'isSecureContext',{configurable:true,value:true}); } catch(e){}
  return out;
})()
"@
    $ins = $insecure | ConvertFrom-Json
    if (-not $ins.active -or -not $ins.hint) { throw "insecure-context paste mode missing: $insecure" }
    Write-Host '  [PASS] HTTP LAN address explains why it cannot read the clipboard'

    $cancelled = Invoke-Cdp @"
(function(){
  document.getElementById('termPasteCancel').click();
  var b=document.getElementById('termPasteBox'),h=document.getElementById('termPasteHint');
  return JSON.stringify({active:b.classList.contains('active'),hint:h&&h.classList.contains('show')});
})()
"@
    $cc = $cancelled | ConvertFrom-Json
    if ($cc.active -or $cc.hint) { throw "paste mode did not close: $cancelled" }
    Write-Host '  [PASS] paste-mode banner cancel button works'

    $escaped = Invoke-Cdp @"
(function(){
  document.getElementById('termPaste').click();
  var b=document.getElementById('termPasteBox');
  b.dispatchEvent(new KeyboardEvent('keydown',{key:'Escape',bubbles:true,cancelable:true}));
  return b.classList.contains('active');
})()
"@
    if ($escaped) { throw 'Esc did not leave paste mode' }
    Write-Host '  [PASS] Esc leaves paste mode'

    $race = Invoke-Cdp @"
(function(){
  try { Object.defineProperty(navigator,'clipboard',{configurable:true,value:{writeText:function(){return Promise.resolve();},
    readText:function(){return new Promise(function(_,rej){setTimeout(function(){rej(new Error('denied'));},300);});}}}); } catch(e){}
  document.getElementById('termPaste').click();
  document.querySelector('.term-wrap').dispatchEvent(new KeyboardEvent('keydown',{key:'Escape',bubbles:true,cancelable:true}));
  return new Promise(function(ok){setTimeout(function(){
    ok(JSON.stringify({active:document.getElementById('termPasteBox').classList.contains('active'),
      hint:document.getElementById('termPasteHint').classList.contains('show')}));
  },700);});
})()
"@
    $rc = $race | ConvertFrom-Json
    if ($rc.active -or $rc.hint) { throw "Esc did not cancel a pending clipboard read: $race" }
    Write-Host '  [PASS] Esc cancels a slow clipboard read before paste mode opens'

    $menu = Invoke-Cdp @"
(function(){
  var w=document.querySelector('.term-wrap');
  var ev=new MouseEvent('contextmenu',{bubbles:true,cancelable:true,clientX:120,clientY:140});
  w.dispatchEvent(ev);
  var m=document.getElementById('termMenu');
  return JSON.stringify({prevented:ev.defaultPrevented,shown:!!m&&getComputedStyle(m).display!=='none',
    items:m?m.querySelectorAll('button').length:0,wraps:document.querySelectorAll('.term-wrap').length,
    active:document.getElementById('termPasteBox')?document.getElementById('termPasteBox').classList.contains('active'):null,
    view:document.getElementById('view')?document.getElementById('view').value:null});
})()
"@
    $mn = $menu | ConvertFrom-Json
    if (-not $mn.prevented -or -not $mn.shown -or $mn.items -lt 4) { throw "terminal context menu missing: $menu" }
    Write-Host "  [PASS] right click shows terminal menu with $($mn.items) actions"

    $menuCopy = Invoke-Cdp @"
(function(){
  window.__copied='';
  try { Object.defineProperty(navigator,'clipboard',{configurable:true,value:{writeText:function(t){window.__copied=t;return Promise.resolve();},readText:function(){return Promise.resolve('MENU\nPASTE');}}}); } catch(e){}
  var p=document.getElementById('termPre'),n=p.firstChild,r=document.createRange();
  r.setStart(n,0);r.setEnd(n,4);
  var s=getSelection();s.removeAllRanges();s.addRange(r);
  document.querySelector('#termMenu [data-a=copy]').click();
  return new Promise(function(ok){setTimeout(function(){ok(window.__copied);},100);});
})()
"@
    if ($menuCopy.Length -ne 4) { throw "menu copy failed: '$menuCopy'" }
    Write-Host "  [PASS] right-click menu copy works: '$menuCopy'"

    $null = Read-Writer 200
    $null = Invoke-Cdp "document.querySelector('#termMenu [data-a=paste]').click();true"
    Start-Sleep -Milliseconds 500
    $menuPaste = Read-Writer 3000
    if ($menuPaste -ne "MENU`rPASTE") { throw "menu paste mismatch: '$($menuPaste.Replace("`r",'<CR>').Replace("`n",'<LF>'))'" }
    Write-Host '  [PASS] right-click menu paste sends clipboard text to TCP'

    $copied2 = Invoke-Cdp @"
(function(){
  window.__copied='';
  try { Object.defineProperty(navigator,'clipboard',{configurable:true,value:{writeText:function(t){window.__copied=t;return Promise.resolve();},readText:function(){return Promise.resolve('');}}}); } catch(e){}
  var p=document.getElementById('termPre'),n=p.firstChild,r=document.createRange();
  r.setStart(n,0);r.setEnd(n,5);
  var s=getSelection();s.removeAllRanges();s.addRange(r);
  document.querySelector('.term-wrap').dispatchEvent(new KeyboardEvent('keydown',{key:'c',ctrlKey:true,shiftKey:true,bubbles:true,cancelable:true}));
  return new Promise(function(ok){setTimeout(function(){ok(window.__copied);},100);});
})()
"@
    if ($copied2.Length -ne 5) { throw "Ctrl+Shift+C copy mismatch: '$copied2'" }
    Write-Host "  [PASS] Ctrl+Shift+C copied selected text: '$copied2'"

    $visible = Invoke-Cdp "(function(){var t=document.getElementById('termTools');return getComputedStyle(t).display;})()"
    if ($visible -ne 'flex') { throw "terminal clipboard tools not visible: $visible" }
    Write-Host '  [PASS] terminal clipboard buttons are visible in terminal view'
    Write-Host 'TERM SCROLL/CLIPBOARD TEST: OK' -ForegroundColor Green
}
finally {
    if ($ws) { $ws.Dispose() }
    if ($writer) { $writer.Dispose() }
    foreach ($p in @($browser, $web, $hub)) {
        if ($p) { Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue }
    }
}
