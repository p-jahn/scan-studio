param([string]$Label = 'startup', [int]$Runs = 3)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot
$output = Join-Path $repo ('.amp\in\artifacts\' + $Label + '-' + (Get-Date -Format 'yyyyMMdd-HHmmss-fff'))
New-Item -ItemType Directory -Path $output -Force | Out-Null
Start-Transcript -Path (Join-Path $output 'runner.log') | Out-Null
try {
    $dotnet = (Get-Command dotnet -ErrorAction Stop).Source
    $env:DOTNET_ROOT = Split-Path $dotnet
    & $dotnet build (Join-Path $PSScriptRoot 'UiSmoke\UiSmoke.csproj') -c Release --nologo
    if ($LASTEXITCODE -ne 0) { throw 'Startup check build failed' }
    foreach ($scenario in @('--enabled', '--disabled', '--invalid', '--background')) {
        for ($run = 1; $run -le $Runs; $run++) {
            $directory = Join-Path $output ($scenario.TrimStart('-') + '-' + $run)
            & $dotnet (Join-Path $PSScriptRoot 'UiSmoke\bin\Release\net10.0-windows10.0.19041.0\UiSmoke.dll') --startup $directory $scenario
            if ($LASTEXITCODE -ne 0) { throw "Startup check failed: $directory" }
            Write-Host "$scenario run ${run}: $(Get-Content (Join-Path $directory 'startup.json'))"
        }
    }
} finally { Stop-Transcript | Out-Null }
