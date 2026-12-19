using System.ComponentModel;
using System.Runtime.InteropServices;
using WinRT.Interop;

namespace ZOpenStorm.App;

internal sealed class TrayIcon : IDisposable
{
    private const uint Callback = 0x8000 + 41;
    private readonly MainWindow window;
    private readonly Action pause, exit;
    private readonly nint hwnd, icon;
    private readonly SubclassProc procedure;
    private readonly uint taskbarCreated;
    private const string ActivateMessage = "ZOpenStorm.ActivateMainWindow";
    private readonly uint reactivate;
    private bool visible;

    public TrayIcon(MainWindow window, Action pause, Action exit)
    {
        this.window = window;
        this.pause = pause;
        this.exit = exit;
        hwnd = WindowNative.GetWindowHandle(window);
        icon = LoadImageW(0, Path.Combine(AppContext.BaseDirectory, "Assets", "OpenStorm.ico"), 1, 0, 0, 0x10 | 0x40);
        procedure = OnMessage;
        taskbarCreated = RegisterWindowMessageW("TaskbarCreated");
        reactivate = RegisterWindowMessageW(ActivateMessage);
        if (!SetWindowSubclass(hwnd, procedure, 1, 0))
        {
            if (icon != 0) DestroyIcon(icon);
            throw new Win32Exception();
        }
    }
    public static void ActivateExisting(bool demo)
    {
        var target = FindWindowW(null, demo ? "Z-OpenStorm · 演示设备" : "Z-OpenStorm");
        if (target != 0)
        {
            ShowWindow(target, 9);
            SetForegroundWindow(target);
            PostMessageW(target, RegisterWindowMessageW(ActivateMessage), 0, 0);
        }
    }
    private NotifyData Data() => new()
    {
        Size = (uint)Marshal.SizeOf<NotifyData>(), Window = hwnd, Id = 1, Flags = 7, Message = Callback,
        Icon = icon, Tip = "Z-OpenStorm", Info = "", InfoTitle = ""
    };
    public void Show()
    {
        if (visible) return;
        var data = Data();
        if (!Shell_NotifyIconW(0, ref data)) throw new IOException("无法添加托盘图标。");
        visible = true;
    }
    public void Hide()
    {
        if (!visible) return;
        var data = Data();
        Shell_NotifyIconW(2, ref data);
        visible = false;
    }
    private nint OnMessage(nint handle, uint message, nuint wparam, nint lparam, nuint id, nuint data)
    {
        if (message == reactivate) { window.ShowWindow(); return 0; }
        if (message == taskbarCreated && visible)
        {
            visible = false;
            try { Show(); } catch { window.ShowWindow(); }
        }
        if (message == Callback)
        {
            if (lparam is 0x202 or 0x203 or 0x400 or 0x401) window.ShowWindow();
            if (lparam is 0x205 or 0x7B) Menu();
            return 0;
        }
        return DefSubclassProc(handle, message, wparam, lparam);
    }
    private void Menu()
    {
        nint menu = CreatePopupMenu();
        try
        {
            AppendMenuW(menu, 0, 1, "打开 Z-OpenStorm");
            AppendMenuW(menu, 0, 2, "暂停或恢复后台任务");
            AppendMenuW(menu, 0, 3, "退出");
            GetCursorPos(out var p);
            SetForegroundWindow(hwnd);
            switch (TrackPopupMenu(menu, 0x100 | 2, p.X, p.Y, 0, hwnd, 0))
            {
                case 1: window.ShowWindow(); break;
                case 2: pause(); break;
                case 3: exit(); break;
            }
        }
        finally { DestroyMenu(menu); }
    }
    public void Dispose()
    {
        Hide();
        RemoveWindowSubclass(hwnd, procedure, 1);
        if (icon != 0) DestroyIcon(icon);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyData
    {
        public uint Size;
        public nint Window;
        public uint Id, Flags, Message;
        public nint Icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Tip;
        public uint State, StateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Info;
        public uint Version;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string InfoTitle;
        public uint InfoFlags;
        public Guid Guid;
        public nint Balloon;
    }
    [StructLayout(LayoutKind.Sequential)] private struct Point { public int X, Y; }
    private delegate nint SubclassProc(nint hwnd, uint message, nuint wparam, nint lparam, nuint id, nuint data);
    [DllImport("shell32", CharSet = CharSet.Unicode, ExactSpelling = true)] private static extern bool Shell_NotifyIconW(uint message, ref NotifyData data);
    [DllImport("comctl32")] private static extern bool SetWindowSubclass(nint hwnd, SubclassProc proc, nuint id, nuint data);
    [DllImport("comctl32")] private static extern bool RemoveWindowSubclass(nint hwnd, SubclassProc proc, nuint id);
    [DllImport("comctl32")] private static extern nint DefSubclassProc(nint hwnd, uint message, nuint wparam, nint lparam);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern nint LoadImageW(nint instance, string file, uint type, int cx, int cy, uint flags);
    [DllImport("user32")] private static extern bool DestroyIcon(nint icon);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern uint RegisterWindowMessageW(string message);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern nint FindWindowW(string? className, string title);
    [DllImport("user32")] private static extern bool PostMessageW(nint hwnd, uint message, nuint wparam, nint lparam);
    [DllImport("user32")] private static extern bool ShowWindow(nint hwnd, int command);
    [DllImport("user32")] private static extern bool SetForegroundWindow(nint hwnd);
    [DllImport("user32")] private static extern nint CreatePopupMenu();
    [DllImport("user32")] private static extern bool DestroyMenu(nint menu);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern bool AppendMenuW(nint menu, uint flags, nuint id, string text);
    [DllImport("user32")] private static extern bool GetCursorPos(out Point point);
    [DllImport("user32")] private static extern int TrackPopupMenu(nint menu, uint flags, int x, int y, int reserved, nint hwnd, nint rect);
}
