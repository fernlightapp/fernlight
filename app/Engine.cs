// SPDX-License-Identifier: GPL-3.0-or-later
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Fernlight;

/// <summary>The receiving engine (engine.dll). <see cref="Received"/> is raised on engine threads.</summary>
sealed class Engine
{
    [StructLayout(LayoutKind.Sequential)]
    struct Config
    {
        public nint Name, DataDir;
        public int Width, Height, Fps, RequirePin;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate void EventFn(nint user, nint json, nint data, int size);

    [DllImport("engine")] static extern nint fernlight_create(in Config config, EventFn onEvent, nint user);
    [DllImport("engine")] static extern int fernlight_start(nint r);
    [DllImport("engine")] static extern void fernlight_set_window(nint r, nint hwnd);
    [DllImport("engine")] static extern void fernlight_set_clean_window(nint r, nint hwnd);
    [DllImport("engine")] static extern ulong fernlight_clean_frames(nint r);
    [DllImport("engine")] static extern void fernlight_set_smooth(nint r, int smooth);
    [DllImport("engine")] static extern void fernlight_disconnect(nint r);
    [DllImport("engine")] static extern void fernlight_destroy(nint r);
    [DllImport("engine")] static extern nint fernlight_last_error();
    [DllImport("engine")] static extern int fernlight_test_video(nint r, int width, int height, int frames);
    [DllImport("engine")] static extern void fernlight_allow_new(nint r, int allow);
    [DllImport("engine")] static extern void fernlight_remember(nint r, int remember);
    [DllImport("engine")] static extern void fernlight_cancel_pin(nint r);
    [DllImport("engine")] static extern void fernlight_list_devices(nint r, OutputFn onDevice, nint user);
    [DllImport("engine")] static extern void fernlight_forget_device(nint r, [MarshalAs(UnmanagedType.LPUTF8Str)] string deviceId);
    [DllImport("engine")] static extern void fernlight_record(nint r, [MarshalAs(UnmanagedType.LPUTF8Str)] string? path);
    [DllImport("engine")] static extern int fernlight_screenshot(nint r, [MarshalAs(UnmanagedType.LPUTF8Str)] string path);
    [DllImport("engine")] static extern ulong fernlight_video_frames(nint r);
    [DllImport("engine")] static extern void fernlight_set_volume(nint r, double volume);
    [DllImport("engine")] static extern void fernlight_set_output(nint r, [MarshalAs(UnmanagedType.LPUTF8Str)] string deviceId);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void OutputFn(nint user, nint id, nint name);
    [DllImport("engine")] static extern void fernlight_list_outputs(OutputFn onOutput, nint user);
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool SetDllDirectory(string path);

    readonly EventFn _callback;  // kept in a field so it isn't collected while the engine uses it
    readonly Lock _gate = new();  // the sound calls may come while Fernlight is closing
    readonly Lock _cleanGate = new();  // for calls that need the window's thread to be free, so that thread never takes it. Before _gate
    nint _handle, _clean;

    public event Action<JsonElement, byte[]?>? Received;

    public Engine() => _callback = OnEvent;

    /// <summary>GStreamer ships next to the app in a release; during development it comes from MSYS2.</summary>
    static readonly string Bundled = Path.Combine(AppContext.BaseDirectory, "gstreamer");

    /// <summary>Where the settings are kept: in the user's own folder once installed, next to the app during development.</summary>
    public static string DataFolder()
    {
        string beside = Path.Combine(AppContext.BaseDirectory, "data");
        return Directory.Exists(beside) || !Directory.Exists(Bundled) ? beside
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Fernlight");
    }

    static void FindGStreamer(string dataDir)
    {
        bool bundled = Directory.Exists(Bundled);
        SetDllDirectory(bundled ? Path.Combine(Bundled, "bin") : @"C:\msys64\ucrt64\bin");
        if (!bundled) return;
        // Only our own plugins, whatever other GStreamer this PC has.
        Environment.SetEnvironmentVariable("GST_PLUGIN_SYSTEM_PATH_1_0", Path.Combine(Bundled, "lib", "gstreamer-1.0"));
        Environment.SetEnvironmentVariable("GST_PLUGIN_PATH_1_0", "");
        Environment.SetEnvironmentVariable("GST_REGISTRY_1_0", Path.Combine(dataDir, "gstreamer.bin"));
        Environment.SetEnvironmentVariable("GST_REGISTRY_FORK", "no");
    }

