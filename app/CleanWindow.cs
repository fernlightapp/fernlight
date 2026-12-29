// SPDX-License-Identifier: GPL-3.0-or-later
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace Fernlight;

/// <summary>Only the phone's picture, without a border: for OBS and other programs that capture a window. Drag it to move it, or its edges to resize it.</summary>
sealed class CleanWindow : Window
{
    [StructLayout(LayoutKind.Sequential)] struct Box { public int Left, Top, Right, Bottom; }
    [DllImport("user32")] static extern bool GetWindowRect(nint hwnd, out Box box);

    const double Smallest = 160;
    readonly Settings _settings;
    double _aspect = 1;  // width / height

    public VideoHost Video { get; } = new(passMouse: true);

    public CleanWindow(Settings settings)
    {
        _settings = settings;
        Title = "Fernlight video";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowActivated = false;  // must not interrupt a game
        Background = Brushes.Black;
        MinWidth = MinHeight = 40;
        Content = Video;
        (Left, Top) = (settings.CleanLeft, settings.CleanTop);
        SourceInitialized += (_, _) => HwndSource.FromHwnd(new WindowInteropHelper(this).Handle).AddHook(OnMessage);
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
    }

    /// <summary>Takes the picture's shape. Its longer side keeps its length when the phone is turned.</summary>
    public void Fit(double width, double height)
    {
        if (width <= 0 || height <= 0) return;
        _aspect = width / height;
        double longer = Math.Max(Smallest, _settings.CleanSize);
        (Width, Height) = _aspect > 1 ? (longer, longer / _aspect) : (longer * _aspect, longer);
        // Screens can have changed since: keep it where it can be reached.
        double left = SystemParameters.VirtualScreenLeft, top = SystemParameters.VirtualScreenTop;
        Left = Math.Clamp(Left, left, Math.Max(left, left + SystemParameters.VirtualScreenWidth - Width));
        Top = Math.Clamp(Top, top, Math.Max(top, top + SystemParameters.VirtualScreenHeight - Height));
    }

    nint OnMessage(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        switch (message)
        {
            case 0x84:  // WM_NCHITTEST: the edges resize, the rest moves
                GetWindowRect(hwnd, out var at);
                int x = (short)(lParam & 0xffff), y = (short)(lParam >> 16 & 0xffff), edge = 8;
                int column = x < at.Left + edge ? 0 : x >= at.Right - edge ? 2 : 1, row = y < at.Top + edge ? 0 : y >= at.Bottom - edge ? 2 : 1;
                handled = true;
                return (row, column) switch { (0, 0) => 13, (0, 1) => 12, (0, 2) => 14, (1, 0) => 10, (1, 2) => 11, (2, 0) => 16, (2, 1) => 15, (2, 2) => 17, _ => 2 };
            case 0xA3:  // a double click would maximize it
                handled = true;
                break;
            case 0x214:  // WM_SIZING: keep the picture's shape, so there are never black bars
                var box = Marshal.PtrToStructure<Box>(lParam);
                int side = (int)wParam;  // 1 left, 2 right, 3-5 top, 6-8 bottom
                if (side is 3 or 6) box.Right = box.Left + (int)Math.Round((box.Bottom - box.Top) * _aspect);
                else
                {
                    int height = (int)Math.Round((box.Right - box.Left) / _aspect);
                    if (side is 4 or 5) box.Top = box.Bottom - height;
                    else box.Bottom = box.Top + height;
                }
                Marshal.StructureToPtr(box, lParam, false);
                handled = true;
                return 1;
            case 0x232:  // WM_EXITSIZEMOVE
                (_settings.CleanLeft, _settings.CleanTop, _settings.CleanSize) = (Left, Top, Math.Max(ActualWidth, ActualHeight));
                _settings.Save();
                break;
        }
        return 0;
    }
}
