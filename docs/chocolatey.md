# Prepare a Chocolatey archive for an offline server

Prepare packages on a technician PC. The server upgrades existing machine installations from a verified local folder.

## Set up both machines

Use a technician PC with machine-wide [Chocolatey CLI 2.x](https://docs.chocolatey.org/en-us/choco/setup/). The [single setup](setup.md) includes CLI 2.8.0 for eligible servers. Its [published technical minimum](https://github.com/chocolatey/choco/blob/2.8.0/README.md#L86-L91) is .NET Framework 4.8 and Windows PowerShell 2.0. **Use Windows PowerShell 5.1 where compatible** and check the [current support policy](https://docs.chocolatey.org/en-us/chocolatey-products-dependencies-and-support-lifecycle/). A CLI minimum gives no assurance that a package script, installer or online source works on an old system. Setup leaves Windows Management Framework unchanged.

- **Server 2008 SP2** can run Windows-only plans with the revised .NET Framework 4.6.2. It cannot run Chocolatey CLI 2.x.
- **Server 2008 R2 SP1 through 2025** are application maintenance targets on full, non-clustered x64 installations. Review the [lab matrix](windows-lab.md) before testing older releases.
- If Chocolatey is missing, incompatible or incorrectly registered, remove applications from the maintenance plan. Windows Update can proceed independently after its own checks pass.

Check that the machine variable `ChocolateyInstall` points to a protected local directory containing `bin\choco.exe`. Run the manager elevated. Scheduled jobs run as SYSTEM. Reserve at least 10 GiB on the system drive plus room for staging and installation.

## Choose the package IDs

Each [product variant](../src/Core/Products.cs) expects a unique package ID. To retain upstream IDs, use **Catalog → Map approved ID** or adapt the [example profile](../examples/profile.json) and select **Server → Import profile** on both machines.

| Machine variant | Example package ID | Check before approval |
| --- | --- | --- |
| `spm.7zip.x64.exe` | [`7zip.install`](https://community.chocolatey.org/packages/7zip.install) | Verify the x64 EXE selection and silent upgrade. Keep MSI installations separate. |
| `spm.googlechrome.x64.msi` | [`googlechrome`](https://community.chocolatey.org/packages/googlechrome) | Verify the x64 enterprise MSI. The upstream script references remote installers. |

Validate each release, publisher, architecture, language and installer type. **Track ID** is for monitoring only. Profile import replaces schedule defaults, reserve, exclusions, mappings and tracking associations. Export your current profile before editing. Online source, archive location and version policies stay local.

## Prepare packages on the technician PC

**Free CLI.** Follow the [manual internalization guide](https://docs.chocolatey.org/en-us/guides/create/recompile-packages/). Embed verified installers, replace network downloads with local installation steps and run `choco pack` beside the reviewed `.nuspec`. Put all `.nupkg` files, including dependencies, in one flat folder. Use **Package archive → Inspect folder** on your reviewed files, then **Import packages** with the displayed digest.

**Business or MSP.** Install the [license and compatible Chocolatey Licensed Extension](https://docs.chocolatey.org/en-us/licensed-extension/setup/) on the technician PC. In **Server → Settings**, enter one approved HTTPS source without embedded credentials. Use **Catalog → Find exact ID**, check a stable version and select **Collect checked versions**. This invokes [`choco download --internalize`](https://docs.chocolatey.org/en-us/choco/commands/download/). Review remaining URLs, locale choices and dependencies. VMware Tools and PDFCreator require locally prepared packages.

The feed holds up to 1,000 packages totaling 5 GiB. Match `<id>.<version>.nupkg` to the single root `.nuspec`. Use two to four numeric version components. Extra packaging revisions can fail verification if Windows reports a different version.

## Approve and transfer

1. Verify [vendor signatures](https://learn.microsoft.com/en-us/powershell/module/microsoft.powershell.security/get-authenticodesignature?view=powershell-5.1) and redistribution rights. Apply your signing policy before hashing. Archive hashes verify integrity only. Scripts and dependencies can still contact external services or initiate restarts.
2. Test unattended upgrades in a disposable VM without internet access. Verify the resulting version, exit code and restart behavior.
3. Choose **Package archive → Export archive**. Transfer the entire `Feed-…` folder. Send the **SHA-256 of `SHA256SUMS`** separately over a trusted channel.
4. On the server, leave the HTTPS source blank. Select **Package archive → Import packages** and enter the independently received digest. Import merges packages into protected machine storage and rejects conflicting copies.
5. Use **Applications → Check archive → Details**. Close the application. Approve adoption only for recognized installations outside Chocolatey management. Review backup and previous-package warnings in **Maintenance plan → Preview only**. **Review and authorize…** opens final approval.

Check **Sessions** and test the application after maintenance. The manager treats [exit code 3010](https://docs.chocolatey.org/en-us/choco/commands/upgrade/) as a restart request and checks both Chocolatey and Windows for the target version. If either check fails, inspect `%ChocolateyInstall%\logs\chocolatey.log` before retrying. Retaining an old package does not restore application data.
