# Runs only inside a disposable Windows Server Core container with networking disabled.
$ErrorActionPreference = 'Stop'
$build = [Microsoft.Win32.Registry]::GetValue('HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion', 'CurrentBuildNumber', '')
if ($env:SPM_DISPOSABLE_OFFLINE -ne '1' -or $build -ne '20348' -or
    [Security.Principal.WindowsIdentity]::GetCurrent().User.Value -ne 'S-1-5-93-2-1') {
    throw 'Run this test as ContainerAdministrator in the isolated Server Core 2022 CI container.'
}
if ([Environment]::GetEnvironmentVariable('ChocolateyInstall', 'Machine')) {
    throw 'Use a clean image without Chocolatey.'
}
$installer = 'C:\Payload\ServerPatchManager-Setup.exe'
$result = Start-Process $installer -ArgumentList '/S' -Wait -PassThru
if ($result.ExitCode -ne 0) {
    throw "Offline setup failed, exit code $($result.ExitCode)."
}
$root = [Environment]::GetEnvironmentVariable('ChocolateyInstall', 'Machine')
$version = & "$root\bin\choco.exe" --version
if ($LASTEXITCODE -ne 0 -or $version -ne '2.8.0') { throw 'Bundled CLI not ready.' }
if (!(Test-Path "$env:ProgramFiles\Server Patch Manager\ServerPatch.exe")) { throw 'Missing application.' }
Write-Host "Fresh offline install passed on build $([Environment]::OSVersion.Version). Chocolatey $version."

# Exercise the installed assemblies and CLI with two locally built, script-free packages.
$work = New-Item -ItemType Directory -Path (Join-Path $env:TEMP ('spm-lab-' + [Guid]::NewGuid().ToString('N')))
$feed = New-Item -ItemType Directory -Path (Join-Path $work.FullName 'feed')
$application = "$env:ProgramFiles\Server Patch Manager"
Copy-Item 'C:\Payload\ServerPatch.Tests.exe', 'C:\Payload\ServerPatch.Tests.exe.config' $work.FullName
Copy-Item "$application\ServerPatch.Core.dll", "$application\ServerPatch.Windows.dll" $work.FullName
$env:ChocolateyInstall = $root
$choco = "$root\bin\choco.exe"
Push-Location -LiteralPath $work.FullName
try {
    foreach ($release in '1.0.0', '2.0.0') {
        Set-Content -LiteralPath 'version.txt' -Value $release -Encoding Ascii
        @"
<package xmlns="http://schemas.microsoft.com/packaging/2015/06/nuspec.xsd">
  <metadata>
    <id>spm-lab-fixture</id>
    <version>$release</version>
    <authors>Server Patch Manager</authors>
    <description>Offline upgrade test containing one text file.</description>
  </metadata>
  <files><file src="version.txt" target="tools" /></files>
</package>
"@ | Set-Content -LiteralPath 'spm-lab-fixture.nuspec' -Encoding Ascii
        & $choco pack spm-lab-fixture.nuspec
        if ($LASTEXITCODE -ne 0) { throw "Packing the fixture failed for $release." }
        Move-Item -LiteralPath "spm-lab-fixture.$release.nupkg" -Destination $feed.FullName
    }
    & $choco install spm-lab-fixture --version=1.0.0 "--source=$($feed.FullName)" --yes --no-progress
    if ($LASTEXITCODE -ne 0) { throw 'Installing the initial fixture package failed.' }
    & .\ServerPatch.Tests.exe --offline-fixture
    if ($LASTEXITCODE -ne 0) { throw 'The production Chocolatey adapter failed the offline upgrade test.' }
}
finally { Pop-Location }
