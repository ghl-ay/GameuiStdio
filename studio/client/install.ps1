$ErrorActionPreference = "Stop"
$Root = Split-Path -Parent $MyInvocation.MyCommand.Path
$Bun = Join-Path $Root "runtime\bun\bun.exe"
if (-not (Test-Path -LiteralPath $Bun)) {
  $Command = Get-Command bun -ErrorAction SilentlyContinue
  if (-not $Command) { throw "Bundled Bun not found and no bun executable is available." }
  $Bun = $Command.Source
}
& $Bun (Join-Path $Root "install.ts") @args
exit $LASTEXITCODE
