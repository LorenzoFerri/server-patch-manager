## Windows desktop preview

Download **ServerPatchManager-…-Setup.exe**. Open it once and approve the Windows elevation prompt. The setup includes Chocolatey CLI 2.8.0 and .NET Framework 4.8 for modern machines. It reuses a working Chocolatey 2.x installation.

- **Server 2016, 2019, 2022, 2025**. Use the graphical application on a non-clustered x64 Desktop Experience server. An older .NET installation can require a manual reboot and a second launch of setup.
- **Server 2008 R2 SP1, 2012 and 2012 R2**. Setup selects the read-only inventory tool. It skips Chocolatey and framework installation.
- **Server 2008 SP2**. Use **ServerPatchLegacyAudit-…exe** directly. This is the same read-only tool without the modern installer.

This unsigned preview is for a disposable lab. Real pre-2022 systems, production update services, third-party installations and automatic restarts have not been validated end to end. A successful inventory does not imply patch coverage. The public build contains no customer-specific application packages.

Check the executable against **SHA256SUMS** and obtain a trusted signed build for managed deployment. See the repository for setup instructions and the Windows lab checklist.
