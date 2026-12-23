# Native Windows Server inventory

Open **ServerPatchLegacyAudit.exe** to run a local, read-only inventory. No installation, PowerShell, .NET or package manager is required. The tool runs with the caller's permissions. Use **Copy report** to copy its contents to the clipboard. The report contains machine details and should be kept private.

The inventory includes the Windows version, machine role, hardware, uptime, fixed drives, running services, uninstall registrations and pending restart indicators. On 64-bit Windows it reads both machine registry views. The registry view does not establish the architecture of individual applications. User registrations cover the current account only.

**Search updates** asks for confirmation before contacting the configured Windows Update service. Windows may refresh local metadata. The tool never downloads update payloads, changes update policies, installs software or restarts the machine. Treat incomplete results and zero offers with caution.

A separate worker keeps the window responsive. Closing the window ends its worker. Local inventory is limited to one minute and an explicit search to fifteen minutes. The report is limited to two million UTF-16 code units and 2,000 offers. Failures and truncation appear in the report.

## Build and verify

From the repository root on a build machine with Visual Studio C++ x86 tools and a Windows SDK, run the following in PowerShell.

~~~powershell
& .\legacy\build.ps1
foreach ($mode in '--self-test', '--probe') {
    $proc = Start-Process .\artifacts\ServerPatchLegacyAudit.exe -ArgumentList $mode -Wait -PassThru
    if ($proc.ExitCode -ne 0) { throw "$mode failed" }
}
~~~

- `--self-test` checks synthetic build and role labels, Unicode and report limits. It performs no machine inventory.
- `--probe` exercises the local inventory worker and data transfer without a GUI or update search. It checks that the worker can return the OS version and a report. Individual unavailable capabilities remain report warnings.

The x86 build targets the Windows 6.0 API and statically links the C++ runtime. It requires WoW64 on 64-bit servers. The import list is written to `artifacts/legacy/imports.txt`. A successful build or a probe on a newer runner does not establish compatibility with an older OS.

Before deployment, check the exact executable on separate Windows Server 2008 SP2 (build 6002 or 6003), 2008 R2 SP1 (7601), 2012 (9200) and 2012 R2 (9600) VMs. Verify launch as a standard user, both machine registry views where applicable, localized product names, clipboard output, unavailable update services and a configured WSUS search. Record build, architecture, language and observed results for each VM.
