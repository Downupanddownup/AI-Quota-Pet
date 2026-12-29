[CmdletBinding()]
param(
    [switch]$SkipTests,
    [switch]$Clean
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
Set-Location $root

$csc64 = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$csc32 = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
$csc = if (Test-Path $csc64) { $csc64 } elseif (Test-Path $csc32) { $csc32 } else { throw 'csc.exe not found' }

$outRoot = Join-Path $root 'out'
$relDir = Join-Path $outRoot 'release'
$workDir = Join-Path $outRoot 'work'
$toolOut = Join-Path $workDir 'tools'
$testOut = Join-Path $workDir 'tests'

if ($Clean -and (Test-Path $outRoot)) {
    Remove-Item $outRoot -Recurse -Force
}
# Close an already-running release EXE instance so its file lock does not block rebuild.
$mainExePre = Join-Path $relDir 'AI-Quota-Pet.exe'
$runningInstances = @(Get-CimInstance Win32_Process -Filter "Name='AI-Quota-Pet.exe'" -ErrorAction SilentlyContinue | Where-Object { $_.ExecutablePath -eq $mainExePre })
foreach ($ri in $runningInstances) { Stop-Process -Id ([int]$ri.ProcessId) -Force -ErrorAction SilentlyContinue }
if ($runningInstances.Count -gt 0) { Start-Sleep -Seconds 1 }
if (Test-Path $relDir) { Remove-Item $relDir -Recurse -Force }
New-Item -ItemType Directory -Force -Path $relDir, $workDir, $toolOut, $testOut | Out-Null

$refs = @(
    '/r:System.dll',
    '/r:System.Core.dll',
    '/r:System.Drawing.dll',
    '/r:System.Windows.Forms.dll',
    '/r:System.Net.Http.dll',
    '/r:System.Web.Extensions.dll',
    '/r:System.Runtime.Serialization.dll',
    '/r:System.Xml.dll',
    '/r:System.Data.dll',
    '/r:System.Management.dll'
)

function Invoke-Csc {
    param([string]$TargetExe, [string]$TargetKind, [string[]]$Sources, [string[]]$ExtraRefs, [switch]$Unsafe)
    $args = @('/nologo', '/preferreduilang:en', '/langversion:5', '/optimize+', '/debug-', ('/target:' + $TargetKind), '/platform:anycpu', ('/out:' + $TargetExe)) + $refs
    if ($Unsafe) { $args += '/unsafe+' }
    if ($ExtraRefs) { $args += $ExtraRefs }
    $args += $Sources
    & $csc $args
    if ($LASTEXITCODE -ne 0) { throw ("csc failed for " + $TargetExe + " exit=" + $LASTEXITCODE) }
}

Write-Host '[1/5] Compiling src -> out/release/AI-Quota-Pet.exe (C# 5)' -ForegroundColor Cyan
$srcFiles = @(Get-ChildItem (Join-Path $root 'src') -Recurse -Filter '*.cs' | ForEach-Object { $_.FullName })
if ($srcFiles.Count -eq 0) { throw 'No src/*.cs files found' }
$mainExe = Join-Path $relDir 'AI-Quota-Pet.exe'
Invoke-Csc -TargetExe $mainExe -TargetKind 'winexe' -Sources $srcFiles -Unsafe

Write-Host '[2/5] Copying assets -> out/release/assets' -ForegroundColor Cyan
$relAssets = Join-Path $relDir 'assets'
Copy-Item (Join-Path $root 'assets') $relAssets -Recurse -Force
if (Test-Path (Join-Path $root 'README.md')) { Copy-Item (Join-Path $root 'README.md') (Join-Path $relDir 'README.md') -Force }

# Ensure placeholder PNG exists (never overwrites an existing placeholder).
# Let tools/tests in out/work resolve the referenced release assembly locally without shipping it twice.
Copy-Item $mainExe (Join-Path $toolOut 'AI-Quota-Pet.exe') -Force
Copy-Item $mainExe (Join-Path $testOut 'AI-Quota-Pet.exe') -Force

$assetToolDir = Join-Path $root 'tools/AssetGenerator'
$assetGenExe = Join-Path $toolOut 'AssetGenerator.exe'
Invoke-Csc -TargetExe $assetGenExe -TargetKind 'exe' -Sources @(Get-ChildItem $assetToolDir -Filter '*.cs' | ForEach-Object { $_.FullName }) -ExtraRefs @('/r:' + $mainExe) -Unsafe
& $assetGenExe
if ($LASTEXITCODE -ne 0) { throw 'AssetGenerator failed' }
if (-not (Test-Path (Join-Path $relAssets 'codex/default/images/placeholder.png'))) {
    Copy-Item (Join-Path $root 'assets/codex/default/images/placeholder.png') (Join-Path $relAssets 'codex/default/images/placeholder.png') -Force
}

Write-Host '[3/5] Compiling independent tools -> out/work/tools' -ForegroundColor Cyan
$toolFolders = @(Get-ChildItem (Join-Path $root 'tools') -Directory | Where-Object { $_.Name -ne 'AssetGenerator' })
foreach ($tf in $toolFolders) {
    $cs = @(Get-ChildItem $tf.FullName -Filter '*.cs' | ForEach-Object { $_.FullName })
    if ($cs.Count -eq 0) { continue }
    $exe = Join-Path $toolOut ($tf.Name + '.exe')
    Invoke-Csc -TargetExe $exe -TargetKind 'exe' -Sources $cs -ExtraRefs @('/r:' + $mainExe) -Unsafe
}

Write-Host '[4/5] Compiling tests -> out/work/tests (separate from release)' -ForegroundColor Cyan
$testFiles = @(Get-ChildItem (Join-Path $root 'tests') -Recurse -Filter '*.cs' | ForEach-Object { $_.FullName })
$testExe = Join-Path $testOut 'AiQuotaPet.Tests.exe'
if ($testFiles.Count -gt 0) {
    Invoke-Csc -TargetExe $testExe -TargetKind 'exe' -Sources $testFiles -ExtraRefs @('/r:' + $mainExe) -Unsafe
}

# Check no token/key files accidentally landed in release.
$badFiles = @(Get-ChildItem $relDir -Recurse -File | Where-Object { $_.Name -match 'kimi-code\.json|kimi_code_key|credentials|settings\.json' })
if ($badFiles.Count -gt 0) { throw ('Forbidden files in release: ' + ($badFiles.FullName -join ', ')) }

if (-not $SkipTests -and (Test-Path $testExe)) {
    Write-Host '[5/5] Running offline unit and resource tests' -ForegroundColor Cyan
    & $testExe --offline
    if ($LASTEXITCODE -ne 0) { throw ("Offline tests failed with exit " + $LASTEXITCODE) }
} else {
    Write-Host '[5/5] Offline tests skipped' -ForegroundColor Yellow
}

# Verify release contains only formal EXE + assets + docs (no test/probe exe).
$releaseExes = @(Get-ChildItem $relDir -Filter '*.exe')
if ($releaseExes.Count -ne 1 -or $releaseExes[0].Name -ne 'AI-Quota-Pet.exe') {
    throw ('Release must contain only AI-Quota-Pet.exe, found: ' + ($releaseExes.Name -join ', '))
}

Write-Host ('BUILD OK: ' + $mainExe) -ForegroundColor Green
