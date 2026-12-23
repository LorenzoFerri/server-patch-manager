# Runs only inside a disposable Windows Server Core container with networking disabled.
$ErrorActionPreference = 'Stop'
if ([Environment]::GetEnvironmentVariable('ChocolateyInstall', 'Machine')) {
    throw 'Use a clean image without Chocolatey.'
}
$installer = 'C:\Payload\ServerPatchManager-Setup.exe'
$result = Start-Process $installer -ArgumentList '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /LOG=C:\setup.log' -Wait -PassThru
if ($result.ExitCode -ne 0) {
    Get-Content C:\setup.log -Tail 40
    throw "Offline setup failed, exit code $($result.ExitCode)."
}
$root = [Environment]::GetEnvironmentVariable('ChocolateyInstall', 'Machine')
$version = & "$root\bin\choco.exe" --version
if ($LASTEXITCODE -ne 0 -or $version -ne '2.8.0') { throw 'Bundled CLI not ready.' }
if (!(Test-Path "$env:ProgramFiles\Server Patch Manager\ServerPatch.exe")) { throw 'Missing application.' }
Write-Host "Fresh offline install passed on build $([Environment]::OSVersion.Version). Chocolatey $version."
