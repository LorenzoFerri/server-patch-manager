# CI only. The host supplies a read-only payload to a fresh, disposable Server Core container.
$ErrorActionPreference = 'Stop'
$build = [Microsoft.Win32.Registry]::GetValue('HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion', 'CurrentBuildNumber', '')
if ($env:SPM_DISPOSABLE_ONLINE -ne '1' -or $build -ne '20348' -or
    [Security.Principal.WindowsIdentity]::GetCurrent().User.Value -ne 'S-1-5-93-2-1') {
    throw 'Run only as ContainerAdministrator in the disposable Windows Server Core 2022 test container.'
}
if ((Test-Path "$env:ProgramFiles\7-Zip") -or (Test-Path "${env:ProgramFiles(x86)}\7-Zip")) {
    throw 'Use a clean image without 7-Zip.'
}

# Only seed the older build. The production adapter must discover and obtain the update itself.
switch ($env:SPM_TEST_VARIANT) {
    'x86.exe' {
        $baseline = 'C:\Payload\7z2605.exe'
        $digest = '6435A470FE7C4769962DBED8A60C641EE21401C833CED06077C80E33E7845A5E'
        $program = $baseline
        $options = '/S'
    }
    'x64.msi' {
        $baseline = 'C:\Payload\7z2605-x64.msi'
        $digest = '3FE4AB99FA15629C652944309A2B2BC6E41FC933FC6B63F5DF1EBCF3AEA68263'
        $program = "$env:SystemRoot\System32\msiexec.exe"
        $options = "/i $baseline /qn /norestart"
    }
    default { throw 'Unknown 7-Zip test variant.' }
}
if ((Get-FileHash -Algorithm SHA256 -LiteralPath $baseline).Hash -ne $digest) {
    throw 'Unexpected 7-Zip 26.05 digest.'
}
$setup = Start-Process $program -ArgumentList $options -Wait -PassThru
if ($setup.ExitCode -ne 0) { throw "Baseline installation failed with code $($setup.ExitCode)." }
& 'C:\Payload\ServerPatch.Tests.exe' --online-fixture
if ($LASTEXITCODE -ne 0) { throw 'The online update integration test failed.' }
