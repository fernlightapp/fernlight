// SPDX-License-Identifier: GPL-3.0-or-later
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;

namespace Fernlight;

/// <summary>One theme: a name and its colors.</summary>
public sealed class Theme(string name, bool dark, params string[] colors)
{
    internal static readonly string[] Keys = ["Bg", "Panel", "Ink", "Soft", "Accent", "OnAccent", "Line"];

    public string Name => name;
    public bool Dark => dark;
    public SolidColorBrush[] Brushes { get; } = [.. colors.Select(c =>
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(c));
        brush.Freeze();
        return brush;
    })];

    // For the previews in settings.
    public Brush Bg => Brushes[0];
    public Brush Ink => Brushes[2];
    public Brush Accent => Brushes[4];
    public Brush Line => Brushes[6];
}

static class Themes
{
    [DllImport("dwmapi")] static extern int DwmSetWindowAttribute(nint hwnd, int attribute, in int value, int size);

    public static readonly Theme[] All =
    [
        new("Light", false, "#ffffff", "#e9eef2", "#17212b", "#52606c", "#1c5bc7", "#ffffff", "#d5dde3"),
        new("Dark", true, "#1f2429", "#30383f", "#f1f4f6", "#aeb9c2", "#8dbbff", "#0b2145", "#3a434b"),
        new("Ferry", true, "#0d3b40", "#17555b", "#fff0e4", "#a8d0cd", "#ffb491", "#3b1709", "#22626a"),
        new("Kite", false, "#f6c51d", "#ffdb63", "#14286b", "#3b4370", "#14286b", "#ffe58f", "#d8a800"),
        new("Blossom", false, "#eab6d1", "#f7d6e6", "#123d2c", "#33523f", "#a81f55", "#ffffff", "#d392b4"),
        new("Tomato", true, "#b12e1c", "#8f2010", "#fff3e6", "#ffd3c4", "#ffd24d", "#4a1008", "#c9523f"),
    ];

    /// <summary>The theme with this name. An empty or unknown name follows Windows' light or dark setting.</summary>
    public static Theme Find(string name) => All.FirstOrDefault(t => t.Name == name) ??
        (Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is 0
            ? All[1] : All[0]);

    public static void Fill(ResourceDictionary resources, Theme theme)
    {
        for (int i = 0; i < Theme.Keys.Length; i++) resources[Theme.Keys[i]] = theme.Brushes[i];
    }

    /// <summary>Colors the window's title bar like the rest of it.</summary>
    public static void PaintTitleBar(Window window, Theme theme)
    {
        nint hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == 0) return;
        static int Value(SolidColorBrush b) => b.Color.R | b.Color.G << 8 | b.Color.B << 16;
        _ = DwmSetWindowAttribute(hwnd, 20, theme.Dark ? 1 : 0, 4);          // color of the buttons
        _ = DwmSetWindowAttribute(hwnd, 35, Value(theme.Brushes[0]), 4);     // background
        _ = DwmSetWindowAttribute(hwnd, 36, Value(theme.Brushes[2]), 4);     // text
    }
}
