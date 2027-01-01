using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace Bloxstrap.Integrations
{
    /// <summary>
    /// PSYstrap: the mouse while a small Roblox window is stretched over the whole screen. The real cursor never leaves the small
    /// window, so every click lands where the one you see points at. It moves slower by as much as the picture is stretched, so on
    /// the screen it's as fast as always. The camera turns by raw mouse movement, which this doesn't touch.
    /// </summary>
    public sealed class StretchMouse : IDisposable
    {
        private const int WH_MOUSE_LL = 14, WM_MOUSEMOVE = 0x0200;

        private readonly record struct Area(int Left, int Top, int Right, int Bottom, int ScreenLeft, int ScreenTop, float ScaleX, float ScaleY);

        private readonly HookProc _hookProc;
        private readonly Dispatcher _dispatcher;
        private readonly Func<bool> _wanted;
        private readonly Action<int, int> _moved;
        private IntPtr _window;

        // only used on the thread of the hook
        private IntPtr _hook;
        private Area? _area;
        private float _restX, _restY;
        private bool _magnifier, _hidden;
        private CursorCopy? _cursor;
        private DispatcherTimer? _timer;
        private int _ticks;

        /// <param name="wanted">Whether Roblox has the mouse right now. Asked for every movement, so it has to be quick.</param>
        /// <param name="moved">Where the real cursor went. Nobody else hears about these movements. Comes on another thread.</param>
        public StretchMouse(Func<bool> wanted, Action<int, int> moved)
        {
            _wanted = wanted;
            _moved = moved;
            _hookProc = OnMouse;

            using var ready = new ManualResetEventSlim();
            Dispatcher? dispatcher = null;

            var thread = new Thread(() =>
            {
                SetThreadDpiAwarenessContext(-4); // real pixels on every monitor, the same ones the hook has
                dispatcher = Dispatcher.CurrentDispatcher;
                ready.Set();
                Dispatcher.Run();
            }) { IsBackground = true, Name = "StretchMouse", Priority = ThreadPriority.Highest };

            thread.Start();
            ready.Wait();
            _dispatcher = dispatcher!;
        }

        /// <param name="window">The stretched Roblox window, zero when it isn't.</param>
        public void Update(IntPtr window)
        {
            if (window == _window)
                return;

            _window = window;
            _dispatcher.BeginInvoke(DispatcherPriority.Send, () => Listen(window));
        }

        private void Listen(IntPtr window)
        {
            _timer?.Stop();
            _timer = null;
            _area = null;

            if (window == IntPtr.Zero)
            {
                HideRealCursor(false);
                _cursor?.Dispose();
                _cursor = null;

                if (_hook != IntPtr.Zero)
                    UnhookWindowsHookEx(_hook);

                _hook = IntPtr.Zero;
                return;
            }

            // Windows asks the newest hook first
            if (_hook == IntPtr.Zero)
                _hook = SetWindowsHookExW(WH_MOUSE_LL, _hookProc, GetModuleHandleW(null), 0);

            _cursor ??= new CursorCopy();
            _timer = new DispatcherTimer(DispatcherPriority.Send) { Interval = TimeSpan.FromMilliseconds(15) };
            _timer.Tick += (_, _) => Tick(window);
            _timer.Start();
        }

        /// <summary>Windows shows it again by itself if PSYstrap crashes.</summary>
        private void HideRealCursor(bool hide)
        {
            if (hide != _hidden && (_magnifier || (_magnifier = MagInitialize())) && MagShowSystemCursor(!hide))
                _hidden = hide;
        }

        /// <summary>Roblox changes the cursor, hides it, and moves it by itself too.</summary>
        private void Tick(IntPtr window)
        {
            bool wanted = _wanted();
            _area = wanted ? Measure(window) : null;
            HideRealCursor(_area is not null);

            if (_area is not { } area)
            {
                _cursor!.Hide();
                return;
            }

            _cursor!.Refresh();

            if (_ticks++ % 20 == 0)
                _cursor.Raise();

            if (GetCursorPos(out var at))
                ShowCursorAt(area, at.X + _restX, at.Y + _restY);
        }

        private static Area? Measure(IntPtr window)
        {
            var corner = default(Point);
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };

            if (!GetClientRect(window, out var game) || game.Right < 8 || game.Bottom < 8 || !ClientToScreen(window, ref corner) || !GetMonitorInfoW(MonitorFromWindow(window, 2), ref info))
                return null;

            var screen = info.Monitor;
            return new(corner.X, corner.Y, corner.X + game.Right, corner.Y + game.Bottom, screen.Left, screen.Top,
                (screen.Right - screen.Left) / (float)game.Right, (screen.Bottom - screen.Top) / (float)game.Bottom);
        }

        private IntPtr OnMouse(int code, IntPtr wParam, IntPtr lParam)
        {
            // MSLLHOOKSTRUCT: x @0, y @4, flags @12, 1 is movement made by a program
            if (code >= 0 && (int)wParam == WM_MOUSEMOVE && (Marshal.ReadInt32(lParam, 12) & 1) == 0 && _area is { } area && _wanted() && GetCursorPos(out var at))
            {
                _restX += (Marshal.ReadInt32(lParam) - at.X) / area.ScaleX;
                _restY += (Marshal.ReadInt32(lParam, 4) - at.Y) / area.ScaleY;
                int x = (int)_restX, y = (int)_restY;
                _restX -= x;
                _restY -= y;
                x = Math.Clamp(at.X + x, area.Left, area.Right - 1);
                y = Math.Clamp(at.Y + y, area.Top, area.Bottom - 1);

                if (x != at.X || y != at.Y)
                {
                    SetCursorPos(x, y);
                    _moved(x, y);
                }

                // with the part of a pixel that's left over, or it would jump on the screen
                ShowCursorAt(area, x + _restX, y + _restY);
                return (IntPtr)1;
            }

            return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
        }

        private void ShowCursorAt(Area area, float x, float y) =>
            _cursor?.MoveTo(area.ScreenLeft + (int)((x - area.Left + .5f) * area.ScaleX), area.ScreenTop + (int)((y - area.Top + .5f) * area.ScaleY));

        public void Dispose()
        {
            _dispatcher.Invoke(() => Listen(IntPtr.Zero));
            _dispatcher.InvokeShutdown();
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Point { public int X, Y; }

        [StructLayout(LayoutKind.Sequential)]
        private struct Rect { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        private struct MonitorInfo { public int Size; public Rect Monitor, Work; public uint Flags; }

        private delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")] private static extern IntPtr SetThreadDpiAwarenessContext(nint context);
        [DllImport("user32.dll")] private static extern bool GetCursorPos(out Point point);
        [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
        [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr window, out Rect rect);
        [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr window, ref Point point);
        [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr window, int flags);
        [DllImport("user32.dll")] private static extern bool GetMonitorInfoW(IntPtr monitor, ref MonitorInfo info);
        [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookExW(int type, HookProc callback, IntPtr module, uint thread);
        [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
        [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
        [DllImport("magnification.dll")] private static extern bool MagInitialize();
        [DllImport("magnification.dll")] private static extern bool MagShowSystemCursor(bool show);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandleW(string? name);
    }
}
