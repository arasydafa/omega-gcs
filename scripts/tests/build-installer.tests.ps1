# Checks the order of the release steps with a stand-in compiler and signer:
# every publish binary is signed before the installer is compiled, the installer after.
$ErrorActionPreference = "Stop"

$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$work = Join-Path $root "artifacts\installer-test"
$publish = Join-Path $work "publish"
$log = Join-Path $work "steps.log"
$installer = Join-Path $root "artifacts\installer\OmegaGCS-Setup-0.0.0-test.exe"

Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force $publish | Out-Null
foreach ($name in "Omega Ground Control Station.exe", "Omega Ground Control Station.dll", "Gcs.Core.dll") {
    Set-Content (Join-Path $publish $name) "stand-in"
}

$signer = Join-Path $work "sign.ps1"
Set-Content $signer @"
param([string[]]`$Path, [string]`$Thumbprint)
foreach (`$item in `$Path) { Add-Content '$log' ('sign ' + (Split-Path -Leaf `$item)) }
"@

$compiler = Join-Path $work "iscc.cmd"
Set-Content $compiler -Encoding ascii @"
@echo off
echo compile>>"$log"
if not exist "$(Split-Path -Parent $installer)" mkdir "$(Split-Path -Parent $installer)"
echo stand-in>"$installer"
exit /b 0
"@

try {
    & (Join-Path $root "scripts\build-installer.ps1") -Version "0.0.0-test" `
        -PublishDir $publish -Iscc $compiler -SignThumbprint "TEST" -SignScript $signer

    $steps = @(Get-Content $log | ForEach-Object { $_.Trim() })
    $compile = [array]::IndexOf($steps, "compile")
    $expectedBefore = "sign Gcs.Core.dll", "sign Omega Ground Control Station.dll", "sign Omega Ground Control Station.exe"
    foreach ($step in $expectedBefore) {
        $at = [array]::IndexOf($steps, $step)
        if ($at -lt 0 -or $at -gt $compile) {
            throw "'$step' did not happen before compiling. Steps: $($steps -join ' | ')"
        }
    }
    if ($steps[-1] -ne "sign OmegaGCS-Setup-0.0.0-test.exe") {
        throw "The installer was not signed last. Steps: $($steps -join ' | ')"
    }
    Write-Host "PASS build-installer signs before compiling."
}
finally {
    Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
    Remove-Item $installer -Force -ErrorAction SilentlyContinue
}
