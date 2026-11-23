param(
    [Parameter(Mandatory = $true)][string]$InstallDir,
    [Parameter(Mandatory = $true)][string]$ModelDir,
    [string]$DataDir = ""
)

$ErrorActionPreference = "Stop"
if (-not [string]::IsNullOrWhiteSpace($env:GAMEUI_MODEL_DIR)) {
    $ModelDir = $env:GAMEUI_MODEL_DIR
}
if (-not [string]::IsNullOrWhiteSpace($env:GAMEUI_DATA_DIR)) {
    $DataDir = $env:GAMEUI_DATA_DIR
}
$installRoot = [System.IO.Path]::GetFullPath($InstallDir)
$runtimeRoot = Join-Path $installRoot "runtime\ComfyUI"
$comfyRoot = Join-Path $runtimeRoot "ComfyUI"
$standaloneRoot = Join-Path $runtimeRoot "standalone-env"
$pythonExe = Join-Path $comfyRoot ".venv\Scripts\python.exe"
$mainScript = Join-Path $comfyRoot "main.py"
if ([string]::IsNullOrWhiteSpace($DataDir)) {
    $dataRoot = Join-Path $env:LOCALAPPDATA "GameUIStudio"
} else {
    $dataRoot = [System.IO.Path]::GetFullPath($DataDir)
}
$logPath = Join-Path $installRoot "installer\post_install.log"

New-Item -ItemType Directory -Force -Path (Split-Path $logPath) | Out-Null
Start-Transcript -Path $logPath -Force | Out-Null

function Set-ObjectProperty {
    param($Object, [string]$Name, $Value)
    $Object | Add-Member -NotePropertyName $Name -NotePropertyValue $Value -Force
}

try {
    if (-not (Test-Path -LiteralPath $pythonExe)) {
        throw "ComfyUI Python runtime not found: $pythonExe"
    }
    if (-not (Test-Path -LiteralPath $mainScript)) {
        throw "ComfyUI main.py not found: $mainScript"
    }

    $modelsRoot = [System.IO.Path]::GetFullPath($ModelDir)
    New-Item -ItemType Directory -Force -Path $modelsRoot | Out-Null
    foreach ($name in @("diffusion_models", "text_encoders", "vae", "loras", "BiRefNet", "background_removal", "checkpoints")) {
        New-Item -ItemType Directory -Force -Path (Join-Path $modelsRoot $name) | Out-Null
    }

    $modelLink = Join-Path $comfyRoot "models"
    if (-not (Test-Path -LiteralPath $modelLink)) {
        New-Item -ItemType Junction -Path $modelLink -Target $modelsRoot | Out-Null
    } else {
        $item = Get-Item -LiteralPath $modelLink -Force
        if ($item.LinkType -ne "Junction" -and $item.PSIsContainer) {
            $children = @(Get-ChildItem -LiteralPath $modelLink -Force -ErrorAction SilentlyContinue)
            if ($children.Count -eq 0) {
                [System.IO.Directory]::Delete($modelLink, $false)
                New-Item -ItemType Junction -Path $modelLink -Target $modelsRoot | Out-Null
            } else {
                Write-Warning "ComfyUI models directory contains files; leaving it unchanged: $modelLink"
            }
        }
    }

    $venvCfg = Join-Path $comfyRoot ".venv\pyvenv.cfg"
    if (Test-Path -LiteralPath $venvCfg) {
        $lines = Get-Content -LiteralPath $venvCfg
        $updated = foreach ($line in $lines) {
            if ($line -match "^\s*home\s*=") { "home = $standaloneRoot" } else { $line }
        }
        Set-Content -LiteralPath $venvCfg -Value $updated -Encoding UTF8
    }

    New-Item -ItemType Directory -Force -Path $dataRoot | Out-Null
    New-Item -ItemType Directory -Force -Path (Join-Path $dataRoot "logs") | Out-Null
    New-Item -ItemType Directory -Force -Path (Join-Path $dataRoot "workbench") | Out-Null

    $workflowSource = Join-Path $installRoot "Workflows"
    $workflowTarget = Join-Path $comfyRoot "user\default\workflows"
    if (Test-Path -LiteralPath $workflowSource) {
        New-Item -ItemType Directory -Force -Path $workflowTarget | Out-Null
        Get-ChildItem -LiteralPath $workflowSource -File -Filter "*.json" | ForEach-Object {
            Copy-Item -LiteralPath $_.FullName -Destination (Join-Path $workflowTarget $_.Name) -Force
        }
    }

    $configPath = Join-Path $dataRoot "config.json"
    if (Test-Path -LiteralPath $configPath) {
        $config = Get-Content -LiteralPath $configPath -Raw | ConvertFrom-Json
    } else {
        $config = [pscustomobject]@{}
    }

    Set-ObjectProperty $config "SchemaVersion" 2
    Set-ObjectProperty $config "ComfyUiRoot" $runtimeRoot
    Set-ObjectProperty $config "PythonExecutable" $pythonExe
    Set-ObjectProperty $config "MainScript" $mainScript
    Set-ObjectProperty $config "ComfyUiPort" 8188
    Set-ObjectProperty $config "ListenMode" "Local"
    Set-ObjectProperty $config "LanAddress" ""
    Set-ObjectProperty $config "LanSubnet" ""
    Set-ObjectProperty $config "LanInterfaceAlias" ""
    Set-ObjectProperty $config "AutoSelectLanInterface" $true
    Set-ObjectProperty $config "ExtraArguments" ""
    Set-ObjectProperty $config "DistributionPort" 8190
    Set-ObjectProperty $config "ClientDistDirectory" (Join-Path $installRoot "client-dist")
    Set-ObjectProperty $config "OutputDirectory" (Join-Path $dataRoot "workbench")
    if (-not $config.PSObject.Properties["ThemePreference"]) {
        Set-ObjectProperty $config "ThemePreference" "System"
    }
    if (-not $config.PSObject.Properties["CloudLlm"]) {
        Set-ObjectProperty $config "CloudLlm" ([pscustomobject]@{
            Enabled = $false
            BaseUrl = ""
            Model = ""
            VisionModel = ""
            ApiKeyProtected = ""
            SessionId = ""
            TextVerified = $false
            VisionVerified = $false
            LastTestedAt = $null
            LastError = $null
        })
    }

    $config | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $configPath -Encoding UTF8

    Set-Content -LiteralPath (Join-Path $installRoot "installer\model-path.txt") -Value $modelsRoot -Encoding UTF8
    Write-Host "Configured ComfyUI root: $runtimeRoot"
    Write-Host "Model directory: $modelsRoot"
}
finally {
    Stop-Transcript | Out-Null
}
