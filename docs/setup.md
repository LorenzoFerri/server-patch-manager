# Install Server Patch Manager

Use **`ServerPatchManager-0.2.0-preview.1-Setup.exe`** on all targets. This unsigned preview is intended for isolated, restorable labs. Compare the executable with `SHA256SUMS` and verify its source. A matching hash alone cannot establish publisher identity.

## Before setup

Use a full, non-clustered Windows Server installation and a local administrator account. Close the application and finish scheduled work in the existing version before upgrading. Verify your backup and console access.

Check [Microsoft's SHA-2 servicing requirements](https://support.microsoft.com/en-us/servicing/os/windows/2020/09/2019-sha-2-code-signing-support-requirement-for-windows-and-wsus) **before** launching setup. Install any missing servicing stack and SHA-2 updates and complete the required restart. Setup does not supply these OS updates.

| Target | Servicing prerequisites | Bundled runtime |
| --- | --- | --- |
| Server 2008 SP2 full, x86 or x64 | KB4493730 and KB4474419 (September 10, 2019 revision or newer), or superseding updates | .NET Framework 4.6.2 |
| Server 2008 R2 SP1 x64 | KB4490628 and KB4474419 (September 10, 2019 revision or newer), or superseding updates | .NET Framework 4.8 |
| Server 2012, 2012 R2, 2016, 2019, 2022 or 2025 x64 | Check pending servicing and restart requirements | .NET Framework 4.8 |

**Server 2008 SP2 needs the revised .NET Framework 4.6.2 offline installer.** The bundle uses a release published on or after June 23, 2021. [Microsoft explains why older redistributables fail](https://learn.microsoft.com/en-us/intune/configmgr/core/clients/deploy/prerequisites-for-deploying-clients-to-windows-computers#known-issue-with-net-version-462-on-windows-server-2008-sp2). This runtime excludes [Server 2008 SP2 Core](https://learn.microsoft.com/en-us/dotnet/framework/get-started/system-requirements). The manager accepts full Standard, Enterprise, Datacenter and Web installations on 2008 and 2008 R2, including the corresponding full editions without Hyper-V.

For application upgrades, [Chocolatey CLI 2.8.0 lists Windows PowerShell 2.0 as its minimum](https://github.com/chocolatey/choco/blob/2.8.0/README.md#L86-L91). Use 5.1 where compatible. Check each package's own requirements.

## Run setup

1. Open the executable and approve elevation. Setup selects the framework for the host and reuses a suitable installed runtime.
2. On Server 2008 R2 SP1 or later, setup includes the [Chocolatey CLI 2.8.0 MSI](https://github.com/chocolatey/choco/releases/tag/2.8.0) for application upgrades. It reuses compatible machine installations. Review any conflicts before changing them. Missing or incompatible Chocolatey leaves Windows-only maintenance available.
3. If a prerequisite requests a restart, restart Windows manually during a safe window and reopen the same executable. Setup never restarts the server or installs Windows Management Framework.
4. Interactive setup opens **Server Patch Manager**. Later, use the desktop or Start Menu shortcut. Review **Server** before preparing a plan. Setup grants no update approvals.

For unattended lab setup, pass the [NSIS silent switch](https://nsis.sourceforge.io/Docs/Chapter3.html) in uppercase. From an elevated Windows PowerShell 2.0 or later session, capture the exit code before continuing.

~~~powershell
$setup = Start-Process .\ServerPatchManager-0.2.0-preview.1-Setup.exe -ArgumentList '/S' -Wait -PassThru
$setup.ExitCode
~~~

| Setup exit code | Meaning and next step |
| --- | --- |
| `0` | Setup completed. Server 2008 SP2 skips Chocolatey by design. |
| `11` | Windows maintenance installed. Check Windows PowerShell and the machine-wide Chocolatey registration before attempting application upgrades. |
| `3010` | A prerequisite needs a restart. Restart manually when safe and rerun setup. |
| `1633` | Setup cannot select a runtime for this Windows build. |
| `1603` | Setup failed. Review framework installation, file permissions and any embedded package archive. |

Use Windows' installed programs list to uninstall. Complete or cancel staged work first. Removing the app leaves shared prerequisites and protected session history in place. The optional [native inventory tool](../legacy/README.md) runs independently without setup.

## Build on a technician machine

Use Windows, the .NET SDK, .NET Framework 4.6.2 reference assemblies and [NSIS 3.13](https://nsis.sourceforge.io/Download). Run from the repository root. Supply the full path to `makensis.exe` if NSIS is installed elsewhere.

~~~powershell
dotnet build ServerPatch.sln -c Release
.\installer\Build-Setup.ps1 -Compiler "${env:ProgramFiles(x86)}\NSIS\makensis.exe"
~~~

The build script downloads both Microsoft redistributables and the Chocolatey MSI into `artifacts\prerequisites` and verifies pinned SHA-256 hashes and Authenticode signatures. The output is `artifacts\ServerPatchManager-Setup.exe`. Apply your organization's signing policy and record the final executable's SHA-256 separately. For the standalone audit executable, use the [native build instructions](../legacy/README.md#build-and-verify).

## Include a private package archive

Use the [Chocolatey preparation guide](chocolatey.md) to produce a reviewed export. Create a private folder outside the checkout. Put `SHA256SUMS` and the exported packages under `Feed`. Add an optional portable `profile.json` at the top level to map each supported variant to its package. Never include credentials. Only the technician builds this variant.

~~~text
CustomerBundle/
  profile.json
  Feed/
    SHA256SUMS
    <id>.<version>.nupkg
~~~

~~~powershell
.\installer\Build-Setup.ps1 -CustomerFolder 'D:\CustomerBundle' -ArchiveDigest $approvedDigest
~~~

Use the independently approved SHA-256 of the manifest as `$approvedDigest`. Validate the profile separately. The package list and profile become part of the installer. Sign and distribute that build privately. It must stay out of public releases and CI. Setup imports the archive into protected machine storage using the normal digest and package checks. It initializes the profile only when no local settings exist. An active session blocks this import. Keep the complete installer, including prerequisites and embedded packages, below 2 GiB.

The app does not grant elevated approval to any package as a side effect of setup. A customer still reviews a maintenance plan before Windows Update, application upgrades or a planned restart.
