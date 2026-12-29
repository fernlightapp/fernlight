// SPDX-License-Identifier: GPL-3.0-or-later
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Input;

namespace Fernlight;

public partial class AboutWindow : Window
{
    // A button stays hidden while its link is empty. The source link comes when the repository is public.
    const string SupportLink = "https://ko-fi.com/fernlightapp", SourceLink = "";

    internal AboutWindow(ResourceDictionary colors)
    {
        InitializeComponent();
        Resources.MergedDictionaries.Add(colors);
        Version.Text = $"Version {Assembly.GetExecutingAssembly().GetName().Version?.ToString(3)}";
        SupportRow.Visibility = SupportLink != "" ? Visibility.Visible : Visibility.Collapsed;
        Source.Visibility = SourceLink != "" ? Visibility.Visible : Visibility.Collapsed;
        MaxHeight = SystemParameters.WorkArea.Height;
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
    }

    void Support_Click(object sender, RoutedEventArgs e) => Open(SupportLink);
    void Source_Click(object sender, RoutedEventArgs e) => Open(SourceLink);
    void License_Click(object sender, RoutedEventArgs e) => Open(Path.Combine(AppContext.BaseDirectory, "LICENSE.txt"));
    void Notices_Click(object sender, RoutedEventArgs e) => Open(Path.Combine(AppContext.BaseDirectory, "THIRD_PARTY_NOTICES.txt"));

    /// <summary>Opens a web page in the browser, or a text file.</summary>
    void Open(string what)
    {
        Problem.Visibility = Visibility.Collapsed;
        if (what == "") return;
        try { Process.Start(new ProcessStartInfo(what) { UseShellExecute = true })?.Dispose(); }
        catch (Exception x) when (x is Win32Exception or FileNotFoundException)
        {
            Problem.Text = $"Couldn't open {what}";
            Problem.Visibility = Visibility.Visible;
        }
    }
}
