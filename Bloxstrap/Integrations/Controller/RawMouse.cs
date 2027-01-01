using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Bloxstrap.Integrations.Controller
{
    /// <summary>
    /// PSYstrap: how far the mouse itself moved, without what Windows' pointer speed and "enhance pointer precision" make of it.
    /// Roblox turns the camera by the same numbers. It has a thread of its own, and Moved comes on that one: on the UI thread the
    /// mouse got stuck for a moment and then jumped whenever the overlay was busy.
    ///
    /// Windows 11 bundles raw movement for programs in the background and hands over the last bit 50 to 70 ms late, so the camera
    /// kicked again after the mouse had stopped. The hook gets every movement right away, but in pointer pixels. So Moved goes by
    /// the hook, with the ratio between the two from the last movements, and the raw numbers correct it when they get here.
    /// </summary>
    public sealed class RawMouse : IDisposable
    {
        private const int WM_INPUT = 0x00FF, HWND_MESSAGE = -3, WH_MOUSE_LL = 14, WM_MOUSEMOVE = 0x0200;
        private const uint RIDEV_REMOVE = 0x1, RIDEV_INPUTSINK = 0x100, RID_INPUT = 0x10000003;

        private readonly Action<float, float, bool> _moved;
        private readonly Func<bool> _holdCursor;
        private readonly HookProc _hookProc;
        private readonly Dispatcher _dispatcher;
        private HwndSource _window = null!;
        private IntPtr _hook;
        private bool _wanted;
        private volatile bool _on;

        private const double Late = .02; // seconds after the last movement
        private const int FewPixels = 4; // too few to tell the ratio, they're rounded

        // only used on the thread of the hook and the window
        private float _ratio = 1; // raw per pointer pixel
        private float _aheadX, _aheadY; // passed on already, the raw numbers for it are still on their way
        private int _pointerX, _pointerY; // the same in pointer pixels
        private double _hookAt;

        /// <param name="moved">X, Y and whether it only corrects what came before.</param>
        /// <param name="holdCursor">While this is true, real mouse movement doesn't move the cursor.</param>
        public RawMouse(Action<float, float, bool> moved, Func<bool> holdCursor)
        {
            _moved = moved;
            _holdCursor = holdCursor;
            _hookProc = OnMouse;

            using var ready = new ManualResetEventSlim();
            Dispatcher? dispatcher = null;

            var thread = new Thread(() =>
            {
                SetThreadDpiAwarenessContext(-4); // so GetCursorPos counts the same pixels as the hook on every monitor
                dispatcher = Dispatcher.CurrentDispatcher;
                CreateWindow();
                ready.Set();
                Dispatcher.Run();
            }) { IsBackground = true, Name = "RawMouse", Priority = ThreadPriority.Highest };

            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            ready.Wait();
            _dispatcher = dispatcher!;
        }

        private void CreateWindow()
        {
            _window = new HwndSource(new HwndSourceParameters("PSYstrapRawMouse") { ParentWindow = new IntPtr(HWND_MESSAGE), WindowStyle = 0 });
            _window.AddHook(OnMessage);
        }

        /// <summary>Only listen while it's needed, a mouse can report a thousand times a second.</summary>
        public bool On
        {
            get => _wanted;
            set
            {
                if (value == _wanted)
                    return;

                _wanted = value;
                _dispatcher.BeginInvoke(DispatcherPriority.Send, () => Listen(value));
            }
        }

        private void Listen(bool on)
        {
            var device = new RawInputDevice { UsagePage = 1, Usage = 2 /* mouse */, Flags = on ? RIDEV_INPUTSINK : RIDEV_REMOVE, Window = on ? _window.Handle : IntPtr.Zero };

            if (RegisterRawInputDevices(new[] { device }, 1, Marshal.SizeOf<RawInputDevice>()))
            {
                _on = on;
                Settle();
            }
            else
                App.Logger.WriteLine("RawMouse", $"Couldn't {(on ? "listen to" : "let go of")} the mouse (error {Marshal.GetLastWin32Error()})");

            // Windows asks the newest hook first, so movement never gets to the slower one in InputHooks
            if (_on && _hook == IntPtr.Zero)
                _hook = SetWindowsHookExW(WH_MOUSE_LL, _hookProc, GetModuleHandleW(null), 0);
            else if (!_on && _hook != IntPtr.Zero)
            {
                UnhookWindowsHookEx(_hook);
                _hook = IntPtr.Zero;
            }
        }

        private IntPtr OnMouse(int code, IntPtr wParam, IntPtr lParam)
        {
            // MSLLHOOKSTRUCT: flags @12, 1 is movement made by a program
            if (code >= 0 && (int)wParam == WM_MOUSEMOVE && (Marshal.ReadInt32(lParam, 12) & 1) == 0 && _holdCursor())
            {
                // where the pointer would go now, it's still where it was
                if (_on && GetCursorPos(out var at))
                    FromHook(Marshal.ReadInt32(lParam) - at.X, Marshal.ReadInt32(lParam, 4) - at.Y);

                return (IntPtr)1;
            }

            return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
        }

        private IntPtr OnMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (message != WM_INPUT || !_on)
                return IntPtr.Zero;

            int size = Marshal.SizeOf<RawInput>();

            // Flags 1: a position instead of a movement (remote desktop, drawing tablets)
            if (GetRawInputData(lParam, RID_INPUT, out var input, ref size, 24) > 0 && input.Type == 0 && (input.Flags & 1) == 0 && (input.X != 0 || input.Y != 0))
                FromRaw(input.X, input.Y);

            return IntPtr.Zero; // Windows still wants to clean up, so not handled
        }

        private void FromHook(int x, int y)
        {
            _hookAt = MouseStick.Now;

            if (x == 0 && y == 0)
                return;

            _pointerX += x;
            _pointerY += y;
            _aheadX += x * _ratio;
            _aheadY += y * _ratio;
            _moved(x * _ratio, y * _ratio, false);
        }

        private void FromRaw(int x, int y)
        {
            bool ahead = _aheadX != 0 || _aheadY != 0;
            float missingX = x - _aheadX, missingY = y - _aheadY;
            float pointer = MathF.Sqrt((float)_pointerX * _pointerX + (float)_pointerY * _pointerY);

            if (pointer >= FewPixels)
                _ratio += (Math.Clamp(MathF.Sqrt((float)x * x + (float)y * y) / pointer, .02f, 50) - _ratio) * .4f;

            Settle();

            // The mouse has stopped by now. Being a pixel or two off is better than a camera that moves again.
            if (ahead && MouseStick.Now - _hookAt > Late)
                return;

            _moved(missingX, missingY, ahead);
        }

        private void Settle() => (_aheadX, _aheadY, _pointerX, _pointerY) = (0, 0, 0, 0);

        public void Dispose()
        {
            _dispatcher.Invoke(() =>
            {
                Listen(false);
                _window.Dispose();
            });
            _dispatcher.InvokeShutdown();
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RawInputDevice { public ushort UsagePage, Usage; public uint Flags; public IntPtr Window; }

        // RAWINPUTHEADER (24 bytes on x64) and RAWMOUSE
        [StructLayout(LayoutKind.Sequential)]
        private struct RawInput
        {
            public int Type, Size; public IntPtr Device, Extra;
            public ushort Flags; public ushort Padding; public uint Buttons, RawButtons; public int X, Y; public uint More;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Point { public int X, Y; }

        [DllImport("user32.dll")] private static extern IntPtr SetThreadDpiAwarenessContext(nint context);
        [DllImport("user32.dll")] private static extern bool GetCursorPos(out Point point);
        private delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookExW(int type, HookProc callback, IntPtr module, uint thread);
        [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
        [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandleW(string? name);
        [DllImport("user32.dll", SetLastError = true)] private static extern bool RegisterRawInputDevices(RawInputDevice[] devices, uint count, int size);
        [DllImport("user32.dll")] private static extern int GetRawInputData(IntPtr input, uint what, out RawInput data, ref int size, int headerSize);
    }
}
