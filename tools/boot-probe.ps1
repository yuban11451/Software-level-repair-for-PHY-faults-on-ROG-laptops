#!/usr/bin/env powershell
# Boot-time probe for the ROG LAN fault (development tool, not part of the release).
# Records one row per invocation into data/boot-probe.csv.
# Usage:
#   powershell -File tools/boot-probe.ps1 -Note "shutdown->on"
#   powershell -File tools/boot-probe.ps1 -Report
#   powershell -File tools/boot-probe.ps1 -Install     # SYSTEM task: AtStartup + AtLogOn, +20s
#   powershell -File tools/boot-probe.ps1 -Uninstall

param(
    [string]$Note = 'manual',
    [switch]$Report,
    [switch]$Install,
    [switch]$Uninstall,
    [switch]$IncludeMac,
    [string]$DataDir,
    [int]$Delay = 0
)

$ErrorActionPreference = 'Continue'
if ($Delay -gt 0) { Start-Sleep -Seconds $Delay }
$TaskName = 'RogLanFixProbe'

if (-not $DataDir) {
    if ($PSScriptRoot) { $DataDir = Join-Path $PSScriptRoot '..\data' } else { $DataDir = '.\data' }
}
$CsvPath = Join-Path $DataDir 'boot-probe.csv'

function Get-KernelBootInfo {
    $script:kernelBootTime = $null
    try {
        $e = Get-WinEvent -FilterHashtable @{ LogName = 'System'; ProviderName = 'Microsoft-Windows-Kernel-Boot'; Id = 27 } -MaxEvents 1 -ErrorAction Stop
        [xml]$x = $e.ToXml()
        $v = $x.Event.EventData.Data | Where-Object { $_.Name -eq 'BootType' }
        $script:kernelBootTime = $e.TimeCreated
        if ($v) { return ('{0}@{1}' -f $v.'#text', $e.TimeCreated.ToString('s')) }
        return 'unknown'
    } catch { return 'unavailable' }
}

function Get-LastShutdownLabel ($bootTime) {
    try {
        $e = Get-WinEvent -FilterHashtable @{ LogName = 'System'; ProviderName = 'User32'; Id = 1074 } -MaxEvents 1 -ErrorAction Stop
        if ($e.TimeCreated -gt $bootTime) { return 'unknown' }
        $kind = 'other'
        if ($e.Message -match '\u91CD\u65B0\u542F\u52A8|restart') { $kind = 'restart' }
        elseif ($e.Message -match '\u5173\u673A|\u5173\u95ED\u7535\u6E90|shut ?down|power off') { $kind = 'shutdown' }
        return ('{0}@{1}' -f $kind, $e.TimeCreated.ToString('s'))
    } catch { return 'none' }
}

function Get-TargetNics {
    Get-NetAdapter -ErrorAction SilentlyContinue | Where-Object {
        $_.InterfaceDescription -match 'Realtek|GbE|Ethernet' -and $_.InterfaceDescription -notmatch 'Virtual|WAN'
    }
}

function S ($v) {
    if ($null -eq $v) { return '' }
    return [string]$v
}

function Get-WifiRadio {
    $svc = Get-Service WlanSvc -ErrorAction SilentlyContinue
    if (-not $svc -or $svc.Status -ne 'Running') { return 'service-stopped' }
    $out = @(cmd /c 'chcp 65001 >nul & netsh wlan show interfaces' 2>$null)
    $hw = $out | Select-String -Pattern 'Hardware (On|Off)' | Select-Object -First 1
    $sw = $out | Select-String -Pattern 'Software (On|Off)' | Select-Object -First 1
    $h = ''
    $s = ''
    if ($hw) { $h = $hw.Matches[0].Value }
    if ($sw) { $s = $sw.Matches[0].Value }
    if ($h -or $s) { return ('{0}/{1}' -f $h, $s) }
    return 'unknown'
}

