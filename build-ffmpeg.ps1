# Builds a small FFmpeg for the installer, with only what Fernlight uses. MSYS2's own needs about 100 more libraries.
# Its version must be the one that MSYS2's gst-libav was built with.
# Needs: pacman -S --needed make mingw-w64-ucrt-x86_64-nasm
param([string]$Out = "$(& "$PSScriptRoot\build-folder.ps1")\ffmpeg")
$ErrorActionPreference = 'Stop'
$version = '9.1'
$sha256 = '1A4D394AE63D190A526CD052EB4415C156B5C5E2DF37EFAB41A7DE0B8FDE2433'  # checked against FFmpeg's signature
$archive = "$Out\ffmpeg-$version.tar.xz"

New-Item -ItemType Directory -Force $Out | Out-Null
if (-not (Test-Path $archive)) {
    [Net.ServicePointManager]::SecurityProtocol = 'Tls12'
    (New-Object Net.WebClient).DownloadFile("https://ffmpeg.org/releases/ffmpeg-$version.tar.xz", $archive)
}
if ((Get-FileHash $archive).Hash -ne $sha256) { throw "$archive is not the expected file" }

$options = @(
    '--prefix=../small', '--enable-shared', '--disable-static', '--disable-programs', '--disable-doc', '--disable-debug',
    '--disable-autodetect', '--disable-network', '--enable-w32threads', '--disable-everything',
    '--enable-decoder=aac,alac,h264', '--enable-encoder=aac', '--enable-parser=aac,h264', '--extra-ldflags=-static-libgcc'
) -join ' '
$script = @"
set -e
cd "`$(cygpath -u '$Out')"
rm -rf "ffmpeg-$version" small
tar xf "ffmpeg-$version.tar.xz"
cd "ffmpeg-$version"
./configure $options > ../configure.log 2>&1 || { tail -20 ../configure.log; exit 1; }
make -j8 > ../make.log 2>&1 || { tail -20 ../make.log; exit 1; }
make install > ../install.log 2>&1
cp COPYING.LGPLv2.1 ../small/
"@
[IO.File]::WriteAllText("$Out\build.sh", $script.Replace("`r`n", "`n"))
$env:MSYSTEM = 'UCRT64'
$env:CHERE_INVOKING = '1'
# Git's cmp and diff stand in for MSYS2's, if those aren't installed.
$env:MSYS2_PATH_TYPE = 'inherit'
if (Test-Path "$env:ProgramFiles\Git\usr\bin\cmp.exe") { $env:PATH = "$env:PATH;$env:ProgramFiles\Git\usr\bin" }
& C:\msys64\usr\bin\bash.exe -l "$Out\build.sh"
if ($LASTEXITCODE) { throw 'ffmpeg build failed' }
Get-ChildItem "$Out\small\bin" -Filter *.dll | ForEach-Object { "$($_.Name) $([math]::Round($_.Length / 1KB)) KB" }
