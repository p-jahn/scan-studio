$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    # Locate Blood CLI
    $blood = (Get-Command blood -ErrorAction SilentlyContinue)?.Source
    if (-not $blood) {
        $candidate = Join-Path $env:LOCALAPPDATA 'Programs\Blood\bin\blood.exe'
        if (Test-Path $candidate) { $blood = $candidate }
    }
    if (-not $blood) { throw 'blood.exe not found. Install Blood and add it to PATH.' }

    # Ensure LLVM clang / lld-link are on PATH if installed in default user or machine location
    foreach ($llvmBin in @("$env:LOCALAPPDATA\Programs\LLVM\bin", 'C:\Program Files\LLVM\bin')) {
        if ((Test-Path (Join-Path $llvmBin 'clang.exe')) -and ($env:PATH -notlike "*$llvmBin*")) {
            $env:PATH = "$llvmBin;$env:PATH"
        }
    }

    # Ensure MSVC + Windows SDK LIB/INCLUDE are set if not already in a Developer Prompt
    if (-not $env:LIB) {
        $vsRoots = @(
            'C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\VC\Tools\MSVC',
            'C:\Program Files\Microsoft Visual Studio\2022\Community\VC\Tools\MSVC',
            'C:\Program Files\Microsoft Visual Studio\2022\Professional\VC\Tools\MSVC',
            'C:\Program Files\Microsoft Visual Studio\2022\Enterprise\VC\Tools\MSVC'
        )
        $vc = $null
        foreach ($root in $vsRoots) {
            if (Test-Path $root) {
                $vc = (Get-ChildItem $root | Sort-Object Name -Descending | Select-Object -First 1).FullName
                if ($vc) { break }
            }
        }
        $sdkRoot = 'C:\Program Files (x86)\Windows Kits\10\Lib'
        $sdk = if (Test-Path $sdkRoot) {
            (Get-ChildItem $sdkRoot | Where-Object { $_.Name -match '^10\.' } | Sort-Object Name -Descending | Select-Object -First 1).Name
        } else { $null }
        if ($vc -and $sdk) {
            $env:LIB = "$vc\lib\x64;C:\Program Files (x86)\Windows Kits\10\Lib\$sdk\ucrt\x64;C:\Program Files (x86)\Windows Kits\10\Lib\$sdk\um\x64"
            $env:INCLUDE = "$vc\include;C:\Program Files (x86)\Windows Kits\10\Include\$sdk\ucrt;C:\Program Files (x86)\Windows Kits\10\Include\$sdk\um;C:\Program Files (x86)\Windows Kits\10\Include\$sdk\shared"
        }
    }

    $gitHash = (git rev-parse --short HEAD 2>$null)?.Trim()
    if (-not $gitHash) { $gitHash = 'dev' }
    Set-Content -Path '.\native\build_hash.h' -Value "#define SCAN_STUDIO_GIT_HASH `"$gitHash`"" -Encoding ascii

    & $blood check
    if ($LASTEXITCODE -ne 0) { throw 'Blood check failed.' }
    & $blood test
    if ($LASTEXITCODE -ne 0) { throw 'Tests failed.' }

    if (Test-Path '.\dist\ScanStudio') { Remove-Item -Recurse -Force '.\dist\ScanStudio' }
    New-Item -ItemType Directory -Force -Path '.\dist\ScanStudio' | Out-Null
    & $blood build scan_studio.main -o .\dist\ScanStudio\ScanStudio.exe
    if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }

    Copy-Item .\assets\ScanStudio.ico .\dist\ScanStudio\ScanStudio.ico -Force
    Copy-Item .\LICENSE .\dist\ScanStudio\LICENSE -Force
    Copy-Item .\THIRD-PARTY-NOTICES.md .\dist\ScanStudio\THIRD-PARTY-NOTICES.md -Force
    Write-Host "Ready: $PSScriptRoot\dist\ScanStudio\ScanStudio.exe"
} finally { Pop-Location }
