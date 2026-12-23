# Server Patch Manager

A Windows Forms desktop application for local Windows Server maintenance. It uses [Chocolatey CLI](https://docs.chocolatey.org/en-us/choco/commands/upgrade/) for application upgrades and Windows Update Agent for operating system, Defender and approved SQL Server updates. Operators review a plan before it can change the server.

**Lab build, unsigned.** Start with an isolated, restorable VM. Installation and scheduled restart are real operations. The [lab matrix](docs/windows-lab.md) tracks the scenarios that still need verification. Review the code, package scripts and signing policy before deployment.

[**Download a versioned build**](https://github.com/LorenzoFerri/server-patch-manager/releases) · [Installation guide](docs/setup.md) · [Lab checklist](docs/windows-lab.md)

| Target | File to open | Scope |
| --- | --- | --- |
| Server 2016, 2019, 2022 or 2025 with Desktop Experience | `ServerPatchManager-<version>-Setup.exe` | Graphical maintenance application |
| Server 2008 R2 SP1, 2012 or 2012 R2 x64 with desktop | Same setup | Automatically selects read-only inventory |
| Server 2008 SP2 x86 or x64 with WoW64 | `ServerPatchLegacyAudit-<version>.exe` | Portable read-only inventory |

These are design targets. The [legacy tool](legacy/README.md) still needs actual 2008 and 2012 testing. It uses native Windows APIs and runs without .NET, PowerShell or Chocolatey. No setup is needed when opening the standalone inventory file.

## One-file setup

Open the setup executable on the target x64 Windows machine and approve the Windows elevation prompt. Setup installs the application, creates Start Menu and desktop shortcuts and opens the graphical interface. No terminal, file extraction or prerequisite downloads are needed on the target. Use a signed copy prepared by your technician for managed deployments.

The installer carries the [official Chocolatey CLI 2.8.0 MSI](https://github.com/chocolatey/choco/releases/tag/2.8.0) and the [Microsoft .NET Framework 4.8 offline redistributable](https://dotnet.microsoft.com/en-us/download/dotnet-framework/net48). It reuses a working machine-wide Chocolatey 2.x installation. It stops on conflicting registrations, missing Windows PowerShell 5.1 or a failed verification. If Windows requires a restart during setup, restart at a safe time and reopen the file. Uninstalling the app leaves Chocolatey, .NET and the protected session history intact.

The public setup contains the tools, not a customer's software or configuration. A technician can [bundle a reviewed archive and initial profile](docs/setup.md) in the same executable. This removes manual imports on each server. Setup never approves updates or schedules a maintenance restart.

## Desktop preview

![Server tab on Windows, using synthetic inventory](docs/server.png)

The screenshot shows a test machine populated with synthetic records by the Windows desktop smoke test.

## First run on a modern server

1. Use the installed **Server Patch Manager** shortcut. Keep reports and job state under the protected machine store.
2. Review **Server** and any incomplete checks. **Windows Update** uses the machine's existing update source. A scan may refresh Windows metadata.
3. To manage applications, [prepare the Chocolatey archive](docs/chocolatey.md). Use **Catalog** for approved package mappings. Use **Applications** to check installed software against local packages. Manual tracking associations are informational.
4. Select updates and open **Maintenance plan → Preview only**. This path requires no approvals and creates no job. **Review and authorize** checks the target versions, licenses, backup confirmation, server roles and exceptions before final approval.
5. Keep the window open for immediate maintenance. Immediate jobs never request a reboot. Scheduled jobs use Task Scheduler under SYSTEM. If a restart is approved, sign out. Closing an RDP window can leave a session connected.
6. Open **Sessions** for progress, recovery, reports, session logs and CBS excerpts. A job requiring review blocks new plans. Verify installers have exited before recovery. Recovery never reruns an installation or requests another restart.

A headless audit saves machine inventory and available Windows updates to `%ProgramData%\ServerPatchManager\Reports`. It never installs packages, creates tasks or requests a restart.

~~~powershell
$process = Start-Process .\ServerPatch.exe -ArgumentList audit -Wait -PassThru
$process.ExitCode
~~~

Exit code 0 indicates a complete audit, 1 indicates warnings or failure and 2 indicates unsupported arguments or process architecture. Keep full reports private. Review reduced diagnostic ZIPs before sharing.

## Compatibility and operating limits

| Area | Behavior |
| --- | --- |
| OS | Maintenance targets non-clustered Windows Server 2016, 2019, 2022 and 2025 x64 with Desktop Experience. Server Core is audit only. See [legacy inventory](docs/legacy.md) for older machines. |
| Runtime | The application targets .NET Framework 4.6.2. Application management needs machine-wide Chocolatey CLI 2.x, .NET Framework 4.8 and Windows PowerShell 5.1. Windows update plans do not require Chocolatey. |
| Language | English UI. Decisions use numeric builds and roles, SIDs, UTC, service names, GUIDs and revision numbers. The WUA session requests en-US product metadata. Unknown metadata or an unrecognized app variant stays outside the installable set. |
| Applications | 21 product profiles, including architecture and channel variants. Only newer stable numeric versions from a verified local feed are eligible. Adopting a previously unmanaged installation requires explicit consent. Per-user entries are inventory only. |
| Offline work | Import and export self-contained packages and dependencies with a separately verified manifest digest. Free CLI users can prepare packages manually. Automated internalization requires an eligible Chocolatey license. Windows Update and Acronis have independent network requirements. |
| Backup | An operator must confirm recoverability. An optional [Acronis report](docs/backup.md) is checked at approval. The worker never stores a token or refreshes credentials. Reassess backup availability if scheduling far ahead. |
| Restart | The worker rechecks time, role, pending restart, interactive sessions, SMB files, services and VM state. Domain controllers require separate approval and health checks. Optional coordination uses a restricted `\\<PDC>\ServerPatch$\restart.lock` shared by participating servers. |
| Existing deployments | Finish old plans in the version that created them. Earlier pending markers block maintenance. Recreate mappings, policy and package approvals. Old job files, raw installer caches and old profile formats are never imported as trusted state. |

A package digest binds the selected bytes to the approved archive. It cannot establish publisher trust, prove that a package is offline or prevent its scripts from restarting Windows. Review and test every dependency. Retained versions are for manual recovery. The maintenance window limits new operations and restart requests. It does not forcibly kill an installer already running.

## Architecture

| Project | Responsibility |
| --- | --- |
| [Core](src/Core) | Application use cases, policies, immutable approval snapshots, state transitions and contracts. No UI or Windows dependencies. |
| [Windows](src/Windows) | Windows APIs, WUA callbacks, inventory, Chocolatey processes, archive, ACLs, task registration, diagnostic reports and Acronis. |
| [Desktop](src/Desktop) | WinForms views, selections and operator prompts. References Core only and calls `IConsoleService`. |
| [App](src/App/Program.cs) | The composition root constructs adapters and injects dependencies. Starts the GUI, audit, package provisioning or a tightly scoped worker. |
| [Tests](tests) | Offline fixtures, simulated maintenance and optional read-only Windows integration checks. |

Each job has a single atomic snapshot. A short machine-wide lock serializes admission and settings changes. A separate session lease prevents competing workers. The desktop subscribes to changes. Completion callbacks and service notifications drive progress. A failed report can be regenerated from the saved state.

## Build and test

Use a current .NET SDK on Windows with .NET Framework reference assemblies available locally or through restore.

~~~powershell
dotnet build ServerPatch.sln -c Release
.\tests\bin\Release\net462\ServerPatch.Tests.exe it-IT
~~~

See [installer build instructions](docs/setup.md) to produce the offline executable. The raw build output is under `src/App/bin/Release/net462`. Pass `en-US --windows` to the test executable on a disposable elevated Windows Server runner to include native host, registry and local WUA history checks. [CI](.github/workflows/build.yml) targets Windows Server 2022 and 2025 and runs the suite under six regional formats. Changing process culture does not change the OS language. CI tests installation and repair on disposable runners, and initial setup with no network and no existing Chocolatey in a Windows Server Core 2022 container. No live maintenance job, application upgrade or reboot is performed.

## Releases

Set the version in [Directory.Build.props](Directory.Build.props) and push a matching tag such as `v0.1.0-preview.1`. After both Windows builds pass, the release job publishes the two tested executables and `SHA256SUMS`. A suffix such as `-preview.1` marks the release as a prerelease. Branch pushes and pull requests run the checks without publishing.

For an offline Linux development check with the Mono 4.6.2 reference assemblies in `/usr/lib/mono/4.6.2-api`, build the same solution and use `mono tests/bin/Release/net462/ServerPatch.Tests.exe it-IT`. The application itself is Windows-only.