    /// <summary>Starts receiving. Takes a moment, so call it off the window's thread.</summary>
    public void Start(string name, string dataDir, nint window, int width, int height, int fps, bool allowNew, bool smooth)
    {
        FindGStreamer(dataDir);
        Directory.CreateDirectory(dataDir);
        var config = new Config
        {
            Name = Marshal.StringToCoTaskMemUTF8(name), DataDir = Marshal.StringToCoTaskMemUTF8(dataDir),
            Width = width, Height = height, Fps = fps, RequirePin = 1,
        };
        try
        {
            _handle = fernlight_create(in config, _callback, 0);
            if (_handle == 0) throw new InvalidOperationException(LastError());
            fernlight_set_window(_handle, window);
            lock (_cleanGate) fernlight_set_clean_window(_handle, _clean);
            fernlight_allow_new(_handle, allowNew ? 1 : 0);
            fernlight_set_smooth(_handle, smooth ? 1 : 0);
            if (fernlight_start(_handle) == 0) return;
            string error = LastError();
            Stop();
            throw new InvalidOperationException(error);
        }
        finally
        {
            Marshal.FreeCoTaskMem(config.Name);
            Marshal.FreeCoTaskMem(config.DataDir);
        }
    }

    /// <summary>Shows the picture in this window as well; 0 stops that. Never call it on the window's thread, which has to help.</summary>
    public void SetCleanWindow(nint window)
    {
        lock (_cleanGate)
        {
            _clean = window;
            if (_handle != 0) fernlight_set_clean_window(_handle, window);
        }
    }

    public void Disconnect() { if (_handle != 0) fernlight_disconnect(_handle); }

    public void TestVideo(int width, int height, int frames) => _ = fernlight_test_video(_handle, width, height, frames);

    /// <summary>Pictures shown since mirroring started.</summary>
    public ulong VideoFrames() { lock (_gate) return _handle != 0 ? fernlight_video_frames(_handle) : 0; }

    /// <summary>Records into this file (without its ending) until null. The "recording" and "recorded" events tell how it goes.</summary>
    public void Record(string? path) { lock (_gate) if (_handle != 0) fernlight_record(_handle, path); }

    /// <summary>Saves the picture as PNG. Null, or what went wrong. Takes a moment, so call it off the window's thread.</summary>
    public string? Screenshot(string path)
    {
        lock (_gate) return _handle == 0 ? "nothing is connected" : fernlight_screenshot(_handle, path) == 0 ? null : LastError();
    }

    /// <summary>Whether a small buffer hides short hiccups. Can take a moment while something plays.</summary>
    public void SetSmooth(bool smooth) { lock (_gate) if (_handle != 0) fernlight_set_smooth(_handle, smooth ? 1 : 0); }

    /// <summary>Whether unknown devices get a PIN.</summary>
    public void AllowNew(bool allow) { lock (_gate) if (_handle != 0) fernlight_allow_new(_handle, allow ? 1 : 0); }

    /// <summary>Whether the next device that enters its PIN is remembered, or let in just once.</summary>
    public void Remember(bool remember) { lock (_gate) if (_handle != 0) fernlight_remember(_handle, remember ? 1 : 0); }

    /// <summary>The PIN on screen stops working.</summary>
    public void CancelPin() { lock (_gate) if (_handle != 0) fernlight_cancel_pin(_handle); }

    /// <summary>The devices that connect without a PIN.</summary>
    public List<(string Id, string Name)> Devices()
    {
        var found = new List<(string, string)>();
        lock (_gate) if (_handle != 0) fernlight_list_devices(_handle, (_, id, name) => found.Add((Marshal.PtrToStringUTF8(id)!, Marshal.PtrToStringUTF8(name)!)), 0);
        return found;
    }

    /// <summary>The device needs a PIN again. Ends its session if it is connected.</summary>
    public void Forget(string id) { lock (_gate) if (_handle != 0) fernlight_forget_device(_handle, id); }

    public void SetVolume(double volume) { lock (_gate) if (_handle != 0) fernlight_set_volume(_handle, volume); }

    /// <summary>Plays on the speaker with this id; empty follows Windows. Can take a moment.</summary>
    public void SetOutput(string id) { lock (_gate) if (_handle != 0) fernlight_set_output(_handle, id); }

    /// <summary>The speakers and headphones connected to this PC.</summary>
    public static List<(string Id, string Name)> Outputs()
    {
        var found = new List<(string, string)>();
        fernlight_list_outputs((_, id, name) => found.Add((Marshal.PtrToStringUTF8(id)!, Marshal.PtrToStringUTF8(name)!)), 0);
        return found;
    }

    /// <summary>Blocks until every engine thread has ended. Never call it on the window's thread.</summary>
    public void Stop()
    {
        nint handle;
        lock (_cleanGate)
        {
            lock (_gate) (handle, _handle) = (_handle, 0);
            if (handle != 0) fernlight_destroy(handle);
        }
    }

    static string LastError() => Marshal.PtrToStringUTF8(fernlight_last_error()) ?? "unknown error";

    void OnEvent(nint user, nint json, nint data, int size)
    {
        try
        {
            byte[]? bytes = null;
            if (data != 0 && size > 0) Marshal.Copy(data, bytes = new byte[size], 0, size);
            using var doc = JsonDocument.Parse(Marshal.PtrToStringUTF8(json)!);
            Received?.Invoke(doc.RootElement.Clone(), bytes);
        }
        catch (JsonException) { }  // a phone sent text that isn't valid UTF-8: skip it, never crash the engine thread
    }
}
