// SPDX-License-Identifier: GPL-3.0-or-later
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using Forms = System.Windows.Forms;

namespace Fernlight;

/// <summary>Fernlight's icon next to the clock. A click opens the window, a right click opens the menu.</summary>
sealed class TrayIcon : IDisposable
{
    [DllImport("user32")] static extern bool SetForegroundWindow(nint hwnd);

    readonly Forms.NotifyIcon _icon;
    readonly ContextMenu _menu;
    readonly HwndSource _front = new(new HwndSourceParameters("Fernlight tray", 0, 0) { WindowStyle = unchecked((int)0x80000000) });  // never visible

    public TrayIcon(ResourceDictionary colors, Action open, Action settings, Action quit)
    {
        _menu = new ContextMenu { Placement = PlacementMode.MousePoint, Style = (Style)Application.Current.FindResource("Menu") };
        _menu.Resources.MergedDictionaries.Add(colors);
        Add("Open Fernlight", open);
        Add("Settings", settings);
        Add("Quit Fernlight", quit);

        using var picture = Application.GetResourceStream(new Uri("pack://application:,,,/Fernlight.ico")).Stream;
        _icon = new Forms.NotifyIcon
        {
            Icon = new System.Drawing.Icon(picture, Forms.SystemInformation.SmallIconSize),
            Text = "Fernlight",
            Visible = true,
        };
        _icon.MouseClick += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Left) open();
            else if (e.Button == Forms.MouseButtons.Right)
            {
                // A click elsewhere closes the menu only if Fernlight was in front when it opened.
                SetForegroundWindow(_front.Handle);
                _menu.IsOpen = true;
            }
        };
    }

    void Add(string text, Action action)
    {
        var item = new MenuItem { Header = text, Style = (Style)Application.Current.FindResource("MenuRow") };
        item.Click += (_, _) => action();
        _menu.Items.Add(item);
    }

    public void Dispose()
    {
        _menu.IsOpen = false;
        _icon.Dispose();
        _front.Dispose();
    }
}
