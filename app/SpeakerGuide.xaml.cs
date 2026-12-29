// SPDX-License-Identifier: GPL-3.0-or-later
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Fernlight;

public partial class SpeakerGuide : UserControl
{
    static readonly Point Icon = new(84, 342), Phone = new(120, 282), Pc = new(120, 336);
    static readonly IEasingFunction Smooth = new CubicEase { EasingMode = EasingMode.EaseInOut };
    readonly List<(IAnimatable Target, DependencyProperty Property)> _running = [];
    bool _thenBack;

    public SpeakerGuide()
    {
        InitializeComponent();
        IsVisibleChanged += (_, _) => Restart();
        Restart();
    }

    /// <summary>The name this PC has on the phone.</summary>
    public string Receiver { set => OnPc.Text = PcRow.Text = value; }

    /// <summary>Also show choosing Fernlight again afterwards, for when the phone holds on to an old session.</summary>
    public bool ThenBack
    {
        get => _thenBack;
        set
        {
            _thenBack = value;
            Restart();
        }
    }

    void Restart()
    {
        foreach (var (target, property) in _running) target.BeginAnimation(property, null);
        _running.Clear();
        AutomationProperties.SetName(this, "Drawing of an iPhone: tap the small TV icon under the song, then choose iPhone" +
            (_thenBack ? ", then choose Fernlight again" : ""));
        if (!IsVisible) return;
        if (!SystemParameters.ClientAreaAnimation)  // animations are switched off in Windows: show the main step, still
        {
            (SheetMove.Y, Dim.Opacity, PhoneCheck.Opacity, PcCheck.Opacity) = (0, 0.35, 1, 0);
            (Finger.Opacity, FingerMove.X, FingerMove.Y) = (0.6, Phone.X, Phone.Y);
            return;
        }
        // Times are in seconds.
        double end = _thenBack ? 8.4 : 6.6, close = end - 1.8;
        var taps = new List<(double At, Point Where)> { (1.3, Icon), (3.0, Phone) };
        if (_thenBack) taps.Add((4.9, Pc));

        List<(double, double)> show = [(0, 0)], press = [(0, 1)], x = [], y = [];
        foreach (var (at, where) in taps)
        {
            show.AddRange([(at - 0.5, 0), (at - 0.25, 0.6), (at + 0.25, 0.6), (at + 0.5, 0)]);
            press.AddRange([(at - 0.2, 1), (at, 0.72), (at + 0.2, 1)]);
            // It jumps to the next place while it can't be seen.
            x.Add((at - 0.55, where.X));
            y.Add((at - 0.55, where.Y));
        }
        Play(Finger, OpacityProperty, end, show);
        Play(FingerPress, ScaleTransform.ScaleXProperty, end, press);
        Play(FingerPress, ScaleTransform.ScaleYProperty, end, press);
        Play(FingerMove, TranslateTransform.XProperty, end, x, jump: true);
        Play(FingerMove, TranslateTransform.YProperty, end, y, jump: true);
        Play(SheetMove, TranslateTransform.YProperty, end, [(0, 200), (1.4, 200), (1.8, 0), (close, 0), (close + 0.4, 200)]);
        Play(Dim, OpacityProperty, end, [(0, 0), (1.4, 0), (1.8, 0.35), (close, 0.35), (close + 0.4, 0)]);

        List<(double, double)> phone = [(0, 0), (3.05, 1)], pc = [(0, 1), (3.05, 0)];
        if (_thenBack)
        {
            phone.Add((4.95, 0));
            pc.Add((4.95, 1));
        }
        foreach (var target in new FrameworkElement[] { PhoneCheck, OnPhone, AirIcon }) Play(target, OpacityProperty, end, phone, jump: true);
        foreach (var target in new FrameworkElement[] { PcCheck, OnPc, TvIcon }) Play(target, OpacityProperty, end, pc, jump: true);
    }

    void Play(IAnimatable target, DependencyProperty property, double length, List<(double At, double Value)> frames, bool jump = false)
    {
        var a = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromSeconds(length), RepeatBehavior = RepeatBehavior.Forever };
        foreach (var (at, value) in frames)
        {
            var time = KeyTime.FromTimeSpan(TimeSpan.FromSeconds(at));
            a.KeyFrames.Add(jump ? new DiscreteDoubleKeyFrame(value, time) : new EasingDoubleKeyFrame(value, time, Smooth));
        }
        target.BeginAnimation(property, a);
        _running.Add((target, property));
    }
}
