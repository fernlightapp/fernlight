// SPDX-License-Identifier: GPL-3.0-or-later
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Fernlight;

public partial class Overlay : Window
{
    [StructLayout(LayoutKind.Sequential)] struct Box { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct MonitorInfo { public int Size; public Box Whole, Work; public uint Flags; }
    [DllImport("user32")] static extern nint GetForegroundWindow();
    [DllImport("user32")] static extern nint MonitorFromWindow(nint hwnd, uint flags);
    [DllImport("user32")] static extern bool GetMonitorInfoW(nint monitor, ref MonitorInfo info);
    [DllImport("user32")] static extern bool GetWindowRect(nint hwnd, out Box box);
    [DllImport("user32")] static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32")] static extern int GetWindowLongW(nint hwnd, int index);
    [DllImport("user32")] static extern int SetWindowLongW(nint hwnd, int index, int value);

    readonly Player _player;
    readonly DispatcherTimer _time = new() { Interval = TimeSpan.FromSeconds(3) };
    nint _hwnd, _near;

    internal Overlay(Player player, ResourceDictionary theme)
    {
        InitializeComponent();
        Resources.MergedDictionaries.Add(theme);
        DataContext = _player = player;
        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            // Click-through, never active, and not in Alt+Tab.
            _ = SetWindowLongW(_hwnd, -20, GetWindowLongW(_hwnd, -20) | 0x20 | 0x08000000 | 0x80);
        };
        SizeChanged += (_, _) => Place();
        player.PropertyChanged += OnPlayer;
        Closed += (_, _) => player.PropertyChanged -= OnPlayer;
        _time.Tick += (_, _) => { _time.Stop(); Fade(Card); Fade(Note); };
    }

    /// <summary>The song, for a moment; with the volume when that's what changed.</summary>
    public void ShowSong(double? volume = null)
    {
        Loudness.Visibility = volume != null ? Visibility.Visible : Visibility.Collapsed;
        Time.Visibility = volume != null ? Visibility.Collapsed : Visibility.Visible;
        LoudnessText.Text = $"Volume {volume:0}%";
        LoudnessBar.RenderTransform = new ScaleTransform((volume ?? 0) / 100, 1);
        ShowState();
        Hide(Note);
        Reveal(Card);
    }

    public void ShowNote(string text)
    {
        NoteText.Text = text;
        Hide(Card);
        Reveal(Note);
    }

    /// <summary>The recording's time, near this window until it's null.</summary>
    public void ShowRecording(string? time, nint near)
    {
        _near = time != null ? near : 0;
        if (time != null) SignTime.Text = time;
        if (time != null == Sign.IsVisible) return;
        Sign.Visibility = time != null ? Visibility.Visible : Visibility.Collapsed;
        ShowOrHide();
    }

    void OnPlayer(object? sender, PropertyChangedEventArgs e) { if (e.PropertyName == nameof(Player.Playing)) ShowState(); }

    void ShowState() => State.Data = Geometry.Parse(_player.Playing ? "M7 4l13 8-13 8z" : "M6 4h4v16H6zM14 4h4v16h-4z");

    void Reveal(FrameworkElement part)
    {
        part.BeginAnimation(OpacityProperty, null);
        part.Opacity = 1;
        part.Visibility = Visibility.Visible;
        ShowOrHide();
        _time.Stop();
        _time.Start();
    }

    void Fade(FrameworkElement part)
    {
        if (part.Visibility != Visibility.Visible) return;
        var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(SystemParameters.ClientAreaAnimation ? 250 : 0));
        fade.Completed += (_, _) =>
        {
            if (_time.IsEnabled) return;  // shown again meanwhile
            Hide(part);
            ShowOrHide();
        };
        part.BeginAnimation(OpacityProperty, fade);
    }

    static void Hide(FrameworkElement part) => part.Visibility = Visibility.Collapsed;

    void ShowOrHide()
    {
        if (Sign.Visibility != Visibility.Visible && Note.Visibility != Visibility.Visible && Card.Visibility != Visibility.Visible)
        {
            Hide();
            return;
        }
        Show();
        Place();
    }

    /// <summary>Goes to the top right of the screen that the game is on.</summary>
    void Place()
    {
        if (_hwnd == 0 || !IsVisible) return;
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfoW(MonitorFromWindow(_near != 0 ? _near : GetForegroundWindow(), 1), ref info)) return;
        const uint keepSize = 1, noActivate = 0x10;
        SetWindowPos(_hwnd, -1, info.Whole.Left, info.Whole.Top, 0, 0, keepSize | noActivate);  // that screen's scaling can change the size
        if (!GetWindowRect(_hwnd, out var box)) return;
        int gap = (int)(24 * VisualTreeHelper.GetDpi(this).DpiScaleX);
        SetWindowPos(_hwnd, -1, info.Whole.Right - (box.Right - box.Left) - gap, info.Whole.Top + gap, 0, 0, keepSize | noActivate);
    }
}
