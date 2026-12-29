// SPDX-License-Identifier: GPL-3.0-or-later
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace Fernlight;

/// <summary>Shows the shortcuts and lets the user press new keys for them.</summary>
public partial class ShortcutsWindow : Window
{
    const string Help = "Click a shortcut, then press the new keys.";
    readonly Settings _settings;
    readonly Shortcuts _shortcuts;
    readonly bool _ready;
    Shortcut? _choosing;

    internal ShortcutsWindow(Settings settings, Shortcuts shortcuts, ResourceDictionary colors)
    {
        (_settings, _shortcuts) = (settings, shortcuts);
        InitializeComponent();
        Resources.MergedDictionaries.Add(colors);
        On.IsChecked = settings.UseShortcuts;
        ForMusic.IsChecked = settings.MusicShortcuts;
        MaxHeight = SystemParameters.WorkArea.Height;
        ShowKeys(Help);
        Deactivated += (_, _) => Choose(null);
        Closed += (_, _) => _shortcuts.Paused = false;
        _ready = true;
    }

    void ShowKeys(string hint)
    {
        Rows.Children.Clear();
        foreach (var (id, name, _) in Shortcuts.All)
        {
            if (Shortcuts.ForMusic(id) && !_settings.MusicShortcuts) continue;
            var keys = _shortcuts.Keys(id);
            bool choosing = _choosing == id;
            var button = new Button { Style = (Style)FindResource(choosing ? "GoButton" : "WordButton"), Content = choosing ? "Press the keys" : keys.Shown, FontSize = 14, MinWidth = 150 };
            AutomationProperties.SetName(button, $"{name}: {button.Content}");
            button.Click += (_, _) => Choose(choosing ? null : id);
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            DockPanel.SetDock(button, Dock.Right);
            row.Children.Add(button);
            var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            words.Children.Add(new TextBlock { Text = name });
            if (!choosing && _shortcuts.InUse(keys)) words.Children.Add(new TextBlock { Text = "Another program uses these keys. Choose others.", Style = (Style)FindResource("Small") });
            row.Children.Add(words);
            Rows.Children.Add(row);
        }
        Hint.Text = hint;
    }

    void Choose(Shortcut? id)
    {
        if (_choosing == id) return;
        _choosing = id;
        _shortcuts.Paused = id != null;  // or the old keys would never arrive here
        ShowKeys(id == null ? Help : "Hold Ctrl or Alt and press a key, or use a function key. Backspace removes the shortcut, Esc keeps it as it was.");
        Focus();
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (_choosing is not { } id)
        {
            if (key == Key.Escape) Close();
            return;
        }
        e.Handled = true;
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin or
            Key.ImeProcessed or Key.DeadCharProcessed) return;  // more is coming
        var keys = new Combo(Keyboard.Modifiers, key);
        if (key == Key.Escape) Choose(null);
        else if (key == Key.Back && !keys.Fits) Set(id, default);
        else if (keys.Fits) Set(id, keys);
        else Hint.Text = "Those keys can't be used, because games and typing need them. Hold Ctrl or Alt as well.";
    }

    void Set(Shortcut id, Combo keys)
    {
        var other = Shortcuts.All.FirstOrDefault(s => s.Id != id && !keys.None && _shortcuts.Keys(s.Id) == keys);
        _shortcuts.Change(id, keys);
        Choose(null);
        if (other.Name != null) Hint.Text = $"“{other.Name}” used those keys and has none now.";
    }

    void On_Changed(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        _settings.UseShortcuts = On.IsChecked == true;
        _settings.Save();
        _shortcuts.Update();
    }

    void ForMusic_Changed(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        _settings.MusicShortcuts = ForMusic.IsChecked == true;
        _settings.Save();
        _shortcuts.Update();
        Choose(null);
        ShowKeys(Help);
    }

    void Reset_Click(object sender, RoutedEventArgs e)
    {
        Choose(null);
        _shortcuts.Reset();
        ShowKeys(Help);
    }
}
