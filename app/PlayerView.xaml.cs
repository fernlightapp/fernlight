// SPDX-License-Identifier: GPL-3.0-or-later
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace Fernlight;

public partial class PlayerView : UserControl
{
    bool _compact;
    DateTime _soundClosed;

    public PlayerView()
    {
        InitializeComponent();
        SizeChanged += (_, _) => Arrange();
        IsVisibleChanged += (_, _) => SoundPopup.IsOpen = false;
        // The panel's colors must line up with the cover, which is cropped top and bottom.
        Cover.SizeChanged += (_, _) => Edge.Height = Stacked || Cover.ActualHeight == 0 ? double.NaN : Cover.ActualHeight;
    }

    Player? Player => DataContext as Player;
    bool Stacked => !_compact && ActualWidth < 640;

    /// <summary>The user wants the other view: mini from full, or full from mini.</summary>
    public event Action? SwitchRequested;
    public event Action? CloseRequested;
    public event Action? SettingsRequested;

    /// <summary>The mini player's layout.</summary>
    public bool Compact
    {
        get => _compact;
        set
        {
            _compact = value;
            Arrange();
        }
    }

    void Arrange()
    {
        if (_compact) ArrangeCompact();
        else ArrangeFull();
    }

    void ArrangeFull()
    {
        bool stacked = Stacked;
        Grid.SetColumn(Panel, stacked ? 0 : 1);
        Grid.SetRow(Panel, stacked ? 1 : 0);
        PanelColumn.Width = new GridLength(stacked ? 0 : 1, GridUnitType.Star);
        // Below the cover, the panel takes what a square cover leaves, and always enough for its buttons.
        PanelRow.Height = new GridLength(stacked ? Math.Max(220, ActualHeight - ActualWidth) : 0);
        Track.FontSize = stacked ? 26 : 32;
        Track.LineHeight = stacked ? 30 : 36;
        Track.MaxHeight = Track.LineHeight * (stacked ? 2 : 3);
        // The buttons sit under the words: the words keep that much room below them.
        Words.Margin = new Thickness(18, 0, 18, 72 + 36);  // buttons with their gap, then the time
        Words.SizeChanged -= PlaceKeys;
        Words.SizeChanged += PlaceKeys;
        PlaceKeys(null, null);
    }

    void PlaceKeys(object? sender, SizeChangedEventArgs? e) => Keys.Margin = new Thickness(0, Words.ActualHeight + 24, 0, 36);

    void ArrangeCompact()
    {
        CoverColumn.Width = new GridLength(120);
        PanelColumn.Width = new GridLength(1, GridUnitType.Star);
        Words.VerticalAlignment = VerticalAlignment.Top;
        Words.Margin = new Thickness(16, 12, 120, 0);
        foreach (var (text, size, line) in new[] { (Track, 18.0, 24.0), (Artist, 14.0, 19.0) })
        {
            (text.FontSize, text.LineHeight, text.MaxHeight) = (size, line, line);
            (text.TextWrapping, text.TextAlignment, text.Margin) = (TextWrapping.NoWrap, TextAlignment.Left, new Thickness());
        }
        Keys.HorizontalAlignment = HorizontalAlignment.Left;
        Keys.VerticalAlignment = VerticalAlignment.Bottom;
        Keys.Margin = new Thickness(4);
        PlayKey.Margin = new Thickness();
        foreach (var key in new[] { PreviousKey, PlayKey, NextKey }) key.Width = key.Height = 44;
        PreviousKey.FontSize = NextKey.FontSize = 22;
        PlayKey.FontSize = 30;
        Time.HorizontalAlignment = HorizontalAlignment.Right;
        Time.Margin = new Thickness(0, 0, 14, 16);
        SwitchKey.VerticalAlignment = VerticalAlignment.Top;
        SwitchKey.Width = SwitchKey.Height = 36;
        SwitchKey.Margin = new Thickness(0, 4, 40, 0);
        SwitchKey.Content = "M14 4h6v6M20 4l-7 7M10 20H4v-6M4 20l7-7";
        AutomationProperties.SetName(SwitchKey, "Full player");
        SwitchKey.ToolTip = "Full player";
        SoundKey.HorizontalAlignment = HorizontalAlignment.Right;
        SoundKey.VerticalAlignment = VerticalAlignment.Top;
        SoundKey.Width = SoundKey.Height = 36;
        SoundKey.Margin = new Thickness(0, 4, 76, 0);
        GearKey.Visibility = Visibility.Collapsed;  // no room; the tray has it
        CloseKey.Visibility = Visibility.Visible;
    }

    /// <summary>What the volume and speaker menu controls.</summary>
    internal Sound? Sound { set => Menu.DataContext = value; }

    async void Sound_Click(object sender, RoutedEventArgs e)
    {
        // Clicking the button while the menu is open has just closed it: leave it closed.
        if (DateTime.UtcNow - _soundClosed < TimeSpan.FromMilliseconds(250) || Menu.DataContext is not Sound sound) return;
        await sound.RefreshAsync();
        SoundPopup.IsOpen = true;
        Menu.Volume.Focus();
    }

    void Sound_Closed(object? sender, EventArgs e) => _soundClosed = DateTime.UtcNow;

    void Sound_KeyDown(object sender, KeyEventArgs e)
    {
        bool leave = e.Key == Key.System && e.SystemKey == Key.F4;  // Windows ignores Alt+F4 while the menu is open
        if (e.Key != Key.Escape && !leave) return;
        SoundPopup.IsOpen = false;
        SoundKey.Focus();
        e.Handled = true;
        if (leave) Window.GetWindow(this)?.Close();
    }

    void Previous_Click(object sender, RoutedEventArgs e) => Player?.Previous();
    void Play_Click(object sender, RoutedEventArgs e) => Player?.PlayPause();
    void Next_Click(object sender, RoutedEventArgs e) => Player?.Next();
    void Switch_Click(object sender, RoutedEventArgs e) => SwitchRequested?.Invoke();
    void Gear_Click(object sender, RoutedEventArgs e) => SettingsRequested?.Invoke();
    void Close_Click(object sender, RoutedEventArgs e) => CloseRequested?.Invoke();
}
