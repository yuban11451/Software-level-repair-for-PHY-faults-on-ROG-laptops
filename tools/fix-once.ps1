# Fault-state fix ladder (development tool, run manually while the link is dead).
# L1 pnputil /restart-device  -> L2 speed/duplex renegotiation -> L3 NDIS disable/enable
# Logs to data/fix-log.csv; restores *SpeedDuplex=Auto in finally.
# usage:
#   powershell -File tools/fix-once.ps1            # run ladder (refuses if link is up)
#   powershell -File tools/fix-once.ps1 -WhatIf    # print plan + snapshot only
#   powershell -File tools/fix-once.ps1 -Force     # run even if link is up

param(
    [switch]$Force,
    [switch]$WhatIf,
    [int]$LinkWaitSeconds = 10
)

$ErrorActionPreference = 'Continue'
$dataDir = Join-Path $PSScriptRoot '..\data'
$logPath = Join-Path $dataDir 'fix-log.csv'

if (-not ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Write-Output 'ERROR: administrator required'
    exit 2
}

function Get-TargetNic {
    Get-NetAdapter -ErrorAction SilentlyContinue | Where-Object {
        $_.InterfaceDescription -match 'Realtek|GbE|Ethernet' -and $_.InterfaceDescription -notmatch 'Virtual|Wi-Fi|Wireless|WLAN|WAN'
    } | Select-Object -First 1
}

function Get-Snap {
    $n = Get-TargetNic
    if (-not $n) { return 'NO_ADAPTER|' }
    $link = if ($n.LinkSpeed) { $n.LinkSpeed } else { '' }
    return ('{0}|{1}|{2}' -f $link, $n.MediaConnectionState, $n.Status)
}

function Test-LinkUp {
    $n = Get-TargetNic
    if (-not $n) { return $false }
    return ($n.Status -eq 'Up' -and $n.LinkSpeed -and $n.LinkSpeed -notmatch '^0')
}

function Wait-Link([int]$seconds) {
    for ($i = 0; $i -lt $seconds; $i++) {
        Start-Sleep -Seconds 1
        if (Test-LinkUp) { return $true }
    }
    return $false
}

function Write-Log([string]$step, [string]$before, [string]$after, [string]$result, [string]$note) {
    if (-not (Test-Path $dataDir)) { New-Item -ItemType Directory -Path $dataDir -Force | Out-Null }
    $row = [pscustomobject]@{
        Timestamp = (Get-Date).ToString('s')
        Step      = $step
        Before    = $before
        After     = $after
        Result    = $result
        Note      = $note
    }
    $row | Export-Csv -Path $logPath -Append -NoTypeInformation -Encoding UTF8
}

function Set-Duplex([int]$value) {
    $n = Get-TargetNic
    Set-NetAdapterAdvancedProperty -Name $n.Name -RegistryKeyword '*SpeedDuplex' -RegistryValue $value -ErrorAction Stop
}

$nic = Get-TargetNic
if (-not $nic) { Write-Output 'ERROR: target NIC not found'; exit 2 }

$before = Get-Snap
$duplex = Get-NetAdapterAdvancedProperty -Name $nic.Name -RegistryKeyword '*SpeedDuplex' -ErrorAction SilentlyContinue
$duplexValue = if ($duplex) { ($duplex.RegistryValue | Select-Object -First 1) } else { $null }

Write-Output ("NIC       : {0}" -f $nic.InterfaceDescription)
Write-Output ("Instance  : {0}" -f $nic.PnPDeviceID)
Write-Output ("Link      : {0}" -f $before)
Write-Output ("SpeedDuplex={0}" -f $duplexValue)

if ($duplexValue -ne $null -and [int]$duplexValue -ne 0) {
    Write-Output ("WARN: *SpeedDuplex={0} (previous run left it); restoring Auto" -f $duplexValue)
    try {
        Set-Duplex 0
        Write-Log 'RESTORE-AUTO' '' '' 'INFO' ("was " + $duplexValue)
        Write-Output 'restored: Auto'
    } catch {
        Write-Output ('ERROR: restore failed - ' + $_.Exception.Message)
    }
}

