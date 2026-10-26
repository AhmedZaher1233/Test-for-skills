# Starts EROS on http://localhost:5173 using the per-user .NET 10 SDK.
# Usage:  .\run.ps1            (normal)
#         .\run.ps1 -Reset     (delete the database first; it is re-seeded on start)
param([switch]$Reset)

$ErrorActionPreference = 'Stop'
$dotnetRoot = Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet'
if (-not (Test-Path (Join-Path $dotnetRoot 'dotnet.exe'))) {
    Write-Host 'Installing .NET 10 SDK for the current user...'
    $script = Join-Path $env:TEMP 'dotnet-install.ps1'
    Invoke-WebRequest -UseBasicParsing -Uri 'https://dot.net/v1/dotnet-install.ps1' -OutFile $script
    & $script -Channel 10.0 -InstallDir $dotnetRoot -NoPath
}
$env:DOTNET_ROOT = $dotnetRoot
$env:PATH = "$dotnetRoot;$env:PATH"
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:ASPNETCORE_ENVIRONMENT = 'Development'

$web = Join-Path $PSScriptRoot 'src\Eros.Web'
if ($Reset) { Remove-Item -Recurse -Force (Join-Path $web 'App_Data') -ErrorAction SilentlyContinue }

& (Join-Path $dotnetRoot 'dotnet.exe') run --project $web --urls http://localhost:5173
