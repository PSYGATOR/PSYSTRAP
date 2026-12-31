using System.Runtime.InteropServices;

using Vortice.DXGI;

namespace Bloxstrap.Integrations.Shaders
{
    /// <summary>PSYstrap: waits for the refreshes of whichever screen a window is on. Use it on one thread.</summary>
    internal sealed class ScreenClock : IDisposable
    {
        private readonly IntPtr _window;
        private IntPtr _monitor;
        private IDXGIOutput? _output;
        private double _beat;

        /// <summary>Seconds between two refreshes.</summary>
        public double Refresh { get; private set; } = 1 / 60d;

        public ScreenClock(IntPtr window)
        {
            _window = window;
            FindScreen();
        }

        private static double Now => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;

        /// <summary>Waits for the next refresh. Returns when it was, without the small delays Windows adds to waking us up.</summary>
        public double Wait()
        {
            FindScreen();
            double before = Now;

            // a screen that's off or was just unplugged doesn't wait at all
            try { _output?.WaitForVBlank(); }
            catch (SharpGen.Runtime.SharpGenException) { }

            if (Now - before < .0002)
                Thread.Sleep(Math.Max(1, (int)(Refresh * 1000)));

            double now = Now, passed = Math.Round((now - _beat) / Refresh);
            double expected = _beat + passed * Refresh;
            _beat = passed is < 1 or > 8 ? now : expected + (now - expected) * .05;
            return _beat;
        }

        /// <summary>Checks if the window is on another screen now.</summary>
        public void FindScreen()
        {
            IntPtr monitor = MonitorFromWindow(_window, MONITOR_DEFAULTTONEAREST);

            if (monitor == _monitor)
                return;

            _monitor = monitor;
            _output?.Dispose();
            _output = null;

            using var factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();

            for (int i = 0; _output is null && factory.EnumAdapters1(i, out var adapter).Success; i++)
            {
                using (adapter)
                    for (int k = 0; _output is null && adapter.EnumOutputs(k, out var output).Success; k++)
                    {
                        if (output.Description.Monitor == monitor)
                            _output = output;
                        else
                            output.Dispose();
                    }
            }

            var mode = new DEVMODE { Size = (short)Marshal.SizeOf<DEVMODE>() };

            if (_output is not null && EnumDisplaySettingsW(_output.Description.DeviceName.TrimEnd('\0'), ENUM_CURRENT_SETTINGS, ref mode) && mode.Frequency > 1)
                Refresh = 1d / mode.Frequency;

            App.Logger.WriteLine("ScreenClock", $"Screen refreshes {1 / Refresh:0} times a second");
        }

        public void Dispose() => _output?.Dispose();

        private const uint MONITOR_DEFAULTTONEAREST = 2;
        private const int ENUM_CURRENT_SETTINGS = -1;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DEVMODE
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
            public short SpecVersion, DriverVersion, Size, DriverExtra;
            public int Fields, X, Y, Orientation, FixedOutput;
            public short Color, Duplex, YResolution, TTOption, Collate;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string FormName;
            public short LogPixels;
            public int BitsPerPel, Width, Height, Flags, Frequency, ICMMethod, ICMIntent, MediaType, DitherType, Reserved1, Reserved2, PanningWidth, PanningHeight;
        }

        [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool EnumDisplaySettingsW(string device, int mode, ref DEVMODE result);
    }
}