if ($WhatIf) {
    Write-Output 'PLAN: L2 100Mbps Full -> Auto -> wait; L3 disable/enable -> wait; L1 pnputil /restart-device -> wait'
    exit 0
}

if (Test-LinkUp -and -not $Force) {
    Write-Output 'Link is UP; nothing to do. Use -Force to run the ladder anyway.'
    exit 0
}

if (-not (Test-Path $dataDir)) { New-Item -ItemType Directory -Path $dataDir -Force | Out-Null }

$stepResults = @()
$success = $false
$changedDuplex = $false

try {
    # L2: force 100Mbps Full, then back to Auto (PHY renegotiation)
    $s0 = Get-Snap
    Set-Duplex 4
    Start-Sleep -Seconds 3
    Set-Duplex 0
    $changedDuplex = $true
    $ok = Wait-Link 6
    $s1 = Get-Snap
    Write-Log 'L2-renegotiate' $s0 $s1 $(if ($ok) { 'SUCCESS' } else { 'FAIL' }) '100Mbps Full -> Auto'
    Write-Output ('L2 renegotiate    : {0} -> {1} : {2}' -f $s0, $s1, $(if ($ok) { 'SUCCESS' } else { 'FAIL' }))
    if ($ok) { $success = $true; throw 'DONE' }

    # L3: NDIS disable/enable
    $s0 = Get-Snap
    Disable-NetAdapter -Name $nic.Name -Confirm:$false -ErrorAction Stop
    Start-Sleep -Seconds 2
    Enable-NetAdapter -Name $nic.Name -Confirm:$false -ErrorAction Stop
    $ok = Wait-Link 5
    $s1 = Get-Snap
    Write-Log 'L3-ndis-reset' $s0 $s1 $(if ($ok) { 'SUCCESS' } else { 'FAIL' }) 'disable/enable'
    Write-Output ('L3 ndis reset     : {0} -> {1} : {2}' -f $s0, $s1, $(if ($ok) { 'SUCCESS' } else { 'FAIL' }))
    if ($ok) { $success = $true; throw 'DONE' }

    # L1: PNP re-enumeration (last resort)
    $s0 = Get-Snap
    $out = & pnputil.exe /restart-device $nic.PnPDeviceID 2>&1 | Out-String
    $ok = Wait-Link $LinkWaitSeconds
    $s1 = Get-Snap
    Write-Log 'L1-restart-device' $s0 $s1 $(if ($ok) { 'SUCCESS' } else { 'FAIL' }) ($out.Trim() -replace '\s+', ' ')
    Write-Output ('L1 restart-device : {0} -> {1} : {2}' -f $s0, $s1, $(if ($ok) { 'SUCCESS' } else { 'FAIL' }))
    if ($ok) { $success = $true }
}
catch {
    if ($_.Exception.Message -ne 'DONE') {
        Write-Output ('ERROR: ' + $_.Exception.Message)
        Write-Log 'EXCEPTION' $before (Get-Snap) 'ERROR' $_.Exception.Message
    }
}
finally {
    # Always restore Auto if we touched the property
    if ($changedDuplex) {
        try { Set-Duplex 0 } catch { Write-Output ('WARN: failed to restore *SpeedDuplex=Auto: ' + $_.Exception.Message) }
    }
    $final = Get-Snap
    Write-Output ('FINAL     : {0}  ({1})' -f $final, $(if ($success) { 'link up' } else { 'still down - replug cable or full power cycle (EC reset)' }))
}

$svc = Get-Service WlanSvc -ErrorAction SilentlyContinue
if ($svc -and $svc.Status -ne 'Running') {
    try {
        Start-Service WlanSvc -ErrorAction Stop
        Write-Output 'WlanSvc   : started'
        Write-Log 'WIFI' '' '' 'INFO' 'WlanSvc started'
    } catch {
        Write-Output ('WlanSvc   : start failed - ' + $_.Exception.Message)
        Write-Log 'WIFI' '' '' 'ERROR' $_.Exception.Message
    }
}

if ($success) { exit 0 } else { exit 1 }
