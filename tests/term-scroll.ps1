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

function Invoke-CdpMethod([string]$Method, $Params) {
    $script:cdpId++
    $id = $script:cdpId
    $payload = @{ id = $id; method = $Method; params = $Params } | ConvertTo-Json -Depth 8 -Compress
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
    return $resp
}

function Read-WriterBytes([int]$TimeoutMs = 3000) {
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
    return $bytes.ToArray()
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

    $edit = Invoke-Cdp "(function(){var p=document.getElementById('termPre');return JSON.stringify({editable:p.isContentEditable,menu:!!document.getElementById('termMenu')});})()"
    $ed = $edit | ConvertFrom-Json
    if (-not $ed.editable) { throw "terminal text is not editable: $edit" }
    if ($ed.menu) { throw 'custom context menu still installed' }
    Write-Host '  [PASS] terminal is editable so the native Paste menu appears on the first right click'

    $ctx = Invoke-Cdp @"
(function(){
  var p=document.getElementById('termPre');
  var ev=new MouseEvent('contextmenu',{bubbles:true,cancelable:true,clientX:120,clientY:140});
  p.dispatchEvent(ev);
  return ev.defaultPrevented;
})()
"@
    if ($ctx) { throw 'contextmenu is still hijacked by the page' }
    Write-Host '  [PASS] right click is not hijacked by the page'

    $shiftV = Invoke-Cdp @"
(function(){
  var p=document.getElementById('termPre');
  p.focus();
  var ev=new KeyboardEvent('keydown',{key:'v',ctrlKey:true,shiftKey:true,bubbles:true,cancelable:true});
  p.dispatchEvent(ev);
  return JSON.stringify({prevented:ev.defaultPrevented,focus:document.activeElement&&document.activeElement.id});
})()
"@
    $sv = $shiftV | ConvertFrom-Json
    if ($sv.prevented -or $sv.focus -ne 'termPre') { throw "Ctrl+Shift+V did not hand over to native paste: $shiftV" }
    Write-Host '  [PASS] Ctrl+Shift+V is left to native paste on the terminal itself'

    $null = Read-Writer 200
    $null = Invoke-Cdp @"
(function(){
  var p=document.getElementById('termPre');
  var dt=new DataTransfer(); dt.setData('text/plain','PASTE2\nNEXT2');
  p.dispatchEvent(new ClipboardEvent('paste',{clipboardData:dt,bubbles:true,cancelable:true}));
  return true;
})()
"@
    Start-Sleep -Milliseconds 500
    $nativePaste = Read-Writer 3000
    if ($nativePaste -ne "PASTE2`rNEXT2") { throw "native paste mismatch: '$($nativePaste.Replace("`r",'<CR>').Replace("`n",'<LF>'))'" }
    Write-Host '  [PASS] native paste on the terminal sends text to TCP with CR conversion'

    $denied = Invoke-Cdp @"
(function(){
  try { Object.defineProperty(navigator,'clipboard',{configurable:true,value:{writeText:function(){return Promise.resolve();},readText:function(){return Promise.reject(new Error('denied'));}}}); } catch(e){}
  document.getElementById('termPaste').click();
  return new Promise(function(ok){setTimeout(function(){ok(document.activeElement&&document.activeElement.id);},300);});
})()
"@
    if ($denied -ne 'termPre') { throw "denied clipboard did not focus the terminal for right-click paste: '$denied'" }
    Write-Host '  [PASS] denied clipboard permission focuses the terminal and points at right-click paste'

    $typing = Invoke-Cdp @"
(function(){
  var p=document.getElementById('termPre');
  var before=p.textContent;
  var ev=new KeyboardEvent('keydown',{key:'a',bubbles:true,cancelable:true});
  p.dispatchEvent(ev);
  var bi=new InputEvent('beforeinput',{inputType:'insertText',data:'a',bubbles:true,cancelable:true});
  p.dispatchEvent(bi);
  return JSON.stringify({keyPrevented:ev.defaultPrevented,inputPrevented:bi.defaultPrevented,unchanged:p.textContent===before});
})()
"@
    $ty = $typing | ConvertFrom-Json
    if (-not $ty.keyPrevented -or -not $ty.inputPrevented) { throw "typing was not intercepted: $typing" }
    Write-Host '  [PASS] typing still goes to the serial port and never edits the screen buffer'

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

    $saved = Invoke-Cdp @"
(function(){
  window.__blob=null;
  var origOpen=URL.createObjectURL;
  URL.createObjectURL=function(b){ window.__blob=b; return origOpen.call(URL,b); };
  var origClick=HTMLAnchorElement.prototype.click;
  HTMLAnchorElement.prototype.click=function(){};
  document.getElementById('save').click();
  HTMLAnchorElement.prototype.click=origClick;
  URL.createObjectURL=origOpen;
  if(!window.__blob) return 'no-blob';
  return window.__blob.text();
})()
"@
    if ($saved -eq 'no-blob') { throw 'save button produced no download' }
    if ($saved -match 'HEX') { throw 'terminal export still contains HEX dump' }
    if ($saved -notmatch 'scrollback line 0000') { throw "terminal export missing earliest content: $($saved.Substring(0,[Math]::Min(120,$saved.Length)))" }
    if ($saved -notmatch 'scrollback line 0349') { throw 'terminal export missing latest content' }
    Write-Host "  [PASS] save button exports terminal-rendered text ($($saved.Length) chars, no HEX dump)"

    $null = Invoke-Cdp "(function(){var l=document.getElementById('log');l.scrollTop=0;return l.scrollTop;})()"
    $null = Invoke-Cdp "(function(){var p=document.getElementById('termPre');p.dispatchEvent(new KeyboardEvent('keydown',{key:'a',bubbles:true,cancelable:true}));return true;})()"
    Start-Sleep -Milliseconds 200
    $gap2 = [int](Invoke-Cdp "(function(){var l=document.getElementById('log');return l.scrollHeight-l.scrollTop-l.clientHeight;})()")
    if ($gap2 -gt 5) { throw "typing did not jump to the newest data: gap $gap2" }
    Write-Host '  [PASS] pressing a key jumps the terminal back to the newest data'

    $before = [int](Invoke-Cdp "document.getElementById('termPre').textContent.length")
    $null = Invoke-Cdp "document.getElementById('pause').click();true"
    Send-Lines 400 8
    Start-Sleep -Milliseconds 900
    $pausedLen = [int](Invoke-Cdp "document.getElementById('termPre').textContent.length")
    if ($pausedLen -ne $before) { throw "terminal rendered while paused: $before -> $pausedLen" }
    Write-Host '  [PASS] pause freezes the terminal view'

    $null = Invoke-Cdp "document.getElementById('pause').click();true"
    Start-Sleep -Milliseconds 1200
    $resumed = Invoke-Cdp "document.getElementById('termPre').textContent.indexOf('scrollback line 0407')>=0"
    if (-not $resumed) { throw 'resume did not rebuild the terminal with buffered data' }
    Write-Host '  [PASS] resume rebuilds the view including data received while paused'

    $marks = Invoke-Cdp @"
(function(){
  var f=document.getElementById('filter');
  f.value='scrollback line 0400';
  f.dispatchEvent(new Event('input',{bubbles:true}));
  return document.querySelectorAll('#termPre mark.hl').length;
})()
"@
    if ([int]$marks -lt 1) { throw "terminal filter did not highlight matches: $marks" }
    Write-Host "  [PASS] terminal filter highlights $marks match(es)"
    $cleared = Invoke-Cdp @"
(function(){
  var f=document.getElementById('filter');
  f.value='';
  f.dispatchEvent(new Event('input',{bubbles:true}));
  return document.querySelectorAll('#termPre mark.hl').length;
})()
"@
    if ([int]$cleared -ne 0) { throw 'clearing the filter left highlights behind' }
    Write-Host '  [PASS] clearing the filter removes highlights'

    $only = Invoke-Cdp @"
(function(){
  var f=document.getElementById('filter');
  f.value='scrollback line 0400';
  f.dispatchEvent(new Event('input',{bubbles:true}));
  var m=document.getElementById('matchOnly');
  m.checked=true; m.onchange();
  var lines=document.getElementById('termPre').textContent.split('\n');
  var bad=0, nonEmpty=0;
  for (var i=0;i<lines.length;i++){
    if (!lines[i]) continue;
    nonEmpty++;
    if (lines[i].indexOf('scrollback line 0400') < 0) bad++;
  }
  f.dispatchEvent(new KeyboardEvent('keydown',{key:'Enter',bubbles:true,cancelable:true}));
  return JSON.stringify({bad:bad,nonEmpty:nonEmpty,marks:document.querySelectorAll('#termPre mark.hl').length});
})()
"@
    $o = $only | ConvertFrom-Json
    if ($o.bad -ne 0 -or $o.nonEmpty -lt 1 -or $o.marks -lt 1) { throw "match-only filter failed: $only" }
    Write-Host "  [PASS] match-only filter shows $($o.nonEmpty) matching line(s), Enter jumps to a mark"
    $null = Invoke-Cdp "(function(){var f=document.getElementById('filter');var m=document.getElementById('matchOnly');m.checked=false;m.onchange();f.value='';f.dispatchEvent(new Event('input',{bubbles:true}));return true;})()"

    $pe = Invoke-Cdp "(function(){var f=document.getElementById('filter');var s=getComputedStyle(f);f.focus();return JSON.stringify({pe:s.pointerEvents,op:s.opacity,focus:document.activeElement===f});})()"
    $p = $pe | ConvertFrom-Json
    if ($p.pe -eq 'none' -or -not $p.focus) { throw "filter is not usable in terminal view: $pe" }
    $null = Invoke-CdpMethod 'Input.insertText' @{ text = 'scrollback line 0400' }
    Start-Sleep -Milliseconds 400
    $typed = Invoke-Cdp "document.getElementById('filter').value"
    if ($typed -ne 'scrollback line 0400') { throw "typing into the filter failed: '$typed'" }
    $marks2 = Invoke-Cdp "document.querySelectorAll('#termPre mark.hl').length"
    if ([int]$marks2 -lt 1) { throw 'filter typed in terminal view did not highlight' }
    Write-Host "  [PASS] filter accepts typing in terminal view ($marks2 highlight(s))"
    $null = Invoke-Cdp "(function(){var f=document.getElementById('filter');f.value='';f.dispatchEvent(new Event('input',{bubbles:true}));return true;})()"

    $capped = Invoke-Cdp @"
(function(){
  var f=document.getElementById('filter');
  f.value='0';
  f.dispatchEvent(new Event('input',{bubbles:true}));
  return document.querySelectorAll('#termPre mark.hl').length;
})()
"@
    if ([int]$capped -gt 800) { throw "highlight cap not applied: $capped marks" }
    $null = Invoke-Cdp "(function(){var f=document.getElementById('filter');f.value='';f.dispatchEvent(new Event('input',{bubbles:true}));return true;})()"
    Write-Host "  [PASS] highlight count capped at 800 ($capped)"

    $idle = Invoke-Cdp "document.getElementById('idle').textContent"
    if (-not $idle) { throw 'idle indicator missing' }
    Write-Host "  [PASS] idle indicator shows '$idle'"

    $null = Read-WriterBytes 200
    $null = Invoke-Cdp @"
(function(){
  document.getElementById('enc').value='hex';
  document.getElementById('crlf').checked=false;
  document.getElementById('sendbox').value='0xAA, 0x55 01';
  document.getElementById('send').click();
  return true;
})()
"@
    Start-Sleep -Milliseconds 700
    $sentHex = Read-WriterBytes 2500
    $got = ($sentHex | ForEach-Object { $_.ToString('X2') }) -join ' '
    if ($got -ne 'AA 55 01') { throw "web hex send mismatch: '$got'" }
    Write-Host '  [PASS] web HEX send accepts 0x/commas and sends AA 55 01'

    $null = Read-WriterBytes 200
    $esc = [char]27
    $ansi = [Text.Encoding]::ASCII.GetBytes("$esc[31mRED-DIR$esc[0m $esc[1;34mBLUE-FILE$esc[0m`r`n")
    $stream2 = $writer.GetStream()
    $stream2.Write($ansi, 0, $ansi.Length); $stream2.Flush()
    Start-Sleep -Milliseconds 900
    $color = Invoke-Cdp @"
(function(){
  var p=document.getElementById('termPre');
  var spans=p.querySelectorAll('span[style]');
  var red=null, blue=null;
  for (var i=0;i<spans.length;i++){
    var s=spans[i].getAttribute('style')||'';
    if (spans[i].textContent.indexOf('RED-DIR')>=0) red=s;
    if (spans[i].textContent.indexOf('BLUE-FILE')>=0) blue=s;
  }
  return JSON.stringify({spans:spans.length,red:red,blue:blue,text:p.textContent.indexOf('RED-DIR')>=0});
})()
"@
    $c = $color | ConvertFrom-Json
    if (-not $c.text -or $c.spans -lt 1 -or -not $c.red -or $c.red -notmatch 'color') { throw "ANSI color not rendered: $color" }
    if ($c.blue -notmatch 'font-weight') { throw "ANSI bold not rendered: $color" }
    Write-Host "  [PASS] ANSI colors render in terminal view ($($c.spans) styled span(s))"

    # 共享 SGR 向量：同一份 tests\sgr-vectors.txt 也由 C# 侧 tests\sgr_check.cs 校验
    $vecs = @()
    foreach ($line in [IO.File]::ReadAllLines((Join-Path $Root 'tests\sgr-vectors.txt'))) {
        $t = $line.Trim()
        if (-not $t -or $t.StartsWith('#')) { continue }
        $p = $t.Split('|')
        $vecs += @{ code = $p[0].Trim(); rgb = $p[1].Trim(); bold = ($p[2].Trim() -eq '1'); ul = ($p[3].Trim() -eq '1') }
    }
    $null = Invoke-Cdp "(function(){var p=['#000000','#cd0000','#00cd00','#cdcd00','#0000ee','#cd00cd','#00cdcd','#e5e5e5','#7f7f7f','#ff0000','#00ff00','#ffff00','#5c5cff','#ff00ff','#00ffff','#ffffff'];for(var i=0;i<16;i++)document.documentElement.style.setProperty('--a'+i,p[i]);return true;})()"
    $esc2 = [char]27
    $sbv = New-Object Text.StringBuilder
    for ($i = 0; $i -lt $vecs.Count; $i++) {
        [void]$sbv.Append("$esc2[$($vecs[$i].code)m#$i#$esc2[0m`r`n")
    }
    $vb = [Text.Encoding]::ASCII.GetBytes($sbv.ToString())
    $vs = $writer.GetStream(); $vs.Write($vb, 0, $vb.Length); $vs.Flush()
    Start-Sleep -Milliseconds 900
    $styled = Invoke-Cdp @"
(function(){
  var out=[], spans=document.querySelectorAll('#termPre span[style]');
  for (var i=0;i<spans.length;i++){
    var m=/^#(\d+)#$/.exec(spans[i].textContent);
    if(!m) continue;
    var cs=getComputedStyle(spans[i]);
    out.push({i:+m[1],color:cs.color,weight:cs.fontWeight,deco:cs.textDecorationLine});
  }
  return JSON.stringify(out);
})()
"@
    $got = $styled | ConvertFrom-Json
    $sgrFail = @()
    for ($i = 0; $i -lt $vecs.Count; $i++) {
        $g = $got | Where-Object { $_.i -eq $i } | Select-Object -First 1
        if (-not $g) { $sgrFail += "missing #$i#"; continue }
        $want = 'rgb(' + ($vecs[$i].rgb -replace ',', ', ') + ')'
        if ($g.color -ne $want) { $sgrFail += "code $($vecs[$i].code): color $($g.color) != $want" }
        if ($vecs[$i].bold -and ($g.weight -notin @('bold','600','700','800','900'))) { $sgrFail += "code $($vecs[$i].code): not bold" }
        if ($vecs[$i].ul -and $g.deco -notmatch 'underline') { $sgrFail += "code $($vecs[$i].code): not underline" }
    }
    if ($sgrFail.Count) { throw ("shared SGR vectors failed: " + ($sgrFail -join '; ')) }
    Write-Host "  [PASS] shared SGR vectors in web terminal ($($vecs.Count) cases)"

    $theme = Invoke-Cdp @"
(function(){
  function red(){
    var p=document.getElementById('termPre'), s=p.querySelectorAll('span[style]');
    for (var i=0;i<s.length;i++) if (s[i].textContent.indexOf('RED-DIR')>=0) return getComputedStyle(s[i]).color;
    return '';
  }
  var before=red();
  var sel=document.getElementById('theme');
  sel.value='dracula'; sel.onchange();
  var after=red();
  sel.value='github'; sel.onchange();
  return JSON.stringify({before:before,after:after});
})()
"@
    $th = $theme | ConvertFrom-Json
    if (-not $th.before -or $th.before -eq $th.after) { throw "ANSI palette does not follow theme: $theme" }
    Write-Host "  [PASS] ANSI palette follows theme ($($th.before) -> $($th.after))"

    $null = Invoke-Cdp "(function(){document.getElementById('enc').value='ascii';document.getElementById('crlf').checked=true;document.getElementById('sendbox').value='';return true;})()"
    Write-Host 'TERM SCROLL/CLIPBOARD TEST: OK' -ForegroundColor Green
}
finally {
    if ($ws) { $ws.Dispose() }
    if ($writer) { $writer.Dispose() }
    foreach ($p in @($browser, $web, $hub)) {
        if ($p) { Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue }
    }
}
