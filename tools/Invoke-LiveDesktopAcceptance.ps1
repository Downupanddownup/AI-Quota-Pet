[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$exe = Join-Path $root 'out\work\tools\DesktopProof.exe'
if (-not (Test-Path $exe)) { throw "DesktopProof.exe not built yet. Run build.ps1 first." }
& $exe
exit $LASTEXITCODE
