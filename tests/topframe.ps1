#requires -Version 5.1
# Emit a fake `top` screen (with ANSI escapes) into the hub so the page sees it as RX.
param(
    [int]$Port = 2101,
    [int]$Seconds = 25,
    [int]$IntervalMs = 800
)

$ESC = [char]27
$lines = @(
    "$ESC[2J$ESC[H",
    "top - {0} up 3 days,  2:14,  2 users,  load average: 0.10, 0.16, 0.17",
    "Tasks: 195 total,   1 running, 194 sleeping,   0 stopped,   0 zombie",
    "%Cpu(s):  1.2 us,  4.0 sy,  0.0 ni, 94.7 id,  0.0 wa,  0.0 hi,  0.0 si,  0.0 st",
    "MiB Mem :   5824.0 total,   3107.0 free,    584.0 used,   2130.0 buff/cache",
    "",
    "    PID USER      PR  NI    VIRT    RES    SHR S  %CPU  %MEM     TIME+ COMMAND",
    "  16616 root      20   0   74392  12128   3020 S  12.0   0.3   0:03.12 monitor",
    "  16636 root      20   0   76204  12344   3012 S   6.8   0.3   0:07.21 fpgaserver",
    "      1 root      20   0   39992   6672   4320 S   0.0   0.1   0:01.03 systemd",
    "    401 root      20   0   27580   4880   3260 S   0.0   0.1   0:00.42 systemd-journald",
    "    889 message+  20   0    7044   4212   3020 S   0.0   0.1   0:00.21 dbus-daemon"
)

$c = New-Object System.Net.Sockets.TcpClient
$c.Connect('127.0.0.1', $Port)
$s = $c.GetStream()
$deadline = (Get-Date).AddSeconds($Seconds)
$i = 0
while ((Get-Date) -lt $deadline) {
    $i++
    $out = New-Object Text.StringBuilder
    for ($k = 0; $k -lt $lines.Count; $k++) {
        $line = $lines[$k]
        if ($k -gt 0) {
            $line = $line.Replace('{0}', (Get-Date).ToString('HH:mm:ss'))
            $line = "$line$ESC[K"
        }
        [void]$out.Append($line).Append("`r`n")
    }
    if ($i -gt 1) {
        # only home the cursor from the second frame on
        $payload = $ESC + '[H' + $out.ToString()
    } else {
        $payload = $out.ToString()
    }
    $bytes = [Text.Encoding]::ASCII.GetBytes($payload)
    $s.Write($bytes, 0, $bytes.Length); $s.Flush()
    Start-Sleep -Milliseconds $IntervalMs
}
$c.Close()
