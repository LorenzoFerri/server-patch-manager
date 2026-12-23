param([Parameter(Mandatory)][string]$Executable)
$ErrorActionPreference = 'Stop'
foreach ($invocation in '/S', '/S', '/S arbitrary') {
    $result = Start-Process $Executable -ArgumentList $invocation -PassThru -Wait
    $expected = if ($invocation -eq '/S') { 0 } else { 87 }
    if ($result.ExitCode -ne $expected) { throw "Portable check $invocation returned $($result.ExitCode)." }
    foreach ($path in 'CommonPrograms', 'CommonDesktopDirectory') {
        if (Test-Path (Join-Path ([Environment]::GetFolderPath($path)) 'Server Patch Manager.lnk')) { throw 'Unexpected shortcut.' }
    }
    foreach ($folder in $env:ProgramFiles, ${env:ProgramFiles(x86)}) {
        if ((Test-Path "$folder\ServerPatchManager-*") -or (Test-Path "$folder\Server Patch Manager")) {
            throw 'Unexpected persistent application files.'
        }
    }
}
Write-Host 'Portable application startup, argument validation and workspace cleanup passed.'
