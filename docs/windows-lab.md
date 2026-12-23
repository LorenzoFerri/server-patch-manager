# Windows Server lab protocol

**Full Windows patching and reboot cycles remain unverified.** Desktop maintenance has yet to be tested on Windows Server 2008 through 2019. Component results on Server Core guests are listed separately in the [application results](application-tests.md). Use isolated, restorable machines and keep console access.

## Evidence and limits

Use the [CI run](https://github.com/LorenzoFerri/server-patch-manager/actions/workflows/build.yml) for the specific commit or release tag. Review the [application results](application-tests.md) separately. This table describes test coverage. A successful adapter test does not establish end-to-end maintenance on a desktop server.

| Check | What it exercises | Limit |
| --- | --- | --- |
| [Compatibility](../tests/CompatibilityTests.cs) and [maintenance](../tests/MaintenanceTests.cs) | Build, roles, configuration, eligibility, scheduling, installation and reboot decisions | Simulated hosts, update results and reboots. |
| [Launcher fixtures](../tests/SetupTests.nsi) | Simulates .NET release selection for old and current Windows builds | No real legacy OS or x86 hardware is exercised. |
| Windows Server 2022 and 2025 runners | Six regional formats, synthetic WinForms data, [read-only native integration](../tests/WindowsSmoke.cs), [portable startup and cleanup](../tests/Portable.ps1) | Process culture differs from OS language. No live Windows patch installation or reboot. |
| [Desktop application lab](../tests/DesktopRun.cs) | The real WinForms buttons, consent dialog, shared composition root, immediate worker, history and reports run in a disposable Windows Server desktop. The test requests the previous stable version only for the first install, then uses the normal online check for the update. | The harness drives native controls in process. It does not automate UAC or install on existing registered products. |
| [Connected Server Core containers](../tests/OnlineFixture.cs) | The production catalog and installer resolve both releases from live WinGet metadata, verify the selected installer and confirm registry versions. 7-Zip additionally checks the installed file version and PE architecture. | Separate clean containers on x64 systems. The x86 EXE runs under WoW64. This exercises the application components independently of the desktop maintenance policy. |
| [Disconnected Server Core 2022 container](../tests/FreshSetup.ps1) | Portable launch and cleanup on a clean image with networking disabled | This tests startup only. Server Core remains excluded from desktop maintenance. |
| [Native inventory](../legacy/README.md) and [PowerShell fixtures](../tests/LegacyAudit.Tests.ps1) | Independent tools retained in the repository | Neither tool is a separate release asset. |

## Reproduce an application case

The [WinForms workflow](../.github/workflows/desktop-lab.yml) checks the [21 application profiles](../tests/ApplicationMatrix.txt) against each hosted image. It records unsupported and already installed products and launches a fresh desktop for each eligible case. An excluded profile is untested. The [container workflow](../.github/workflows/applications.yml) starts a clean image per profile. An empty variants input requests the entire matrix. Its overall status stays unsuccessful if any requested pair fails. A focused run can repeat a comma-separated subset of those IDs. Choose `upgrade` for the complete cycle. The separate `current` scenario installs the latest version and requires a new lookup to confirm that version. It provides no upgrade evidence. The `legacy` pool requests 2016 and 2019 images with Hyper-V isolation and checks that the guest starts before testing. Each container must report the requested build.

The full container matrix runs in two independent batches per OS. A case that exceeds six minutes counts as incomplete. The test runner stops only that disposable container and continues with the remaining profiles. Each result is appended to the job summary. These limits apply to the lab alone.

The harness supplies product variant IDs only. The version selector takes the previous stable catalog release for the initial installation. A new online search must find a newer release. Both installers come from the application’s regular HTTPS discovery and verification path. The launcher includes neither installer. Desktop tests approve exactly one application in a disposable environment and check that the plan contains zero Windows updates and no restart. Successful sessions must have a verified result and a report. Service warnings stay visible in logs.

## Build and probe the launcher

Build on Windows with the .NET SDK, .NET Framework 4.6.2 reference assemblies and [NSIS 3.13](https://nsis.sourceforge.io/Download). The [build script](../installer/Build-Setup.ps1) verifies the pinned Microsoft redistributable by SHA-256 and Authenticode. Run from the repository root. Use an elevated session for the last two lines.

~~~powershell
dotnet build ServerPatch.sln -c Release
.\installer\Build-Setup.ps1
$check = Start-Process .\artifacts\ServerPatchManager.exe -ArgumentList '/S' -Wait -PassThru
$check.ExitCode
~~~

The CI artifact contains `ServerPatchManager.exe`. On a release tag the workflow renames the same binary to `ServerPatchManager-0.3.0-preview.1.exe`. The launcher accepts only normal startup and the uppercase `/S` probe. The probe loads the application assemblies and checks their versions and the product catalog without opening the UI or installing prerequisites. Expect exit code 0 on success, 87 for invalid arguments, 1633 for an unsupported build and 1603 for a missing runtime or launch failure. Interactive .NET installation can also return 1602 if declined or 3010 if Windows requires a restart.

## Test matrix

This table tracks real maintenance runs on desktop installations. Use the same portable executable on all targets. Verify a restore, check [servicing prerequisites](setup.md#requisiti-del-server) and use a controlled update source. Test full desktop installations first. In separate Core and cluster cases, verify maintenance is refused. Do not expect the .NET application to load on Server 2008 SP2 Core.

| Windows Server | Build | Architecture | Windows Update | Application upgrades |
| --- | --- | --- | --- | --- |
| 2008 SP2 | 6002, 6003 | x86 and x64 | Pending | Pending, limited catalog |
| 2008 R2 SP1 | 7601 | x64 | Pending | Pending |
| 2012 | 9200 | x64 | Pending | Pending |
| 2012 R2 | 9600 | x64 | Pending | Pending |
| 2016 | 14393 | x64 | Pending | Pending |
| 2019 | 17763 | x64 | Pending | Pending |
| 2022 | 20348 | x64 | Pending | [8 of 21 in WinForms](application-tests.md) |
| 2025 | 26100 | x64 | Pending | [8 of 21 in WinForms](application-tests.md) |

Run each target in English and Italian. Repeat representative cases in German and Japanese. Record OS language, regional format and time zone separately. Include a non-ASCII path. Compare decisions by update ID, revision, service name and SID across languages.

## Baseline on every VM

1. On a VM that predates .NET 4.6.2 and lacks a compatible runtime, decline the prompt and check that nothing was installed. Repeat with consent. If Windows requests a restart, perform it manually in a safe window and reopen the executable. On a VM with a suitable runtime, expect only the normal elevation prompt. Confirm that closing the app removes its temporary folder and leaves no shortcuts or application registration. Inspect the protected state under `%ProgramData%\ServerPatchManager`.
2. Test online discovery with default settings. Both the operator and any scheduled SYSTEM worker need trusted HTTPS access to `api.github.com`, `raw.githubusercontent.com` and the relevant [approved publisher and redirect hosts](../src/Windows/OnlineRules.cs). On older hosts verify TLS 1.2 client support, usable cipher suites, trusted roots, clock and proxy policy. A GitHub limit or failed TLS handshake must appear as a failed lookup. Do not relax certificate checks.
3. Compare build, boot, services, shares, software and offers with independent Windows inventory and update history. Disable the controlled update source and repeat. If Windows Update Agent reports `0x80248014`, leave the revision unconfirmed and preserve the configured source. Verify an ordinary user cannot modify machine state or staged binaries.

## Desktop workflow

Restore between independent cases. Record each session ID and preserve sanitized evidence before reverting.

1. Choose **Server → Cerca aggiornamenti**. Check the Windows and application summaries separately and verify the proposed standard selection. Open all seven views. Filter and sort selections, verify hidden choices in the plan, cancel confirmation and check for zero changes. Round-trip a profile and reject an invalid reserve.
2. Scan Windows Update and WSUS separately. Check SQL consent, license changes, exclusive updates and withdrawn revisions. Install one approved patch immediately. Compare progress, results, installed revision and restart flags with Windows. Expect no application-initiated restart.
3. Upgrade one recognized machine-wide application directly. Compare architecture, locale, installer format, approved URL and SHA-256 with the [WinGet manifest](https://github.com/microsoft/winget-pkgs). Verify the installed version. On 2008 SP2 x86 test 7-Zip, Everything and WinMerge separately. Record unsupported, ambiguous or missing variants without claiming an upgrade. Test changes to the approved manifest, a digest mismatch, an unapproved redirect and a running application. No installer should start in these cases.
4. Schedule and cancel a plan. Repeat with a restart-required update. Close the UI and sign out. Move the original launcher away. Verify the protected runtime copy, SYSTEM tasks, UTC boundaries, one restart within the approved minute, changed boot identity, post-boot checks and operator-only logon display. Test early restart consent and cancellation while waiting.
5. Reopen **Sessioni** and compare logs, CBS and reports. Inspect the diagnostic ZIP for sensitive data. Test optional Acronis checks with fresh, stale, ambiguous and wrong-tenant lab snapshots.

## Faults and separate role labs

- Try a second plan, busy installer, pending restart, insufficient space, changed source and missed window. Expect no conflicting or late installation. Interrupt a disposable worker and simulate report or cache failure. Verify recovery preserves history and never repeats an installer.
- Repeat restart checks with an active session, disconnected RDP, open SMB file and missing critical service. Unknown session or file counts must block a restart. Only an explicitly approved member-server RDP exception may ignore a disconnected session.
- Check cluster exclusion. Server 2008 SP2 Hyper-V lacks [secondary operation status](https://learn.microsoft.com/en-us/previous-versions/windows/desktop/virtual/msvm-computersystem). Verify all automatic restarts are refused there. On newer Hyper-V hosts, start a guest or a disk merge after approval and verify restart refusal.
- On isolated single and multiple domain controllers, verify dedicated consent, replication health, partner changes and contention for the PDC share lock. A second job must leave the first owner's lock intact.

Record release hash, VM build, expected and actual results, task history, exit codes and boot times. Mark unavailable fixtures as pending. Stop on any unapproved change or restart.
