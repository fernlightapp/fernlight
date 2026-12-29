<img src="design/fernlight-profile.png" width="96" alt="">

# Fernlight

Your iPhone's screen and music on your Windows PC. Works with AirPlay.

Fernlight is free and open source, has no ads and doesn't track you. It is still being tested, and there is no ready-made download yet.

## What it does

- **Screen mirroring** with sound, up to 60 pictures per second. The window follows when you turn your phone.
- **Music** with cover art, a mini player, your own choice of speaker, and working media keys.
- **Recording** to MP4, and screenshots.
- **Shortcuts in games:** record or take a screenshot without leaving your game. Shortcuts for music can be switched on too.
- **An extra window for OBS** that shows only the picture. Not tried with OBS itself yet.
- **Privacy:** a new device needs the PIN shown on your PC, and you can forget devices at any time. Once a day, Fernlight asks GitHub whether there is a new version, which you can switch off.
- **Six themes**, or your Windows theme with its accent color.

It doesn't need Apple's Bonjour.

## What it can't do

- Show protected video, such as Netflix or the Apple TV app.
- Play in several rooms at once (AirPlay 2 multi-room).
- Connect more than one device at a time.
- Jump to another place in a song from the PC.

## Build it yourself

You need Windows 11, the [.NET 10 SDK](https://dotnet.microsoft.com/download) and [MSYS2](https://www.msys2.org) in its usual folder, `C:\msys64`.

1. In the **MSYS2 UCRT64** window, install the engine's tools:

   ```sh
   pacman -S --needed mingw-w64-ucrt-x86_64-{gcc,cmake,ninja,pkgconf,openssl,libplist,gstreamer,gst-plugins-base,gst-plugins-good,gst-plugins-bad,gst-libav}
   ```

2. In PowerShell, in this folder:

   ```powershell
   powershell -ExecutionPolicy Bypass -File build-engine.ps1
   powershell -ExecutionPolicy Bypass -File start-fernlight.ps1
   ```

The builds go to `C:\fernlight-build`. To use another folder, put its path in a file called `build-folder.txt`.

To make an installer, get [Inno Setup 7](https://jrsoftware.org/isinfo.php), plus the packages `make` and `mingw-w64-ucrt-x86_64-nasm` from MSYS2, and run `build-installer.ps1`. It also builds a small FFmpeg from its source. It needs no other downloads on the PC it's used on, and keeps its settings in `%LOCALAPPDATA%\Fernlight`.

If Windows Firewall asks, allow Fernlight on private networks. Without that, your iPhone can't find the PC.

## Support it

Fernlight is free. If you like it, you can [support it on Ko-fi](https://ko-fi.com/fernlightapp).

## How it's made

| Folder | What's in it |
|---|---|
| `app` | The windows and settings (C#, WPF) |
| `engine` | Receives, decodes and records (C++, GStreamer) |
| `third_party` | The AirPlay library from [UxPlay](https://github.com/FDH2/UxPlay), and Fernlight's changes to it |
| `installer` | The Windows installer |
| `tests` | A pretend iPhone for testing |
| `design` | Mockups and the icon |

## License

Fernlight is licensed under the GNU General Public License, version 3 or later. See [LICENSE.txt](LICENSE.txt), and [THIRD_PARTY_NOTICES.txt](THIRD_PARTY_NOTICES.txt) for the software it uses.

Fernlight isn't made, approved or supported by Apple. AirPlay, Apple TV and iPhone are trademarks of Apple Inc.
