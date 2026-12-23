# CI only. The host supplies a read-only payload to a fresh, disposable Server Core container.
$ErrorActionPreference = 'Stop'
$build = [Microsoft.Win32.Registry]::GetValue('HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion', 'CurrentBuildNumber', '')
if ($env:SPM_DISPOSABLE_ONLINE -ne '1' -or $build -ne '20348' -or
    [Security.Principal.WindowsIdentity]::GetCurrent().User.Value -ne 'S-1-5-93-2-1') {
    throw 'Run only as ContainerAdministrator in the disposable Windows Server Core 2022 test container.'
}
if ([Environment]::GetEnvironmentVariable('ChocolateyInstall', 'Machine') -or
    (Test-Path "$env:ProgramFiles\7-Zip")) {
    throw 'Use a clean image without Chocolatey or 7-Zip.'
}

# Only seed the older build. The production adapter must discover and obtain the update itself.
$baseline = 'C:\Payload\7z2605-x64.msi'
if ((Get-FileHash -Algorithm SHA256 -LiteralPath $baseline).Hash -ne '3FE4AB99FA15629C652944309A2B2BC6E41FC933FC6B63F5DF1EBCF3AEA68263') {
    throw 'Unexpected 7-Zip 26.05 x64 MSI digest.'
}
$setup = Start-Process "$env:SystemRoot\System32\msiexec.exe" -ArgumentList "/i $baseline /qn /norestart" -Wait -PassThru
if ($setup.ExitCode -ne 0) { throw "Baseline MSI failed with code $($setup.ExitCode)." }
& 'C:\Payload\ServerPatch.Tests.exe' --online-fixture
if ($LASTEXITCODE -ne 0) { throw 'The online update integration test failed.' }
