param([switch]$RealScanner)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot
$output = Join-Path $repo ('.amp\in\artifacts\mcp-' + (Get-Date -Format 'yyyyMMdd-HHmmss-fff'))
New-Item -ItemType Directory -Path $output -Force | Out-Null
Start-Transcript -Path (Join-Path $output 'runner.log') | Out-Null
try {
    $dotnet = (Get-Command dotnet -ErrorAction Stop).Source
    $env:DOTNET_ROOT = Split-Path $dotnet
    & $dotnet build (Join-Path $PSScriptRoot 'UiSmoke\UiSmoke.csproj') -c Release
    if ($LASTEXITCODE -ne 0) { throw 'MCP UI check build failed' }
    $mode = if ($RealScanner) { '--mcp-real' } else { '--mcp' }
    & $dotnet (Join-Path $PSScriptRoot 'UiSmoke\bin\Release\net10.0-windows10.0.19041.0\UiSmoke.dll') $mode $output --background
    if ($LASTEXITCODE -ne 0) { throw "MCP UI check failed; see $output" }
} finally { Stop-Transcript | Out-Null }
