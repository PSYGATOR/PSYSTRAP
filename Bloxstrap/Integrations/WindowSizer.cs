using System.Runtime.InteropServices;

namespace Bloxstrap.Integrations
{
    /// <summary>
    /// PSYstrap: gives the Roblox window any size. Roblox stops at 816 x 638 because Windows asks it for its smallest size first.
    /// SWP_NOSENDCHANGING moves the window without asking, and Roblox draws its picture in whatever size it gets.
    /// </summary>
    public sealed class WindowSizer
    {
        public const int Smallest = 100, Widest = 7680, Tallest = 4320;

        private const string LOG_IDENT = "WindowSizer";

        private IntPtr _window;
        private DateTime _seen;
        private (int Width, int Height)? _size;
        private WINDOWPLACEMENT _before;
        private bool _unmaximize;

        /// <summary>Why it isn't doing anything right now, or empty.</summary>
        public string Status { get; private set; } = "";

        /// <summary>Call this now and then: minimizing makes Windows ask Roblox again, so the size has to be set again.</summary>
        /// <param name="size">Of the picture, without the title bar. Null for Roblox's own.</param>
        /// <param name="wholeOnScreen">Also when it's been moved.</param>
        public void Update(IntPtr window, (int Width, int Height)? size, bool wholeOnScreen = false)
        {
            if (window == IntPtr.Zero)
                return;

            // PSYstrap only knows the scaling of the main screen, this counts real pixels on every one
            IntPtr dpi = SetThreadDpiAwarenessContext(new IntPtr(-4));

            try { Apply(window, size, wholeOnScreen); }
            finally
            {
                if (dpi != IntPtr.Zero)
                    SetThreadDpiAwarenessContext(dpi);
            }
        }

        private void Apply(IntPtr window, (int Width, int Height)? size, bool wholeOnScreen)
        {
            if (window != _window)
            {
                _window = window;
                _seen = DateTime.Now;
                _size = null;
            }

            Status = "";

            if (size is not (int width, int height))
            {
                if (_size is not null)
                    PutBack();

                return;
            }

            if (IsIconic(window))
                return;

            // F11 takes the title bar away
            if ((GetWindowLong(window, GWL_STYLE) & WS_CAPTION) != WS_CAPTION)
            {
                Status = "Roblox is in full screen. Press F11 in the game to leave it.";
                return;
            }

            if (_size != size)
            {
                if (_size is null)
                {
                    _before = new WINDOWPLACEMENT { Length = Marshal.SizeOf<WINDOWPLACEMENT>() };
                    GetWindowPlacement(window, ref _before);
                }

                App.Logger.WriteLine(LOG_IDENT, $"Making Roblox {width} x {height}");
                _size = size;
                _unmaximize = true;
            }

            if (IsZoomed(window))
            {
                // Roblox opens maximized if it was closed like that. Later on it's you who pressed the button, so leave it
                if (!_unmaximize && DateTime.Now - _seen > TimeSpan.FromSeconds(10))
                {
                    Status = "Roblox is maximized. It gets this size again when you make it a normal window.";
                    return;
                }

                ShowWindow(window, SW_SHOWNOACTIVATE);
            }

            _unmaximize = false;

            // not while it's being dragged
            var thread = new GUITHREADINFO { Size = Marshal.SizeOf<GUITHREADINFO>() };

            if (GetGUIThreadInfo(GetWindowThreadProcessId(window, out _), ref thread) && (thread.Flags & GUI_INMOVESIZE) != 0)
                return;

            if (!GetWindowRect(window, out var outside) || !GetClientRect(window, out var inside))
                return;

            bool fits = inside.Right == width && inside.Bottom == height;

            if (fits && !wholeOnScreen)
                return;

            int fullWidth = width + (outside.Right - outside.Left - inside.Right);
            int fullHeight = height + (outside.Bottom - outside.Top - inside.Bottom);
            int x = outside.Left, y = outside.Top;

            var monitor = new MONITORINFO { Size = Marshal.SizeOf<MONITORINFO>() };

            if (GetMonitorInfo(MonitorFromWindow(window, MONITOR_DEFAULTTONEAREST), ref monitor))
            {
                var area = monitor.Work;
                x = Math.Max(area.Left, Math.Min(x, area.Right - fullWidth));
                y = Math.Max(area.Top, Math.Min(y, area.Bottom - fullHeight));
            }

            if (fits && x == outside.Left && y == outside.Top)
                return;

            SetWindowPos(window, IntPtr.Zero, x, y, fullWidth, fullHeight, SWP_NOZORDER | SWP_NOACTIVATE | SWP_NOSENDCHANGING);
        }

