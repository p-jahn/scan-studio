# Runs two real scans and a preview. Invoke through Invoke-BackgroundDesktop.ps1.
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot
$output = Join-Path $repo ('.amp\in\artifacts\ui-smoke-' + (Get-Date -Format 'yyyyMMdd-HHmmss-fff'))
New-Item -ItemType Directory -Path $output -Force | Out-Null
Start-Transcript -Path (Join-Path $output 'runner.log') | Out-Null
try {
    $dotnet = (Get-Command dotnet -ErrorAction Stop).Source
    $project = Join-Path $PSScriptRoot 'UiSmoke\UiSmoke.csproj'
    & $dotnet build $project -c Release
    if ($LASTEXITCODE -ne 0) { throw 'Smoke check build failed' }
    & $dotnet (Join-Path $PSScriptRoot 'UiSmoke\bin\Release\net10.0-windows10.0.19041.0\UiSmoke.dll') --scan $output
    if ($LASTEXITCODE -ne 0) { throw "UI smoke check failed; see $output" }
} finally {
    Stop-Transcript | Out-Null
}
