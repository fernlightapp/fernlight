// SPDX-License-Identifier: GPL-3.0-or-later
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Fernlight;

/// <summary>The six themes, and following Windows. Used in setup and in settings.</summary>
public partial class ThemePicker : UserControl
{
    Settings? _settings;
    bool _refreshing;  // showing the settings, not changing them

    public ThemePicker()
    {
        InitializeComponent();
        Tiles.ItemsSource = Themes.All;
        Loaded += (_, _) => Refresh();
    }

    public event Action? Changed;

    internal Settings Settings { set { _settings = value; Refresh(); } }

    void Refresh()
    {
        if (_settings == null) return;
        _refreshing = true;
        Match.IsChecked = _settings.Theme == "";
        string shown = Themes.Find(_settings.Theme).Name;
        for (int i = 0; i < Tiles.Items.Count; i++)
            if (Tiles.ItemContainerGenerator.ContainerFromIndex(i) is ContentPresenter p && VisualTreeHelper.GetChildrenCount(p) > 0 &&
                VisualTreeHelper.GetChild(p, 0) is RadioButton tile)
                tile.IsChecked = Themes.All[i].Name == shown;
        _refreshing = false;
    }

    void Theme_Checked(object sender, RoutedEventArgs e) => Choose(((Theme)((FrameworkElement)sender).DataContext).Name);

    void Match_Changed(object sender, RoutedEventArgs e) => Choose(Match.IsChecked == true ? "" : Themes.Nearest().Name);

    void Choose(string name)
    {
        if (_refreshing) return;
        _settings!.Theme = name;
        _settings.Save();
        Changed?.Invoke();
        Refresh();
    }
}
