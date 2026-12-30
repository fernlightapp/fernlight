// SPDX-License-Identifier: GPL-3.0-or-later
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Fernlight;

/// <summary>The song being played and its buttons. Both the music screen and the mini player show this.</summary>
sealed class Player : INotifyPropertyChanged
{
    readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromMilliseconds(500) };
    readonly DispatcherTimer _pauseDelay = new();
    readonly DispatcherTimer _staleCover = new() { Interval = TimeSpan.FromSeconds(6) };
    readonly DispatcherTimer _noticeTime = new() { Interval = TimeSpan.FromSeconds(4) };
    double _position, _duration;
    DateTime _positionAt, _coverAt, _skippedAt;
    string _notice = "";
    bool _running;     // sound is arriving, so the clock moves

    public Player()
    {
        _tick.Tick += (_, _) => Changed(nameof(Position), nameof(TimeText));
        _pauseDelay.Tick += (_, _) => { _pauseDelay.Stop(); SetPlaying(false); };
        _staleCover.Tick += (_, _) => { _staleCover.Stop(); SetCover(null); };
        _noticeTime.Tick += (_, _) => { _noticeTime.Stop(); Notice(""); };
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public PhoneRemote Remote { get; set; } = new();
    public string Title { get; private set; } = "";
    public string Artist { get; private set; } = "";
    public string Album { get; private set; } = "";
    public ImageSource? Cover { get; private set; }
    /// <summary>The cover as the phone sent it.</summary>
    public byte[]? CoverData { get; private set; }
    /// <summary>The cover's right-hand edge, one pixel wide.</summary>
    public ImageSource? Edge { get; private set; }
    /// <summary>The cover with only a few pixels, which looks soft when it's stretched.</summary>
    public ImageSource? Backdrop { get; private set; }
    public bool Playing { get; private set; }
    public double Duration => _duration;
    public double Position => Math.Clamp(_position + (_running ? (DateTime.UtcNow - _positionAt).TotalSeconds : 0), 0, _duration);
    public string TimeText => _notice != "" ? _notice : _duration > 0 ? $"{Clock(Position)} of {Clock(_duration)}" : "";

    public static string Clock(double s) => $"{(int)s / 60}:{(int)s % 60:00}";

    // ---- news from the phone ----

    public void SetTrack(string title, string artist, string album)
    {
        // Phones don't always say that a song has no cover. If a new album brings none, drop the old one.
        // A cover that came just before the title already belongs to this song.
        if (album != Album && DateTime.UtcNow - _coverAt > TimeSpan.FromSeconds(2)) { _staleCover.Stop(); _staleCover.Start(); }
        (Title, Artist, Album) = (title, artist, album);
        Changed(nameof(Title), nameof(Artist));
    }

    public void SetCover(byte[]? data)
    {
        _staleCover.Stop();
        _coverAt = DateTime.UtcNow;
        Cover = Edge = Backdrop = null;
        CoverData = null;
        try
        {
            if (data != null)
            {
                using var stream = new MemoryStream(data);
                var image = BitmapFrame.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                Edge = new CroppedBitmap(image, new Int32Rect(image.PixelWidth - 1, 0, 1, image.PixelHeight));
                Cover = image;
                CoverData = data;
                Backdrop = new TransformedBitmap(image, new ScaleTransform(Math.Min(1, 12.0 / image.PixelWidth), Math.Min(1, 12.0 / image.PixelHeight)));
            }
        }
        catch (Exception e) when (e is NotSupportedException or FileFormatException or ArgumentException) { }  // damaged picture
        Changed(nameof(Backdrop), nameof(Edge), nameof(Cover));
    }

    public void SetProgress(double position, double duration)
    {
        (_position, _duration, _positionAt) = (position, Math.Max(duration, 0), DateTime.UtcNow);
        ClockChanged();
    }

    /// <summary>
    /// Sound started or stopped. Skipping a song also stops it for a moment, so a stop shows after a short wait.
    /// A locked phone even restarts its audio stream when skipping (<paramref name="restarting"/>), which takes longer.
    /// </summary>
    public void SetRunning(bool running, bool restarting = false)
    {
        _position = Position;
        _positionAt = DateTime.UtcNow;
        _tick.IsEnabled = _running = running;
        _pauseDelay.Stop();
        if (running) SetPlaying(true);
        else if (Playing)
        {
            bool skipping = restarting || DateTime.UtcNow - _skippedAt < TimeSpan.FromSeconds(3);
            _pauseDelay.Interval = TimeSpan.FromSeconds(skipping ? 4 : 0.8);
            _pauseDelay.Start();
        }
        ClockChanged();
    }

    public void Clear()
    {
        SetRunning(false);
        _pauseDelay.Stop();
        SetPlaying(false);
        SetProgress(0, 0);
        SetTrack("", "", "");
        SetCover(null);
        Notice("");
    }

    // ---- buttons ----

    public async void PlayPause()
    {
        bool play = !Playing;
        SetPlaying(play);  // answer the click at once; undone below if the phone refuses
        if (await Remote.SendAsync(play ? "play" : "pause")) return;
        SetPlaying(_running);
        Notice("Your iPhone didn't respond");
    }

    public void Next() => Send("nextitem");
    public void Previous() => Send("previtem");

    async void Send(string command)
    {
        _skippedAt = DateTime.UtcNow;
        if (!await Remote.SendAsync(command)) Notice("Your iPhone didn't respond");
    }

    // ---- helpers ----

    void SetPlaying(bool playing)
    {
        if (Playing == playing) return;
        Playing = playing;
        Changed(nameof(Playing));
    }

    void Notice(string text)
    {
        _noticeTime.Stop();
        if (text != "") _noticeTime.Start();
        _notice = text;
        Changed(nameof(TimeText));
    }

    void ClockChanged() => Changed(nameof(Duration), nameof(Position), nameof(TimeText));

    void Changed(params string[] names)
    {
        foreach (string name in names) PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
