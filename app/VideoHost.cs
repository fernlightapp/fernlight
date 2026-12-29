// SPDX-License-Identifier: GPL-3.0-or-later
using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace Fernlight;

/// <summary>A black native window that the engine draws video into.</summary>
/// <param name="passMouse">Leaves the mouse to the window around it.</param>
sealed class VideoHost(bool passMouse) : HwndHost
{
    public VideoHost() : this(false) { }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct WndClass
    {
        public uint Style;
        public nint WndProc;
        public int ClassExtra, WindowExtra;
        public nint Instance, Icon, Cursor, Background;
        public string? Menu;
        public string Name;
    }

    [DllImport("user32", CharSet = CharSet.Unicode)] static extern ushort RegisterClassW(in WndClass c);
    [DllImport("user32", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern nint CreateWindowExW(int ex, string cls, string? title, int style, int x, int y, int w, int h,
        nint parent, nint menu, nint instance, nint param);
    [DllImport("user32")] static extern bool DestroyWindow(nint hwnd);
    [DllImport("user32")] static extern nint LoadCursorW(nint instance, nint name);
    [DllImport("gdi32")] static extern nint GetStockObject(int id);

    const string ClassName = "FernlightVideo";
    static readonly ushort Registered = RegisterClassW(new WndClass
    {
        WndProc = NativeLibrary.GetExport(NativeLibrary.Load("user32"), "DefWindowProcW"),
        Cursor = LoadCursorW(0, 32512),   // arrow
        Background = GetStockObject(4),   // black
        Name = ClassName,
    });

    protected override HandleRef BuildWindowCore(HandleRef parent)
    {
        const int disabled = 0x08000000, child = 0x40000000, visible = 0x10000000, clipChildren = 0x02000000, clipSiblings = 0x04000000;
        nint hwnd = Registered == 0 ? 0 : CreateWindowExW(0, ClassName, null, child | visible | clipChildren | clipSiblings | (passMouse ? disabled : 0),
            0, 0, 1, 1, parent.Handle, 0, 0, 0);
        if (hwnd == 0) throw new System.ComponentModel.Win32Exception();
        return new HandleRef(this, hwnd);
    }

    protected override void DestroyWindowCore(HandleRef hwnd) => DestroyWindow(hwnd.Handle);
}
