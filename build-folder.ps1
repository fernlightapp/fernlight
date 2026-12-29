# Says where the builds go. The path is short because Windows tools fail on very long ones.
# To use another folder, put its path in a file called build-folder.txt next to this script.
$own = "$PSScriptRoot\build-folder.txt"
if (Test-Path $own) { (Get-Content $own -TotalCount 1).Trim() } else { 'C:\fernlight-build' }
