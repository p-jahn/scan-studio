# Simulates display languages in isolated test processes; does not change Windows language settings.
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot
$output = Join-Path $repo ('.amp\in\artifacts\localization-' + (Get-Date -Format 'yyyyMMdd-HHmmss-fff'))
New-Item -ItemType Directory -Path $output -Force | Out-Null
Start-Transcript -Path (Join-Path $output 'runner.log') | Out-Null
try {
    $dotnet = (Get-Command dotnet -ErrorAction Stop).Source
    & $dotnet build (Join-Path $PSScriptRoot 'UiSmoke\UiSmoke.csproj') -c Release
    if ($LASTEXITCODE -ne 0) { throw 'Localization check build failed' }
    foreach ($language in @('de-DE', 'en-US', 'fr-FR')) {
        & $dotnet (Join-Path $PSScriptRoot 'UiSmoke\bin\Release\net10.0-windows10.0.19041.0\UiSmoke.dll') --localization (Join-Path $output $language) $language
        if ($LASTEXITCODE -ne 0) { throw "Localization check failed for $language; see $output" }
    }
} finally { Stop-Transcript | Out-Null }
