[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$InterfaceAlias,
    [Parameter(Mandatory = $true)][string]$RemoteAddress,
    [Parameter(Mandatory = $true)][string]$Ports,
    [string]$LogPath,
    [switch]$SetPrivate
)

$ErrorActionPreference = "Stop"
$transcriptStarted = $false
if ($LogPath) {
    $logDirectory = Split-Path -Parent $LogPath
    if ($logDirectory) { New-Item -ItemType Directory -Force -Path $logDirectory | Out-Null }
    Start-Transcript -Path $LogPath -Force | Out-Null
    $transcriptStarted = $true
}

try {
    $principal = New-Object Security.Principal.WindowsPrincipal(
        [Security.Principal.WindowsIdentity]::GetCurrent()
    )
    if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
        throw "Game UI Studio firewall setup requires Administrator."
    }

    $portNumbers = @($Ports.Split(',') | ForEach-Object {
        $value = 0
        if (-not [int]::TryParse($_.Trim(), [ref]$value) -or $value -lt 1 -or $value -gt 65535) {
            throw "Invalid firewall port: $_"
        }
        $value
    })
    if ($portNumbers.Count -eq 0) { throw "No firewall ports were provided." }

    if ($SetPrivate) {
        try {
            Set-NetConnectionProfile -InterfaceAlias $InterfaceAlias -NetworkCategory Private -ErrorAction Stop
            Write-Host "Network profile set to Private: $InterfaceAlias"
        }
        catch {
            # 直连/未识别网络经常无法改成“专用”；不要因此中断，后面用 Private+Public 规则兜底。
            Write-Warning "无法将 $InterfaceAlias 设为专用网络：$($_.Exception.Message)"
        }
    }

    foreach ($port in $portNumbers) {
        $ruleName = "Game UI Studio $port"
        $existing = Get-NetFirewallRule -DisplayName $ruleName -ErrorAction SilentlyContinue
        if ($existing) {
            Remove-NetFirewallRule -DisplayName $ruleName -ErrorAction Stop
        }
        New-NetFirewallRule `
            -DisplayName $ruleName `
            -Direction Inbound `
            -Protocol TCP `
            -LocalPort $port `
            -Action Allow `
            -Profile Any `
            -RemoteAddress $RemoteAddress `
            -ErrorAction Stop | Out-Null
        Write-Host "Allowed TCP $port from $RemoteAddress on $InterfaceAlias (Private/Public/Domain)"
    }

    Write-Host "Game UI Studio LAN firewall rules are ready."
    if ($transcriptStarted) { Stop-Transcript | Out-Null }
    exit 0
}
catch {
    Write-Error $_.Exception.Message
    if ($transcriptStarted) { Stop-Transcript | Out-Null }
    exit 1
}
