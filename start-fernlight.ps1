# Closes the Fernlight that runs from the build folder, brings it up to date and starts it again.
param([string]$Out = "$(& "$PSScriptRoot\build-folder.ps1")\app", [switch]$NoStart)
$ErrorActionPreference = 'Stop'
$folder = "$Out\bin\Fernlight\release"
$exe = "$folder\Fernlight.exe"
foreach ($p in Get-Process Fernlight -ErrorAction SilentlyContinue | Where-Object Path -eq $exe) {
    "Closing Fernlight..."
    # Closing the window may only send it to the tray, so ask it to quit.
    $quit = $null
    if ([Threading.EventWaitHandle]::TryOpenExisting("Local\Fernlight-quit-$($p.Id)", [ref]$quit)) { [void]$quit.Set() }
    else { [void]$p.CloseMainWindow() }
    if (-not $p.WaitForExit(5000)) {
        "Fernlight is asking you something: follow its window to finish closing it."
        if (-not $p.WaitForExit(90000)) { throw "Fernlight did not close. Quit it from the tray, then run this again." }
    }
}
'Updating...'
& "$PSScriptRoot\build-app.ps1" -Out $Out | Out-Null
$version = (Get-FileHash "$folder\engine.dll").Hash.Substring(0, 6)
if ($NoStart) { "Fernlight is up to date (version $version)."; return }
Start-Process $exe
"Fernlight is up to date and running (version $version)."
