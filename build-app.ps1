# Builds the app. Run build-engine.ps1 first.
param([string]$Out = "$(& "$PSScriptRoot\build-folder.ps1")\app", [string]$Engine = "$(& "$PSScriptRoot\build-folder.ps1")\engine")
$ErrorActionPreference = 'Stop'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
& "$env:ProgramFiles\dotnet\dotnet.exe" build "$PSScriptRoot\app\Fernlight.csproj" -c Release --artifacts-path $Out "-p:EngineDir=$Engine" -v minimal --nologo
if ($LASTEXITCODE) { throw 'app build failed' }
