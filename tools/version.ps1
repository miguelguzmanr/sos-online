<#
.SYNOPSIS
  Prints the mod's version, 1.<protocol>.<release>: the build stamps it and publish-release.ps1 tags it.

.DESCRIPTION
  The middle number is Protocol.Version (SosOnline\Net\Protocol.cs): PCs with the same one can play together. The last
  counts releases on that protocol, from the tags v1.<protocol>.*: a commit that carries such a tag gets its number,
  any other commit the next one (the release it would become). Needs the tags (git fetch --tags).
#>
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$protocolFile = Join-Path $root "SosOnline\Net\Protocol.cs"
$m = Select-String -Path $protocolFile -Pattern 'public const int Version = (\d+);' | Select-Object -First 1
if (-not $m) { throw "Protocol.Version not found in $protocolFile." }
$protocol = [int]$m.Matches[0].Groups[1].Value

function Get-ReleaseNumbers([string[]]$tags) {
    foreach ($t in $tags) { if ($t -match "^v1\.$protocol\.(\d+)$") { [int]$Matches[1] } }
}
$here = @(Get-ReleaseNumbers @(git -C $root tag --points-at HEAD 2>$null))
if ($here.Count -gt 0) { $release = ($here | Measure-Object -Maximum).Maximum }
else {
    $all = @(Get-ReleaseNumbers @(git -C $root tag --list "v1.$protocol.*" 2>$null))
    $release = if ($all.Count -gt 0) { ($all | Measure-Object -Maximum).Maximum + 1 } else { 0 }
}
"1.$protocol.$release"
