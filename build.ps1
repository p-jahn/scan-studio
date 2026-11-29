$ErrorActionPreference = 'Stop'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$dotnet = (Get-Command dotnet -ErrorAction Stop).Source
Push-Location $PSScriptRoot
try {
    & $dotnet test .\ScanStudio.Tests\ScanStudio.Tests.csproj -c Release --nologo
    if ($LASTEXITCODE -ne 0) { throw 'Tests failed.' }
    & $dotnet publish .\ScanStudio\ScanStudio.csproj -c Release -r win-x64 --self-contained true -o .\dist\ScanStudio --nologo
    if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }
    Write-Host "Ready: $PSScriptRoot\dist\ScanStudio\ScanStudio.exe"
} finally { Pop-Location }
