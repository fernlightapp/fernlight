// SPDX-License-Identifier: GPL-3.0-or-later
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace Fernlight;

public partial class SettingsWindow : Window
{
    readonly Settings _settings;
    readonly Engine _engine;
    System.Threading.Tasks.Task _smoothing = System.Threading.Tasks.Task.CompletedTask;
    bool _refreshing;  // showing the settings, not changing them

    /// <param name="colors">The main window's theme colors, which change with the theme.</param>
    internal SettingsWindow(Settings settings, Engine engine, ResourceDictionary colors)
    {
        (_settings, _engine) = (settings, engine);
        InitializeComponent();
        Resources.MergedDictionaries.Add(colors);
        Look.Settings = Ending.Settings = settings;
        Look.Changed += () => ThemeChanged?.Invoke();
        PcName.Text = settings.Name;
        Stream = "";
        ShowPicture();
        ShowDevices();
        ShowFolder();
        MaxHeight = SystemParameters.WorkArea.Height;
        Activated += (_, _) => Ending.Refresh();  // the closing screens can change the same settings
        Closed += (_, _) => SaveName();
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
    }

    public event Action? ThemeChanged, NameChanged, PictureChanged, CleanChanged, UpdatesChanged, ShortcutsRequested, AboutRequested;

    /// <summary>What the phone sends right now, as text; empty when it isn't mirroring.</summary>
    internal string Stream
    {
        set => Receiving.Text = value != "" ? $"Now {value}. Changes apply next time you connect." : "Higher is sharper, but needs faster Wi-Fi.";
    }

    internal void ShowPicture()
    {
        _refreshing = true;
        (_settings.Quality switch { 1080 => Q1080, 1440 => Q1440, _ => Q2160 }).IsChecked = true;
        (_settings.Fps == 30 ? F30 : F60).IsChecked = true;
        NewDevices.IsChecked = _settings.AllowNew;
        Clean.IsChecked = _settings.Clean;
        News.IsChecked = _settings.CheckUpdates;
        NewSongs.IsChecked = _settings.ShowNewSongs;
        Smooth.IsChecked = _settings.Smooth;
        _refreshing = false;
    }

    void Picture_Changed(object sender, RoutedEventArgs e)
    {
        if (_refreshing) return;
        _settings.Quality = Q1080.IsChecked == true ? 1080 : Q1440.IsChecked == true ? 1440 : 2160;
        _settings.Fps = F30.IsChecked == true ? 30 : 60;
        _settings.Save();
        PictureChanged?.Invoke();
    }

    /// <summary>Lists the remembered devices, each with a button to forget it.</summary>
    internal void ShowDevices()
    {
        Devices.Children.Clear();
        foreach (var (id, name) in _engine.Devices())
        {
            var remove = new Button { Style = (Style)FindResource("WordButton"), Content = "Forget", FontSize = 14 };
            AutomationProperties.SetName(remove, $"Forget {name}");
            remove.Click += (_, _) => { _engine.Forget(id); ShowDevices(); };
            var row = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
            DockPanel.SetDock(remove, Dock.Right);
            row.Children.Add(remove);
            row.Children.Add(new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
            Devices.Children.Add(row);
        }
    }

    void NewDevices_Changed(object sender, RoutedEventArgs e)
    {
        if (_refreshing) return;
        _settings.AllowNew = NewDevices.IsChecked == true;
        _settings.Save();
        _engine.AllowNew(_settings.AllowNew);
    }

    void Clean_Changed(object sender, RoutedEventArgs e)
    {
        if (_refreshing) return;
        _settings.Clean = Clean.IsChecked == true;
        _settings.Save();
        CleanChanged?.Invoke();
    }

    void Smooth_Changed(object sender, RoutedEventArgs e)
    {
        if (_refreshing) return;
        bool smooth = _settings.Smooth = Smooth.IsChecked == true;
        _settings.Save();
        _smoothing = _smoothing.ContinueWith(_ => _engine.SetSmooth(smooth), System.Threading.Tasks.TaskScheduler.Default);  // in the order of the clicks
    }

    void NewSongs_Changed(object sender, RoutedEventArgs e)
    {
        if (_refreshing) return;
        _settings.ShowNewSongs = NewSongs.IsChecked == true;
        _settings.Save();
    }

    void News_Changed(object sender, RoutedEventArgs e)
    {
        if (_refreshing) return;
        _settings.CheckUpdates = News.IsChecked == true;
        _settings.Save();
        UpdatesChanged?.Invoke();
    }

    void Shortcuts_Click(object sender, RoutedEventArgs e) => ShortcutsRequested?.Invoke();

    void About_Click(object sender, RoutedEventArgs e) => AboutRequested?.Invoke();

    void ShowFolder() => Folder.Text = (string)(Folder.ToolTip = _settings.FilesFolder());

    void Folder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Choose where recordings and screenshots go" };
        if (System.IO.Directory.Exists(_settings.FilesFolder())) dialog.InitialDirectory = _settings.FilesFolder();
        if (dialog.ShowDialog(this) != true) return;
        _settings.Folder = dialog.FolderName;
        _settings.Save();
        ShowFolder();
    }

    void PcName_Done(object sender, KeyboardFocusChangedEventArgs e) => SaveName();
    void PcName_KeyDown(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) SaveName(); }

    void SaveName()
    {
        string old = _settings.Name;
        _settings.Name = PcName.Text;
        PcName.Text = _settings.Name;
        if (_settings.Name == old) return;
        _settings.Save();
        NameChanged?.Invoke();
    }
}
