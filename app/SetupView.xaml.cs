// SPDX-License-Identifier: GPL-3.0-or-later
using System.Windows;
using System.Windows.Controls;

namespace Fernlight;

public partial class SetupView : UserControl
{
    static readonly (string Heading, string Detail)[] Steps =
    [
        ("Name this PC", "This is what you'll look for on your iPhone."),
        ("Pick a look", "You can change it whenever you like."),
        ("Starting and closing", "All of these stay in settings too."),
    ];

    Settings? _settings;
    int _step;

    public SetupView()
    {
        InitializeComponent();
        SizeChanged += (_, _) => ShowPhone();
        Look.Changed += () => ThemeChanged?.Invoke();
    }

    public event Action? ThemeChanged, Done;

    internal void Start(Settings settings)
    {
        _settings = settings;
        settings.CloseToTray ??= true;
        Look.Settings = Closing.Settings = settings;
        PcName.Text = settings.Name;
        Visibility = Visibility.Visible;
        Show(0);
    }

    void Show(int step)
    {
        _step = step;
        Count.Text = $"Step {step + 1} of {Steps.Length}";
        (Heading.Text, Detail.Text) = Steps[step];
        PcName.Visibility = step == 0 ? Visibility.Visible : Visibility.Collapsed;
        Look.Visibility = step == 1 ? Visibility.Visible : Visibility.Collapsed;
        Closing.Visibility = step == 2 ? Visibility.Visible : Visibility.Collapsed;
        Back.Visibility = step > 0 ? Visibility.Visible : Visibility.Collapsed;
        Next.Content = step == Steps.Length - 1 ? "Finish" : "Continue";
        ShowPhone();
        if (step == 0)
        {
            PcName.Focus();
            PcName.SelectAll();
        }
        else Next.Focus();
    }

    // The closing choices need the whole width.
    void ShowPhone() => Phone.Visibility = _step < 2 && ActualWidth >= 700 ? Visibility.Visible : Visibility.Collapsed;

    void PcName_Changed(object sender, TextChangedEventArgs e) => Shown.Text = Settings.CleanName(PcName.Text);

    void Next_Click(object sender, RoutedEventArgs e)
    {
        _settings!.Name = PcName.Text;
        _settings.SetupDone = _step == Steps.Length - 1;
        _settings.Save();
        if (!_settings.SetupDone)
        {
            Show(_step + 1);
            return;
        }
        Visibility = Visibility.Collapsed;
        Done?.Invoke();
    }

    void Back_Click(object sender, RoutedEventArgs e) => Show(_step - 1);
}
