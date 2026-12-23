# Windows Server lab protocol

**Live maintenance remains unverified on every target.** We have no results from real Windows Server 2008 through 2019 hosts. Use isolated, restorable machines and keep console access.

## Evidence and limits

| Check | What it exercises | Limit |
| --- | --- | --- |
| [Compatibility fixtures](../tests/CompatibilityTests.cs) and [maintenance simulations](../tests/MaintenanceTests.cs) | Numeric builds, WMI roles, desktop eligibility, missing capabilities, planned installation and restart decisions | Host observations, installer results and reboots are simulated. |
| [Setup fixtures](../tests/SetupTests.nsi) | Selects runtime and package prerequisites by build and installed .NET release | Simulates installer decisions without installing .NET on older systems. |
| [PowerShell fixtures](../tests/LegacyAudit.Tests.ps1) | Localized captions, registry views and optional update searches with simulated data | No old Windows PowerShell host or real update server is involved. |
| [Windows CI](https://github.com/LorenzoFerri/server-patch-manager/actions/workflows/build.yml) | Server 2022 and 2025 runners, six regional formats, synthetic UI data, read-only native checks, setup and repair | Changing process culture does not change the OS language. Check the run for the exact commit before claiming a pass. |
| Disconnected Server Core 2022 container | Fresh setup with the bundled CLI, then a local, script-free Chocolatey package upgrade through the production adapter | A text file represents Windows product inventory. Core is excluded from maintenance. |

## Test matrix

Every cell below tracks a real end-to-end lab run. Use the same versioned setup on all targets. Verify a restore, check [servicing prerequisites](setup.md#before-setup) and use a controlled update source. Test full desktop installations first. In separate Core and cluster cases, verify maintenance is refused. Do not expect the .NET application to load on Server 2008 SP2 Core.

| Windows Server | Build | Architecture | Windows Update | Application upgrades |
| --- | --- | --- | --- | --- |
| 2008 SP2 | 6002, 6003 | x86 and x64 | Pending | Unavailable |
| 2008 R2 SP1 | 7601 | x64 | Pending | Pending |
| 2012 | 9200 | x64 | Pending | Pending |
| 2012 R2 | 9600 | x64 | Pending | Pending |
| 2016 | 14393 | x64 | Pending | Pending |
| 2019 | 17763 | x64 | Pending | Pending |
| 2022 | 20348 | x64 | Pending | Pending |
| 2025 | 26100 | x64 | Pending | Pending |

Run each target in English and Italian. Repeat representative cases in German and Japanese. Record OS language, regional format and time zone separately. Include a non-ASCII path. Compare decisions by update ID, revision, service name and SID across languages.

## Baseline on every VM

Check framework selection on a fresh image and reuse of existing prerequisites on repair. Confirm setup never restarts the VM. If a prerequisite requests a restart, perform it manually, rerun setup and verify the installed shortcuts. Compare Windows-only eligibility with and without Chocolatey.

Run the audit from the installed application directory in elevated PowerShell. For separate read-only testing without .NET, follow the [native inventory checklist](../legacy/README.md).

~~~powershell
$audit = Start-Process .\ServerPatch.exe -ArgumentList audit -Wait -PassThru
$audit.ExitCode
Get-ChildItem "$env:ProgramData\ServerPatchManager\Reports" -Recurse -Filter report.html
~~~

Compare build, boot, services, shares, software and offers with independent Windows inventory and update history. Confirm no task, installation or restart occurred. Repeat with the update source unavailable. Expect a nonzero exit and an incomplete result. If WUA reports `0x80248014`, leave the revision unconfirmed and verify that the manager preserves the configured update source. Verify an ordinary user cannot modify machine state or staged binaries.

## Desktop workflow

Restore between independent cases. Record each session ID and preserve sanitized evidence before reverting.

1. Open all nine views. Filter and sort selections, verify hidden choices in the plan, cancel confirmation and check for zero changes. Round-trip a profile and reject an invalid reserve.
2. Scan Windows Update and WSUS separately. Check SQL consent, license changes, exclusive updates and withdrawn revisions. Install one approved patch immediately. Compare progress, results, installed revision and restart flags with Windows. Expect no application-initiated restart.
3. Repeat without Chocolatey. On Server 2008 R2 SP1 and later, add machine-wide Chocolatey CLI 2.x and reviewed self-contained packages. Verify online lookup, local archive transfer using a separately supplied digest, rejection of a changed package, explicit adoption and version agreement between Windows and Chocolatey. Exercise suspension, resumption and pruning.
4. Schedule and cancel a plan. Repeat with a restart-required update. Close the UI and sign out. Verify SYSTEM tasks, UTC boundaries, one restart within the approved minute, changed boot identity, post-boot checks and operator-only logon display. Test early restart consent and cancellation while waiting.
5. Reopen Sessions and compare logs, CBS and reports. Inspect the diagnostic ZIP for sensitive data. Test optional Acronis checks with fresh, stale, ambiguous and wrong-tenant lab snapshots.

## Faults and separate role labs

- Try a second plan, busy installer, pending restart, insufficient space, changed source and missed window. Expect no conflicting or late installation. Interrupt a disposable worker and simulate report or cache failure. Verify recovery preserves history and never repeats an installer.
- Repeat restart checks with an active session, disconnected RDP, open SMB file and missing critical service. Unknown session or file counts must block a restart. Only an explicitly approved member-server RDP exception may ignore a disconnected session.
- Check cluster exclusion. Server 2008 SP2 Hyper-V lacks [secondary operation status](https://learn.microsoft.com/en-us/previous-versions/windows/desktop/virtual/msvm-computersystem). Verify all automatic restarts are refused there. On newer Hyper-V hosts, start a guest or a disk merge after approval and verify restart refusal.
- On isolated single and multiple domain controllers, verify dedicated consent, replication health, partner changes and contention for the PDC share lock. A second job must leave the first owner's lock intact.

Record release hash, VM build, expected and actual results, task history, exit codes and boot times. Mark unavailable fixtures as pending. Stop on any unapproved change or restart.
