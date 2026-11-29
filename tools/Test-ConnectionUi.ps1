# Real network discovery plus simulated power cycles; does not scan the physical printer.
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot
$output = Join-Path $repo ('.amp\in\artifacts\connection-' + (Get-Date -Format 'yyyyMMdd-HHmmss-fff'))
New-Item -ItemType Directory -Path $output -Force | Out-Null
Start-Transcript -Path (Join-Path $output 'runner.log') | Out-Null
try {
    $dotnet = (Get-Command dotnet -ErrorAction Stop).Source
    & $dotnet build (Join-Path $PSScriptRoot 'UiSmoke\UiSmoke.csproj') -c Release
    if ($LASTEXITCODE -ne 0) { throw 'Connection check build failed' }
    & $dotnet (Join-Path $PSScriptRoot 'UiSmoke\bin\Release\net10.0-windows10.0.19041.0\UiSmoke.dll') --connection $output
    if ($LASTEXITCODE -ne 0) { throw "Connection check failed; see $output" }
} finally { Stop-Transcript | Out-Null }
