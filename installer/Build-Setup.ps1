# Run on the Windows build machine. No customer downloads or package installation.
[CmdletBinding()]
param(
    [string]$Compiler = "${env:ProgramFiles(x86)}\NSIS\makensis.exe",
    [string]$CustomerFolder,
    [string]$ArchiveDigest
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$artifacts = Join-Path $repo 'artifacts'
$inputs = Join-Path $artifacts 'prerequisites'
New-Item -ItemType Directory -Path $inputs -Force | Out-Null
function Get-VerifiedDependency([string]$Name, [string]$Uri, [string]$Digest) {
    $path = Join-Path $inputs $Name
    if (!(Test-Path -LiteralPath $path)) {
        Invoke-WebRequest -Uri $Uri -OutFile $path -UseBasicParsing
    }
    if ((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ne $Digest) {
        throw "The pinned SHA-256 check failed for $Name. Review the upstream release."
    }
    $sig = Get-AuthenticodeSignature -LiteralPath $path
    if ($sig.Status -ne 'Valid') { throw "Invalid Authenticode signature for $Name." }
    Write-Host "$Name validated, signed by $($sig.SignerCertificate.Subject)"
}

Get-VerifiedDependency 'chocolatey-2.8.0.0.msi' `
    'https://github.com/chocolatey/choco/releases/download/2.8.0/chocolatey-2.8.0.0.msi' `
    '83B15FE36450086FAC6A33858C3319BE858962D1B2A9701150C3B72BE1A4B0BE'
Get-VerifiedDependency 'ndp462.exe' `
    'https://download.microsoft.com/download/8/b/7/8b79adc2-162c-4cf4-a200-3aeaadc455bf/NDP462-KB3151800-x86-x64-AllOS-ENU.exe' `
    '8550E370DB2400AEDB4397E9958F12041DEF3BB63C03CC7625CE07E09F42303E'
Get-VerifiedDependency 'ndp48.exe' `
    'https://download.microsoft.com/download/f/3/a/f3a6af84-da23-40a5-8d1c-49cc10c8e76f/NDP48-x86-x64-AllOS-ENU.exe' `
    '0A3A390C47E639D0F7FC65B21195FEE6B7F65B066F80F70C60FAB191D14B7E40'

[xml]$props = Get-Content -Raw -LiteralPath (Join-Path $repo 'Directory.Build.props')
$version = $props.SelectSingleNode('/Project/PropertyGroup/Version').InnerText
if ($version -notmatch '^[0-9]+\.[0-9]+\.[0-9]+(-[0-9A-Za-z.-]+)?$') { throw 'Invalid application version.' }
$arguments = @("/DProductVersion=$version")
if ($CustomerFolder -or $ArchiveDigest) {
    if ($env:GITHUB_ACTIONS) { throw 'Customer payloads must stay out of public CI.' }
    if (!$CustomerFolder -or $ArchiveDigest -notmatch '^[a-fA-F0-9]{64}$') {
        throw 'Supply the customer folder and the trusted SHA-256 of Feed\SHA256SUMS together.'
    }
    $manifest = Join-Path $CustomerFolder 'Feed\SHA256SUMS'
    if ((Get-FileHash -LiteralPath $manifest -Algorithm SHA256).Hash -ne $ArchiveDigest) {
        throw 'Unexpected customer package manifest.'
    }
    $folder = Join-Path $artifacts 'customer'
    if (Test-Path -LiteralPath $folder) { throw 'Previous customer build directory still exists.' }
    New-Item -ItemType Directory -Path $folder | Out-Null
    try {
        Copy-Item -LiteralPath (Join-Path $CustomerFolder 'Feed') -Destination $folder -Recurse
        $arguments += "/DArchiveDigest=$ArchiveDigest"
        $profile = Join-Path $CustomerFolder 'profile.json'
        if (Test-Path -LiteralPath $profile) {
            Copy-Item -LiteralPath $profile -Destination $folder
            $arguments += '/DIncludeProfile'
        }
        & $Compiler @arguments (Join-Path $PSScriptRoot 'ServerPatch.nsi')
        if ($LASTEXITCODE -ne 0) { throw 'Installer compilation failed.' }
    }
    finally { Remove-Item -LiteralPath $folder -Recurse -Force }
}
else {
    & $Compiler @arguments (Join-Path $PSScriptRoot 'ServerPatch.nsi')
    if ($LASTEXITCODE -ne 0) { throw 'Installer compilation failed.' }
}
Get-FileHash -LiteralPath (Join-Path $artifacts 'ServerPatchManager-Setup.exe') -Algorithm SHA256