        /// <summary>The window for a picture that gets stretched over the whole screen.</summary>
        /// <param name="sharpness">Percent of the screen's pixels in each direction.</param>
        /// <param name="view">Percent of the normal width you see. Roblox always shows the same up and down, so only the shape counts.</param>
        public static (int Width, int Height)? ForScreen(IntPtr window, int sharpness, int view)
        {
            IntPtr dpi = SetThreadDpiAwarenessContext(new IntPtr(-4));

            try
            {
                var monitor = new MONITORINFO { Size = Marshal.SizeOf<MONITORINFO>() };

                if (window == IntPtr.Zero || !GetMonitorInfo(MonitorFromWindow(window, MONITOR_DEFAULTTONEAREST), ref monitor))
                    return null;

                var frame = default(RECT);
                AdjustWindowRectExForDpi(ref frame, WS_OVERLAPPEDWINDOW, false, 0, GetDpiForWindow(window));

                double screenWidth = monitor.Monitor.Right - monitor.Monitor.Left, screenHeight = monitor.Monitor.Bottom - monitor.Monitor.Top;
                double shape = screenWidth / screenHeight * Math.Clamp(view, 50, 250) / 100;
                double height = Math.Sqrt(screenWidth * screenHeight / shape) * Math.Clamp(sharpness, 20, 100) / 100, width = height * shape;

                // the mouse can't get to parts that are off the screen
                double fit = Math.Min(1, Math.Min((monitor.Work.Right - monitor.Work.Left - (frame.Right - frame.Left)) / width,
                    (monitor.Work.Bottom - monitor.Work.Top - (frame.Bottom - frame.Top)) / height));

                return (Math.Max(Smallest, (int)(width * fit)), Math.Max(Smallest, (int)(height * fit)));
            }
            finally
            {
                if (dpi != IntPtr.Zero)
                    SetThreadDpiAwarenessContext(dpi);
            }
        }

        private void PutBack()
        {
            _size = null;
            App.Logger.WriteLine(LOG_IDENT, "Back to Roblox's own size");

            if (_before.Length == 0)
                return;

            if (IsIconic(_window))
                _before.Show = SW_SHOWMINNOACTIVE;
            else if (_before.Show != SW_SHOWMAXIMIZED)
                _before.Show = SW_SHOWNOACTIVATE;

            SetWindowPlacement(_window, ref _before);
        }

        #region Native
        private const int GWL_STYLE = -16, WS_CAPTION = 0x00C00000, WS_OVERLAPPEDWINDOW = 0x00CF0000;
        private const int SW_SHOWMAXIMIZED = 3, SW_SHOWNOACTIVATE = 4, SW_SHOWMINNOACTIVE = 7;
        private const int GUI_INMOVESIZE = 2, MONITOR_DEFAULTTONEAREST = 2;
        private const uint SWP_NOZORDER = 0x4, SWP_NOACTIVATE = 0x10, SWP_NOSENDCHANGING = 0x400;

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        private struct WINDOWPLACEMENT { public int Length, Flags, Show, MinX, MinY, MaxX, MaxY; public RECT Normal; }

        [StructLayout(LayoutKind.Sequential)]
        private struct MONITORINFO { public int Size; public RECT Monitor, Work; public uint Flags; }

        [StructLayout(LayoutKind.Sequential)]
        private struct GUITHREADINFO { public int Size, Flags; public IntPtr Active, Focus, Capture, MenuOwner, MoveSize, Caret; public RECT CaretRect; }

        [DllImport("user32.dll")] private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
        [DllImport("user32.dll")] private static extern bool AdjustWindowRectExForDpi(ref RECT rect, int style, bool menu, int exStyle, uint dpi);
        [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr window);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
        [DllImport("user32.dll")] private static extern bool IsZoomed(IntPtr window);
        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr window, int command);
        [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr window, int index);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out RECT rect);
        [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr window, out RECT rect);
        [DllImport("user32.dll")] private static extern bool GetWindowPlacement(IntPtr window, ref WINDOWPLACEMENT placement);
        [DllImport("user32.dll")] private static extern bool SetWindowPlacement(IntPtr window, ref WINDOWPLACEMENT placement);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr window, int flags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetMonitorInfoW")] private static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);
        [DllImport("user32.dll")] private static extern int GetWindowThreadProcessId(IntPtr window, out int process);
        [DllImport("user32.dll")] private static extern bool GetGUIThreadInfo(int thread, ref GUITHREADINFO info);
        #endregion
    }
}
