$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot
$output = Join-Path $repo ('.amp\in\artifacts\window-size-' + (Get-Date -Format 'yyyyMMdd-HHmmss-fff'))
New-Item -ItemType Directory -Path $output -Force | Out-Null
Start-Transcript -Path (Join-Path $output 'runner.log') | Out-Null
try {
    $dotnet = (Get-Command dotnet -ErrorAction Stop).Source
    $env:DOTNET_ROOT = Split-Path $dotnet
    & $dotnet build (Join-Path $PSScriptRoot 'UiSmoke\UiSmoke.csproj') -c Release --nologo
    if ($LASTEXITCODE -ne 0) { throw 'Window-size check build failed' }
    # Each stage starts a new process, sharing only its isolated settings directory.
    foreach ($stage in @('initial', 'restored', 'minimized', '--background', 'maximized', 'invalid', 'oversized')) {
        $directory = Join-Path $output $stage.TrimStart('-')
        & $dotnet (Join-Path $PSScriptRoot 'UiSmoke\bin\Release\net10.0-windows10.0.19041.0\UiSmoke.dll') --window-size $directory $stage
        if ($LASTEXITCODE -ne 0) { throw "Window-size check failed: $directory" }
        Get-Content (Join-Path $directory 'window-size.log')
    }
} finally { Stop-Transcript | Out-Null }
