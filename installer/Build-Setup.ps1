# Build the portable launcher on Windows. Downloads happen only on the build machine.
[CmdletBinding()]
param([string]$Compiler = "${env:ProgramFiles(x86)}\NSIS\makensis.exe")

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$artifacts = Join-Path $repo 'artifacts'
$inputs = Join-Path $artifacts 'prerequisites'
New-Item -ItemType Directory -Path $inputs -Force | Out-Null

function Get-VerifiedRedistributable([string]$File, [string]$Uri, [string]$Digest) {
    $path = Join-Path $inputs $File
    if (!(Test-Path -LiteralPath $path)) {
        Invoke-WebRequest -Uri $Uri -OutFile $path -UseBasicParsing
    }
    if ((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ne $Digest) {
        throw "Unexpected SHA-256 for $File. Review the upstream release."
    }
    $signature = Get-AuthenticodeSignature -LiteralPath $path
    if ($signature.Status -ne 'Valid') {
        throw "Authenticode verification failed for $File ($($signature.Status)). $($signature.StatusMessage)"
    }
    Write-Host "Validated $File, signed by $($signature.SignerCertificate.Subject)"
}

# Revised 4.6.2 runtime and the complete 4.0 redistributable containing the
# Server 2008 SP2 shared loader update. Never package the individual MSUs.
Get-VerifiedRedistributable 'ndp462.exe' 'https://download.microsoft.com/download/8/b/7/8b79adc2-162c-4cf4-a200-3aeaadc455bf/NDP462-KB3151800-x86-x64-AllOS-ENU.exe' '8550E370DB2400AEDB4397E9958F12041DEF3BB63C03CC7625CE07E09F42303E'
Get-VerifiedRedistributable 'dotnet40.exe' 'https://download.microsoft.com/download/9/5/A/95A9616B-7A37-4AF6-BC36-D6EA96C8DAAE/dotNetFx40_Full_x86_x64.exe' '65E064258F2E418816B304F646FF9E87AF101E4C9552AB064BB74D281C38659F'

if ($env:GITHUB_ACTIONS -eq 'true') {
    # Exercise the launcher's extraction command in a fresh, protected directory.
    # Do not run WUSA or any extracted setup program on the runner.
    $stage = Join-Path $env:ProgramFiles "ServerPatch-KB956250-$([guid]::NewGuid())"
    New-Item -ItemType Directory -Path $stage | Out-Null
    try {
        $extract = Start-Process -FilePath (Join-Path $inputs 'dotnet40.exe') -ArgumentList ('/x:"{0}" /q' -f $stage) -Wait -PassThru
        if ($extract.ExitCode -ne 0) { throw "Extraction failed with code $($extract.ExitCode)." }
        $expected = @{
            x86 = '5AC30D2F8B1A478DF43CDB8982D316127ABD69830B6E8C1C268A817F9DC6E750'
            x64 = '454DC7A6D227D10729C08F33AF2E0A6B2D31933A7D684A6C0811753B6E292D46'
        }
        foreach ($arch in $expected.Keys) {
            $msu = Join-Path $stage "Windows6.0-KB956250-v6001-$arch.msu"
            if ((Get-FileHash -LiteralPath $msu -Algorithm SHA256).Hash -ne $expected[$arch]) {
                throw "Unexpected KB956250 digest for $arch."
            }
            Write-Host "Verified KB956250 extraction for $arch."
        }
    } finally {
        Remove-Item -LiteralPath $stage -Recurse -Force
    }
}

[xml]$props = Get-Content -Raw -LiteralPath (Join-Path $repo 'Directory.Build.props')
$version = $props.SelectSingleNode('/Project/PropertyGroup/Version').InnerText
if ($version -notmatch '^[0-9]+\.[0-9]+\.[0-9]+(-[0-9A-Za-z.-]+)?$') { throw 'Invalid application version.' }
$fileVersion = ($version -split '-', 2)[0] + '.0'
& $Compiler /WX "/DProductVersion=$version" "/DFileVersion=$fileVersion" (Join-Path $PSScriptRoot 'ServerPatch.nsi')
if ($LASTEXITCODE -ne 0) { throw 'Portable launcher compilation failed.' }
Get-FileHash -LiteralPath (Join-Path $artifacts 'ServerPatchManager.exe') -Algorithm SHA256
