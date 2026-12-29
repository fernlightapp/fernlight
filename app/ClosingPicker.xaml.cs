// SPDX-License-Identifier: GPL-3.0-or-later
using System.Windows;
using System.Windows.Controls;

namespace Fernlight;

/// <summary>Starting with Windows, and what closing the window does. Used in setup and in settings.</summary>
public partial class ClosingPicker : UserControl
{
    Settings? _settings;
    bool _refreshing;  // showing the settings, not changing them

    public ClosingPicker() => InitializeComponent();

    internal Settings Settings { set { _settings = value; Refresh(); } }

    internal void Refresh()
    {
        if (_settings == null) return;
        _refreshing = true;
        WithWindows.IsChecked = Startup.On;
        ToTray.IsChecked = _settings.CloseToTray == true;
        ToEnd.IsChecked = _settings.CloseToTray == false;
        Remind.IsChecked = _settings.RemindMusic;
        _refreshing = false;
    }

    void Close_Checked(object sender, RoutedEventArgs e)
    {
        if (_refreshing) return;
        _settings!.CloseToTray = ToTray.IsChecked == true;
        _settings.Save();
    }

    void WithWindows_Changed(object sender, RoutedEventArgs e) { if (!_refreshing) Startup.On = WithWindows.IsChecked == true; }

    void Remind_Changed(object sender, RoutedEventArgs e)
    {
        if (_refreshing) return;
        _settings!.RemindMusic = Remind.IsChecked == true;
        _settings.Save();
    }
}
