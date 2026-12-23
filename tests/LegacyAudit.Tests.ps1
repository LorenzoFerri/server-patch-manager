#requires -Version 5.1
# Run with Windows PowerShell from any working directory. No WMI, COM or registry access.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

function Assert-Audit([bool]$Passed, [string]$Message) {
    if (-not $Passed) { throw $Message }
}

# Static registry handles cannot be shadowed by PowerShell functions. Substitute
# only the handles and their type constraint, leaving the enumeration code intact.
$path = Join-Path $PSScriptRoot '..\tools\LegacyAudit.ps1'
$source = [IO.File]::ReadAllText($path)
$source = $source.Replace('[Microsoft.Win32.RegistryKey]$Hive', '[object]$Hive')
$source = $source.Replace('[Microsoft.Win32.Registry]::LocalMachine', '$machineHive')
$source = $source.Replace('[Microsoft.Win32.Registry]::CurrentUser', '$userHive')
Assert-Audit ($source -notmatch 'Microsoft\.Win32\.Registry') 'Unexpected registry access in LegacyAudit.'
$audit = [scriptblock]::Create($source)

function New-TestHive([string]$Label) {
    $hive = [pscustomobject]@{ Label = $Label }
    Add-Member -InputObject $hive -MemberType ScriptMethod -Name OpenSubKey -Value {
        param($path)
        if ($path -notin @('SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall',
            'SOFTWARE\Wow6432Node\Microsoft\Windows\CurrentVersion\Uninstall')) {
            throw "Unexpected uninstall path $path"
        }
        $entries = [pscustomobject]@{ Label = $this.Label }
        Add-Member -InputObject $entries -MemberType ScriptMethod -Name GetSubKeyNames -Value {
            @('visible', 'hidden')
        }
        Add-Member -InputObject $entries -MemberType ScriptMethod -Name OpenSubKey -Value {
            param($id)
            $entry = [pscustomobject]@{
                Values = @{ DisplayName = $this.Label; DisplayVersion = '1.2.3'; Publisher = 'Éditeur'
                    SystemComponent = [int]($id -eq 'hidden') }
            }
            Add-Member -InputObject $entry -MemberType ScriptMethod -Name GetValue -Value {
                param($name, $defaultValue = $null)
                if ($this.Values.ContainsKey($name)) { return $this.Values[$name] }
                return $defaultValue
            }
            Add-Member -InputObject $entry -MemberType ScriptMethod -Name Close -Value {}
            return $entry
        }
        Add-Member -InputObject $entries -MemberType ScriptMethod -Name Close -Value {}
        return $entries
    }
    return $hive
}

$machineHive = New-TestHive '装置管理'
$userHive = New-TestHive 'Utilità personale'

function Get-WmiObject([string]$Class, [string]$Filter) {
    switch ($Class) {
        'Win32_OperatingSystem' {
            $os = [pscustomobject]@{
                Caption = $sample.Caption; Version = $sample.Version; BuildNumber = $sample.Build
                ProductType = [uint32]$sample.ProductType; LastBootUpTime = '20250102030405.000000+000'
            }
            Add-Member -InputObject $os -MemberType ScriptMethod -Name ConvertToDateTime -Value {
                param($dmtf)
                if ($dmtf -ne '20250102030405.000000+000') { throw 'Unexpected WMI boot timestamp.' }
                return [datetime]::new(2025, 1, 2, 3, 4, 5, [DateTimeKind]::Utc)
            }
            return $os
        }
        'Win32_ComputerSystem' {
            return [pscustomobject]@{
                Manufacturer = 'Équipement'; Model = '測試'; NumberOfLogicalProcessors = 4
                TotalPhysicalMemory = [uint64]8GB; DomainRole = [uint16]$sample.Role
            }
        }
        'Win32_LogicalDisk' {
            if ($Filter -ne 'DriveType = 3') { throw "Unexpected disk filter $Filter" }
            return [pscustomobject]@{ DeviceID = 'D:'; Size = [uint64]160GB; FreeSpace = [uint64]48GB }
        }
        'Win32_Service' {
            if ($Filter -ne 'Started = TRUE') { throw "Unexpected service filter $Filter" }
            return [pscustomobject]@{ Name = 'wuauserv'; DisplayName = 'Servizio aggiornamenti' }
        }
        default { throw "Unexpected WMI class $Class" }
    }
}

function Test-Path([string]$LiteralPath) {
    switch ($LiteralPath) {
        'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending' { return $false }
        'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired' { return $true }
        default { throw "Unexpected registry query $LiteralPath" }
    }
}

