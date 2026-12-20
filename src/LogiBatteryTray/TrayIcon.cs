using System;
using System.Drawing;
using System.Runtime.InteropServices;
using Forms = System.Windows.Forms;

namespace LogiBatteryWinUI;

internal sealed class TrayIcon : Forms.NativeWindow, IDisposable
{
    private const int Callback = 0x8001;
    private const uint Id = 1;
    private const uint Add = 0;
    private const uint Modify = 1;
    private const uint Delete = 2;
    private const uint SetVersion = 4;
    private const int LeftButtonUp = 0x0202;
    private const int ContextMenu = 0x007B;
    private const int KeyboardSelect = 0x0401;
    private static readonly int TaskbarCreated = RegisterWindowMessage("TaskbarCreated");
    private NotifyData data;
    private bool registered;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyData
    {
        internal uint Size;
        internal IntPtr Window;
        internal uint Id;
        internal uint Flags;
        internal uint Message;
        internal IntPtr Icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] internal string Tip;
        internal uint State;
        internal uint StateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] internal string Info;
        internal uint Version;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] internal string Title;
        internal uint InfoFlags;
        internal Guid Guid;
        internal IntPtr BalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Identifier
    {
        internal uint Size;
        internal IntPtr Window;
        internal uint Id;
        internal Guid Guid;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Bounds
    {
        internal int Left, Top, Right, Bottom;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Shell_NotifyIcon(uint message, ref NotifyData data);

    [DllImport("shell32.dll")]
    private static extern int Shell_NotifyIconGetRect(ref Identifier identifier, out Bounds bounds);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int RegisterWindowMessage(string name);

    internal event Action Clicked;

    internal TrayIcon()
    {
        CreateHandle(new Forms.CreateParams { Caption = "Logi Battery Tray" });
        data.Size = (uint)Marshal.SizeOf<NotifyData>();
        data.Window = Handle;
        data.Id = Id;
        data.Flags = 0x87; // NIF_MESSAGE | NIF_ICON | NIF_TIP | NIF_SHOWTIP
        data.Message = Callback;
        data.Version = 4;
    }

    internal void Update(Icon icon, string tooltip)
    {
        data.Tip = tooltip;
        data.Icon = icon.Handle;
        if (!registered || !Shell_NotifyIcon(Modify, ref data))
            Register();
    }

    internal Rectangle GetBounds()
    {
        var id = new Identifier { Size = (uint)Marshal.SizeOf<Identifier>(), Window = Handle, Id = Id };
        return Shell_NotifyIconGetRect(ref id, out Bounds bounds) == 0
            ? Rectangle.FromLTRB(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom)
            : Rectangle.Empty;
    }

    private void Register()
    {
        registered = Shell_NotifyIcon(Add, ref data);
        if (registered)
            Shell_NotifyIcon(SetVersion, ref data);
    }

    protected override void WndProc(ref Forms.Message message)
    {
        if (message.Msg == Callback)
        {
            long notification = message.LParam.ToInt64();
            if ((notification >> 16 & 0xFFFF) == Id &&
                (notification & 0xFFFF) is LeftButtonUp or ContextMenu or KeyboardSelect)
                Clicked?.Invoke();
        }
        else if (message.Msg == TaskbarCreated && data.Icon != IntPtr.Zero)
        {
            Register();
        }

        base.WndProc(ref message);
    }

    public void Dispose()
    {
        if (registered)
            Shell_NotifyIcon(Delete, ref data);
        DestroyHandle();
    }
}
