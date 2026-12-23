# Each case gets a new machine inventory. No installer is mounted into the container.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string[]]$Variants,
    [Parameter(Mandatory)][ValidateSet('2022','2025')][string]$Server
)
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:SPM_RUNNER -ne 'github-hosted') {
    throw 'Run only on a disposable Windows runner.'
}
Start-Service docker
$payload = (Resolve-Path "$PSScriptRoot\bin\Release\net462").Path
$image = "mcr.microsoft.com/windows/servercore:ltsc$Server"
docker pull $image
if ($LASTEXITCODE -ne 0) { throw 'The matching Windows Server Core image is unavailable.' }
$failed = @()
$results = @("### Windows Server Core $Server", '', '| Variant | Result |', '| --- | --- |')
foreach ($variant in $Variants) {
    if ($variant -notmatch '^spm\.[a-z0-9-]+\.x(86|64)\.(it\.|en-us\.)?(exe|msi)$') { throw "Invalid variant $variant" }
    Write-Host "::group::$variant"
    $output = docker run --rm --env SPM_DISPOSABLE_ONLINE=1 --volume "$($payload):C:\Payload:ro" $image C:\Payload\ServerPatch.Tests.exe --online-fixture $variant 2>&1
    $code = $LASTEXITCODE
    $output | ForEach-Object { Write-Host "$_" }
    Write-Host '::endgroup::'
    if ($code -eq 0 -and ($output -match '^PASS Online ')) {
        $description = "Passed · " + (($output -match '^WinGet ') -join ' ')
    } else {
        $failed += $variant
        $description = 'Failed · ' + (($output | Where-Object { "$_" -match 'Exception:|^docker:' } | Select-Object -First 1) -replace '^.*?Exception: ', '')
    }
    $description = $description.Replace('|', '/').Replace([char]0, ' ').Trim()
    $results += "| $variant | $description |"
    Write-Host $results[-1]
}
$results | Out-File -Encoding utf8 -Append $env:GITHUB_STEP_SUMMARY
if ($failed.Count -gt 0) { throw ("Incomplete install and upgrade cases · " + ($failed -join ', ')) }