function New-Object([string]$TypeName, [hashtable]$Property, [string]$ComObject) {
    if ($TypeName -eq 'PSObject') { return [pscustomobject]$Property }
    switch ($ComObject) {
        'Microsoft.Update.SystemInfo' { return [pscustomobject]@{ RebootRequired = $true } }
        'Microsoft.Update.Session' {
            $calls.Sessions++
            $session = [pscustomobject]@{}
            Add-Member -InputObject $session -MemberType ScriptMethod -Name CreateUpdateSearcher -Value {
                $searcher = [pscustomobject]@{}
                Add-Member -InputObject $searcher -MemberType ScriptMethod -Name Search -Value {
                    param($criteria)
                    if ($criteria -ne "Type='Software' and IsHidden=0 and IsInstalled=0") {
                        throw "Unexpected search criteria $criteria"
                    }
                    $update = [pscustomobject]@{
                        Title = 'Aggiornamento della sicurezza'
                        Identity = [pscustomobject]@{ UpdateID = '76b13ef8-470b-4f36-93ac-4c04355ede06'; RevisionNumber = 7 }
                        KBArticleIDs = @('1234567')
                    }
                    return [pscustomobject]@{ ResultCode = $calls.Code; Updates = @($update) }
                }
                return $searcher
            }
            return $session
        }
        default { throw "Unexpected object $TypeName $ComObject" }
    }
}

$samples = @(
    @{ Caption = 'Windows Server 2008 Édition Standard SP2'; Version = '6.0.6002'; Build = '6002'; ProductType = 3; Role = 2 }
    @{ Caption = 'Windows Server 2008 R2 Enterprise SP1'; Version = '6.1.7601'; Build = '7601'; ProductType = 2; Role = 4 }
    @{ Caption = 'Windows Server 2012 標準版'; Version = '6.2.9200'; Build = '9200'; ProductType = 3; Role = 3 }
    @{ Caption = 'Windows Server 2012 R2 Edizione Datacenter'; Version = '6.3.9600'; Build = '9600'; ProductType = 2; Role = 5 }
)

foreach ($sample in $samples) {
    $calls = @{ Sessions = 0; Code = 2 }
    $rows = @(& $audit)
    $failures = @($rows | Where-Object Kind -eq 'Error')
    if ($failures.Count) { throw "$($sample.Caption) $($failures[0].Section) $($failures[0].Message)" }
    $os = $rows | Where-Object Kind -eq 'OperatingSystem'
    $system = $rows | Where-Object Kind -eq 'Hardware'
    $drive = $rows | Where-Object Kind -eq 'Drive'
    $service = $rows | Where-Object Kind -eq 'RunningService'
    Assert-Audit ($os.Caption -ceq $sample.Caption -and $os.Version -eq $sample.Version -and
        $os.Build -eq $sample.Build -and $os.ProductType -eq $sample.ProductType -and
        $system.DomainRole -eq $sample.Role) "OS or role mismatch for $($sample.Caption)"
    Assert-Audit ($os.LastBootUtc -eq [datetime]::new(2025, 1, 2, 3, 4, 5, [DateTimeKind]::Utc)) 'Boot conversion'
    Assert-Audit ($drive.Device -eq 'D:' -and $drive.FreeBytes -eq 48GB -and $system.MemoryBytes -eq 8GB) 'Numeric capacities'
    Assert-Audit ($service.Name -ceq 'wuauserv') 'Expected the stable service name.'
    $apps = @($rows | Where-Object Kind -eq 'Application')
    $expectedScopes = @('MachineNative', 'CurrentUser')
    if ([IntPtr]::Size -eq 8) { $expectedScopes += 'Machine32' }
    Assert-Audit ($apps.Count -eq $expectedScopes.Count) 'System components should be hidden.'
    foreach ($scope in $expectedScopes) {
        $item = $apps | Where-Object Scope -eq $scope
        $name = if ($scope -eq 'CurrentUser') { 'Utilità personale' } else { '装置管理' }
        Assert-Audit ($item.Name -ceq $name -and $item.Key -eq 'visible' -and $item.Version -eq '1.2.3') "Application scope $scope"
    }
    $flags = $rows | Where-Object Kind -eq 'RestartIndicators'
    $agent = $rows | Where-Object Kind -eq 'UpdateAgentRestart'
    Assert-Audit ($flags.WindowsUpdate -and -not $flags.Servicing -and $agent.Required) 'Separate restart signals'
    Assert-Audit ($calls.Sessions -eq 0) 'An ordinary inventory must not initiate an update search.'

    $rows = @(& $audit -SearchUpdates)
    $offered = $rows | Where-Object Kind -eq 'OfferedUpdate'
    Assert-Audit ($calls.Sessions -eq 1 -and $offered.Title -ceq 'Aggiornamento della sicurezza' -and
        $offered.Revision -eq 7 -and $offered.Articles[0] -eq '1234567') 'Opt-in update search'
    $calls.Code = 3
    $rows = @(& $audit -SearchUpdates)
    $failures = @($rows | Where-Object Kind -eq 'Error')
    Assert-Audit ($failures.Count -eq 1 -and $failures[0].Section -eq 'UpdateSearch' -and
        @($rows | Where-Object Kind -eq 'OfferedUpdate').Count -eq 0) 'Incomplete update search cannot report offers.'
    Write-Host "PASS LegacyAudit $($sample.Caption)"
}
