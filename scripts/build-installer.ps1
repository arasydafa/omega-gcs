param(
    [ValidateSet("win-x64", "win-arm64")]
    [string]$Runtime = "win-x64",

    [ValidateSet("framework-dependent", "self-contained")]
    [string]$Mode = "framework-dependent",

    [string]$Version = "",

    [string]$PublishDir = "",

    [string]$Iscc = "",

    [string]$SignThumbprint = "",

    # Replaced by the release script tests; normally the signer next to this file.
    [string]$SignScript = ""
)

$ErrorActionPreference = "Stop"

$root = Split-Path -Parent $PSScriptRoot

if ([string]::IsNullOrWhiteSpace($PublishDir)) {
    $PublishDir = Join-Path $root "artifacts\publish\$Runtime-$Mode"
}

$exe = Join-Path $PublishDir "Omega Ground Control Station.exe"
if (-not (Test-Path $exe)) {
    throw "Publish output not found at '$exe'. Run scripts\publish.ps1 first."
}

if ([string]::IsNullOrWhiteSpace($Version)) {
    $Version = (Get-Item $exe).VersionInfo.FileVersion
    if ([string]::IsNullOrWhiteSpace($Version) -or $Version -eq "0.0.0.0") {
        $Version = "1.0.0"
    }
}

if ([string]::IsNullOrWhiteSpace($Iscc)) {
    $command = Get-Command iscc.exe -ErrorAction SilentlyContinue
    if ($null -ne $command) {
        $Iscc = $command.Source
    }
    else {
        $candidates = @(
            "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
            "$env:ProgramFiles\Inno Setup 6\ISCC.exe"
        )
        $Iscc = $candidates | Where-Object { Test-Path $_ } | Select-Object -First 1
    }
}

if ([string]::IsNullOrWhiteSpace($Iscc) -or -not (Test-Path $Iscc)) {
    throw "Inno Setup 6 compiler not found. Install it or pass -Iscc <path to ISCC.exe>."
}

# Inno's Source path is relative to the .iss file; a relative publish path keeps
# command-line defines free of spaces even when the repository lives under "Omega Ground
# Control Station".
$installerDir = Join-Path $root "installer"
Push-Location $installerDir
try {
    $relativePublish = (Resolve-Path -Relative $PublishDir).TrimEnd('\')
}
finally {
    Pop-Location
}

if ($relativePublish.Contains(' ')) {
    throw "Publish path '$relativePublish' contains spaces; use a path without spaces or edit PublishDir in the .iss file."
}

if ([string]::IsNullOrWhiteSpace($SignScript)) {
    $SignScript = Join-Path $PSScriptRoot "sign.ps1"
}

# Inno Setup copies the files into the installer when it compiles, so the binaries have
# to be signed first. Third-party binaries that already carry a signature keep it.
if (-not [string]::IsNullOrWhiteSpace($SignThumbprint)) {
    $unsigned = @(
        Get-ChildItem $PublishDir -Recurse -File |
            Where-Object { $_.Extension -in ".exe", ".dll" } |
            Where-Object { (Get-AuthenticodeSignature $_.FullName).Status -ne "Valid" } |
            ForEach-Object { $_.FullName }
    )
    if ($unsigned.Count -gt 0) {
        & $SignScript -Path $unsigned -Thumbprint $SignThumbprint
    }
}

Write-Host "Building installer $Version from $PublishDir"
& $Iscc "/DMyAppVersion=$Version" "/DPublishDir=$relativePublish" (Join-Path $installerDir "OmegaGCS.iss")
if ($LASTEXITCODE -ne 0) {
    throw "Inno Setup failed with exit code $LASTEXITCODE."
}

$installer = Join-Path $root "artifacts\installer\OmegaGCS-Setup-$Version.exe"
if (-not (Test-Path $installer)) {
    throw "Installer was not produced at '$installer'."
}

if (-not [string]::IsNullOrWhiteSpace($SignThumbprint)) {
    & $SignScript -Path @($installer) -Thumbprint $SignThumbprint
}

Write-Host "Installer: $installer"
$signature = Get-AuthenticodeSignature $installer
Write-Host "Signature: $($signature.Status)"
