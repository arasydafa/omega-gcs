param(
    [ValidateSet("win-x64", "win-arm64")]
    [string]$Runtime = "win-x64",

    [ValidateSet("framework-dependent", "self-contained")]
    [string]$Mode = "framework-dependent",

    [string]$Output = "",

    [string]$Version = ""
)

$ErrorActionPreference = "Stop"

$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root "Omega Ground Control Station.csproj"

if ([string]::IsNullOrWhiteSpace($Output)) {
    $Output = Join-Path $root "artifacts\publish\$Runtime-$Mode"
}

$selfContained = $Mode -eq "self-contained"
$versionArgs = @()
if (-not [string]::IsNullOrWhiteSpace($Version)) {
    # Informational versions may carry -pre/+meta; AssemblyVersion/FileVersion must be
    # numeric. Normalise to four numeric parts and keep the full string for Version.
    $numeric = ($Version -split '[-+]')[0]
    $parts = @($numeric.Split('.') | Where-Object { $_ -ne '' })
    $valid = $parts.Count -ge 2 -and $parts.Count -le 4
    if ($valid) {
        foreach ($part in $parts) {
            if ($part -notmatch '^\d+$') {
                $valid = $false
                break
            }
        }
    }

    if (-not $valid) {
        throw "Version '$Version' must start with 2-4 numeric parts, e.g. 1.2.0 or 1.2.0-rc1."
    }

    $numericParts = @($parts | ForEach-Object { [int]$_ })
    while ($numericParts.Count -lt 3) {
        $numericParts += 0
    }

    $fileVersion = ($numericParts + 0 + 0 + 0)[0..3] -join '.'
    $versionArgs = @(
        "-p:Version=$Version",
        "-p:FileVersion=$fileVersion",
        "-p:AssemblyVersion=$fileVersion"
    )
}

Write-Host "Publishing $Mode for $Runtime to $Output"
dotnet publish $project `
    -c Release `
    -r $Runtime `
    --self-contained $selfContained `
    -p:PublishSingleFile=false `
    -p:PublishReadyToRun=false `
    @versionArgs `
    -o $Output

if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed with exit code $LASTEXITCODE."
}

$exe = Join-Path $Output "Omega Ground Control Station.exe"
$publishedVersion = if (Test-Path $exe) {
    (Get-Item $exe).VersionInfo.FileVersion
} else {
    "unknown"
}

Write-Host "Published $publishedVersion to $Output"
if ($selfContained) {
    Write-Host "Self-contained output bundles .NET; WebView2 is still a machine prerequisite."
} else {
    Write-Host "Framework-dependent output needs the .NET 10 Desktop Runtime and WebView2 on the target."
}
