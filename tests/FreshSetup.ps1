# Runs only inside a disposable Windows Server Core container with networking disabled.
$ErrorActionPreference = 'Stop'
$build = [Microsoft.Win32.Registry]::GetValue('HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion', 'CurrentBuildNumber', '')
if ($env:SPM_DISPOSABLE_OFFLINE -ne '1' -or $build -ne '20348' -or
    [Security.Principal.WindowsIdentity]::GetCurrent().User.Value -ne 'S-1-5-93-2-1') {
    throw 'Run this test as ContainerAdministrator in the isolated Server Core 2022 CI container.'
}
& 'C:\Payload\Portable.ps1' -Executable 'C:\Payload\ServerPatchManager.exe'
Write-Host 'Disconnected portable launch passed.'
