# Each case gets a new machine inventory. No installer is mounted into the container.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string[]]$Variants,
    [Parameter(Mandatory)][ValidateSet('2016','2019','2022','2025')][string]$Server,
    [ValidateSet('upgrade','current')][string]$Scenario = 'upgrade'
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
$expected = @{ '2016' = '14393'; '2019' = '17763'; '2022' = '20348'; '2025' = '26100' }[$Server]
$isolation = if ($Server -in '2016','2019') { 'hyperv' } else { 'process' }
if ($isolation -eq 'hyperv') {
    docker run --rm --isolation=hyperv $image cmd.exe /c ver
    if ($LASTEXITCODE -ne 0) { throw "Cannot start the Server $Server guest with Hyper-V isolation. No application was tested." }
}
$failed = @()
$mode = if ($Scenario -eq 'upgrade') { '--online-fixture' } else { '--online-current' }
$label = if ($Scenario -eq 'upgrade') { 'Install and upgrade' } else { 'Current install only' }
$results = @("### Windows Server Core $Server · $label", '', '| Variant | Result |', '| --- | --- |')
$results | Out-File -Encoding utf8 -Append $env:GITHUB_STEP_SUMMARY
foreach ($variant in $Variants) {
    if ($variant -notmatch '^spm\.[a-z0-9-]+\.x(86|64)\.(it\.|en\.|en-us\.)?(exe|msi)$') { throw "Invalid variant $variant" }
    Write-Host "::group::$variant"
    $name = 'spm-test-' + [guid]::NewGuid().ToString('N')
    $info = [System.Diagnostics.ProcessStartInfo]::new('docker.exe')
    $info.UseShellExecute = $false
    $info.RedirectStandardOutput = $true
    $info.RedirectStandardError = $true
    foreach ($argument in @('run', '--rm', '--name', $name, "--isolation=$isolation",
        '--env', "SPM_EXPECTED_BUILD=$expected", '--env', 'SPM_DISPOSABLE_ONLINE=1',
        '--volume', "$($payload):C:\Payload:ro", $image, 'C:\Payload\ServerPatch.Tests.exe', $mode, $variant)) {
        $info.ArgumentList.Add($argument)
    }
    $child = [System.Diagnostics.Process]::Start($info)
    try {
        $stdout = $child.StandardOutput.ReadToEndAsync()
        $stderr = $child.StandardError.ReadToEndAsync()
        # Wait for the exit event. Bound a hung case to this disposable guest only.
        $expired = !$child.WaitForExit(360000)
        if ($expired) {
            $child.Kill($true)
            docker rm --force $name
        }
        $code = if ($expired) { 124 } else { $child.ExitCode }
        $output = @(($stdout.GetAwaiter().GetResult() + "`n" + $stderr.GetAwaiter().GetResult()) -split "\r?\n" | Where-Object { $_ })
        if ($expired) { $output += 'Exception: Isolated case exceeded six minutes. Upgrade unverified.' }
    } finally {
        $child.Dispose()
    }
    $output | ForEach-Object { Write-Host "$_" }
    Write-Host '::endgroup::'
    if ($code -eq 0 -and ($output -match '^PASS Online ')) {
        $description = "Passed · $label · " + (($output -match '^WinGet ') -join ' ')
    } else {
        $failed += $variant
        $description = 'Failed · ' + (($output | Where-Object { "$_" -match 'Exception:|^docker:' } | Select-Object -First 1) -replace '^.*?Exception: ', '')
    }
    $description = $description.Replace('|', '/').Replace([char]0, ' ').Trim()
    $row = "| $variant | $description |"
    Write-Host $row
    $row | Out-File -Encoding utf8 -Append $env:GITHUB_STEP_SUMMARY
}
if ($failed.Count -gt 0) { throw ("Incomplete cases ($label) · " + ($failed -join ', ')) }
