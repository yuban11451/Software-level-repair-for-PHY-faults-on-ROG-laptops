# Remove stale IPv4 state from a disconnected NIC (development tool).
# A media-disconnected Realtek NIC can keep a Deprecated IPv4 address and a
# default route; Windows then keeps showing it as the primary connection.
# usage:
#   powershell -File tools/clean-net.ps1
#   powershell -File tools/clean-net.ps1 -WhatIf

param(
    [switch]$WhatIf
)

$ErrorActionPreference = 'Continue'
$dataDir = Join-Path $PSScriptRoot '..\data'
$logPath = Join-Path $dataDir 'net-clean.csv'

if (-not ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Write-Output 'ERROR: administrator required'
    exit 2
}

function Add-Log([string]$item, [string]$action, [string]$result) {
    if (-not (Test-Path $dataDir)) { New-Item -ItemType Directory -Path $dataDir -Force | Out-Null }
    $row = [pscustomobject]@{
        Timestamp = (Get-Date).ToString('s')
        Nic       = $nic.InterfaceDescription
        Item      = $item
        Action    = $action
        Result    = $result
    }
    $row | Export-Csv -Path $logPath -Append -NoTypeInformation -Encoding UTF8
}

$nic = Get-NetAdapter -Physical -ErrorAction SilentlyContinue |
    Where-Object { $_.InterfaceDescription -match 'Realtek|GbE|Ethernet' -and $_.InterfaceDescription -notmatch 'Virtual|Wi-Fi|Wireless|WLAN' } |
    Select-Object -First 1

if (-not $nic) { Write-Output 'ERROR: target NIC not found'; exit 2 }

Write-Output ("NIC  : {0} ({1})" -f $nic.InterfaceDescription, $nic.Status)
if ($nic.MediaConnectionState -ne 'Disconnected') {
    Write-Output 'media state is not Disconnected; nothing to clean'
    exit 0
}

$addrs = @(Get-NetIPAddress -InterfaceIndex $nic.ifIndex -AddressFamily IPv4 -ErrorAction SilentlyContinue |
    Where-Object { $_.AddressState -eq 'Deprecated' })
$routes = @(Get-NetRoute -InterfaceIndex $nic.ifIndex -AddressFamily IPv4 -DestinationPrefix '0.0.0.0/0' -ErrorAction SilentlyContinue)

if ($addrs.Count -eq 0 -and $routes.Count -eq 0) {
    Write-Output 'no stale IPv4 state found'
    exit 0
}

foreach ($a in $addrs) {
    Write-Output ("stale address: {0} ({1})" -f $a.IPAddress, $a.AddressState)
    if (-not $WhatIf) {
        try {
            Remove-NetIPAddress -InterfaceIndex $nic.ifIndex -IPAddress $a.IPAddress -Confirm:$false -ErrorAction Stop
            Add-Log $a.IPAddress 'removed-address' 'OK'
        } catch { Add-Log $a.IPAddress 'removed-address' ('ERROR ' + $_.Exception.Message) }
    }
}

foreach ($r in $routes) {
    Write-Output ("stale route: {0} -> {1}" -f $r.DestinationPrefix, $r.NextHop)
    if (-not $WhatIf) {
        try {
            Remove-NetRoute -InterfaceIndex $nic.ifIndex -DestinationPrefix '0.0.0.0/0' -Confirm:$false -ErrorAction Stop
            Add-Log '0.0.0.0/0' 'removed-route' 'OK'
        } catch { Add-Log '0.0.0.0/0' 'removed-route' ('ERROR ' + $_.Exception.Message) }
    }
}

if ($WhatIf) { Write-Output 'WHATIF: no changes made' }

Write-Output ('remaining IPv4 routes: ' + (@(Get-NetRoute -InterfaceIndex $nic.ifIndex -AddressFamily IPv4 -ErrorAction SilentlyContinue).Count))
