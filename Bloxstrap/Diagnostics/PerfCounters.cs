using System.Runtime.InteropServices;

namespace Bloxstrap.Diagnostics
{
    /// <summary>
    /// PSYstrap: Windows' own performance counters (what Task Manager and Performance Monitor show), read by their English
    /// names so it works in every Windows language.
    /// </summary>
    public sealed class PerfCounters : IDisposable
    {
        private const uint PDH_FMT_DOUBLE = 0x200;
        private const uint PDH_FMT_NOCAP100 = 0x8000;
        private const uint PDH_MORE_DATA = 0x800007D2;

        private readonly IntPtr _query;
        private readonly Dictionary<string, IntPtr> _counters = new();

        public PerfCounters(params string[] paths)
        {
            if (PdhOpenQueryW(IntPtr.Zero, IntPtr.Zero, out _query) != 0)
                return;

            foreach (string path in paths)
            {
                if (PdhAddEnglishCounterW(_query, path, IntPtr.Zero, out IntPtr counter) == 0)
                    _counters[path] = counter;
            }

            PdhCollectQueryData(_query);
        }

        /// <summary>Takes a reading. Values are for the time since the reading before.</summary>
        public void Sample() => PdhCollectQueryData(_query);

        /// <summary>Every instance of a counter with its value (one entry for counters without instances).</summary>
        public List<(string Instance, double Value)> Read(string path)
        {
            var result = new List<(string, double)>();

            if (!_counters.TryGetValue(path, out IntPtr counter))
                return result;

            uint size = 0;

            if (PdhGetFormattedCounterArrayW(counter, PDH_FMT_DOUBLE | PDH_FMT_NOCAP100, ref size, out _, IntPtr.Zero) != PDH_MORE_DATA)
                return result;

            IntPtr buffer = Marshal.AllocHGlobal((int)size);

            try
            {
                if (PdhGetFormattedCounterArrayW(counter, PDH_FMT_DOUBLE | PDH_FMT_NOCAP100, ref size, out uint count, buffer) != 0)
                    return result;

                // PDH_FMT_COUNTERVALUE_ITEM: name pointer, status (padded to 8 bytes), the double
                for (int i = 0; i < count; i++)
                {
                    IntPtr item = buffer + i * 24;

                    // 0 and 1 are "valid" and "new data"
                    if ((uint)Marshal.ReadInt32(item + 8) > 1)
                        continue;

                    result.Add((Marshal.PtrToStringUni(Marshal.ReadIntPtr(item)) ?? "", BitConverter.Int64BitsToDouble(Marshal.ReadInt64(item + 16))));
                }
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }

            return result;
        }

        public double? ReadOne(string path)
        {
            var values = Read(path);
            return values.Count > 0 ? values[0].Value : null;
        }

        public void Dispose()
        {
            if (_query != IntPtr.Zero)
                PdhCloseQuery(_query);
        }

        [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
        private static extern uint PdhOpenQueryW(IntPtr source, IntPtr userData, out IntPtr query);

        [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
        private static extern uint PdhAddEnglishCounterW(IntPtr query, string path, IntPtr userData, out IntPtr counter);

        [DllImport("pdh.dll")]
        private static extern uint PdhCollectQueryData(IntPtr query);

        [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
        private static extern uint PdhGetFormattedCounterArrayW(IntPtr counter, uint format, ref uint size, out uint count, IntPtr buffer);

        [DllImport("pdh.dll")]
        private static extern uint PdhCloseQuery(IntPtr query);
    }
}
