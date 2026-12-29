// SPDX-License-Identifier: GPL-3.0-or-later
using System.Windows;
using System.Windows.Media;

namespace Fernlight;

/// <summary>Darkens the part of the song still to come. Display only: iPhones don't accept jumping to a time.</summary>
sealed class ProgressShade : FrameworkElement
{
    static readonly Brush Later = Frozen(Color.FromArgb(0x70, 0, 0, 0));
    static Brush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

    public static readonly DependencyProperty PositionProperty = Register(nameof(Position));
    public static readonly DependencyProperty DurationProperty = Register(nameof(Duration));
    static DependencyProperty Register(string name) => DependencyProperty.Register(name, typeof(double), typeof(ProgressShade),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public double Position { get => (double)GetValue(PositionProperty); set => SetValue(PositionProperty, value); }
    public double Duration { get => (double)GetValue(DurationProperty); set => SetValue(DurationProperty, value); }

    protected override void OnRender(DrawingContext d)
    {
        double x = Duration > 0 ? RenderSize.Width * Math.Clamp(Position / Duration, 0, 1) : RenderSize.Width;
        d.DrawRectangle(Later, null, new Rect(x, 0, RenderSize.Width - x, RenderSize.Height));
    }
}
