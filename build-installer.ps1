# Builds the installer: engine, app, and everything they need on a PC that has none of our tools.
param([string]$Out = "$(& "$PSScriptRoot\build-folder.ps1")\installer", [string]$Compression = 'lzma2/max')
$ErrorActionPreference = 'Stop'
$ucrt = 'C:\msys64\ucrt64'
$pacman = 'C:\msys64\usr\bin\pacman.exe'
$dotnet = "$env:ProgramFiles\dotnet"
$iscc = "$env:ProgramFiles\Inno Setup 7\ISCC.exe"
$env:PATH = "$ucrt\bin;$env:PATH"
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$engine = "$(& "$PSScriptRoot\build-folder.ps1")\engine"
$stage = "$Out\files"
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force -Confirm:$false }

& "$PSScriptRoot\build-engine.ps1" -Out $engine | Out-Null

# The app looks for .NET in its own folder.
& "$dotnet\dotnet.exe" publish "$PSScriptRoot\app\Fernlight.csproj" -c Release --artifacts-path "$Out\build" -o $stage "-p:EngineDir=$engine" -p:DebugType=none -p:AppHostDotNetSearch=AppRelative -p:AppHostRelativeDotNet=dotnet -v quiet --nologo
if ($LASTEXITCODE) { throw 'app build failed' }
$runtime = (Get-ChildItem "$dotnet\shared\Microsoft.WindowsDesktop.App" -Directory | Where-Object Name -match '^10\.0\.\d+$' | Sort-Object { [version]$_.Name } | Select-Object -Last 1).Name
foreach ($part in "host\fxr\$runtime", "shared\Microsoft.NETCore.App\$runtime", "shared\Microsoft.WindowsDesktop.App\$runtime") {
    New-Item -ItemType Directory -Force (Split-Path "$stage\dotnet\$part") | Out-Null
    Copy-Item "$dotnet\$part" "$stage\dotnet\$part" -Recurse
}
Copy-Item "$dotnet\LICENSE.txt", "$dotnet\ThirdPartyNotices.txt" "$stage\dotnet"

# Only the plugins that the engine names in its pipelines, and the libraries those need.
$plugins = 'app', 'audioconvert', 'audioparsers', 'audiorate', 'audioresample', 'coreelements', 'd3d11', 'isomp4', 'libav', 'mediafoundation', 'nvcodec',
    'amfcodec', 'qsv', 'openh264', 'png', 'videoconvertscale', 'videoparsersbad', 'videotestsrc', 'volume', 'wasapi2'
$bin = "$stage\gstreamer\bin"
$lib = "$stage\gstreamer\lib\gstreamer-1.0"
New-Item -ItemType Directory -Force $bin, $lib, "$stage\licenses" | Out-Null
$todo = New-Object Collections.Queue
$todo.Enqueue("$engine\engine.dll")
# Our own small FFmpeg takes the place of MSYS2's.
$ffmpeg = "$(& "$PSScriptRoot\build-folder.ps1")\ffmpeg\small"
if (-not (Test-Path "$ffmpeg\bin\avcodec-*.dll")) { & "$PSScriptRoot\build-ffmpeg.ps1" | Out-Null }
foreach ($p in $plugins) {
    Copy-Item "$ucrt\lib\gstreamer-1.0\libgst$p.dll" $lib
    $todo.Enqueue("$lib\libgst$p.dll")
}
while ($todo.Count) {
    foreach ($line in objdump -p $todo.Dequeue() | Select-String 'DLL Name: (.+)$') {
        $name = $line.Matches[0].Groups[1].Value.Trim()
        $from = "$ffmpeg\bin\$name", "$ucrt\bin\$name" | Where-Object { Test-Path $_ } | Select-Object -First 1
        if ((Test-Path "$bin\$name") -or -not $from) { continue }  # there already, or part of Windows
        Copy-Item $from $bin
        $todo.Enqueue("$bin\$name")
    }
}

# The license of every package those libraries come from.
function Get-Field($info, $field) { (($info | Select-String "^$field\s*: (.*)$").Matches[0].Groups[1].Value -replace 'spdx:', '').Trim() }
$packages = & $pacman -Qqo (Get-ChildItem $bin | Where-Object { -not (Test-Path "$ffmpeg\bin\$($_.Name)") } | ForEach-Object { "/ucrt64/bin/$($_.Name)" }) | Sort-Object -Unique
$list = foreach ($p in $packages) {
    $info = & $pacman -Qi $p
    $short = $p -replace '^mingw-w64-ucrt-x86_64-', ''
    "$short $(Get-Field $info 'Version')`n    $(Get-Field $info 'Licenses')`n    $(Get-Field $info 'URL')"
    if (Test-Path "$ucrt\share\licenses\$short") { Copy-Item "$ucrt\share\licenses\$short" "$stage\licenses\$short" -Recurse }
}
Copy-Item "$ffmpeg\COPYING.LGPLv2.1" "$stage\licenses\LGPL-2.1.txt"
$head = "FFmpeg 9.1`n    LGPL-2.1-or-later`n    https://ffmpeg.org/releases/ffmpeg-9.1.tar.xz, built by build-ffmpeg.ps1 in Fernlight's source code`n`n" +
    "The other libraries in the gstreamer folder, as built by MSYS2 (https://packages.msys2.org).`nTheir source code is at https://repo.msys2.org/mingw/sources/`nThe license texts are in this folder. LGPL-2.1.txt is for every LGPL library without a folder of its own.`n`n"
[IO.File]::WriteAllText("$stage\licenses\LIBRARIES.txt", $head + ($list -join "`n") + "`n")

$version = ([xml](Get-Content "$PSScriptRoot\app\Fernlight.csproj")).Project.PropertyGroup.Version | Where-Object { $_ }
& $iscc /Q "/DVersion=$version" "/DStage=$stage" "/DCompression=$Compression" "/O$Out" "$PSScriptRoot\installer\Fernlight.iss"
if ($LASTEXITCODE) { throw 'installer build failed' }
$setup = Get-Item "$Out\Fernlight-Setup-$version.exe"
"$($setup.FullName) ($([math]::Round($setup.Length / 1MB)) MB, $(@($packages).Count) packages, .NET $runtime)"
