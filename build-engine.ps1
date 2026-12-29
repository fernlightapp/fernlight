# Builds engine.dll with MSYS2.
param([string]$Out = "$(& "$PSScriptRoot\build-folder.ps1")\engine", [switch]$Test)
$ErrorActionPreference = 'Stop'
$env:PATH = "C:\msys64\ucrt64\bin;$env:PATH"
cmake -G Ninja -S "$PSScriptRoot\engine" -B $Out
if ($LASTEXITCODE) { throw 'configure failed' }
cmake --build $Out
if ($LASTEXITCODE) { throw 'build failed' }
if ($Test) {
    $data = "$Out\test-data"
    if (Test-Path $data) { Remove-Item $data -Recurse -Force -Confirm:$false }
    New-Item -ItemType Directory $data | Out-Null
    & "$Out\engine_test.exe" $data
    if ($LASTEXITCODE) { throw 'engine test failed' }
}
