// SPDX-License-Identifier: GPL-3.0-or-later
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Fernlight;

/// <summary>Finds out why a phone can't see or reach this PC, and offers to fix what it can.</summary>
public partial class CheckWindow : Window
{
    readonly Func<string> _name;
    readonly Func<Task> _restart;

    /// <param name="restart">Restarts the receiver, if nothing is connected.</param>
    internal CheckWindow(ResourceDictionary colors, Func<string> name, Func<Task> restart)
    {
        (_name, _restart) = (name, restart);
        InitializeComponent();
        Resources.MergedDictionaries.Add(colors);
        MaxHeight = SystemParameters.WorkArea.Height;
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        Loaded += async (_, _) => await CheckAsync();
    }

    async Task CheckAsync()
    {
        Heading.Text = "Checking";
        Again.IsEnabled = false;
        string name = _name();
        var results = await Task.Run(() => Network.Check(name));
        Results.Children.Clear();
        foreach (var r in results.OrderBy(r => r.Good)) Results.Children.Add(Row(r));
        int problems = results.Count(r => !r.Good);
        Heading.Text = problems switch { 0 => "This PC looks fine", 1 => "Found one problem", _ => $"Found {problems} problems" };
        Again.IsEnabled = true;
    }

    Border Row(Network.Result result)
    {
        var mark = new Path
        {
            Data = Geometry.Parse(result.Good ? "M1 6l4 4L14 1" : "M7 0v7M7 11v.5"), StrokeThickness = 2.4, Width = 16, Margin = new Thickness(0, 6, 14, 0),
            VerticalAlignment = VerticalAlignment.Top, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
        };
        mark.SetResourceReference(Shape.StrokeProperty, result.Good ? "Soft" : "Accent");
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        words.Children.Add(new TextBlock { Text = result.Title, TextWrapping = TextWrapping.Wrap, FontWeight = result.Good ? FontWeights.Normal : FontWeights.SemiBold });
        words.Children.Add(new TextBlock { Text = result.Detail, Style = (Style)FindResource("Small") });
        var row = new DockPanel();
        DockPanel.SetDock(mark, Dock.Left);
        row.Children.Add(mark);
        if (result.Fix != Network.Fix.None)
        {
            var fix = new Button
            {
                Style = (Style)FindResource("GoButton"), Margin = new Thickness(24, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
                Content = result.Fix switch { Network.Fix.Firewall => "Allow Fernlight", Network.Fix.Restart => "Restart it", _ => "Open settings" },
            };
            fix.Click += async (_, _) => await FixAsync(result.Fix);
            DockPanel.SetDock(fix, Dock.Right);
            row.Children.Add(fix);
        }
        row.Children.Add(words);
        return new Border { Style = (Style)FindResource("Row"), Child = row };
    }

    async Task FixAsync(Network.Fix fix)
    {
        if (fix == Network.Fix.NetworkSettings)
        {
            Network.OpenNetworkSettings();
            return;
        }
        Results.IsEnabled = false;
        if (fix == Network.Fix.Firewall) await Network.AllowFirewallAsync();
        else await _restart();
        Results.IsEnabled = true;
        await CheckAsync();
    }

    async void Again_Click(object sender, RoutedEventArgs e) => await CheckAsync();
}
