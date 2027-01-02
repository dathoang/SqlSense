using System;
using System.Runtime.InteropServices;
using Avalonia.Controls;
using SqlSense.Diagnostics;

namespace SqlSense.App
{
    /// <summary>
    /// Brings a window to the front because the user just asked for it somewhere else (a file opened in the file
    /// manager). <see cref="Window.Activate"/> asks as the application itself, which window managers that guard
    /// against stolen focus (KWin) answer with a flashing taskbar entry only. This asks as a taskbar or wmctrl does.
    /// </summary>
    internal static class X11Activation
    {
        private const int ClientMessage = 33;
        private const nint SubstructureMask = (1 << 19) | (1 << 20); // SubstructureNotify, SubstructureRedirect
        private const nint FromUserTool = 2;

        /// <summary>Does nothing where the window is not an X11 one.</summary>
        public static void Request(Window window)
        {
            var handle = window.TryGetPlatformHandle();
            if (!OperatingSystem.IsLinux() || handle?.HandleDescriptor != "XID") return;
            try
            {
                var display = XOpenDisplay(0);
                if (display == 0) return;
                try
                {
                    var message = new ClientMessageEvent
                    {
                        Type = ClientMessage,
                        Window = handle.Handle,
                        MessageType = XInternAtom(display, "_NET_ACTIVE_WINDOW", 0),
                        Format = 32,
                        Source = FromUserTool,
                    };
                    XSendEvent(display, XDefaultRootWindow(display), 0, SubstructureMask, ref message);
                }
                finally
                {
                    // Sends what is still queued.
                    XCloseDisplay(display);
                }
            }
            catch (Exception ex) when (ex is DllNotFoundException || ex is EntryPointNotFoundException)
            {
                Log.Info("Window not brought to the front: " + ex.Message);
            }
        }

        /// <summary>XClientMessageEvent, in the room of an XEvent (24 longs), which is what Xlib reads.</summary>
        [StructLayout(LayoutKind.Sequential, Size = 192)]
        private struct ClientMessageEvent
        {
            public int Type;
            public nint Serial;
            public int SendEvent;
            public nint Display;
            public nint Window;
            public nint MessageType;
            public int Format;
            public nint Source, Time, CurrentWindow, Unused1, Unused2;
        }

        [DllImport("libX11.so.6")]
        private static extern nint XOpenDisplay(nint name);

        [DllImport("libX11.so.6")]
        private static extern int XCloseDisplay(nint display);

        [DllImport("libX11.so.6")]
        private static extern nint XDefaultRootWindow(nint display);

        [DllImport("libX11.so.6")]
        private static extern nint XInternAtom(nint display, [MarshalAs(UnmanagedType.LPStr)] string name, int onlyIfExists);

        [DllImport("libX11.so.6")]
        private static extern int XSendEvent(nint display, nint window, int propagate, nint mask, ref ClientMessageEvent message);
    }
}
