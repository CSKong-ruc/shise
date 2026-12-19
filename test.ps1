$ErrorActionPreference = 'Stop'
$sample = Join-Path $PSScriptRoot 'src\Sample.jpg'
$out = Join-Path ([IO.Path]::GetTempPath()) ("shise-" + [guid]::NewGuid() + ".png")
function Invoke-Colorizer {
    $process = Start-Process -FilePath (Join-Path $PSScriptRoot 'Shise.exe') -ArgumentList ('--convert "{0}" "{1}"' -f $sample, $out) -PassThru -Wait -WindowStyle Hidden
    return $process.ExitCode
}
Add-Type -AssemblyName System.Drawing
try {
    if ((Invoke-Colorizer) -ne 0) { throw 'Conversion failed' }
    $source = [Drawing.Bitmap]::new($sample)
    $result = [Drawing.Bitmap]::new($out)
    try {
        if ($source.Size -ne $result.Size) { throw 'Size changed' }
        $color = 0
        for ($x = 0; $x -lt $result.Width; $x += 20) {
            for ($y = 0; $y -lt $result.Height; $y += 20) {
                $p = $result.GetPixel($x, $y)
                if ([Math]::Abs([int]$p.R - $p.B) -gt 5) { $color++ }
            }
        }
        if ($color -eq 0) { throw 'No color detected' }
        Write-Host $result.Size $color 'colored samples'
    } finally { $source.Dispose(); $result.Dispose() }
    $hash = (Get-FileHash -LiteralPath $out).Hash
    if ((Invoke-Colorizer) -ne 1 -or (Get-FileHash -LiteralPath $out).Hash -ne $hash) { throw 'Overwrite guard failed' }
    Write-Host 'Conversion and overwrite protection passed.'
} finally {
    if (Test-Path -LiteralPath $out) { [IO.File]::Delete($out) }
}
