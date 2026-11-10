[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$InterfaceAlias,
    [Parameter(Mandatory = $true)][string]$RemoteAddress,
    [Parameter(Mandatory = $true)][string]$LocalAddress,
    [Parameter(Mandatory = $true)][string]$Ports,
    [int]$ComfyPort = 8188,
    [string]$HostProgram = "",
    [string]$ComfyProgram = "",
    [string]$LogPath,
    [switch]$Remove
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

    if ($Remove) {
        Get-NetFirewallRule -Group "Game UI Studio" -ErrorAction SilentlyContinue |
            Remove-NetFirewallRule -ErrorAction SilentlyContinue
        Get-NetFirewallRule -DisplayName "Game UI Studio *" -ErrorAction SilentlyContinue |
            Remove-NetFirewallRule -ErrorAction SilentlyContinue
        Write-Host "Game UI Studio LAN firewall rules removed."
        if ($transcriptStarted) { Stop-Transcript | Out-Null }
        exit 0
    }

    $desiredNames = @()
    $newRules = @()
    $backups = @()
    $committedRules = @()
    try {
        Get-NetFirewallRule -DisplayName "Game UI Studio * (new*)" -ErrorAction SilentlyContinue |
            Remove-NetFirewallRule -ErrorAction SilentlyContinue

        foreach ($port in $portNumbers) {
            $ruleName = "Game UI Studio $port"
            $stableName = "GameUIStudio_$port"
            $newName = "GameUIStudio_${port}_new_$PID"
            $program = ""
            if ($port -eq $ComfyPort -and $ComfyProgram) { $program = $ComfyProgram }
            elseif ($port -ne $ComfyPort -and $HostProgram) { $program = $HostProgram }
            if (-not $program -or -not (Test-Path -LiteralPath $program)) {
                throw "Cannot determine the executable for port $port; refusing to create a port-wide firewall rule."
            }

            $ruleArguments = @{
                Name = $newName
                DisplayName = "$ruleName (new $PID)"
                Group = "Game UI Studio"
                Direction = "Inbound"
                Protocol = "TCP"
                LocalPort = $port
                Action = "Allow"
                Profile = "Any"
                RemoteAddress = $RemoteAddress
                LocalAddress = $LocalAddress
                InterfaceAlias = $InterfaceAlias
                Program = $program
                ErrorAction = "Stop"
            }
            New-NetFirewallRule @ruleArguments | Out-Null
            $newRules += [pscustomobject]@{ Name = $newName; StableName = $stableName; DisplayName = $ruleName }
            $desiredNames += $stableName
        }

        $backupIndex = 0
        foreach ($newRule in $newRules) {
            $oldRules = @(
                Get-NetFirewallRule -Name $newRule.StableName -ErrorAction SilentlyContinue
                Get-NetFirewallRule -DisplayName $newRule.DisplayName -ErrorAction SilentlyContinue |
                    Where-Object { $_.Name -notlike "*_new_$PID" -and $_.Name -notlike "*_backup_*" }
            ) | Sort-Object -Property Name -Unique
            foreach ($oldRule in $oldRules) {
                $backupName = "GameUIStudio_backup_${backupIndex}_$PID"
                $backupIndex++
                Rename-NetFirewallRule -Name $oldRule.Name -NewName $backupName -ErrorAction Stop
                $backups += [pscustomobject]@{ OriginalName = $oldRule.Name; BackupName = $backupName }
            }
        }

        foreach ($newRule in $newRules) {
            Rename-NetFirewallRule -Name $newRule.Name -NewName $newRule.StableName -ErrorAction Stop
            $committedRules += $newRule.StableName
            Set-NetFirewallRule -Name $newRule.StableName -NewDisplayName $newRule.DisplayName -ErrorAction Stop
            Write-Host "Allowed TCP $($newRule.DisplayName.Replace('Game UI Studio ', '')) from $RemoteAddress on $InterfaceAlias"
        }

        Get-NetFirewallRule -DisplayName "Game UI Studio *" -ErrorAction SilentlyContinue |
            Where-Object { $desiredNames -notcontains $_.Name -and $_.Name -notlike "*_backup_*" } |
            Remove-NetFirewallRule -ErrorAction SilentlyContinue
        Get-NetFirewallRule -Group "Game UI Studio" -ErrorAction SilentlyContinue |
            Where-Object { $desiredNames -notcontains $_.Name -and $_.Name -notlike "*_backup_*" } |
            Remove-NetFirewallRule -ErrorAction SilentlyContinue

        foreach ($backup in $backups) {
            Get-NetFirewallRule -Name $backup.BackupName -ErrorAction SilentlyContinue |
                Remove-NetFirewallRule -ErrorAction SilentlyContinue
        }

        Write-Host "Game UI Studio LAN firewall rules are ready."
        if ($transcriptStarted) { Stop-Transcript | Out-Null }
        exit 0
    }
    catch {
        foreach ($name in @($newRules | ForEach-Object { $_.Name }) + @($committedRules)) {
            Get-NetFirewallRule -Name $name -ErrorAction SilentlyContinue |
                Remove-NetFirewallRule -ErrorAction SilentlyContinue
        }
        foreach ($backup in $backups) {
            if (Get-NetFirewallRule -Name $backup.BackupName -ErrorAction SilentlyContinue) {
                Rename-NetFirewallRule -Name $backup.BackupName -NewName $backup.OriginalName -ErrorAction SilentlyContinue
            }
        }
        throw
    }
}
catch {
    Write-Error $_.Exception.Message
    if ($transcriptStarted) { Stop-Transcript | Out-Null }
    exit 1
}
