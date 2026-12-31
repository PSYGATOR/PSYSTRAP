using System.Runtime.InteropServices;

using Microsoft.Win32.SafeHandles;

namespace Bloxstrap.Integrations.Controller
{
    /// <summary>
    /// PSYstrap: waits a few milliseconds and not up to 15 longer, like Thread.Sleep. Windows 11 also ignores timeBeginPeriod for
    /// programs without a window in view, and this works then too.
    /// </summary>
    internal sealed class PreciseWait : IDisposable
    {
        private readonly SafeWaitHandle _timer = CreateWaitableTimerExW(IntPtr.Zero, null, 2 /* high resolution, Windows 10 1803 and up */, 0x1F0003);

        public void Wait(double seconds)
        {
            long due = -(long)(seconds * 1e7); // minus: from now on

            if (_timer.IsInvalid || !SetWaitableTimer(_timer, due, 0, IntPtr.Zero, IntPtr.Zero, false) || WaitForSingleObject(_timer, 100) != 0)
                Thread.Sleep(1);
        }

        public void Dispose() => _timer.Dispose();

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern SafeWaitHandle CreateWaitableTimerExW(IntPtr security, string? name, uint flags, uint access);
        [DllImport("kernel32.dll")] private static extern bool SetWaitableTimer(SafeWaitHandle timer, in long due, int period, IntPtr callback, IntPtr argument, bool wake);
        [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(SafeWaitHandle handle, uint milliseconds);
    }
}
