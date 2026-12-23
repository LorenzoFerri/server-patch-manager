# Deliver a single installer

Give each customer the versioned **ServerPatchManager** setup file from a trusted build. The modern application needs x64 Windows with Windows PowerShell 5.1 and a local administrator account. One elevation prompt starts installation. Setup uses the Windows Installer service and never changes execution policy or update policy. The [upstream MSI](https://docs.chocolatey.org/en-us/choco/setup/) installs Chocolatey only when it is absent. Conflicting installations require operator review.

For an existing installation, close the application and let scheduled work finish before running a new setup. On an older OS, the .NET runtime may require a maintenance restart. The installer will stop and explain when it is safe to continue. The desktop and Start Menu shortcuts open the application without a terminal. Use Windows' installed apps list to uninstall the application. Removing the application does not cancel tasks already staged for maintenance.

For Windows Server 2008 R2 SP1 through 2012 R2 the setup installs only [the native inventory viewer](../legacy/README.md). For 2008 SP2, open the standalone legacy executable from the same release. These systems require separate lab validation.

## Build on a technician machine

Use Windows, Visual Studio C++ x86 build tools, the .NET SDK and [Inno Setup 6.7.4](https://jrsoftware.org/isdl.php). Run from the repository root.

~~~powershell
dotnet build ServerPatch.sln -c Release
.\legacy\build.ps1
.\installer\Build-Setup.ps1
~~~

The build downloads two redistributables into the ignored `artifacts\prerequisites` directory and verifies pinned SHA-256 and Authenticode signatures. It reuses files that pass both checks. The Inno compiler writes `artifacts\ServerPatchManager-Setup.exe`. Verify distribution rights for any additions and apply your organization's signing policy before distributing. Record the SHA-256 of the final signed executable separately. Upstream Chocolatey notices are installed alongside the application.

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

Use the independently approved SHA-256 of the manifest as `$approvedDigest`. Validate the profile separately. The package list and profile become part of the installer. Sign and distribute that build privately. It must stay out of public releases and CI. Setup imports the archive into protected machine storage using the normal digest and package checks. It initializes the profile only when no local settings exist. An active session blocks this import. The installer's 2 GiB single-file limit also applies to embedded packages.

The app does not grant elevated approval to any package as a side effect of setup. A customer still reviews a maintenance plan before Windows Update, application upgrades or a planned restart.
