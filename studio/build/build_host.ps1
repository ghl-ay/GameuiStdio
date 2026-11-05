param(
    [string]$Configuration = "Release",
    [string]$ClientDist = "",
    [string]$Output = ""
)

$ErrorActionPreference = "Stop"
$Studio = Split-Path -Parent $PSScriptRoot
$Repo = Split-Path -Parent $Studio
$Web = Join-Path $Studio "web"

Push-Location $Web
try {
    if (Test-Path -LiteralPath (Join-Path $Web "package-lock.json")) {
        if (-not (Test-Path -LiteralPath (Join-Path $Web "node_modules"))) { npm ci; if ($LASTEXITCODE -ne 0) { throw "npm ci failed with $LASTEXITCODE" } }
    } else {
        npm install; if ($LASTEXITCODE -ne 0) { throw "npm install failed with $LASTEXITCODE" }
    }
    npm run build; if ($LASTEXITCODE -ne 0) { throw "Web build failed with $LASTEXITCODE" }
}
finally {
    Pop-Location
}

if (-not $ClientDist) { $ClientDist = Join-Path $Studio "dist\client" }
if (-not $Output) { $Output = Join-Path $Studio "dist\host" }
if (-not (Test-Path -LiteralPath (Join-Path $ClientDist "catalog.json"))) {
    throw "Client catalog not found: $ClientDist\catalog.json. Run build_client_bundles.py first."
}

if (Test-Path -LiteralPath $Output) {
    Remove-Item -LiteralPath $Output -Recurse -Force
}
New-Item -ItemType Directory -Force -Path $Output | Out-Null
dotnet publish (Join-Path $Studio "host\GameUIStudio.Host\GameUIStudio.Host.csproj") `
    -c $Configuration `
    -r win-x64 `
    --self-contained true `
    -p:PublishSingleFile=true `
    -o $Output
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with $LASTEXITCODE" }

Copy-Item -LiteralPath $ClientDist -Destination (Join-Path $Output "client-dist") -Recurse -Force
Copy-Item -LiteralPath (Join-Path $Studio "README.md") -Destination (Join-Path $Output "README.md") -Force
Copy-Item -LiteralPath (Join-Path $Repo "LICENSE") -Destination (Join-Path $Output "LICENSE") -Force

$zip = Join-Path $Studio "dist\GameUIStudioHost-win-x64.zip"
if (Test-Path -LiteralPath $zip) { Remove-Item -LiteralPath $zip -Force }
Compress-Archive -Path (Join-Path $Output "*") -DestinationPath $zip -CompressionLevel Optimal
Write-Host "Host: $Output"
Write-Host "Package: $zip"
