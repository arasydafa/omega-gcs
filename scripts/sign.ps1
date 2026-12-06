param(
    [Parameter(Mandatory = $true)]
    [string[]]$Path,

    [Parameter(Mandatory = $true)]
    [string]$Thumbprint,

    [string]$TimestampUrl = "http://timestamp.digicert.com"
)

$ErrorActionPreference = "Stop"
$thumbprint = $Thumbprint.Replace(" ", "").Trim()

$signtool = Get-Command signtool.exe -ErrorAction SilentlyContinue
if ($null -ne $signtool) {
    $signtoolPath = $signtool.Source
}
else {
    $kits = "${env:ProgramFiles(x86)}\Windows Kits\10\bin"
    $signtoolPath = Get-ChildItem $kits -Recurse -Filter signtool.exe -ErrorAction SilentlyContinue |
        Where-Object { $_.FullName -match '\\x64\\signtool\.exe$' } |
        Sort-Object FullName -Descending |
        Select-Object -First 1 -ExpandProperty FullName
}

if ([string]::IsNullOrWhiteSpace($signtoolPath) -or -not (Test-Path $signtoolPath)) {
    throw "signtool.exe not found. Install the Windows SDK signing tools or add signtool to PATH."
}

$certificate = @(
    Get-ChildItem Cert:\CurrentUser\My -ErrorAction SilentlyContinue
    Get-ChildItem Cert:\LocalMachine\My -ErrorAction SilentlyContinue
) | Where-Object { $_.Thumbprint -eq $thumbprint } | Select-Object -First 1
if ($null -eq $certificate) {
    throw "No code-signing certificate with thumbprint '$thumbprint' in CurrentUser\My or LocalMachine\My."
}

foreach ($item in $Path) {
    $file = (Resolve-Path $item).Path
    Write-Host "Signing $file"
    & $signtoolPath sign /sha1 $thumbprint /fd SHA256 /tr $TimestampUrl /td SHA256 $file
    if ($LASTEXITCODE -ne 0) {
        throw "signtool failed for '$file' with exit code $LASTEXITCODE."
    }

    $signature = Get-AuthenticodeSignature $file
    Write-Host "  $($signature.Status): $file"
    if ($signature.Status -ne "Valid") {
        throw "Signature verification failed for '$file' ($($signature.Status))."
    }
}

Write-Host "Signed $($Path.Count) file(s) with $thumbprint."
