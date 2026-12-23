# Microsoft Download Center 14527. Never execute the SFX or boot the guest.
# All downloaded volumes and the VHD stay on the disposable runner.
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:SPM_RUNNER -ne 'github-hosted') {
    throw 'This inspection requires a disposable Windows runner.'
}
$folder = New-Item -ItemType Directory -Path (Join-Path $env:RUNNER_TEMP 'server2008-x86')
$origin = 'https://download.microsoft.com/download/9/3/6/9368f957-cff4-4f0a-b228-f43af06145b1'
# The entity tags identify the Microsoft CDN objects. They are not SHA-256 digests.
$parts = @(
    @{ File = 'Windows2008Fullx86Ent.part01.exe'; Bytes = 734003200; Tag = '0xC2228E84714D073CA37F985E94C6FE54BC4D13EE46147FDBA8BEF3D888017F13' }
    @{ File = 'Windows2008Fullx86Ent.part02.rar'; Bytes = 734003200; Tag = '0xF136F31121633A39CEB7BE03A9EFCFFC21ED04F677822FDB5977000D114EE6CD' }
    @{ File = 'Windows2008Fullx86Ent.part03.rar'; Bytes = 484091051; Tag = '0x0C8E133000083D60910B3DC2A32EA4C326BA302447C91052B52DA40326F16C41' }
)
foreach ($part in $parts) {
    $file = Join-Path $folder.FullName $part.File
    curl.exe --fail --silent --show-error --proto '=https' --output $file --dump-header "$file.headers" "$origin/$($part.File)"
    if ($LASTEXITCODE -ne 0 -or (Get-Item $file).Length -ne $part.Bytes -or
        !(Select-String -Path "$file.headers" -Pattern ('^ETag:\s*"' + $part.Tag + '"\s*$') -Quiet)) {
        throw "The Microsoft volume has changed or was incomplete. Review $($part.File)."
    }
    Write-Host "$($part.File) SHA-256 $((Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash)"
}
$diskName = 'Windows2008Fullx86Ent.vhd'
$path = Join-Path $folder.FullName $diskName
# Extract exactly the expected VHD and require all volume CRC checks to succeed.
& "$env:ProgramFiles\7-Zip\7z.exe" e -tRar -y "-o$($folder.FullName)" (Join-Path $folder.FullName $parts[0].File) $diskName
if ($LASTEXITCODE -ne 0 -or (Get-Item $path).Length -ne 7653676032) { throw 'VHD extraction failed.' }

$disk = Mount-DiskImage -ImagePath $path -StorageType VHD -Access ReadOnly -PassThru
try {
    $roots = @($disk | Get-Disk | Get-Partition | Where-Object DriveLetter | ForEach-Object {
        $root = "$($_.DriveLetter):\Windows"
        if (Test-Path -LiteralPath "$root\System32\ntoskrnl.exe") { $root }
    })
    if ($roots.Count -ne 1) { throw 'Expected one readable Windows installation.' }
    $windows = $roots[0]
    $kernel = "$windows\System32\ntoskrnl.exe"
    $version = [Diagnostics.FileVersionInfo]::GetVersionInfo($kernel)
    $reader = [IO.BinaryReader]::new([IO.File]::OpenRead($kernel))
    try {
        $reader.BaseStream.Position = 0x3c
        $reader.BaseStream.Position = $reader.ReadUInt32()
        if ($reader.ReadUInt32() -ne 0x4550 -or $reader.ReadUInt16() -ne 0x14c) { throw 'Unexpected kernel architecture.' }
    } finally { $reader.Dispose() }
    if ($version.FileMajorPart -ne 6 -or $version.FileMinorPart -ne 0) { throw 'Unexpected kernel version.' }
    $build = $version.FileBuildPart
    $sp = switch ($build) {
        6001 { 'Pre-SP2. The portable launcher will reject this build.' }
        6002 { 'SP2' }
        6003 { 'SP2 with cumulative updates' }
        default { throw "Unexpected build $build." }
    }
    $clr = "$windows\Microsoft.NET\Framework\v4.0.30319\clr.dll"
    $runtime = if (Test-Path -LiteralPath $clr) { [Diagnostics.FileVersionInfo]::GetVersionInfo($clr).FileVersion } else { 'absent' }
    $report = @(
        '### Windows Server 2008 Enterprise x86 evaluation image'
        ''
        "- Kernel 6.0.$build.$($version.FilePrivatePart) x86"
        "- Service pack classification based on the kernel build. $sp"
        "- .NET Framework v4 CLR file version. $runtime"
        ''
        'Offline inspection only. Windows setup, launcher startup, installation and upgrades remain untested.'
    )
    $report | ForEach-Object { Write-Host $_ }
    $report | Out-File -Encoding utf8 -Append $env:GITHUB_STEP_SUMMARY
} finally {
    Dismount-DiskImage -ImagePath $path
}
