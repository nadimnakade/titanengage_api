$ErrorActionPreference = 'Stop'
$repoPath = Split-Path $PSScriptRoot -Parent
$modelDirectory = Join-Path $repoPath '.local/tessdata'
$modelPath = Join-Path $modelDirectory 'eng.traineddata'
$expectedHash = '8280AED0782FE27257A68EA10FE7EF324CA0F8D85BD2FD145D1C2B560BCB66BA'
New-Item -ItemType Directory -Path $modelDirectory -Force | Out-Null
if ((Test-Path -LiteralPath $modelPath) -and (Get-FileHash -LiteralPath $modelPath -Algorithm SHA256).Hash -eq $expectedHash) {
    Write-Output 'The enhanced English OCR model is already installed.'
    exit 0
}
$downloadPath = Join-Path $modelDirectory 'eng.traineddata.download'
try {
    Invoke-WebRequest 'https://raw.githubusercontent.com/tesseract-ocr/tessdata_best/e12c65a915945e4c28e237a9b52bc4a8f39a0cec/eng.traineddata' -OutFile $downloadPath
    if ((Get-FileHash -LiteralPath $downloadPath -Algorithm SHA256).Hash -ne $expectedHash) {
        throw 'The OCR model checksum did not match the pinned version.'
    }
    Move-Item -LiteralPath $downloadPath -Destination $modelPath -Force
    Write-Output "Installed the enhanced English OCR model at $modelPath"
}
finally {
    if (Test-Path -LiteralPath $downloadPath) { Remove-Item -LiteralPath $downloadPath }
}
