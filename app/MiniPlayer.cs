// SPDX-License-Identifier: GPL-3.0-or-later
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace Fernlight;

/// <summary>A small player that stays above other windows. Drag it anywhere.</summary>
sealed class MiniPlayer : Window
{
    [DllImport("dwmapi")] static extern int DwmSetWindowAttribute(nint hwnd, int attribute, in int value, int size);

    readonly PlayerView _view = new() { Compact = true };

    public MiniPlayer(Player player, Sound sound, ResourceDictionary theme)
    {
        Title = "Fernlight mini player";
        (Width, Height) = (456, 120);
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        Topmost = UseLayoutRounding = true;
        Background = Brushes.Black;
        FontFamily = (FontFamily)FindResource("Body");
        Resources = theme;
        DataContext = player;
        Content = _view;
        _view.Sound = sound;
        Rect area = SystemParameters.WorkArea;
        (Left, Top) = (area.Right - Width - 16, area.Bottom - Height - 16);
        SourceInitialized += (_, _) => _ = DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, 33, 2, 4);  // rounded corners
        MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) DragMove(); };
        _view.CloseRequested += Close;
    }

    public event Action FullRequested { add => _view.SwitchRequested += value; remove => _view.SwitchRequested -= value; }
}
