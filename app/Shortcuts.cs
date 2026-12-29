// SPDX-License-Identifier: GPL-3.0-or-later
using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Interop;

namespace Fernlight;

enum Shortcut { PlayPause, Next, Previous, Louder, Quieter, ShowSong, Record, Screenshot }

/// <summary>A key with the ones held down with it. Written like "Ctrl+Alt+P"; empty is none.</summary>
readonly record struct Combo(ModifierKeys Held, Key Key)
{
    [DllImport("user32")] static extern uint MapVirtualKeyW(uint code, uint type);

    public bool None => Key == Key.None;
    public uint Code => (uint)KeyInterop.VirtualKeyFromKey(Key);

    /// <summary>Whether it can be taken from other programs without getting in the way of typing.</summary>
    public bool Fits => !Held.HasFlag(ModifierKeys.Windows) && Key != Key.F12 &&  // Windows keeps these for itself
        (Held.HasFlag(ModifierKeys.Control) || Held.HasFlag(ModifierKeys.Alt) || Key is >= Key.F1 and <= Key.F24);

    public static Combo Parse(string text)
    {
        var held = ModifierKeys.None;
        string[] parts = text.Split('+');
        foreach (string part in parts[..^1])
            held |= part switch { "Ctrl" => ModifierKeys.Control, "Alt" => ModifierKeys.Alt, "Shift" => ModifierKeys.Shift, _ => ModifierKeys.None };
        return Enum.TryParse(parts[^1], out Key key) && Enum.IsDefined(key) && new Combo(held, key) is { Fits: true } combo ? combo : default;
    }

    public override string ToString() => None ? "" : string.Join('+', [.. HeldNames(Held), Key.ToString()]);

    public string Shown => None ? "None" : string.Join(" + ", [.. HeldNames(Held), KeyName()]);

    public static IEnumerable<string> HeldNames(ModifierKeys held)
    {
        if (held.HasFlag(ModifierKeys.Control)) yield return "Ctrl";
        if (held.HasFlag(ModifierKeys.Alt)) yield return "Alt";
        if (held.HasFlag(ModifierKeys.Shift)) yield return "Shift";
    }

    string KeyName()
    {
        switch (Key)
        {
            case Key.PageUp: return "Page Up";
            case Key.PageDown: return "Page Down";
            case Key.Enter: return "Enter";
            case >= Key.NumPad0 and <= Key.NumPad9: return $"Num {Key - Key.NumPad0}";
            case >= Key.D0 and <= Key.D9: return $"{Key - Key.D0}";
        }
        string name = Key.ToString();
        uint letter = name.StartsWith("Oem") ? MapVirtualKeyW(Code, 2) & 0xffff : 0;  // what this keyboard prints on it
        return letter > 32 ? ((char)letter).ToString() : name;
    }
}

/// <summary>
/// Shortcuts that work while another program, like a game, has the keyboard. Windows hands them over; nothing listens in on
/// the typing or touches the game. Each is only taken while it does something.
/// </summary>
sealed class Shortcuts
{
    [DllImport("user32", SetLastError = true)] static extern bool RegisterHotKey(nint hwnd, int id, uint held, uint key);
    [DllImport("user32")] static extern bool UnregisterHotKey(nint hwnd, int id);

    public static readonly (Shortcut Id, string Name, string Keys)[] All =
    [
        (Shortcut.PlayPause, "Play or pause", "Ctrl+Alt+P"),
        (Shortcut.Next, "Next song", "Ctrl+Alt+Right"),
        (Shortcut.Previous, "Previous song", "Ctrl+Alt+Left"),
        (Shortcut.Louder, "Volume up", "Ctrl+Alt+Up"),
        (Shortcut.Quieter, "Volume down", "Ctrl+Alt+Down"),
        (Shortcut.ShowSong, "Show the song", "Ctrl+Alt+I"),
        (Shortcut.Record, "Start or stop recording", "Ctrl+Alt+R"),
        (Shortcut.Screenshot, "Screenshot", "Ctrl+Alt+S"),
    ];

    public static bool ForMusic(Shortcut id) => id is not (Shortcut.Record or Shortcut.Screenshot);

    const int TestId = 100;
    readonly Settings _settings;
    readonly HwndSource _window;  // never visible, only gets the messages
    readonly Dictionary<Shortcut, Combo> _taken = [];
    bool _music, _mirroring, _paused;

    public Shortcuts(Settings settings)
    {
        _settings = settings;
        _window = new HwndSource(new HwndSourceParameters("Fernlight shortcut keys") { ParentWindow = -3, WindowStyle = 0 });
        _window.AddHook(OnMessage);
    }

    public event Action<Shortcut>? Pressed;

    /// <summary>Lets go of all keys, while the user is choosing new ones.</summary>
    public bool Paused { set { _paused = value; Update(); } }

    public Combo Keys(Shortcut id) => Combo.Parse(_settings.Shortcuts.TryGetValue(id.ToString(), out string? keys) ? keys : All.First(s => s.Id == id).Keys);

    /// <summary>Sets the keys for a shortcut. Another shortcut that had them loses them.</summary>
    public void Change(Shortcut id, Combo keys)
    {
        foreach (var other in All)
            if (other.Id != id && !keys.None && Keys(other.Id) == keys) _settings.Shortcuts[other.Id.ToString()] = "";
        _settings.Shortcuts[id.ToString()] = keys.ToString();
        _settings.Save();
        Update();
    }

    public void Reset()
    {
        _settings.Shortcuts.Clear();
        _settings.Save();
        Update();
    }

    /// <summary>Whether another program has these keys already.</summary>
    public bool InUse(Combo keys)
    {
        if (keys.None || _taken.ContainsValue(keys)) return false;
        if (!RegisterHotKey(_window.Handle, TestId, (uint)keys.Held, keys.Code)) return true;
        UnregisterHotKey(_window.Handle, TestId);
        return false;
    }

    public void Use(bool music, bool mirroring)
    {
        (_music, _mirroring) = (music, mirroring);
        Update();
    }

    Combo Wanted(Shortcut id)
    {
        bool useful = id switch
        {
            Shortcut.Record or Shortcut.Screenshot => _mirroring,
            Shortcut.Louder or Shortcut.Quieter => _music || _mirroring,
            _ => _music && !_mirroring,
        };
        return useful && _settings.UseShortcuts && (_settings.MusicShortcuts || !ForMusic(id)) && !_paused ? Keys(id) : default;
    }

    public void Update()
    {
        foreach (var (id, _, _) in All)
        {
            var wanted = Wanted(id);
            if (_taken.GetValueOrDefault(id) == wanted) continue;
            if (_taken.Remove(id)) UnregisterHotKey(_window.Handle, (int)id);
        }
        // Only now, so that two shortcuts can trade keys.
        foreach (var (id, _, _) in All)
        {
            var wanted = Wanted(id);
            if (wanted.None || _taken.ContainsKey(id)) continue;
            uint once = id is Shortcut.Louder or Shortcut.Quieter ? 0 : 0x4000u;  // MOD_NOREPEAT
            if (RegisterHotKey(_window.Handle, (int)id, (uint)wanted.Held | once, wanted.Code)) _taken[id] = wanted;
        }
    }

    public void Close()
    {
        Use(false, false);
        _window.Dispose();
    }

    nint OnMessage(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == 0x312 && _taken.ContainsKey((Shortcut)(int)wParam)) Pressed?.Invoke((Shortcut)(int)wParam);  // WM_HOTKEY
        return 0;
    }
}
