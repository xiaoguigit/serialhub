#requires -Version 5.1
<#
    SerialHub live monitor.
    Connects to the SerialHub TCP port and prints everything that comes from the
    serial port (and from other clients). Press Ctrl+C to stop.

    Examples:
      .\monitor.ps1
      .\monitor.ps1 -Server 172.16.12.107 -Port 2101
      .\monitor.ps1 -Server 172.16.12.107 -Hex
      .\monitor.ps1 -Server 172.16.12.107 -Send "AT+VERSION?`r`n" -Hex
#>
param(
    [string]$Server = '127.0.0.1',
    [int]$Port = 2101,
    [switch]$Hex,
    [string]$Send,
    [switch]$NoReconnect
)

function Get-AsciiText([byte[]]$bytes) {
    $sb = New-Object System.Text.StringBuilder
    foreach ($b in $bytes) {
        if ($b -ge 32 -and $b -lt 127) { [void]$sb.Append([char]$b) } else { [void]$sb.Append('.') }
    }
    return $sb.ToString()
}

function Get-HexText([byte[]]$bytes) {
    return (($bytes | ForEach-Object { $_.ToString('X2') }) -join ' ')
}

$client = $null
while ($true) {
    try {
        if (-not $client -or -not $client.Connected) {
            if ($client) { $client.Close() }
            $client = New-Object System.Net.Sockets.TcpClient
            $client.Connect($Server, $Port)
            $stream = $client.GetStream()
            $stream.ReadTimeout = 250
            Write-Host ("connected to {0}:{1}" -f $Server, $Port) -ForegroundColor Green
            if ($Send) {
                $out = [Text.Encoding]::ASCII.GetBytes($Send)
                $stream.Write($out, 0, $out.Length); $stream.Flush()
                Write-Host ("TX {0} bytes" -f $out.Length) -ForegroundColor DarkCyan
            }
        }

        $buf = New-Object byte[] 4096
        $n = -1                       # -1 = timeout, 0 = peer closed, >0 = data
        try { $n = $stream.Read($buf, 0, $buf.Length) } catch { $n = -1 }
        if ($n -gt 0) {
            $chunk = $buf[0..($n - 1)]
            $ts = (Get-Date).ToString('HH:mm:ss.fff')
            if ($Hex) {
                Write-Host ("[{0}] RX {1,4}B  {2}  |{3}|" -f $ts, $n, (Get-HexText $chunk), (Get-AsciiText $chunk))
            } else {
                $text = [Text.Encoding]::ASCII.GetString($chunk)
                Write-Host ("[{0}] " -f $ts) -NoNewline
                Write-Host $text -NoNewline
            }
        }
        elseif ($n -eq 0 -and $client.Connected) {
            # peer closed
            if ($NoReconnect) { break }
            Write-Host 'disconnected, reconnecting in 2s ...' -ForegroundColor Yellow
            $client.Close(); $client = $null
            Start-Sleep -Seconds 2
        }
    }
    catch {
        if ($NoReconnect) { throw }
        Write-Host ("connection error: {0}; retry in 2s" -f $_.Exception.Message) -ForegroundColor Yellow
        if ($client) { try { $client.Close() } catch {} }
        $client = $null
        Start-Sleep -Seconds 2
    }
}
