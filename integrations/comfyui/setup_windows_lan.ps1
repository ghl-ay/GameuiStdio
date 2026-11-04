[CmdletBinding()]
param(
    [string]$InterfaceAlias = "以太网 2",
    [string]$RemoteAddress = "192.168.100.0/24",
    [ValidateSet("Private", "Public")]
    [string]$Profile = "Private",
    [int]$Port = 8188,
    [switch]$SetPrivate,
    [switch]$Remove
)

$ErrorActionPreference = "Stop"
$RuleName = "ComfyUI LAN"

$principal = New-Object Security.Principal.WindowsPrincipal(
    [Security.Principal.WindowsIdentity]::GetCurrent()
)
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw "Please run this script in an Administrator PowerShell window."
}

if ($Remove) {
    $existing = Get-NetFirewallRule -DisplayName $RuleName -ErrorAction SilentlyContinue
    if ($existing) {
        Remove-NetFirewallRule -DisplayName $RuleName
        Write-Host "Removed firewall rule: $RuleName"
    } else {
        Write-Host "Firewall rule does not exist: $RuleName"
    }
    return
}

if ($SetPrivate) {
    Set-NetConnectionProfile -InterfaceAlias $InterfaceAlias -NetworkCategory Private
    Write-Host "Set network profile to Private: $InterfaceAlias"
}

$existing = Get-NetFirewallRule -DisplayName $RuleName -ErrorAction SilentlyContinue
if ($existing) {
    Remove-NetFirewallRule -DisplayName $RuleName
}

New-NetFirewallRule `
    -DisplayName $RuleName `
    -Direction Inbound `
    -Protocol TCP `
    -LocalPort $Port `
    -Action Allow `
    -Profile $Profile `
    -RemoteAddress $RemoteAddress | Out-Null

Write-Host "Created firewall rule: $RuleName"
Write-Host "Interface: $InterfaceAlias"
Write-Host "Profile: $Profile"
Write-Host "Remote subnet: $RemoteAddress"
Write-Host "Port: $Port"
Write-Host ""
Write-Host "Restart ComfyUI with: --listen 0.0.0.0 --port $Port"
Write-Host "Do not expose this port to the public internet."
