# Legacy Windows Server inventory

Use [LegacyAudit.ps1](../tools/LegacyAudit.ps1) for a one-time inventory on older Windows servers without the desktop application. It targets Windows PowerShell 2.0 through 5.1 with WMI and the local Windows Update Agent. Run it in the native Windows PowerShell process for the machine architecture. A 32-bit process on 64-bit Windows cannot reliably see both registry views and is rejected.

From the repository root, run the local inventory and examine all fields.

~~~powershell
$records = .\tools\LegacyAudit.ps1
$records | Format-List *
~~~

The script reads the OS build, hardware, fixed-drive space in bytes, running service names, machine and current-account uninstall registrations, and pending restart indicators. It does not enumerate other user profiles. The registry view identifies where an entry was found and does not establish the architecture of its executable. Localized captions and update titles are display values. Identifiers, numeric properties and flags drive the queries.

To ask Windows Update Agent for visible, uninstalled software updates, explicitly enable the search.

~~~powershell
$records = .\tools\LegacyAudit.ps1 -SearchUpdates
$records | Where-Object { $_.Kind -eq 'Error' } | Format-List *
$records | Where-Object { $_.Kind -eq 'OfferedUpdate' } | Format-List *
~~~

The search uses the configured update service and may contact the network and refresh Windows Update metadata. The script performs no package downloads, approvals, installations, policy changes or restarts. Each failed section emits an Error record. Treat its findings as incomplete. A successful search returns SearchResult code 2. Zero offers alone cannot establish patch coverage.

For an optional structured export, use `$records | Export-Clixml -Path .\server-audit.xml`. Keep the file private because it contains machine and software details.
