param(
    [string]$RuntimeSource = $env:GAMEUI_COMFYUI_RUNTIME,
    [string]$Version = "",
    [switch]$SkipHostBuild
)

$ErrorActionPreference = "Stop"
$Studio = Split-Path -Parent $PSScriptRoot
$Repo = Split-Path -Parent $Studio
$Iss = Join-Path $Studio "installer\GameUIStudio.iss"
$HostExe = Join-Path $Studio "dist\host\GameUIStudioHost.exe"
$OutputDir = Join-Path $Studio "dist\installer"

if (-not $Version) {
    $deps = Get-Content -Raw -LiteralPath (Join-Path $Studio "dependencies.json") | ConvertFrom-Json
    $Version = [string]$deps.product_version
}

if (-not (Test-Path -LiteralPath $Iss)) { throw "Installer script not found: $Iss" }
if (-not (Test-Path -LiteralPath $RuntimeSource)) { throw "ComfyUI runtime source not found: $RuntimeSource" }

$running = Get-Process -Name GameUIStudioHost -ErrorAction SilentlyContinue
if ($running) {
    throw "GameUIStudioHost.exe is running. Close it before building the installer."
}

if (-not $SkipHostBuild) {
    & powershell -ExecutionPolicy Bypass -File (Join-Path $Studio "build\build_host.ps1")
    if ($LASTEXITCODE -ne 0) { throw "Host build failed with exit code $LASTEXITCODE" }
}

if (-not (Test-Path -LiteralPath $HostExe)) { throw "Host executable not found after build: $HostExe" }

$isccCandidates = @(
    (Join-Path $env:LOCALAPPDATA "Programs\Inno Setup 6\ISCC.exe"),
    "C:\Program Files (x86)\Inno Setup 6\ISCC.exe",
    "C:\Program Files\Inno Setup 6\ISCC.exe"
)
$iscc = $isccCandidates | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
if (-not $iscc) {
    throw "Inno Setup 6 ISCC.exe not found. Install it with: winget install --id JRSoftware.InnoSetup --exact --scope user"
}

$webView2Bootstrapper = Join-Path $Studio "installer\MicrosoftEdgeWebview2Setup.exe"
if (-not (Test-Path -LiteralPath $webView2Bootstrapper)) {
    Invoke-WebRequest -Uri "https://go.microsoft.com/fwlink/p/?LinkId=2124703" -OutFile $webView2Bootstrapper -UseBasicParsing
}

New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null
$setupExe = Join-Path $OutputDir "GameUIStudio-Setup-x64.exe"
if (Test-Path -LiteralPath $setupExe) { Remove-Item -LiteralPath $setupExe -Force }

$compileLog = Join-Path $OutputDir "GameUIStudio-Setup-build.log"
& $iscc "/Qp" "/DAppVersion=$Version" "/DRuntimeSource=$RuntimeSource" $Iss *> $compileLog
if ($LASTEXITCODE -ne 0) {
    Get-Content -LiteralPath $compileLog -Tail 80
    throw "Inno Setup build failed with exit code $LASTEXITCODE. Log: $compileLog"
}
if (-not (Test-Path -LiteralPath $setupExe)) { throw "Installer was not produced: $setupExe" }

$hash = Get-FileHash -Algorithm SHA256 -LiteralPath $setupExe
$hashLine = "$($hash.Hash.ToLowerInvariant())  $([System.IO.Path]::GetFileName($setupExe))"
Set-Content -LiteralPath "$setupExe.sha256" -Value $hashLine -Encoding ASCII

Write-Host "Installer: $setupExe"
Write-Host "SHA256: $($hash.Hash)"
