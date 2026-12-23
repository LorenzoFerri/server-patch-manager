# Build the portable launcher on Windows. Downloads happen only on the build machine.
[CmdletBinding()]
param([string]$Compiler = "${env:ProgramFiles(x86)}\NSIS\makensis.exe")

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$artifacts = Join-Path $repo 'artifacts'
$inputs = Join-Path $artifacts 'prerequisites'
New-Item -ItemType Directory -Path $inputs -Force | Out-Null

# Microsoft reissued 4.6.2 for Server 2008 SP2. Pin the revised offline redistributable.
$runtime = Join-Path $inputs 'ndp462.exe'
$uri = 'https://download.microsoft.com/download/8/b/7/8b79adc2-162c-4cf4-a200-3aeaadc455bf/NDP462-KB3151800-x86-x64-AllOS-ENU.exe'
if (!(Test-Path -LiteralPath $runtime)) {
    Invoke-WebRequest -Uri $uri -OutFile $runtime -UseBasicParsing
}
if ((Get-FileHash -LiteralPath $runtime -Algorithm SHA256).Hash -ne '8550E370DB2400AEDB4397E9958F12041DEF3BB63C03CC7625CE07E09F42303E') {
    throw 'Unexpected .NET Framework 4.6.2 digest. Review the upstream release.'
}
$signature = Get-AuthenticodeSignature -LiteralPath $runtime
if ($signature.Status -ne 'Valid') { throw 'Invalid Authenticode signature for .NET Framework 4.6.2.' }
Write-Host "Validated .NET Framework 4.6.2, signed by $($signature.SignerCertificate.Subject)"

[xml]$props = Get-Content -Raw -LiteralPath (Join-Path $repo 'Directory.Build.props')
$version = $props.SelectSingleNode('/Project/PropertyGroup/Version').InnerText
if ($version -notmatch '^[0-9]+\.[0-9]+\.[0-9]+(-[0-9A-Za-z.-]+)?$') { throw 'Invalid application version.' }
$fileVersion = ($version -split '-', 2)[0] + '.0'
& $Compiler /WX "/DProductVersion=$version" "/DFileVersion=$fileVersion" (Join-Path $PSScriptRoot 'ServerPatch.nsi')
if ($LASTEXITCODE -ne 0) { throw 'Portable launcher compilation failed.' }
Get-FileHash -LiteralPath (Join-Path $artifacts 'ServerPatchManager.exe') -Algorithm SHA256
