#requires -Version 2.0
# Local, read-only inventory for Windows PowerShell on older servers.
param([switch]$SearchUpdates)

$ErrorActionPreference = 'Stop'
if ($env:PROCESSOR_ARCHITEW6432) {
    throw 'Use the native 64-bit Windows PowerShell host to include both machine registry views.'
}

function Read-AuditSection([string]$Section, [scriptblock]$Query) {
    try {
        & $Query
    }
    catch {
        New-Object PSObject -Property @{
            Kind = 'Error'
            Section = $Section
            Message = $_.Exception.Message
        }
    }
}

function Read-Applications([Microsoft.Win32.RegistryKey]$Hive, [string]$Branch, [string]$Scope) {
    $entries = $Hive.OpenSubKey($Branch + '\Microsoft\Windows\CurrentVersion\Uninstall')
    if ($null -eq $entries) { return }
    try {
        foreach ($name in $entries.GetSubKeyNames()) {
            $key = $entries.OpenSubKey($name)
            if ($null -eq $key) { continue }
            try {
                $label = $key.GetValue('DisplayName')
                if ($label -and $key.GetValue('SystemComponent', 0) -ne 1) {
                    New-Object PSObject -Property @{
                        Kind = 'Application'
                        Scope = $Scope
                        Key = $name
                        Name = $label
                        Publisher = $key.GetValue('Publisher')
                        Version = $key.GetValue('DisplayVersion')
                    }
                }
            }
            finally { $key.Close() }
        }
    }
    finally { $entries.Close() }
}

Read-AuditSection 'OperatingSystem' {
    $os = Get-WmiObject -Class Win32_OperatingSystem
    New-Object PSObject -Property @{
        Kind = 'OperatingSystem'
        HostName = $env:COMPUTERNAME
        Caption = $os.Caption
        Version = $os.Version
        Build = $os.BuildNumber
        ProductType = $os.ProductType
        LastBootUtc = $os.ConvertToDateTime($os.LastBootUpTime).ToUniversalTime()
    }
}

Read-AuditSection 'Hardware' {
    $system = Get-WmiObject -Class Win32_ComputerSystem
    New-Object PSObject -Property @{
        Kind = 'Hardware'
        Manufacturer = $system.Manufacturer
        Model = $system.Model
        LogicalProcessors = $system.NumberOfLogicalProcessors
        MemoryBytes = $system.TotalPhysicalMemory
        DomainRole = $system.DomainRole
    }
}

Read-AuditSection 'FixedDrives' {
    Get-WmiObject -Class Win32_LogicalDisk -Filter 'DriveType = 3' | ForEach-Object {
        New-Object PSObject -Property @{
            Kind = 'Drive'
            Device = $_.DeviceID
            SizeBytes = $_.Size
            FreeBytes = $_.FreeSpace
        }
    }
}

Read-AuditSection 'RunningServices' {
    Get-WmiObject -Class Win32_Service -Filter 'Started = TRUE' | ForEach-Object {
        New-Object PSObject -Property @{ Kind = 'RunningService'; Name = $_.Name }
    }
}

Read-AuditSection 'MachineSoftware' {
    Read-Applications ([Microsoft.Win32.Registry]::LocalMachine) 'SOFTWARE' 'MachineNative'
}
if ([IntPtr]::Size -eq 8) {
    Read-AuditSection 'MachineSoftware32' {
        Read-Applications ([Microsoft.Win32.Registry]::LocalMachine) 'SOFTWARE\Wow6432Node' 'Machine32'
    }
}
Read-AuditSection 'CurrentUserSoftware' {
    Read-Applications ([Microsoft.Win32.Registry]::CurrentUser) 'SOFTWARE' 'CurrentUser'
}

Read-AuditSection 'RestartIndicators' {
    $servicing = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing'
    $updates = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update'
    New-Object PSObject -Property @{
        Kind = 'RestartIndicators'
        Servicing = Test-Path -LiteralPath ($servicing + '\RebootPending')
        WindowsUpdate = Test-Path -LiteralPath ($updates + '\RebootRequired')
    }
}
Read-AuditSection 'UpdateAgentRestart' {
    $agent = New-Object -ComObject Microsoft.Update.SystemInfo
    New-Object PSObject -Property @{ Kind = 'UpdateAgentRestart'; Required = $agent.RebootRequired }
}

if ($SearchUpdates) {
    Read-AuditSection 'UpdateSearch' {
        $session = New-Object -ComObject Microsoft.Update.Session
        $searcher = $session.CreateUpdateSearcher()
        $result = $searcher.Search("Type='Software' and IsHidden=0 and IsInstalled=0")
        New-Object PSObject -Property @{
            Kind = 'SearchResult'
            Code = [int]$result.ResultCode
            Count = $result.Updates.Count
        }
        if ($result.ResultCode -ne 2) { throw 'Windows Update Agent returned an incomplete search.' }

        foreach ($entry in $result.Updates) {
            New-Object PSObject -Property @{
                Kind = 'OfferedUpdate'
                UpdateId = $entry.Identity.UpdateID
                Revision = $entry.Identity.RevisionNumber
                Articles = @($entry.KBArticleIDs | ForEach-Object { [string]$_ })
                Title = $entry.Title
            }
        }
    }
}
