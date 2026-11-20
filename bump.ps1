#requires -Version 5.1
<#
    Bump the semantic version, update VERSION + CHANGELOG, optionally tag.

      .\bump.ps1 patch          # 1.1.0 -> 1.1.1
      .\bump.ps1 minor          # 1.1.0 -> 1.2.0
      .\bump.ps1 major          # 1.1.0 -> 2.0.0
      .\bump.ps1 1.4.2          # set explicitly
      .\bump.ps1 minor -Tag     # also create git tag v1.2.0

    The script only edits files; run .\release.ps1 afterwards to rebuild packages.
#>
param(
    [Parameter(Position = 0, Mandatory = $true)][string]$Part,
    [switch]$Tag,
    [string]$Note = ''
)

$ErrorActionPreference = 'Stop'
$Root = Split-Path -Parent $PSCommandPath
$verFile = Join-Path $Root 'VERSION'
$changeLog = Join-Path $Root 'CHANGELOG.md'

$cur = [IO.File]::ReadAllText($verFile).Trim()
if ($cur -notmatch '^(\d+)\.(\d+)\.(\d+)$') { throw "bad VERSION: $cur" }
$major = [int]$Matches[1]; $minor = [int]$Matches[2]; $patch = [int]$Matches[3]

switch ($Part.ToLowerInvariant()) {
    'major' { $major++; $minor = 0; $patch = 0 }
    'minor' { $minor++; $patch = 0 }
    'patch' { $patch++ }
    default {
        if ($Part -notmatch '^\d+\.\d+\.\d+$') { throw "usage: bump.ps1 major|minor|patch|X.Y.Z" }
        $major, $minor, $patch = $Part.Split('.') | ForEach-Object { [int]$_ }
    }
}
$new = "$major.$minor.$patch"
if ($new -eq $cur) { Write-Host "already $cur"; exit 0 }

Set-Content -Path $verFile -Value $new -Encoding ASCII -NoNewline
Add-Content -Path $verFile -Value "`r`n" -Encoding ASCII

$today = Get-Date -Format 'yyyy-MM-dd'
$section = @"

## $new — $today

### 变更

- $Note

"@
$text = [IO.File]::ReadAllText($changeLog, (New-Object Text.UTF8Encoding($false)))
$idx = $text.IndexOf("`n## ")
if ($idx -lt 0) { $text += $section }
else { $text = $text.Substring(0, $idx + 1) + $section.TrimStart("`n") + $text.Substring($idx + 1) }
[IO.File]::WriteAllText($changeLog, $text, (New-Object Text.UTF8Encoding($false)))

Write-Host "version: $cur -> $new" -ForegroundColor Green
if ($Tag) {
    & git -C $Root add VERSION CHANGELOG.md
    & git -C $Root commit -m "release v$new" | Out-Null
    & git -C $Root tag -a "v$new" -m "SerialHub v$new"
    Write-Host "tagged v$new" -ForegroundColor Green
}
Write-Host 'next: .\release.ps1' -ForegroundColor Yellow
