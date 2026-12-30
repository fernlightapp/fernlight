// SPDX-License-Identifier: GPL-3.0-or-later
using System.IO;
using System.Text.Json;

namespace Fernlight;

/// <summary>What Fernlight remembers between runs, in settings.json.</summary>
sealed class Settings
{
    public double Volume { get; set; } = 1;
    /// <summary>The chosen speaker's id; empty follows Windows.</summary>
    public string Output { get; set; } = "";
    /// <summary>
    /// A phone is using this PC for music. If this is still set at the next start, the phone was never switched back:
    /// it then plays silently, and can't reconnect until its user picks another speaker first.
    /// </summary>
    public bool HeldByPhone { get; set; }
    public bool SetupDone { get; set; }
    /// <summary>The theme's name; empty uses Windows' own look.</summary>
    public string Theme { get; set; } = "";
    /// <summary>What closing the window does: true keeps Fernlight in the tray, false ends it, null hasn't been chosen.</summary>
    public bool? CloseToTray { get; set; }
    /// <summary>Show how to switch the music back when closing while a phone plays here.</summary>
    public bool RemindMusic { get; set; } = true;
    /// <summary>The picture height to ask the phone for: 1080, 1440 or 2160.</summary>
    public int Quality { get; set; } = 1440;
    public int Fps { get; set; } = 60;
    /// <summary>Whether devices that Fernlight doesn't know get a PIN.</summary>
    public bool AllowNew { get; set; } = true;

    /// <summary>The screen to describe to the phone. It decides what it really sends.</summary>
    public (int Width, int Height) Screen() => (Quality * 16 / 9, Quality);
    /// <summary>Where recordings and screenshots go; empty is Fernlight's folder in Videos.</summary>
    public string Folder { get; set; } = "";
    public string FilesFolder() => Folder != "" ? Folder : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "Fernlight");
    /// <summary>Show the picture in a window of its own as well, for OBS.</summary>
    public bool Clean { get; set; }
    /// <summary>Where that window was, and how long its longer side.</summary>
    public double CleanLeft { get; set; } = 60;
    public double CleanTop { get; set; } = 60;
    public double CleanSize { get; set; } = 720;
    public bool CheckUpdates { get; set; } = true;
    /// <summary>The new version that the user doesn't want to hear about again.</summary>
    public string SkippedVersion { get; set; } = "";
    public bool UseShortcuts { get; set; } = true;
    /// <summary>Also the ones for music. Most keyboards have media keys for that.</summary>
    public bool MusicShortcuts { get; set; }
    /// <summary>Show each new song at the top right, also when it starts by itself.</summary>
    public bool ShowNewSongs { get; set; }
    /// <summary>A small buffer: hides short hiccups, for a little more delay.</summary>
    public bool Smooth { get; set; }
    /// <summary>The shortcuts with other keys than the original ones; empty means none.</summary>
    public Dictionary<string, string> Shortcuts { get; set; } = [];
    /// <summary>What the phone calls this PC.</summary>
    public string Name { get => _name; set => _name = CleanName(value); }

    string _name = CleanName("");

    /// <summary>A name the phone can show. This PC's own name stands in for an empty one.</summary>
    public static string CleanName(string? name)
    {
        name = new string([.. (name ?? "").Where(c => !char.IsControl(c))]).Trim();
        if (name.Length > 30) name = name[..(char.IsHighSurrogate(name[29]) ? 29 : 30)].Trim();
        return name != "" ? name : Environment.MachineName;
    }

    string _path = "";

    public static Settings Load(string folder)
    {
        string path = Path.Combine(folder, "settings.json");
        Settings? s = null;
        try { s = JsonSerializer.Deserialize<Settings>(File.ReadAllText(path)); }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { }  // first run, or damaged: start fresh
        s ??= new Settings();
        s.Volume = double.IsFinite(s.Volume) ? Math.Clamp(s.Volume, 0, 1) : 1;
        s.Output ??= "";
        s.Theme ??= "";
        s.Folder ??= "";
        s.SkippedVersion ??= "";
        s.Shortcuts ??= [];
        foreach (var (id, keys) in s.Shortcuts) if (keys == null) s.Shortcuts.Remove(id);
        s.CleanSize = Math.Clamp(s.CleanSize, 100, 8000);
        if (s.Quality is not (1080 or 1440 or 2160)) s.Quality = 1440;
        if (s.Fps is not (30 or 60)) s.Fps = 60;
        s._path = path;
        return s;
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.WriteAllText(_path + ".new", JsonSerializer.Serialize(this));
            File.Move(_path + ".new", _path, overwrite: true);  // never leaves a half-written file
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }  // not worth interrupting the music for
    }
}