if ($Uninstall) {
    if (Get-ScheduledTask -TaskName $TaskName -ErrorAction SilentlyContinue) {
        Unregister-ScheduledTask -TaskName $TaskName -Confirm:$false
        Write-Output "removed scheduled task: $TaskName"
    } else {
        Write-Output "scheduled task not present: $TaskName"
    }
    return
}

if ($Install) {
    $scriptPath = Join-Path $PSScriptRoot 'boot-probe.ps1'
    if (Get-ScheduledTask -TaskName $TaskName -ErrorAction SilentlyContinue) {
        Unregister-ScheduledTask -TaskName $TaskName -Confirm:$false
    }
    $action = New-ScheduledTaskAction -Execute 'powershell.exe' `
        -Argument ('-NoProfile -ExecutionPolicy Bypass -File "{0}" -Note auto' -f $scriptPath)
    $t1 = New-ScheduledTaskTrigger -AtStartup
    $t1.Delay = 'PT20S'
    $t2 = New-ScheduledTaskTrigger -AtLogOn
    $t2.Delay = 'PT20S'
    $principal = New-ScheduledTaskPrincipal -UserId 'SYSTEM' -LogonType ServiceAccount -RunLevel Highest
    $settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -StartWhenAvailable
    Register-ScheduledTask -TaskName $TaskName -Action $action -Trigger @($t1, $t2) `
        -Principal $principal -Settings $settings -Description 'ROG LAN fault boot probe (dev only)' | Out-Null
    Write-Output "registered scheduled task: $TaskName (AtStartup + AtLogOn, +20s, SYSTEM)"
    Write-Output 'next: reboot, then run this script with -Report'
    return
}

if ($Report) {
    if (-not (Test-Path $CsvPath)) {
        Write-Output ("no data yet: {0}" -f [System.IO.Path]::GetFullPath($CsvPath))
        return
    }
    $rows = @(Import-Csv -Path $CsvPath)
    Write-Output ("rows: {0}   file: {1}" -f $rows.Count, (Resolve-Path $CsvPath))
    Write-Output ''
    $rows | Select-Object -Last 20 |
        Format-Table Timestamp, Note, LastShutdown, BootType, LinkSpeed, MediaState, Status, Wifi, WifiSvc, WifiSvcStart, WifiRadio, Verdict -AutoSize |
        Out-String -Width 240
    Write-Output '--- grouped by last shutdown ---'
    $rows | Group-Object LastShutdown | ForEach-Object {
        $suspect = @($_.Group | Where-Object { $_.Verdict -ne 'LINK_OK' }).Count
        '{0,-30} runs={1,-3} suspect={2,-3}' -f $_.Name, $_.Count, $suspect
    }
    Write-Output '--- grouped by note ---'
    $rows | Group-Object Note | ForEach-Object {
        $suspect = @($_.Group | Where-Object { $_.Verdict -ne 'LINK_OK' }).Count
        $types = ($_.Group | Select-Object -ExpandProperty BootType -Unique) -join ','
        '{0,-24} runs={1,-3} suspect={2,-3} boottypes={3}' -f $_.Name, $_.Count, $suspect, $types
    }
    return
}

if (-not (Test-Path $DataDir)) { New-Item -ItemType Directory -Path $DataDir -Force | Out-Null }

