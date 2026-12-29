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

    /// <summary>Tests only: "dark #rrggbb" or "light #rrggbb" instead of what Windows is set to.</summary>
    static readonly string[]? Pretend = App.Testing ? Environment.GetEnvironmentVariable("FERNLIGHT_WINDOWS")?.Split(' ') : null;

    static bool WindowsIsDark => Pretend != null ? Pretend[0] == "dark"
        : Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is 0;

    /// <summary>The theme with this name. An empty or unknown name follows Windows.</summary>
    public static Theme Find(string name) => All.FirstOrDefault(t => t.Name == name) ?? LikeWindows(WindowsIsDark);

    /// <summary>The one of ours that comes closest to what Windows is set to.</summary>
    public static Theme Nearest() => WindowsIsDark ? All[1] : All[0];

    /// <summary>Windows' own grays with the user's accent color.</summary>
    static Theme LikeWindows(bool dark)
    {
        Color bg = Parse(dark ? "#202020" : "#f3f3f3"), panel = Parse(dark ? "#333333" : "#e4e4e4"), accent = WindowsAccent(dark);
        // Some accent colors hardly show on these grays, so move those towards white or black.
        for (int i = 0; i < 20 && Math.Min(Contrast(accent, bg), Contrast(accent, panel)) < 4.5; i++) accent = Mix(accent, dark ? Colors.White : Colors.Black, 0.1);
        Color black = Parse("#101010"), on = Contrast(accent, black) > Contrast(accent, Colors.White) ? black : Colors.White;
        return new Theme("Windows", dark, $"{bg}", $"{panel}", dark ? "#ffffff" : "#1a1a1a", dark ? "#c8c8c8" : "#595959", $"{accent}", $"{on}", dark ? "#404040" : "#d4d4d4");
    }

    /// <summary>The shade of the accent color that Windows itself uses on dark or light.</summary>
    static Color WindowsAccent(bool dark)
    {
        if (Pretend is [_, var color]) return Parse(color);
        // Seven shades from light to dark, four bytes each.
        int at = dark ? 4 : 16;
        return Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\Accent", "AccentPalette", null) is byte[] { Length: >= 28 } p
            ? Color.FromRgb(p[at], p[at + 1], p[at + 2]) : Nearest().Brushes[4].Color;
    }

    static Color Parse(string color) => (Color)ColorConverter.ConvertFromString(color);

    static Color Mix(Color a, Color b, double part)
    {
        byte One(byte x, byte y) => (byte)Math.Round(x + (y - x) * part);
        return Color.FromRgb(One(a.R, b.R), One(a.G, b.G), One(a.B, b.B));
    }

    /// <summary>How well one color shows on the other, from 1 to 21, as in the WCAG guidelines.</summary>
    static double Contrast(Color a, Color b)
    {
        static double Part(byte v) => v / 255.0 is var c && c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        static double Light(Color c) => 0.2126 * Part(c.R) + 0.7152 * Part(c.G) + 0.0722 * Part(c.B);
        double x = Light(a), y = Light(b);
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }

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
