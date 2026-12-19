$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
Add-Type -AssemblyName System.IO.Compression.FileSystem
$hashes = [ordered]@{
    'ddcolor.onnx' = '324C626ACEBE624C3F10FCDF1CA85F3C1BA9E896F1457B2AD5072237E34B5C87'
    'onnxruntime.dll' = 'C7151FD9844AD7C7D18525F1177E9EF62D91E4A6AC3583D0BE700554A2B2B1D6'
    'onnxruntime_providers_shared.dll' = '747C2ED0CA260A37D43BAC97F6C60BDA9F42DAADA3918EC991D9F6C6E0A01746'
}
function Confirm-FileHash($Path, $Expected) {
    if ((Get-FileHash -Algorithm SHA256 -LiteralPath $Path).Hash -ne $Expected) {
        throw "SHA-256 mismatch: $Path. Check the source and retry in a clean directory."
    }
}
$stage = New-Item -ItemType Directory -Path (Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString()))
try {
    $wheel = Join-Path $stage.FullName 'runtime.whl'
    foreach ($name in $hashes.Keys) {
        $target = Join-Path $PSScriptRoot $name
        if (Test-Path -LiteralPath $target) {
            Confirm-FileHash $target $hashes[$name]
            continue
        }
        $file = Join-Path $stage.FullName $name
        if ($name -eq 'ddcolor.onnx') {
            $url = 'https://huggingface.co/ipsilondev/ddcolor-onnx/resolve/25624f3dcd76ad520b30b4369dbe313c3a8ed97b/ddcolor_paper_tiny.onnx'
            Invoke-WebRequest -UseBasicParsing -Uri $url -OutFile $file
        } else {
            if (!(Test-Path -LiteralPath $wheel)) {
                $release = Invoke-RestMethod -Uri 'https://pypi.org/pypi/onnxruntime/1.22.1/json'
                $asset = $release.urls | Where-Object { $_.filename -eq 'onnxruntime-1.22.1-cp312-cp312-win_amd64.whl' }
                if ($asset.url -notlike 'https://files.pythonhosted.org/*') { throw 'Missing ONNX Runtime wheel' }
                Invoke-WebRequest -UseBasicParsing -Uri $asset.url -OutFile $wheel
                Confirm-FileHash $wheel '6a64291d57ea966a245f749eb970f4fa05a64d26672e05a83fdb5db6b7d62f87'
            }
            $zip = [IO.Compression.ZipFile]::OpenRead($wheel)
            try {
                [IO.Compression.ZipFileExtensions]::ExtractToFile($zip.GetEntry("onnxruntime/capi/$name"), $file)
            } finally { $zip.Dispose() }
        }
        Confirm-FileHash $file $hashes[$name]
        [IO.File]::Move($file, $target)
    }
    Write-Host 'Model and native libraries verified.'
} finally {
    foreach ($name in (@($hashes.Keys) + 'runtime.whl')) {
        $path = Join-Path $stage.FullName $name
        if (Test-Path -LiteralPath $path) { [IO.File]::Delete($path) }
    }
    [IO.Directory]::Delete($stage.FullName)
}