$os = Get-CimInstance Win32_OperatingSystem
$cs = Get-CimInstance Win32_ComputerSystem
$bios = Get-CimInstance Win32_BIOS
$hiberboot = (Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager\Power' -Name HiberbootEnabled -ErrorAction SilentlyContinue).HiberbootEnabled
$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
$wifi = Get-NetAdapter -ErrorAction SilentlyContinue | Where-Object { $_.InterfaceDescription -match 'Wi-Fi|Wireless|WLAN' } | Select-Object -First 1
$wifiStatus = 'none'
$wifiLink = ''
if ($wifi) { $wifiStatus = S $wifi.Status; $wifiLink = S $wifi.LinkSpeed }
$wifiSvc = 'missing'
$wifiSvcStart = 'missing'
$svc = Get-Service WlanSvc -ErrorAction SilentlyContinue
if ($svc) { $wifiSvc = [string]$svc.Status; $wifiSvcStart = [string]$svc.StartType }
$wifiRadio = Get-WifiRadio
$bootType = Get-KernelBootInfo
$bootTime = $os.LastBootUpTime
if ($script:kernelBootTime) { $bootTime = $script:kernelBootTime }
$lastShutdown = Get-LastShutdownLabel $bootTime
$uptime = [int](((Get-Date) - $bootTime).TotalMinutes)
$stamp = (Get-Date).ToString('s')
$bootStamp = $bootTime.ToString('s')

if ($Note -eq 'auto' -and (Test-Path $CsvPath)) {
    $last = @(Import-Csv -Path $CsvPath) | Select-Object -Last 1
    if ($last -and $last.BootTime -eq $bootStamp) {
        Write-Output "already recorded for this boot: $bootStamp"
        return
    }
}

$nics = @(Get-TargetNics)
if ($nics.Count -eq 0) {
    $row = [pscustomobject]@{
        Timestamp = $stamp; Note = $Note; Model = $cs.Model; Bios = $bios.SMBIOSBIOSVersion
        OsBuild = $os.BuildNumber; BootType = $bootType; LastShutdown = $lastShutdown; BootTime = $bootStamp; UptimeMin = $uptime
        Hiberboot = $hiberboot; Admin = $isAdmin; Nic = ''; NicId = ''; Driver = ''
        LinkSpeed = ''; MediaState = ''; Status = ''; AdminStatus = ''; SpeedDuplex = ''
        Wifi = $wifiStatus; WifiLink = ''; WifiSvc = $wifiSvc; WifiSvcStart = $wifiSvcStart; WifiRadio = $wifiRadio; Mac = ''; Verdict = 'NO_ADAPTER'
    }
    $row | Export-Csv -Path $CsvPath -Append -NoTypeInformation -Encoding UTF8
    Write-Output 'no target NIC found; recorded NO_ADAPTER'
    return
}

foreach ($nic in $nics) {
    $adv = Get-NetAdapterAdvancedProperty -Name $nic.Name -ErrorAction SilentlyContinue |
        Where-Object { $_.RegistryKeyword -in @('*SpeedDuplex', 'SpeedDuplex') } | Select-Object -First 1
    $speedDuplex = ''
    if ($adv) { $speedDuplex = S $adv.DisplayValue }

    $verdict = 'SUSPECT'
    if ($nic.Status -eq 'Up' -and $nic.LinkSpeed -notmatch '^0') { $verdict = 'LINK_OK' }

    $mac = ''
    if ($IncludeMac) { $mac = S $nic.MacAddress }

    $row = [pscustomobject]@{
        Timestamp   = $stamp
        Note        = $Note
        Model       = $cs.Model
        Bios        = $bios.SMBIOSBIOSVersion
        OsBuild     = $os.BuildNumber
        BootType    = $bootType
        LastShutdown = $lastShutdown
        BootTime    = $bootStamp
        UptimeMin   = $uptime
        Hiberboot   = $hiberboot
        Admin       = $isAdmin
        Nic         = $nic.InterfaceDescription
        NicId       = $nic.PnPDeviceID
        Driver      = $nic.DriverVersion
        LinkSpeed   = S $nic.LinkSpeed
        MediaState  = S $nic.MediaConnectionState
        Status      = S $nic.Status
        AdminStatus = S $nic.AdminStatus
        SpeedDuplex = $speedDuplex
        Wifi        = $wifiStatus
        WifiLink    = $wifiLink
        WifiSvc     = $wifiSvc
        WifiSvcStart = $wifiSvcStart
        WifiRadio   = $wifiRadio
        Mac         = $mac
        Verdict     = $verdict
    }
    $row | Export-Csv -Path $CsvPath -Append -NoTypeInformation -Encoding UTF8
    Write-Output ('recorded: {0} | {1} | {2} | {3} | wifi={4} | {5}' -f $Note, (S $nic.LinkSpeed), (S $nic.MediaConnectionState), (S $nic.Status), $wifiStatus, $verdict)
}
