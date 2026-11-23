param(
    [string]$ModelsRoot = $env:GAMEUI_COMFYUI_MODELS_ROOT,
    [string]$OutputDir = "",
    [string]$Version = "1.0.0",
    [string]$VolumeSize = "4g"
)

$ErrorActionPreference = "Stop"
$Studio = Split-Path -Parent $PSScriptRoot
$Repo = Split-Path -Parent $Studio
if ([string]::IsNullOrWhiteSpace($ModelsRoot)) {
    throw "ModelsRoot is required. Pass -ModelsRoot or set GAMEUI_COMFYUI_MODELS_ROOT."
}
if (-not $OutputDir) { $OutputDir = Join-Path $Studio "dist\models" }

$toolDir = Join-Path $Studio "dist\tools"
$standalone7z = Join-Path $toolDir "7zr.exe"
$sevenZipCandidates = @(
    "C:\Program Files\7-Zip\7z.exe",
    "C:\Program Files (x86)\7-Zip\7z.exe",
    $standalone7z
)
$sevenZip = $sevenZipCandidates | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
if (-not $sevenZip) {
    New-Item -ItemType Directory -Force -Path $toolDir | Out-Null
    Invoke-WebRequest -Uri "https://www.7-zip.org/a/7zr.exe" -OutFile $standalone7z -UseBasicParsing
    $sevenZip = $standalone7z
}

$files = @(
    "diffusion_models\qwen_image_2.1_int8_convrot.safetensors",
    "text_encoders\qwen3vl_8b_int8_convrot.safetensors",
    "vae\qwen_image_2.1_vae_bf16.safetensors",
    "BiRefNet\General.safetensors"
)

$missing = @()
foreach ($relative in $files) {
    $source = Join-Path $ModelsRoot $relative
    if (-not (Test-Path -LiteralPath $source)) { $missing += $source }
}
if ($missing.Count -gt 0) {
    throw "Missing model files:`n$($missing -join "`n")"
}

New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null
$archive = Join-Path $OutputDir "GameUIStudio-Qwen21-Models-v$Version.7z"
Get-ChildItem -LiteralPath $OutputDir -File -Filter "GameUIStudio-Qwen21-Models-v$Version.7z*" -ErrorAction SilentlyContinue | ForEach-Object {
    Remove-Item -LiteralPath $_.FullName -Force
}

$listFile = Join-Path $env:TEMP ("game-ui-studio-model-list-" + [guid]::NewGuid().ToString("N") + ".txt")
Set-Content -LiteralPath $listFile -Value $files -Encoding UTF8

Push-Location $ModelsRoot
try {
    & $sevenZip a -t7z -mx=0 "-v$VolumeSize" $archive "@$listFile"
    if ($LASTEXITCODE -ne 0) { throw "7-Zip failed with exit code $LASTEXITCODE" }
}
finally {
    Pop-Location
    Remove-Item -LiteralPath $listFile -Force -ErrorAction SilentlyContinue
}

$volumes = Get-ChildItem -LiteralPath $OutputDir -File | Where-Object { $_.Name -like "GameUIStudio-Qwen21-Models-v$Version.7z*" } | Sort-Object Name
$manifestFiles = foreach ($relative in $files) {
    $source = Join-Path $ModelsRoot $relative
    $item = Get-Item -LiteralPath $source
    [pscustomobject]@{
        path = $relative.Replace("\", "/")
        size = $item.Length
        sha256 = (Get-FileHash -Algorithm SHA256 -LiteralPath $source).Hash.ToLowerInvariant()
    }
}
$manifestVolumes = foreach ($volume in $volumes) {
    [pscustomobject]@{
        name = $volume.Name
        size = $volume.Length
        sha256 = (Get-FileHash -Algorithm SHA256 -LiteralPath $volume.FullName).Hash.ToLowerInvariant()
    }
}
$manifest = [pscustomobject]@{
    pack = "qwen21-core"
    version = $Version
    total_model_bytes = ($manifestFiles | Measure-Object size -Sum).Sum
    files = $manifestFiles
    volumes = $manifestVolumes
}
$manifestPath = Join-Path $OutputDir "GameUIStudio-Qwen21-Models-v$Version.manifest.json"
$manifest | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $manifestPath -Encoding UTF8

Write-Host "Model pack: $archive"
Write-Host "Manifest: $manifestPath"
$volumes | ForEach-Object { Write-Host "Volume: $($_.FullName) ($([math]::Round($_.Length / 1GB, 2)) GB)" }
