param(
    [ValidateSet("win-x64", "win-arm64")]
    [string]$Runtime = "win-x64",

    [ValidateSet("framework-dependent", "self-contained")]
    [string]$Mode = "framework-dependent",

    [string]$Output = ""
)

$ErrorActionPreference = "Stop"

$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root "Omega Ground Control Station.csproj"

if ([string]::IsNullOrWhiteSpace($Output)) {
    $Output = Join-Path $root "artifacts\publish\$Runtime-$Mode"
}

$selfContained = $Mode -eq "self-contained"

Write-Host "Publishing $Mode for $Runtime to $Output"
dotnet publish $project `
    -c Release `
    -r $Runtime `
    --self-contained $selfContained `
    -p:PublishSingleFile=false `
    -p:PublishReadyToRun=false `
    -o $Output

if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed with exit code $LASTEXITCODE."
}

Write-Host "Published to $Output"
Write-Host "Framework-dependent output needs the .NET 10 Desktop Runtime and WebView2 on the target."
