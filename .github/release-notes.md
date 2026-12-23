## Server Patch Manager 0.2.0-preview.1

Open **`ServerPatchManager-0.2.0-preview.1-Setup.exe`** as an administrator. One offline installer targets full, non-clustered Windows Server installations from 2008 SP2 to 2025. Review the [setup guide](https://github.com/LorenzoFerri/server-patch-manager/blob/v0.2.0-preview.1/docs/setup.md) before upgrading.

- **Server 2008 SP2 x86 or x64** targets Windows Update only. Check SHA-2 servicing prerequisites first. Setup includes the revised .NET Framework 4.6.2 installer.
- **Server 2008 R2 SP1, 2012, 2012 R2, 2016, 2019, 2022 and 2025 x64** can also use application upgrades when prerequisites pass. Setup includes .NET Framework 4.8 and Chocolatey CLI 2.8.0. Missing Chocolatey leaves Windows-only plans available.
- Setup never installs Windows Management Framework or restarts the server. If a prerequisite requests a restart, restart manually during a safe window and reopen setup.
- **`ServerPatchLegacyAudit-0.2.0-preview.1.exe`** remains an optional, portable read-only inventory tool.

**Unsigned lab preview.** Check the executable against **SHA256SUMS** and use a disposable VM. Older OS profiles are simulated. Windows CI targets Server 2022 and 2025. No real pre-2022 machines, live patch installations or maintenance reboots have been validated end to end. See the [lab matrix](https://github.com/LorenzoFerri/server-patch-manager/blob/v0.2.0-preview.1/docs/windows-lab.md).
