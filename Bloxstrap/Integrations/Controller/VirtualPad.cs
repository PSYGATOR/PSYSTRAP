using System.ComponentModel;
using System.Runtime.InteropServices;

using Microsoft.Win32.SafeHandles;

namespace Bloxstrap.Integrations.Controller
{
    /// <summary>What an Xbox 360 controller tells the PC.</summary>
    public readonly record struct PadState(ushort Buttons, byte LeftTrigger, byte RightTrigger, short LeftX, short LeftY, short RightX, short RightY);

    /// <summary>
    /// PSYstrap: a made up Xbox controller, plugged in for as long as this object lives. Needs the ViGEmBus driver, and talks
    /// to it directly. (Windows' own InputInjector can fake a controller too, but other programs never see that one.)
    /// Calls can take a moment, so don't use this on the UI thread.
    /// </summary>
    public sealed class VirtualPad : IDisposable
    {
        public const string DriverPage = "https://github.com/nefarius/ViGEmBus/releases/latest";

        private const uint PlugIn = 0x801, Unplug = 0x802, CheckVersion = 0x803, Report = 0xA02;
        private const int ERROR_BUSY = 170, ERROR_NOT_THERE = 55;

        private static readonly Guid Bus = new("96E42B22-F5E9-42F8-B043-ED0F932F014F");

        // Kept open for as long as PSYstrap runs. Opening it a second time gives controllers that don't work and never go away.
        private static SafeFileHandle? _connection;
        private static readonly object _lock = new();

        private readonly SafeFileHandle _driver;
        private readonly int _number;
        private bool _unplugged;

        public static bool DriverInstalled => FindDriver() is not null;

        public VirtualPad()
        {
            _driver = Connect();

            // other programs have controllers on there too, so take the first free number
            for (_number = 1; !Send(_driver, PlugIn, 16, _number, 0 /* Xbox 360 */, 0x045E | 0x028E << 16); _number++)
            {
                if (_number >= 32)
                    throw new Win32Exception(Marshal.GetLastWin32Error());
            }
        }

        private static SafeFileHandle Connect()
        {
            lock (_lock)
            {
                if (_connection is { IsClosed: false })
                    return _connection;

                string path = FindDriver() ?? throw new InvalidOperationException("ViGEmBus isn't installed");
                var driver = CreateFileW(path, 0xC0000000 /* read and write */, 3, IntPtr.Zero, 3 /* existing */, 0x80, IntPtr.Zero);

                if (driver.IsInvalid)
                    throw new Win32Exception();

                if (!Send(driver, CheckVersion, 8, 1))
                {
                    int error = Marshal.GetLastWin32Error();
                    driver.Dispose();
                    throw new Win32Exception(error, "This version of ViGEmBus doesn't work with PSYstrap");
                }

                return _connection = driver;
            }
        }

        public void Update(PadState state)
        {
            int[] report =
            {
                20, _number,
                state.Buttons | state.LeftTrigger << 16 | state.RightTrigger << 24,
                (ushort)state.LeftX | state.LeftY << 16,
                (ushort)state.RightX | state.RightY << 16
            };

            // right after plugging in it's still busy for a moment, or not even there yet if the last one was just unplugged
            for (int i = 0; !Send(_driver, Report, report); i++)
            {
                int error = Marshal.GetLastWin32Error();

                if (error is not (ERROR_BUSY or ERROR_NOT_THERE) || i >= 60)
                    throw new Win32Exception(error);

                Thread.Sleep(50);
            }
        }

        public void Dispose()
        {
            if (_unplugged)
                return;

            _unplugged = true;
            Send(_driver, Unplug, 8, _number);
        }

        private static bool Send(SafeFileHandle driver, uint what, params int[] data)
        {
            uint code = 0x2A << 16 | 2 << 14 | what << 2;
            return DeviceIoControl(driver, code, data, data.Length * 4, IntPtr.Zero, 0, out _, IntPtr.Zero);
        }

        private static string? FindDriver()
        {
            IntPtr list = SetupDiGetClassDevsW(Bus, null, IntPtr.Zero, 0x12 /* present, interfaces */);

            if (list == new IntPtr(-1))
                return null;

            IntPtr detail = Marshal.AllocHGlobal(1024);

            try
            {
                var entry = new InterfaceData { Size = Marshal.SizeOf<InterfaceData>() };

                if (!SetupDiEnumDeviceInterfaces(list, IntPtr.Zero, Bus, 0, ref entry))
                    return null;

                Marshal.WriteInt32(detail, IntPtr.Size == 8 ? 8 : 6); // the size Windows wants in there
                return SetupDiGetDeviceInterfaceDetailW(list, ref entry, detail, 1024, out _, IntPtr.Zero) ? Marshal.PtrToStringUni(detail + 4) : null;
            }
            finally
            {
                Marshal.FreeHGlobal(detail);
                SetupDiDestroyDeviceInfoList(list);
            }
        }

        #region Native
        [StructLayout(LayoutKind.Sequential)]
        private struct InterfaceData { public int Size; public Guid Class; public int Flags; public IntPtr Reserved; }

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode)] private static extern IntPtr SetupDiGetClassDevsW(in Guid type, string? enumerator, IntPtr window, int flags);
        [DllImport("setupapi.dll")] private static extern bool SetupDiEnumDeviceInterfaces(IntPtr list, IntPtr device, in Guid type, int index, ref InterfaceData result);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode)] private static extern bool SetupDiGetDeviceInterfaceDetailW(IntPtr list, ref InterfaceData entry, IntPtr detail, int size, out int needed, IntPtr device);
        [DllImport("setupapi.dll")] private static extern bool SetupDiDestroyDeviceInfoList(IntPtr list);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security, uint how, uint flags, IntPtr template);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool DeviceIoControl(SafeFileHandle device, uint code, int[] input, int inputSize, IntPtr output, int outputSize, out int returned, IntPtr overlapped);
        #endregion
    }
}
