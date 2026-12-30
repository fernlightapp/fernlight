// SPDX-License-Identifier: GPL-3.0-or-later
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Fernlight;

public partial class MainWindow : Window
{
    static readonly string DataFolder = Engine.DataFolder();

    [StructLayout(LayoutKind.Sequential)] struct Dot { public int X, Y; }
    [DllImport("kernel32")] static extern uint SetThreadExecutionState(uint flags);
    [DllImport("user32")] static extern nint WindowFromPoint(Dot point);
    [DllImport("user32")] static extern nint GetAncestor(nint hwnd, uint which);

    readonly Engine _engine = new();
    readonly Player _player = new();
    // iPhones hang up while the PIN is being typed and call back afterwards, so the PIN outlives its connection.
    readonly DispatcherTimer _pinTimeout = new() { Interval = TimeSpan.FromMinutes(2) };
    readonly Settings _settings = Settings.Load(DataFolder);
    readonly Sound _sound;
    MediaKeys? _keys;
    bool _ready;  // setup is done
    bool _stopped, _mirroring, _music;
    bool _tip;     // the last run ended while a phone was still using it for music
    bool _sleptWithMusic;    // or the PC went to sleep then
    string _network = string.Join(' ', Network.Addresses());
    int _tries;              // failed starts in a row
    Prompt _prompt;          // the question on screen
    bool _toTray;            // where the closing that is being asked about leads
    bool _inTray, _outOfSight;
    bool _recording;         // or about to
    DateTime? _recordSince;
    string _savedPath = "";
    bool _finishing;         // the engine is making one file out of a recording's pieces
    bool _savedUnseen;       // a recording that ended together with the session
    readonly DispatcherTimer _recordTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    readonly DispatcherTimer _savedTimer = new() { Interval = TimeSpan.FromSeconds(8) };
    readonly Shortcuts _shortcuts;
    ShortcutsWindow? _shortcutsWindow;
    AboutWindow? _aboutWindow;
    Overlay? _over;
    CleanWindow? _clean;
    Task _cleanCalls = Task.CompletedTask;  // one after the other
    bool _switching;         // making room for another device
    readonly DispatcherTimer _askTimeout = new() { Interval = TimeSpan.FromSeconds(30) };
    readonly DispatcherTimer _networkChanged = new() { Interval = TimeSpan.FromSeconds(3) };  // lets a new connection settle
    readonly DispatcherTimer _updateTimer = new() { Interval = TimeSpan.FromSeconds(App.Testing ? 1 : 10) };
    DateTime _updateAsked;
    Version? _newer;         // than this one
    CheckWindow? _checkWindow;
    (string Name, int Width, int Height, int Fps, string Network) _announced;  // what the phone sees now, and where; empty while the engine isn't running
    Size? _sizeBefore;       // the window's own size, while it has the phone's shape
    readonly DispatcherTimer _streamTimer = new() { Interval = TimeSpan.FromSeconds(1) };  // while settings are open
    (ulong Frames, DateTime At) _counted;
    Task _starting = Task.CompletedTask;
    TrayIcon? _tray;
    SettingsWindow? _settingsWindow;
    double _videoWidth, _videoHeight;
    MiniPlayer? _mini;
    Point? _miniPlace;

