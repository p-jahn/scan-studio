# Offline UI check with synthetic pages; never sends commands to a physical scanner.
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot
$output = Join-Path $repo ('.amp\in\artifacts\corrections-' + (Get-Date -Format 'yyyyMMdd-HHmmss-fff'))
New-Item -ItemType Directory -Path $output -Force | Out-Null
Start-Transcript -Path (Join-Path $output 'runner.log') | Out-Null
try {
    $dotnet = (Get-Command dotnet -ErrorAction Stop).Source
    & $dotnet build (Join-Path $PSScriptRoot 'UiSmoke\UiSmoke.csproj') -c Release
    if ($LASTEXITCODE -ne 0) { throw 'Correction check build failed' }
    & $dotnet (Join-Path $PSScriptRoot 'UiSmoke\bin\Release\net10.0-windows10.0.19041.0\UiSmoke.dll') --corrections $output
    if ($LASTEXITCODE -ne 0) { throw "Correction check failed; see $output" }

    # Independently render the exported PDFs, not the preview, using Windows' PDF engine.
    Add-Type -AssemblyName System.Runtime.WindowsRuntime
    Add-Type -AssemblyName System.Drawing
    $null = [Windows.Storage.StorageFile, Windows.Storage, ContentType=WindowsRuntime]
    $null = [Windows.Data.Pdf.PdfDocument, Windows.Data.Pdf, ContentType=WindowsRuntime]
    $null = [Windows.Storage.Streams.InMemoryRandomAccessStream, Windows.Storage.Streams, ContentType=WindowsRuntime]
    $null = [Windows.Data.Pdf.PdfPageRenderOptions, Windows.Data.Pdf, ContentType=WindowsRuntime]
    $asTask = [System.WindowsRuntimeSystemExtensions].GetMethods() | Where-Object { $_.Name -eq 'AsTask' -and $_.IsGenericMethod -and $_.GetParameters().Count -eq 1 -and $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncOperation`1' } | Select-Object -First 1
    $asAction = [System.WindowsRuntimeSystemExtensions].GetMethods() | Where-Object { $_.Name -eq 'AsTask' -and -not $_.IsGenericMethod -and $_.GetParameters().Count -eq 1 -and $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncAction' } | Select-Object -First 1
    function Await($operation, [Type]$type) {
        $task = $asTask.MakeGenericMethod($type).Invoke($null, @($operation))
        $task.Wait()
        $task.Result
    }
    function Render([string]$name) {
        $file = Await ([Windows.Storage.StorageFile]::GetFileFromPathAsync((Join-Path $output "$name.pdf"))) ([Windows.Storage.StorageFile])
        $pdf = Await ([Windows.Data.Pdf.PdfDocument]::LoadFromFileAsync($file)) ([Windows.Data.Pdf.PdfDocument])
        if ($pdf.PageCount -ne 1) { throw 'Expected one synthetic page' }
        $page = $pdf.GetPage(0)
        try {
            if ([Math]::Abs($page.Size.Width - 793.6) -gt 0.2 -or [Math]::Abs($page.Size.Height - 1122.56) -gt 0.2) { throw 'Physical PDF page size changed' }
            $stream = New-Object Windows.Storage.Streams.InMemoryRandomAccessStream
            $options = New-Object Windows.Data.Pdf.PdfPageRenderOptions
            $options.DestinationWidth = 794
            $options.DestinationHeight = 1123
            $task = $asAction.Invoke($null, @($page.RenderToStreamAsync($stream, $options)))
            $task.Wait()
            $read = [System.IO.WindowsRuntimeStreamExtensions]::AsStreamForRead($stream)
            $image = [Drawing.Bitmap]::FromStream($read)
            try {
                $image.Save((Join-Path $output "$name-rendered.png"), [Drawing.Imaging.ImageFormat]::Png)
                $pixel = $image.GetPixel(100, 250)
                [PSCustomObject]@{ R = [int]$pixel.R; G = [int]$pixel.G; B = [int]$pixel.B }
            } finally { $image.Dispose(); $read.Dispose(); $stream.Dispose() }
        } finally { $page.Dispose() }
    }
    $before = Render 'synthetic-original'
    $after = Render 'synthetic-edited'
    if ([Math]::Abs($before.R - 220) -gt 3 -or [Math]::Abs($before.G - 55) -gt 3 -or [Math]::Abs($before.B - 65) -gt 3) { throw "Original swatch unexpected: $before" }
    if ([Math]::Abs($after.R - 61) -gt 3 -or [Math]::Abs($after.G - 61) -gt 3 -or [Math]::Abs($after.B - 61) -gt 3) { throw "Corrected swatch unexpected: $after" }
    "PASS Windows PDF renderer: original RGB=$($before.R),$($before.G),$($before.B); corrected RGB=$($after.R),$($after.G),$($after.B); A4 size retained" | Tee-Object -FilePath (Join-Path $output 'pdf-validation.log')
} finally { Stop-Transcript | Out-Null }
