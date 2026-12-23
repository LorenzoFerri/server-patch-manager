# Windows Server lab protocol

[Windows CI](https://github.com/LorenzoFerri/server-patch-manager/actions/workflows/build.yml) exercises the desktop with synthetic data, native inventory, local WUA history and verification, and application setup and repair on Server 2022 and 2025. The disconnected container check covers initial Chocolatey installation on Server Core 2022. It does not establish support for running the GUI on Core.

**End-to-end maintenance remains pending.** The matrix below is for real update services, application upgrades and restarts. Use the separate [legacy matrix](../legacy/README.md) for 2008 SP2, 2008 R2 SP1, 2012 and 2012 R2. Build and language fixtures cannot establish that old machines load the binary.

A fresh Windows image can return `0x80248014` if the service is missing from its local update store. In that case verification must report an unconfirmed revision and require review. The manager must not register a new service or switch update source.

## Test matrix

Start with isolated, restorable x64 VMs with no optional server roles. Verify a restore before testing changes. Use the same release files, an elevated lab account, .NET Framework 4.6.2 or later and a controlled update source. Keep hypervisor console access.

| Windows Server | Build | Desktop Experience | Server Core |
| --- | --- | --- | --- |
| 2016 | 14393 | Pending | Pending |
| 2019 | 17763 | Pending | Pending |
| 2022 | 20348 | Pending | Pending |
| 2025 | 26100 | Pending | Pending |

Run each cell in English and Italian. Repeat one Desktop and one Core case in German and Japanese. Record the OS language, regional format and time zone separately. Include a non-ASCII path. Compare decisions by update ID, revision, service name and SID across languages.

## Baseline on every VM

Run the audit from the release directory in PowerShell. **Server Core is audit only.**

~~~powershell
$audit = Start-Process .\ServerPatch.exe -ArgumentList audit -Wait -PassThru
$audit.ExitCode
Get-ChildItem "$env:ProgramData\ServerPatchManager\Reports" -Recurse -Filter report.html
~~~

Compare build, boot, services, shares, software and offers with independent Windows inventory and update history. Confirm no task, installation or restart occurred. Repeat with the update source unavailable. Expect a nonzero exit and an incomplete result. Verify an ordinary user cannot modify machine state or staged binaries.

## Desktop workflow

Restore between independent cases. Record each session ID and preserve sanitized evidence before reverting.

1. Open all nine views. Filter and sort selections, verify hidden choices in the plan, cancel confirmation and check for zero changes. Round-trip a profile and reject an invalid reserve.
2. Scan Windows Update and WSUS separately. Check SQL consent, license changes, exclusive updates and withdrawn revisions. Install one approved patch immediately. Compare progress, results, installed revision and restart flags with Windows. Expect no application-initiated restart.
3. Repeat without Chocolatey, then with machine-wide Chocolatey CLI 2.x and reviewed self-contained packages. Verify online lookup, local archive transfer using a separately supplied digest, rejection of a changed package, explicit adoption and version agreement between Windows and Chocolatey. Exercise suspension, resumption and pruning.
4. Schedule and cancel a plan. Repeat with a restart-required update. Close the UI and sign out. Verify SYSTEM tasks, UTC boundaries, one restart within the approved minute, changed boot identity, post-boot checks and operator-only logon display. Test early restart consent and cancellation while waiting.
5. Reopen Sessions and compare logs, CBS and reports. Inspect the diagnostic ZIP for sensitive data. Test optional Acronis checks with fresh, stale, ambiguous and wrong-tenant lab snapshots.

## Faults and separate role labs

- Try a second plan, busy installer, pending restart, insufficient space, changed source and missed window. Expect no conflicting or late installation. Interrupt a disposable worker and simulate report or cache failure. Verify recovery preserves history and never repeats an installer.
- Repeat restart checks with an active session, disconnected RDP, open SMB file and missing critical service. Only an explicitly approved member-server RDP exception may ignore a disconnected session.
- Check cluster exclusion. On Hyper-V, change a guest from off to running after approval. Expect restart refusal.
- On isolated single and multiple domain controllers, verify dedicated consent, replication health, partner changes and contention for the PDC share lock. A second job must leave the first owner's lock intact.

Record release hash, VM build, expected and actual results, task history, exit codes and boot times. Mark unavailable fixtures as pending. Stop on any unapproved change or restart.