    public MainWindow()
    {
        InitializeComponent();
        ApplyTheme();
        SourceInitialized += (_, _) => ApplyTheme();
        SystemEvents.UserPreferenceChanged += (_, e) => { if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.Color or UserPreferenceCategory.VisualStyle) Dispatcher.BeginInvoke(ApplyTheme); };
        _engine.Received += (e, data) => Dispatcher.BeginInvoke(() => OnEngine(e, data));
        _pinTimeout.Tick += (_, _) => EndPin();
        _askTimeout.Tick += (_, _) => AskSwitch(false);
        _recordTimer.Tick += (_, _) => ShowRecordTime();
        _savedTimer.Tick += (_, _) => ShowSavedFile(null, null);
        _networkChanged.Tick += async (_, _) => { _networkChanged.Stop(); await UseSettingsAsync(); };
        System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged += (_, _) => Dispatcher.BeginInvoke(OnNetwork);
        SystemEvents.PowerModeChanged += (_, e) => { if (!Dispatcher.HasShutdownStarted) Dispatcher.Invoke(() => OnPower(e.Mode)); };
        if (Network.Pretend != null)
        {
            var poll = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
            poll.Tick += (_, _) => OnNetwork();
            poll.Start();
        }
        _tip = _settings.HeldByPhone;
        Music.DataContext = _player;
        Music.Sound = _sound = new Sound(_engine, _settings);
        Music.SwitchRequested += () => ShowMini(true);
        Music.SettingsRequested += ShowSettings;
        _streamTimer.Tick += (_, _) => ShowStream();
        _updateTimer.Tick += (_, _) => _ = CheckUpdatesAsync();
        _shortcuts = new Shortcuts(_settings);
        _shortcuts.Pressed += OnShortcut;
        Loaded += async (_, _) => await StartAsync();
    }

    /// <summary>Shows the window, or only the tray icon when Windows started Fernlight.</summary>
    internal void Begin(bool inTray)
    {
        if (!inTray || !_settings.SetupDone)
        {
            Show();
            return;
        }
        // The engine draws into this window, so it has to exist: open it out of sight, then hide it.
        _inTray = _outOfSight = true;
        (WindowStartupLocation, Left, Top, ShowInTaskbar, ShowActivated) = (WindowStartupLocation.Manual, -32000, -32000, false, false);
        Show();
    }

    void ComeIntoSight()
    {
        _outOfSight = false;
        if (_inTray) Hide();
        ShowInTaskbar = ShowActivated = true;
        (Left, Top) = (Area.Left + (Area.Width - ActualWidth) / 2, Area.Top + (Area.Height - ActualHeight) / 2);
    }

    static Rect Area => SystemParameters.WorkArea;

    async Task StartAsync()
    {
        if (_outOfSight) ComeIntoSight();
        _tray = new TrayIcon(Resources, () => Reveal(), ShowSettings, Quit);
        if (!_settings.SetupDone)
        {
            var done = new TaskCompletionSource();
            Setup.ThemeChanged += ApplyTheme;
            Setup.Done += done.SetResult;
            Setup.Start(_settings);
            UpdateView();
            await done.Task;
            UpdateView();
        }
        _ready = true;
        _updateTimer.Start();
        if (!await StartEngineAsync() || _stopped) return;

        // Development only: --test-video, and --test-music <picture or -> <port of the pretend phone in tests/>.
        string[] args = Environment.GetCommandLineArgs();
        if (args is [_, "--test-music", var picture, var port, ..])
        {
            _player.Remote = new PhoneRemote(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, int.Parse(port)));
            _player.Remote.Use("AB12", "987654");
            foreach (string json in new[] { """{"event":"audio_started","music":true}""",
                """{"event":"track","title":"Everyone I know is moving away","artist":"Tall Weather","album":"Forwarding Address"}""",
                """{"event":"progress","position":90,"duration":302}""", """{"event":"playback","playing":true}""" })
                OnEngine(JsonDocument.Parse(json).RootElement, null);
            if (picture != "-") _player.SetCover(File.ReadAllBytes(picture));
            if (args.Contains("--restart"))  // what a locked phone does when skipping
            {
                await Task.Delay(3000);
                OnEngine(JsonDocument.Parse("""{"event":"audio_stopped"}""").RootElement, null);
                await Task.Delay(2500);
                OnEngine(JsonDocument.Parse("""{"event":"audio_started","music":true}""").RootElement, null);
                OnEngine(JsonDocument.Parse("""{"event":"playback","playing":true}""").RootElement, null);
            }
            if (args.Contains("--new-songs"))  // every 5 seconds the phone tells about a song, each one twice
            {
                for (int i = 0; !_stopped; i++)
                {
                    await Task.Delay(5000);
                    OnEngine(JsonDocument.Parse($"{{\"event\":\"track\",\"title\":\"Song {i / 2 + 1}\",\"artist\":\"Tall Weather\",\"album\":\"Two\"}}").RootElement, null);
                }
            }
            if (args.Contains("--media-keys"))  // presses Next every 5 seconds
            {
                while (!_stopped)
                {
                    await Task.Delay(5000);
                    if (!_stopped) _keys?.Press(3);
                }
            }
            if (args.Contains("--leave"))  // what a phone does when its user picks another speaker
            {
                while (_prompt != Prompt.SwitchMusicBack) await Task.Delay(100);
                await Task.Delay(2000);
                OnEngine(JsonDocument.Parse("""{"event":"disconnected"}""").RootElement, null);
            }
        }
        if (args.Contains("--test-video"))
            await Task.Run(() => { _engine.TestVideo(1170, 2532, 150); _engine.TestVideo(1920, 888, 150); });
        if (args.Contains("--then-leave")) OnEngine(JsonDocument.Parse("""{"event":"disconnected"}""").RootElement, null);
    }

    (string, int, int, int, string) Wanted => (_settings.Name, _settings.Screen().Width, _settings.Screen().Height, _settings.Fps, string.Join(' ', Network.Addresses()));

    bool Idle => _ready && !_stopped && _starting.IsCompleted && !_finishing && !_music && !_mirroring && !_pinTimeout.IsEnabled;

    /// <summary>Starts the engine with the chosen settings, or restarts it.</summary>
    async Task<bool> StartEngineAsync()
    {
        nint video = Video.Handle;
        var (name, width, height, fps, _) = _announced = Wanted;
        bool allowNew = _settings.AllowNew, smooth = _settings.Smooth;
        Guide.Receiver = name;
        var start = Task.Run(() =>
        {
            _engine.Stop();
            _engine.Start(name, DataFolder, video, width, height, fps, allowNew, smooth);
            _sound.Apply();
        });
        _starting = start.ContinueWith(_ => { }, TaskScheduler.Default);  // closing waits for this, failed or not
        try
        {
            await start;
            await _starting;
            if (_stopped) return false;
            _tries = 0;
            if (_keys == null)
            {
                _keys = new MediaKeys(_player, new WindowInteropHelper(this).Handle, Dispatcher);
                _keys.Pressed += ShowSong;
            }
            UpdateView();
            return true;
        }
        catch (Exception e) when (e is InvalidOperationException or DllNotFoundException or IOException)
        {
            await _starting;
            _announced = default;
            ShowInfo("Fernlight couldn't start", e.Message);
            if (_tries++ < 3) _networkChanged.Start();  // just after waking, not everything may be ready
            return false;
        }
    }

    void OnEngine(JsonElement e, byte[]? data)
    {
        if (_stopped) return;
        string Text(string name) => e.TryGetProperty(name, out var v) ? v.GetString() ?? "" : "";
        switch (Text("event"))
        {
            case "ready":
                ShowWaiting();
                break;
            case "pin":
                KeepDevice.IsChecked = true;
                _engine.Remember(true);
                ShowInfo("Enter this PIN on your iPhone", "A new device wants to connect. If it isn't yours, don't allow it.", Text("pin"), choices: [DontAllow]);
                _pinTimeout.Start();
                Reveal();
                break;
            case "recording":
                _recording = e.GetProperty("on").GetBoolean();
                if (_recording && _recordSince == null)
                {
                    _recordSince = DateTime.UtcNow;
                    _recordTimer.Start();
                    Tell("Recording");
                }
                ShowRecording();
                if (!_recording && Text("error") is { Length: > 0 } problem) ShowSavedFile(null, problem);
                break;
            case "joining":
                _finishing = true;
                ShowSavedFile(null, null);
                break;
            case "recorded":
                _finishing = false;
                bool apart = e.TryGetProperty("parts", out var parts) && parts.GetInt32() > 1;
                ShowSavedFile(Text("path"), null, apart ? "Turning your phone split this recording, and the pieces couldn't be joined. They're all in the folder." : null);
                if (_mirroring) break;
                _savedUnseen = true;  // the bar is gone, so tell it on the waiting screen
                if (!_music && _prompt == Prompt.None && !_pinTimeout.IsEnabled) ShowWaiting();
                break;
            case "refused":
                if (!_music && !_mirroring && _prompt == Prompt.None)
                    ShowInfo("A new device tried to connect", "New devices are switched off in settings.", choices: [GotIt]);
                break;
            case "takeover":
                AskSwitch(true);
                break;
            case "paired":
                _settingsWindow?.ShowDevices();
                break;
            case "connecting":
                ShowInfo($"Connecting to {Text("name")}", "");
                break;
            case "video_size":
                _videoWidth = e.GetProperty("width").GetInt32();
                _videoHeight = e.GetProperty("height").GetInt32();
                bool starting = !_mirroring;
                _savedUnseen = _sleptWithMusic = false;
                if (WindowState == WindowState.Normal && !Full) _sizeBefore ??= new Size(ActualWidth, ActualHeight);
                _mirroring = true;
                SetMusic(false);
                if (starting) _prompt = Prompt.None;
                UpdateView();
                if (starting) Reveal(activate: _inTray);
                FitToVideo();
                break;
            case "video_stopped":
                _mirroring = false;
                UpdateView();
                break;
            case "audio_started":
                bool before = _music;
                SetMusic(e.GetProperty("music").GetBoolean());
                UpdateView();
                if (_music && !before && _inTray) Reveal(activate: false);  // new music, not a restart of the same
                break;
            case "audio_stopped":
                // Not the end of the music: a locked phone restarts its audio when skipping. "disconnected" ends it.
                _player.SetRunning(false, restarting: true);
                break;
            case "track":
                bool another = _player.Title != "" && Text("title") != "" && (Text("title"), Text("artist")) != (_player.Title, _player.Artist);
                _player.SetTrack(Text("title"), Text("artist"), Text("album"));
                if (another && _settings.ShowNewSongs) ShowSong();
                break;
            case "cover":
                _player.SetCover(data);
                break;
            case "progress":
                _player.SetProgress(e.GetProperty("position").GetDouble(), e.GetProperty("duration").GetDouble());
                break;
            case "playback":
                _player.SetRunning(e.GetProperty("playing").GetBoolean());
                break;
            case "remote":
                _player.Remote.Use(Text("id"), Text("token"));
                break;
            case "disconnected":
                _mirroring = false;
                RestoreSize();
                SetMusic(false);
                _tip = _sleptWithMusic;
                _player.Clear();
                AskSwitch(false);
                if (_switching) ShowInfo("Ready for the other device", $"Choose {_settings.Name} on it again.", choices: [NotSeen]);
                else if (_prompt == Prompt.SwitchMusicBack) Finish(_toTray);
                else if (_pinTimeout.IsEnabled || _prompt != Prompt.None) UpdateView();
                else ShowWaiting();
                _switching = false;
                _ = UseSettingsAsync();
                break;
            case "error":
                _mirroring = false;
                ShowInfo("Something went wrong", Text("message"));
                break;
        }
    }

    // ---- views ----

    void ShowWaiting()
    {
        if (_savedUnseen) ShowInfo("Recording saved", Path.GetFileName(_savedPath), choices: [ShowSaved, GotIt]);
        else if (_network == "")
            ShowInfo("This PC is offline", "Your iPhone finds Fernlight again once this PC is back on your network.", choices: [NotSeen]);
        else if (_tip)
            ShowInfo("Ready for your iPhone", $"{(_sleptWithMusic ? "This PC went to sleep" : "Fernlight closed")} while your music was still connected. To play here again, choose your iPhone as the speaker, then choose {_settings.Name}.",
                guide: true, choices: [GotIt]);
        else ShowInfo("Ready for your iPhone", $"Open Control Center, tap Screen Mirroring, then choose {_settings.Name}.", choices: [NotSeen]);
    }

    // ---- closing ----

    enum Prompt { None, HowToClose, SwitchMusicBack }

    /// <summary>The user closed the window or the mini player. Doing it again skips the questions.</summary>
    void CloseRequested()
    {
        if (Setup.IsVisible) Leave(toTray: false);
        else if (_prompt == Prompt.HowToClose) Finish(toTray: false);
        else if (_prompt == Prompt.SwitchMusicBack) Finish(_toTray);
        else if (_settings.CloseToTray is { } toTray) Leave(toTray);
        else  // setup normally asks this
        {
            KeepOpen.Content = "Cancel";
            ShowInfo("Keep Fernlight running in the tray?", "Your iPhone can then still find this PC. You can change this in settings.",
                prompt: Prompt.HowToClose, choices: [ToTray, ToEnd, KeepOpen]);
            Reveal();
        }
    }

    /// <summary>Ends Fernlight, whatever closing the window does.</summary>
    internal void Quit()
    {
        if (_prompt == Prompt.SwitchMusicBack && !_toTray) Finish(toTray: false);
        else Leave(toTray: false);
    }

    /// <summary>
    /// iPhones keep playing to a speaker that is gone, silently, and only their user can switch them back.
    /// So ask for that first. Fernlight closes by itself as soon as the phone lets go.
    /// </summary>
    void Leave(bool toTray)
    {
        _toTray = toTray;
        if (!_music || _mirroring || !_settings.RemindMusic)
        {
            Finish(toTray);
            return;
        }
        KeepOpen.Content = "Keep Fernlight open";
        CloseAnyway.Content = toTray ? "Keep playing in the tray" : "Close anyway";
        ShowInfo("Switch your music back first", "On your iPhone, tap the small TV icon under the song and choose iPhone. Fernlight then " +
            (toTray ? "moves to the tray by itself." : "closes by itself."), prompt: Prompt.SwitchMusicBack, guide: true, choices: [KeepOpen, CloseAnyway]);
        Reveal();
        if (WindowState == WindowState.Normal)  // leave room for the drawing and the buttons
        {
            Rect area = Area;
            (Width, Height) = (Math.Max(ActualWidth, 400), Math.Max(ActualHeight, 580));
            Left = Math.Clamp(Left, area.Left, Math.Max(area.Left, area.Right - Width));
            Top = Math.Clamp(Top, area.Top, Math.Max(area.Top, area.Bottom - Height));
        }
    }

    async void Finish(bool toTray)
    {
        if (_stopped) return;
        if (toTray)
        {
            if (_mirroring) _engine.Disconnect();
            CloseMini();
            _settingsWindow?.Close();
            _checkWindow?.Close();
            _inTray = true;
            Hide();
            LeavePrompt();
            return;
        }
        // Stop the engine first: it is still drawing into this window and needs its thread free.
        _stopped = true;
        ShowClean();
        _shortcuts.Close();
        _shortcutsWindow?.Close();
        _aboutWindow?.Close();
        _over?.Close();
        _over = null;
        ((App)Application.Current).StopListening();
        _tray?.Dispose();
        _settingsWindow?.Close();
        _checkWindow?.Close();
        CloseMini();
        Hide();
        _keys?.Close();
        _sound.Flush();
        await _starting;
        await _cleanCalls;
        await Task.Run(_engine.Stop);
        Close();
    }

    /// <summary>Shows the window again, from the tray too.</summary>
    internal void Reveal(bool activate = true)
    {
        if (_stopped) return;
        if (_mini != null)
        {
            if (_inTray || !activate) return;
            _mini.Activate();
            return;
        }
        _inTray = false;
        ShowActivated = activate;
        Show();
        ShowActivated = true;
        if (!activate) return;
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    void LeavePrompt()
    {
        if (_prompt == Prompt.None) return;
        _prompt = Prompt.None;
        if (_music || _mirroring) UpdateView();
        else ShowWaiting();
    }

    void KeepOpen_Click(object sender, RoutedEventArgs e) => LeavePrompt();
    void CloseAnyway_Click(object sender, RoutedEventArgs e) => Finish(_toTray);
    void ToTray_Click(object sender, RoutedEventArgs e) => ChooseClosing(toTray: true);
    void ToEnd_Click(object sender, RoutedEventArgs e) => ChooseClosing(toTray: false);

    void ChooseClosing(bool toTray)
    {
        _settings.CloseToTray = toTray;
        _settings.Save();
        Leave(toTray);
    }

    void NoReminder_Changed(object sender, RoutedEventArgs e)
    {
        if (_prompt != Prompt.SwitchMusicBack) return;  // only being reset
        _settings.RemindMusic = NoReminder.IsChecked != true;
        _settings.Save();
    }

    void GotIt_Click(object sender, RoutedEventArgs e)
    {
        _savedUnseen = _sleptWithMusic = false;
        SetMusic(false);
        ShowWaiting();
    }

    // ---- recording and screenshots ----

    string NewFile() => Path.Combine(Directory.CreateDirectory(_settings.FilesFolder()).FullName, $"Fernlight {DateTime.Now:yyyy-MM-dd HH.mm.ss}");

    void Record_Click(object sender, RoutedEventArgs e) => Record(!_recording);

    void Record(bool on)
    {
        if (on == _recording || (on && !_mirroring)) return;
        string? path = null;
        try { if (on) path = NewFile(); }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            ShowSavedFile(null, x.Message);
            return;
        }
        _recording = on;
        ShowRecording();
        _engine.Record(path);
    }

    void ShowRecording()
    {
        if (!_recording)
        {
            _recordTimer.Stop();
            _recordSince = null;
        }
        RecordKey.Content = _recording ? "M7 7h10v10H7z" : "M12 5a7 7 0 1 0 0 14a7 7 0 1 0 0-14";
        if (_recording) RecordKey.SetResourceReference(ForegroundProperty, "Accent");
        else RecordKey.ClearValue(ForegroundProperty);
        RecordKey.ToolTip = _recording ? "Stop recording (Ctrl+R)" : "Record (Ctrl+R)";
        AutomationProperties.SetName(RecordKey, _recording ? "Stop recording" : "Record");
        RecordTime.Visibility = _recording ? Visibility.Visible : Visibility.Collapsed;
        ShowRecordTime();
    }

    void ShowRecordTime()
    {
        var t = _recordSince is { } since ? DateTime.UtcNow - since : TimeSpan.Zero;
        RecordTime.Text = t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t:mm\\:ss}" : $"{t:m\\:ss}";
        ShowSign();
    }

    async void Screenshot_Click(object? sender, RoutedEventArgs? e)
    {
        if (!_mirroring || !ShotKey.IsEnabled) return;
        ShotKey.IsEnabled = false;
        string path = "";
        string? error;
        try
        {
            path = NewFile() + ".png";
            error = await Task.Run(() => _engine.Screenshot(path));
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { error = x.Message; }
        ShotKey.IsEnabled = true;
        if (error == null && !App.Testing)
        {
            try
            {
                var picture = new BitmapImage();
                picture.BeginInit();
                picture.CacheOption = BitmapCacheOption.OnLoad;
                picture.UriSource = new Uri(path);
                picture.EndInit();
                Clipboard.SetImage(picture);
            }
            catch (Exception x) when (x is COMException or IOException or NotSupportedException) { }  // another program holds the clipboard; the file is there
        }
        ShowSavedFile(path, error);
    }

    /// <summary>Offers to show the new file for a few seconds, or says what went wrong.</summary>
    void ShowSavedFile(string? path, string? error, string? tell = null)
    {
        _savedTimer.Stop();
        Saved.Visibility = error == null && path != null ? Visibility.Visible : Visibility.Collapsed;
        string? note = error != null ? $"Couldn't save: {error}" : _finishing ? "Finishing your recording…" : tell;
        NotSaved.Visibility = note != null && Ask.Visibility != Visibility.Visible ? Visibility.Visible : Visibility.Collapsed;
        NotSaved.Text = note ?? "";
        ShowNews();
        if (path == null && error == null) return;
        Tell(note ?? (path!.EndsWith(".png") ? "Screenshot saved" : "Recording saved"));
        if (error == null) _savedPath = path!;
        string words = path?.EndsWith(".png") == true ? "Show screenshot" : "Show recording";
        bool narrow = ((FrameworkElement)Content).ActualWidth < 470;  // no room for words next to the other buttons
        Saved.Style = (Style)FindResource(narrow ? "InkKey" : "WordButton");
        Saved.Width = narrow ? 48 : double.NaN;
        Saved.FontSize = narrow ? 22 : 14;
        Saved.Content = narrow ? "M4 6h6l2 3h8v10H4z" : words;
        Saved.ToolTip = words;
        AutomationProperties.SetName(Saved, words);
        _savedTimer.Start();
    }

    void Saved_Click(object sender, RoutedEventArgs e)
    {
        System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{_savedPath}\"")?.Dispose();
        ShowSavedFile(null, null);
        if (_savedUnseen) GotIt_Click(sender, e);
    }

    // ---- devices ----

    void KeepDevice_Changed(object sender, RoutedEventArgs e) => _engine.Remember(KeepDevice.IsChecked == true);
    void DontAllow_Click(object sender, RoutedEventArgs e) => EndPin();

    void EndPin()
    {
        _engine.CancelPin();
        ShowWaiting();
    }

    /// <summary>Another device was turned away, because one is connected already.</summary>
    void AskSwitch(bool ask)
    {
        _askTimeout.Stop();
        Ask.Visibility = ask ? Visibility.Visible : Visibility.Collapsed;
        ShowNews();
        if (!ask) return;
        _askTimeout.Start();
        if (_mini != null) ShowMini(false, activate: false);
        else Reveal(activate: false);
    }

    void NotNow_Click(object sender, RoutedEventArgs e) => AskSwitch(false);

    void Switch_Click(object sender, RoutedEventArgs e)
    {
        AskSwitch(false);
        _switching = true;
        _engine.Disconnect();
    }

    void NotSeen_Click(object sender, RoutedEventArgs e)
    {
        if (_checkWindow == null)
        {
            _checkWindow = new CheckWindow(Resources, () => _settings.Name, async () => { if (Idle) await StartEngineAsync(); }) { WindowStartupLocation = WindowStartupLocation.CenterScreen };
            _checkWindow.SourceInitialized += (s, _) => Themes.PaintTitleBar((Window)s!, Themes.Find(_settings.Theme));
            _checkWindow.Closed += (_, _) => _checkWindow = null;
        }
        if (_checkWindow.WindowState == WindowState.Minimized) _checkWindow.WindowState = WindowState.Normal;
        _checkWindow.Show();
        _checkWindow.Activate();
    }

    // ---- sleep and network changes ----

    /// <summary>An address came or went. The engine's announcements don't survive that, not even when the same address returns.</summary>
    void OnNetwork()
    {
        string now = string.Join(' ', Network.Addresses());
        if (now == _network) return;
        bool wasOffline = _network == "";
        _network = now;
        Renew();
        if (Idle && _prompt == Prompt.None && !_savedUnseen && wasOffline != (now == "")) ShowWaiting();
    }

    /// <summary>Restarts the engine soon, or after the session if a phone is connected.</summary>
    void Renew()
    {
        _announced = default;
        _tries = 0;
        _networkChanged.Stop();
        _networkChanged.Start();
    }

    void OnPower(PowerModes mode)
    {
        if (_stopped) return;
        if (mode == PowerModes.Resume) Renew();
        if (mode != PowerModes.Suspend || !(_music || _mirroring)) return;
        _sleptWithMusic = _music && !_mirroring;
        _engine.Disconnect();  // completes a recording too
        // Windows waits about two seconds for this. The engine needs this window's thread meanwhile, so keep it going.
        var frame = new DispatcherFrame();
        var end = DateTime.UtcNow.AddSeconds(1.5);
        var check = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
        check.Tick += (_, _) => { if (!(_music || _mirroring || _recordSince != null) || DateTime.UtcNow > end) frame.Continue = false; };
        check.Start();
        Dispatcher.PushFrame(frame);
        check.Stop();
    }

    // ---- shortcuts in games ----

    /// <summary>The window in front is Fernlight's own, so its changes can be seen there.</summary>
    bool InFront => IsActive && IsVisible && !Full;

    void OnShortcut(Shortcut id)
    {
        switch (id)
        {
            case Shortcut.PlayPause: _player.PlayPause(); break;
            case Shortcut.Next: _player.Next(); break;
            case Shortcut.Previous: _player.Previous(); break;
            case Shortcut.Louder: _sound.Volume += 5; break;
            case Shortcut.Quieter: _sound.Volume -= 5; break;
            case Shortcut.Record: Record(!_recording); return;
            case Shortcut.Screenshot: Screenshot_Click(null, null); return;
        }
        bool loud = id is Shortcut.Louder or Shortcut.Quieter;
        if (!loud) ShowSong();
        else if (InFront || _mini?.IsActive == true) return;
        else if (_mirroring) Tell($"Volume {_sound.Volume:0}%");
        else Over.ShowSong(_sound.Volume);
    }

    /// <summary>Shows the song over the game, unless one of the players can be seen.</summary>
    void ShowSong()
    {
        if (!_stopped && _music && !_mirroring && !PlayerInView) Over.ShowSong();
    }

    bool PlayerInView
    {
        get
        {
            if (_mini != null) return true;
            if (!IsVisible || WindowState == WindowState.Minimized || Music.Visibility != Visibility.Visible) return false;
            // Not when a game covers it.
            var middle = PointToScreen(new Point(ActualWidth / 2, ActualHeight / 2));
            return GetAncestor(WindowFromPoint(new Dot { X = (int)middle.X, Y = (int)middle.Y }), 2) == new WindowInteropHelper(this).Handle;
        }
    }
    Overlay Over => _over ??= new Overlay(_player, Resources);

    /// <summary>Says something over the game, or over Fernlight in fullscreen.</summary>
    void Tell(string text) { if (!InFront && !_stopped) Over.ShowNote(text); }

    void ShowSign()
    {
        bool on = _recording && Full && _mirroring && !_stopped;
        if (on || _over != null) Over.ShowRecording(on ? RecordTime.Text : null, new WindowInteropHelper(this).Handle);
    }

    void ShowShortcuts()
    {
        if (_shortcutsWindow == null)
        {
            _shortcutsWindow = new ShortcutsWindow(_settings, _shortcuts, Resources) { WindowStartupLocation = WindowStartupLocation.CenterScreen, Topmost = Topmost || Full };
            _shortcutsWindow.SourceInitialized += (s, _) => Themes.PaintTitleBar((Window)s!, Themes.Find(_settings.Theme));
            _shortcutsWindow.Closed += (_, _) => _shortcutsWindow = null;
        }
        if (_shortcutsWindow.WindowState == WindowState.Minimized) _shortcutsWindow.WindowState = WindowState.Normal;
        _shortcutsWindow.Show();
        _shortcutsWindow.Activate();
    }

    void ShowAbout()
    {
        if (_aboutWindow == null)
        {
            _aboutWindow = new AboutWindow(Resources) { WindowStartupLocation = WindowStartupLocation.CenterScreen, Topmost = Topmost || Full };
            _aboutWindow.SourceInitialized += (s, _) => Themes.PaintTitleBar((Window)s!, Themes.Find(_settings.Theme));
            _aboutWindow.Closed += (_, _) => _aboutWindow = null;
        }
        if (_aboutWindow.WindowState == WindowState.Minimized) _aboutWindow.WindowState = WindowState.Normal;
        _aboutWindow.Show();
        _aboutWindow.Activate();
    }

    // ---- new versions ----

    /// <summary>Asks once a day, or again after an hour if there was no answer.</summary>
    async Task CheckUpdatesAsync()
    {
        _updateTimer.Interval = TimeSpan.FromHours(1);
        if (_stopped || !_settings.CheckUpdates || DateTime.UtcNow - _updateAsked < TimeSpan.FromHours(23.5)) return;
        DateTime before = _updateAsked;
        _updateAsked = DateTime.UtcNow;
        var (answered, newer) = await Updates.AskAsync();
        if (!answered) _updateAsked = before;
        else _newer = newer;
        if (!_stopped) ShowNews();
    }

    /// <summary>Tells about a new version, but only on the waiting screen, and never by opening the window.</summary>
    void ShowNews()
    {
        bool show = _newer != null && _settings.CheckUpdates && _settings.SkippedVersion != _newer.ToString() && Info.Visibility == Visibility.Visible
            && _prompt == Prompt.None && Pin.Visibility != Visibility.Visible && Ask.Visibility != Visibility.Visible && NotSaved.Visibility != Visibility.Visible;
        News.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (show) NewsText.Text = $"Fernlight {_newer} is out";
    }

    void SkipVersion_Click(object sender, RoutedEventArgs e)
    {
        _settings.SkippedVersion = _newer?.ToString() ?? "";
        _settings.Save();
        ShowNews();
    }

    void GetVersion_Click(object sender, RoutedEventArgs e)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Updates.Page) { UseShellExecute = true })?.Dispose(); }
        catch (System.ComponentModel.Win32Exception) { NewsText.Text = $"Couldn't open {Updates.Page}"; }
    }

    // ---- the window for OBS ----

    /// <summary>Opens, hides or closes the extra window, whichever is right now. It stays hidden while nothing is mirrored.</summary>
    void ShowClean()
    {
        if (!_settings.Clean || _stopped)
        {
            if (_clean is not { } old) return;
            _clean = null;
            old.Hide();
            // The engine has to let go of the window before it's gone.
            _cleanCalls = _cleanCalls.ContinueWith(_ => _engine.SetCleanWindow(0), TaskScheduler.Default);
            _cleanCalls.ContinueWith(_ => Dispatcher.BeginInvoke(old.Close), TaskScheduler.Default);
            return;
        }
        if (!_mirroring)
        {
            _clean?.Hide();
            return;
        }
        if (_clean == null)
        {
            var window = _clean = new CleanWindow(_settings);
            window.Closing += (_, e) =>
            {
                if (_clean != window) return;  // we close it ourselves
                e.Cancel = true;
                _settings.Clean = false;
                _settings.Save();
                _settingsWindow?.ShowPicture();
                _ = Dispatcher.BeginInvoke(ShowClean);
            };
            window.Fit(_videoWidth, _videoHeight);
            window.Show();
            nint handle = window.Video.Handle;
            _cleanCalls = _cleanCalls.ContinueWith(_ => _engine.SetCleanWindow(handle), TaskScheduler.Default);
            return;
        }
        _clean.Fit(_videoWidth, _videoHeight);
        _clean.Show();
    }

    // ---- settings ----

    void ShowStream()
    {
        ulong frames = _engine.VideoFrames();
        var now = DateTime.UtcNow;
        double fps = frames < _counted.Frames ? 0 : (frames - _counted.Frames) / (now - _counted.At).TotalSeconds;
        _counted = (frames, now);
        _settingsWindow?.Stream = _mirroring ? $"{_videoWidth} x {_videoHeight} at {fps:0} fps" : "";
    }

    void Gear_Click(object sender, RoutedEventArgs e) => ShowSettings();

    void ShowSettings()
    {
        if (Setup.IsVisible)  // it asks the same things
        {
            Reveal();
            return;
        }
        if (_settingsWindow == null)
        {
            _settingsWindow = new SettingsWindow(_settings, _engine, Resources);
            _settingsWindow.ThemeChanged += ApplyTheme;
            _settingsWindow.NameChanged += () => _ = UseSettingsAsync();
            _settingsWindow.SourceInitialized += (s, _) => Themes.PaintTitleBar((Window)s!, Themes.Find(_settings.Theme));
            _settingsWindow.Closed += (_, _) => { _settingsWindow = null; _streamTimer.Stop(); };
            _settingsWindow.AboutRequested += ShowAbout;
            _settingsWindow.ShortcutsRequested += ShowShortcuts;
            _settingsWindow.CleanChanged += ShowClean;
            _settingsWindow.UpdatesChanged += () => { ShowNews(); _ = CheckUpdatesAsync(); };
            _settingsWindow.PictureChanged += () => _ = UseSettingsAsync();
            // Not owned by this window: minimizing it would hide the settings too, for good.
            _settingsWindow.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            _settingsWindow.Topmost = Topmost || Full;
            _streamTimer.Start();
        }
        if (_settingsWindow.WindowState == WindowState.Minimized) _settingsWindow.WindowState = WindowState.Normal;
        _settingsWindow.Show();
        _settingsWindow.Activate();
    }

    /// <summary>Announces a changed name, picture setting or network address, and tries again after a failed start. That needs a restart of the engine, so it waits until no phone is connected.</summary>
    async Task UseSettingsAsync()
    {
        while (Idle && Wanted is var wanted && wanted != _announced && wanted.Item5 != "")  // nothing to announce while offline
            if (!await StartEngineAsync()) return;
    }

    /// <summary>Whether a phone uses this PC for music. Remembered, so that the next start can tell if it was left hanging.</summary>
    void SetMusic(bool on)
    {
        if (on) _sleptWithMusic = false;
        _music = on;
        _tip = false;
        if (_settings.HeldByPhone == on) return;
        _settings.HeldByPhone = on;
        _settings.Save();
    }

    void ShowInfo(string heading, string detail, string pin = "", bool guide = false, Prompt prompt = Prompt.None, Button[]? choices = null)
    {
        _pinTimeout.Stop();
        _prompt = Prompt.None;
        NoReminder.IsChecked = false;
        _prompt = prompt;
        Heading.Text = heading;
        Detail.Text = detail;
        Detail.Visibility = detail == "" ? Visibility.Collapsed : Visibility.Visible;
        Pin.Text = string.Join(" ", pin.ToCharArray());
        Pin.Visibility = pin == "" ? Visibility.Collapsed : Visibility.Visible;
        KeepDevice.Visibility = Pin.Visibility;
        Guide.ThenBack = _tip;
        Guide.Visibility = guide ? Visibility.Visible : Visibility.Collapsed;
        Outline.Visibility = guide ? Visibility.Collapsed : Visibility.Visible;
        Choices.Visibility = choices == null ? Visibility.Collapsed : Visibility.Visible;
        foreach (Button b in Choices.Children) b.Visibility = choices?.Contains(b) == true ? Visibility.Visible : Visibility.Collapsed;
        NoReminder.Visibility = prompt == Prompt.SwitchMusicBack ? Visibility.Visible : Visibility.Collapsed;
        UpdateView();
    }

    void Info_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        bool narrow = Info.ActualWidth < 540;
        Grid.SetColumn(Art, narrow ? 0 : 1);
        Grid.SetRowSpan(Art, narrow ? 1 : 2);
        Grid.SetRow(Words, narrow ? 1 : 0);
        Grid.SetRowSpan(Words, narrow ? 1 : 2);
        Words.Margin = narrow ? new Thickness(0, 20, 0, 0) : new Thickness(0, 0, 32, 0);
        (Heading.FontSize, Heading.LineHeight, Detail.FontSize) = narrow ? (28, 32, 16) : (40, 44, 18);
    }

    void UpdateView()
    {
        bool playing = _music && !_mirroring, music = playing && _prompt == Prompt.None;
        _keys?.Active = playing;
        bool video = _mirroring && _prompt == Prompt.None;
        Video.Visibility = video ? Visibility.Visible : Visibility.Hidden;
        Music.Visibility = music ? Visibility.Visible : Visibility.Collapsed;
        Info.Visibility = video || music || Setup.IsVisible ? Visibility.Collapsed : Visibility.Visible;
        Gear.Visibility = Info.Visibility;
        Tools.Visibility = video && !Full ? Visibility.Visible : Visibility.Collapsed;
        if (_mini != null && !music) ShowMini(false, activate: _mirroring || _prompt != Prompt.None || _pinTimeout.IsEnabled);
        // Keep the display on while mirroring (continuous | display required).
        SetThreadExecutionState(_mirroring ? 0x80000002 : 0x80000000);
        ShowNews();
        ShowClean();
        ShowSign();
        if (!_stopped) _shortcuts.Use(_music, _mirroring);
    }

    /// <summary>Swaps the window for the mini player, or back. Coming back by itself doesn't steal the keyboard.</summary>
    void ShowMini(bool show, bool activate = true)
    {
        if (show == (_mini != null)) return;
        if (show)
        {
            _mini = new MiniPlayer(_player, _sound, Resources);
            if (_miniPlace is { } place) (_mini.Left, _mini.Top) = (place.X, place.Y);
            _mini.FullRequested += () => ShowMini(false);
            _mini.Closed += (_, _) => { if (_mini != null) CloseRequested(); };  // closed by the user, not by us
            _mini.Show();
            Hide();
            return;
        }
        ShowActivated = activate;
        Show();
        ShowActivated = true;
        CloseMini();
    }

    void CloseMini()
    {
        if (_mini is not { } mini) return;
        _mini = null;
        _miniPlace = new Point(mini.Left, mini.Top);
        mini.Close();
    }

    // ---- window ----

    /// <summary>Gives the window the picture's shape, keeping its center and staying on screen.</summary>
    void FitToVideo()
    {
        if (WindowState != WindowState.Normal || _videoHeight == 0) return;
        Rect area = Area;
        var content = (FrameworkElement)Content;
        Tools.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double frameWidth = ActualWidth - content.ActualWidth, frameHeight = ActualHeight - content.ActualHeight + Tools.DesiredSize.Height;
        double scale = Math.Min((area.Width * 0.7 - frameWidth) / _videoWidth, (area.Height * 0.88 - frameHeight) / _videoHeight);
        double centerX = Left + ActualWidth / 2, centerY = Top + ActualHeight / 2;
        Width = Math.Max(MinWidth, _videoWidth * scale + frameWidth);
        Height = Math.Max(MinHeight, _videoHeight * scale + frameHeight);
        Left = Math.Clamp(centerX - Width / 2, area.Left, Math.Max(area.Left, area.Right - Width));
        Top = Math.Clamp(centerY - Height / 2, area.Top, Math.Max(area.Top, area.Bottom - Height));
    }

    void OnTop_Click(object sender, RoutedEventArgs e)
    {
        Topmost = !Topmost;
        if (Topmost) OnTop.SetResourceReference(ForegroundProperty, "Accent");
        else OnTop.ClearValue(ForegroundProperty);
        OnTop.ToolTip = Topmost ? "Stop keeping on top" : "Keep on top";
        AutomationProperties.SetName(OnTop, (string)OnTop.ToolTip);
        if (_settingsWindow != null) _settingsWindow.Topmost = Topmost;
    }

    bool Full => WindowStyle == WindowStyle.None;

    void Full_Click(object sender, RoutedEventArgs e) => ShowFull(!Full);

    void ShowFull(bool full)
    {
        if (full == Full) return;
        WindowState = WindowState.Normal;
        WindowStyle = full ? WindowStyle.None : WindowStyle.SingleBorderWindow;
        ResizeMode = full ? ResizeMode.NoResize : ResizeMode.CanResize;
        if (full) WindowState = WindowState.Maximized;
        UpdateView();
        if (!full && _mirroring) FitToVideo();
    }

    /// <summary>The window took the phone's shape for mirroring: give it back its own.</summary>
    void RestoreSize()
    {
        if (_sizeBefore is not { } size) return;
        _sizeBefore = null;
        ShowFull(false);
        if (WindowState != WindowState.Normal) return;
        Rect area = Area;
        double centerX = Left + ActualWidth / 2, centerY = Top + ActualHeight / 2;
        (Width, Height) = (size.Width, size.Height);
        Left = Math.Clamp(centerX - Width / 2, area.Left, Math.Max(area.Left, area.Right - Width));
        Top = Math.Clamp(centerY - Height / 2, area.Top, Math.Max(area.Top, area.Bottom - Height));
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.F11 || (e.Key == Key.Escape && Full))
        {
            ShowFull(!Full);
            e.Handled = true;
        }
        if (Keyboard.Modifiers == ModifierKeys.Control && _mirroring && !e.IsRepeat && e.Key is (Key.R or Key.S))
        {
            if (e.Key == Key.R) Record(!_recording);
            else Screenshot_Click(null, null);
            e.Handled = true;
        }
        base.OnPreviewKeyDown(e);
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_stopped) return;
        e.Cancel = true;
        _ = Dispatcher.BeginInvoke(CloseRequested);  // a window can't be shown or hidden while it is closing
    }

    void ApplyTheme()
    {
        var theme = Themes.Find(_settings.Theme);
        Themes.Fill(Resources, theme);
        Themes.PaintTitleBar(this, theme);
        if (_settingsWindow != null) Themes.PaintTitleBar(_settingsWindow, theme);
        if (_checkWindow != null) Themes.PaintTitleBar(_checkWindow, theme);
        if (_shortcutsWindow != null) Themes.PaintTitleBar(_shortcutsWindow, theme);
        if (_aboutWindow != null) Themes.PaintTitleBar(_aboutWindow, theme);
    }
}
