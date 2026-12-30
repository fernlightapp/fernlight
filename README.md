<img src="design/fernlight-profile.png" width="96" alt="">

# Fernlight

Your iPhone's screen and music on your Windows PC. Works with AirPlay, so there's nothing to install on the phone.

Free and open source, without ads or tracking.

**[Download Fernlight](https://github.com/fernlightapp/fernlight/releases/latest)** for Windows 11 (64-bit). It should also run on Windows 10 version 1809 and later, but that hasn't been tested.

![Fernlight playing a song, with its cover filling the window](docs/pictures/music.png)

## What it does

- **Screen mirroring** with sound, up to 60 pictures per second. The window follows when you turn your phone.
- **Music** with cover art, a mini player, your own choice of speaker, and working media keys.
- **Weak Wi-Fi?** A small buffer can hide short hiccups. It's a switch, because it adds a short delay.
- **Recording** to MP4, and screenshots.
- **In games:** record, take a screenshot or change the song without leaving your game. A small card shows the song for a moment.
- **OBS:** an extra window that shows only your phone's picture.
- **Privacy:** a new device needs the PIN shown on your PC, and you can forget devices at any time.
- **Six themes**, or your Windows theme with its accent color.

![The mini player, and the card that shows the song over a game](docs/pictures/small.png)

![The six themes: Light, Dark, Ferry, Kite, Blossom and Tomato](docs/pictures/themes.png)

## Get started

1. Download the installer and run it. Windows may say **Windows protected your PC**, because the installer isn't signed: signing costs money every year. Choose **More info**, then **Run anyway**.
2. Leave the firewall option ticked. Without it, your iPhone can't connect.
3. Open Fernlight and answer its few questions.
4. **To mirror:** on your iPhone, open Control Center, tap **Screen Mirroring** and choose your PC.
   **For music only:** tap the AirPlay button in your music app and choose your PC.
5. The first time, type the PIN that Fernlight shows.

An iPad works the same way.

## Can't connect?

Click **Can't connect?** in Fernlight. It checks your PC, names what's wrong and can fix some of it.

| What happens | What to try |
|---|---|
| Your PC is in the list, but connecting fails before the PIN | Something on the PC blocks the connection. Try the next three rows. |
| You use a VPN, such as Tailscale | Quit it completely on the PC and the phone, not only disconnect. Turn off its kill switch, or allow local network access. Then restart Fernlight. |
| Windows treats your network as public | On your home network, open **Settings > Network & internet**, then your connection's properties, and choose **Private**. |
| You have another antivirus or firewall | Allow Fernlight in it. |
| Your PC isn't in the list | Use the same network for both, not a guest network or mobile data. Turn the phone's Wi-Fi off and on. |

Still stuck? Open an issue and say which Windows version and phone you have, and what the check says. The log is `engine.log` in `%LOCALAPPDATA%\Fernlight`. It may contain your phone's name. Never share `key.pem` or `paired.txt` from that folder.

## What it can't do

- Show protected video, such as Netflix or the Apple TV app.
- Play in several rooms at once (AirPlay 2 multi-room).
- Connect more than one device at a time.
- Jump to another place in a song from the PC.

## Use it with OBS

1. In Fernlight's settings, turn on **Extra window for OBS**, then start mirroring.
2. In OBS, add a **Window Capture**, choose **Fernlight video** and set the capture method to **Windows 10 (1903 and up)**.
3. For sound, add an **Application Audio Capture** and choose **Fernlight**.
4. To keep the picture in place when you turn your phone, press **Ctrl+E** on it in OBS, set the bounding box type to **Scale to inner bounds** and its size to your canvas.

Make the extra window bigger for a sharper picture, and don't minimize it.

## Your privacy

Fernlight has no account and collects nothing. Your screen and music go straight from your phone to your PC over your own network. Once a day it asks GitHub whether there is a new version, which you can switch off in the settings.
## Support it

Fernlight is free. If you like it, you can [support it on Ko-fi](https://ko-fi.com/fernlightapp).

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

If Windows Firewall asks, allow Fernlight on private networks.

## How it's made

| Folder | What's in it |
|---|---|
| `app` | The windows and settings (C#, WPF) |
| `engine` | Receives, decodes and records (C++, GStreamer) |
| `third_party` | The AirPlay library from [UxPlay](https://github.com/FDH2/UxPlay), and Fernlight's changes to it |
| `installer` | The Windows installer |
| `tests` | A pretend iPhone for testing |
| `design` | Mockups and the icon |
| `docs` | Pictures and release texts |

## License

Fernlight is licensed under the GNU General Public License, version 3 or later. See [LICENSE.txt](LICENSE.txt), and [THIRD_PARTY_NOTICES.txt](THIRD_PARTY_NOTICES.txt) for the software it uses.

Fernlight isn't made, approved or supported by Apple. AirPlay, Apple TV and iPhone are trademarks of Apple Inc.
