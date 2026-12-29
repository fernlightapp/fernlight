// SPDX-License-Identifier: GPL-3.0-or-later
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows;

namespace Fernlight;

/// <summary>Starts Fernlight once. Starting it again brings the running one back, for example from the tray.</summary>
public partial class App : Application
{
    [DllImport("user32")] static extern bool AllowSetForegroundWindow(int processId);

    /// <summary>Development only: set to a folder, it turns on SavePictures and leaves the clipboard alone.</summary>
    static readonly string Pictures = Environment.GetEnvironmentVariable("FERNLIGHT_PICTURES") ?? "";
    internal static bool Testing => Pictures != "";

    /// <summary>Development only: draws the open windows to picture files, for tests on a desktop that nobody sees.</summary>
    void SavePictures(string folder)
    {
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        timer.Tick += (_, _) =>
        {
            foreach (Window w in Windows)
            {
                if (!w.IsVisible || w.Content is not FrameworkElement { ActualWidth: > 0, ActualHeight: > 0 } content) continue;
                var picture = new System.Windows.Media.DrawingVisual();
                var area = new Rect(0, 0, content.ActualWidth, content.ActualHeight);
                using (var d = picture.RenderOpen())
                {
                    d.DrawRectangle(w.Background, null, area);
                    d.DrawRectangle(new System.Windows.Media.VisualBrush(content) { Stretch = System.Windows.Media.Stretch.None, ViewboxUnits = System.Windows.Media.BrushMappingMode.Absolute, Viewbox = area }, null, area);
                }
                var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)area.Width, (int)area.Height, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                bitmap.Render(picture);
                var png = new System.Windows.Media.Imaging.PngBitmapEncoder { Frames = { System.Windows.Media.Imaging.BitmapFrame.Create(bitmap) } };
                using var file = System.IO.File.Create(System.IO.Path.Combine(folder, w.Title + ".png"));
                png.Save(file);
            }
        };
        timer.Start();
    }

    Mutex? _running;              // held until this process ends
    EventWaitHandle? _open, _quit;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args is [Network.FirewallArgument])
        {
            Shutdown(Network.WriteFirewallRule());
            return;
        }
        if (e.Args is [QuitArgument])
        {
            Shutdown(QuitOther() ? 0 : 1);
            return;
        }
        // One per folder, so that a test copy can run next to the real one.
        string id = @"Local\Fernlight-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(AppContext.BaseDirectory.ToLowerInvariant())))[..16];
        _running = new Mutex(false, id);
        if (!Take(TimeSpan.Zero))
        {
            if (EventWaitHandle.TryOpenExisting(id + "-open", out var other))
            {
                AllowSetForegroundWindow(-1);
                other.Set();
                Shutdown();
                return;
            }
            // The other one is just closing. Its engine must be gone before ours can start.
            if (!Take(TimeSpan.FromSeconds(10)))
            {
                Shutdown();
                return;
            }
        }
        var window = new MainWindow();
        MainWindow = window;
        _open = new EventWaitHandle(false, EventResetMode.AutoReset, id + "-open");
        _quit = new EventWaitHandle(false, EventResetMode.AutoReset, $@"Local\Fernlight-quit-{Environment.ProcessId}");  // for updates
        Listen(_open, () => window.Reveal());
        Listen(_quit, window.Quit);
        if (Testing) SavePictures(Pictures);
        window.Begin(inTray: e.Args.Contains(Fernlight.Startup.TrayArgument));
    }

    /// <summary>For the installer: ends the Fernlight that runs from this folder.</summary>
    const string QuitArgument = "--quit";

    static bool QuitOther()
    {
        bool gone = true;
        foreach (var p in System.Diagnostics.Process.GetProcessesByName(System.IO.Path.GetFileNameWithoutExtension(Environment.ProcessPath)))
        {
            using (p)
            {
                try
                {
                    if (p.Id == Environment.ProcessId || !string.Equals(p.MainModule?.FileName, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase)) continue;
                    if (EventWaitHandle.TryOpenExisting($@"Local\Fernlight-quit-{p.Id}", out var quit)) using (quit) quit.Set();
                    gone &= p.WaitForExit(60000);  // it may first ask its user to switch the music back
                }
                catch (Exception x) when (x is System.ComponentModel.Win32Exception or InvalidOperationException) { }  // it just ended, or belongs to another user
            }
        }
        return gone;
    }

    /// <summary>Fernlight is closing: from now on, starting it again waits for that instead of opening this one.</summary>
    internal void StopListening() => _open?.Dispose();

    bool Take(TimeSpan wait)
    {
        try { return _running!.WaitOne(wait); }
        catch (AbandonedMutexException) { return true; }  // the last one ended without letting go: it's ours now
    }

    void Listen(EventWaitHandle signal, Action action) =>
        ThreadPool.RegisterWaitForSingleObject(signal, (_, _) => Dispatcher.BeginInvoke(action), null, Timeout.Infinite, executeOnlyOnce: false);
}
