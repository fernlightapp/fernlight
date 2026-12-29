// SPDX-License-Identifier: GPL-3.0-or-later
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace Fernlight;

/// <summary>The keyboard's media keys, and the song in Windows' own Now Playing panel. Active only while a phone plays music.</summary>
sealed class MediaKeys
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void ButtonFn(nint user, int button);
    [DllImport("engine")] static extern nint fernlight_media_create(nint hwnd, ButtonFn onButton, nint user);
    [DllImport("engine")]
    static extern void fernlight_media_set(nint m, int state, [MarshalAs(UnmanagedType.LPUTF8Str)] string title,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string artist, [MarshalAs(UnmanagedType.LPUTF8Str)] string album);
    [DllImport("engine")] static extern void fernlight_media_cover(nint m, byte[]? data, int size);
    [DllImport("engine")] static extern void fernlight_media_destroy(nint m);

    readonly Player _player;
    readonly ButtonFn _callback;  // kept in a field so it isn't collected while Windows uses it
    nint _handle;
    bool _active;

    public MediaKeys(Player player, nint window, Dispatcher dispatcher)
    {
        _player = player;
        _callback = (_, button) => dispatcher.BeginInvoke(() => Press(button));
        _handle = fernlight_media_create(window, _callback, 0);
        player.PropertyChanged += OnChanged;
    }

    /// <summary>The user pressed a media key, or a button in Windows' panel.</summary>
    public event Action? Pressed;

    public bool Active
    {
        get => _active;
        set
        {
            if (_active == value) return;
            _active = value;
            if (value) fernlight_media_cover(_handle, _player.CoverData, _player.CoverData?.Length ?? 0);
            Show();
        }
    }

    public void Close()
    {
        _player.PropertyChanged -= OnChanged;
        fernlight_media_destroy(Interlocked.Exchange(ref _handle, 0));
    }

    void OnChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!_active) return;
        if (e.PropertyName is nameof(Player.Title) or nameof(Player.Playing)) Show();
        else if (e.PropertyName == nameof(Player.Cover)) fernlight_media_cover(_handle, _player.CoverData, _player.CoverData?.Length ?? 0);
    }

    void Show() => fernlight_media_set(_handle, !_active ? 0 : _player.Playing ? 2 : 1, _player.Title, _player.Artist, _player.Album);

    internal void Press(int button)
    {
        if (!_active) return;
        switch (button)
        {
            case 1: if (!_player.Playing) _player.PlayPause(); break;
            case 2: if (_player.Playing) _player.PlayPause(); break;
            case 3: _player.Next(); break;
            case 4: _player.Previous(); break;
        }
        Pressed?.Invoke();
    }
}
