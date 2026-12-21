param(
    [string]$Python = '.venv/Scripts/python.exe'
)
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path $PSScriptRoot -Parent
if (Get-Command uv -ErrorAction SilentlyContinue) {
    uv pip install --python $Python -r (Join-Path $projectRoot 'python/requirements.txt')
} else {
    & $Python -m ensurepip
    & $Python -m pip install -r (Join-Path $projectRoot 'python/requirements.txt')
}
if ($LASTEXITCODE -ne 0) { throw 'Python dependency installation failed.' }
& $Python (Join-Path $projectRoot 'python/preload_models.py')
if ($LASTEXITCODE -ne 0) { throw 'PaddleOCR model download failed.' }
Write-Host 'Ready. Configure PythonOcr:ExecutablePath if using a different Python interpreter.'
