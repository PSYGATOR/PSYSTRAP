using System.Runtime.InteropServices;

using Microsoft.Win32.SafeHandles;

namespace Bloxstrap.Utility
{
    /// <summary>
    /// PSYstrap: which processes have a file open. Asks Windows about the file itself, so nothing is done to the
    /// processes (no handles to them are opened).
    /// </summary>
    public static class FileOwner
    {
        private const uint FILE_READ_ATTRIBUTES = 0x80;
        private const uint OPEN_EXISTING = 3;
        private const uint FILE_SHARE_ALL = 7;
        private const int FileProcessIdsUsingFileInformation = 47;
        private const int STATUS_INFO_LENGTH_MISMATCH = unchecked((int)0xC0000004);

        public static List<int> Find(string path)
        {
            var result = new List<int>();

            using var file = CreateFileW(path, FILE_READ_ATTRIBUTES, FILE_SHARE_ALL, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);

            if (file.IsInvalid)
                return result;

            for (int size = 1024; size <= 65536; size *= 4)
            {
                IntPtr buffer = Marshal.AllocHGlobal(size);

                try
                {
                    int status = NtQueryInformationFile(file, out _, buffer, (uint)size, FileProcessIdsUsingFileInformation);

                    if (status == STATUS_INFO_LENGTH_MISMATCH)
                        continue;

                    if (status < 0)
                        return result;

                    // ULONG count, padding, then that many ULONG_PTR process IDs
                    int count = Marshal.ReadInt32(buffer);

                    for (int i = 0; i < count; i++)
                        result.Add((int)Marshal.ReadIntPtr(buffer, IntPtr.Size * (i + 1)));

                    return result;
                }
                finally
                {
                    Marshal.FreeHGlobal(buffer);
                }
            }

            return result;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct IO_STATUS_BLOCK
        {
            public IntPtr Status;
            public IntPtr Information;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

        [DllImport("ntdll.dll")]
        private static extern int NtQueryInformationFile(SafeFileHandle file, out IO_STATUS_BLOCK ioStatus, IntPtr buffer, uint length, int informationClass);
    }
}
