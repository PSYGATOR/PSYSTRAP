using System.Runtime.InteropServices;

using Microsoft.Win32;

namespace Bloxstrap.Diagnostics
{
    /// <summary>PSYstrap: the graphics cards in this PC, and Windows' per-app graphics card choice.</summary>
    public static class GpuInfo
    {
        /// <param name="Luid">In the form Windows' GPU counters use: luid_0x00000000_0x0000abcd</param>
        public record Gpu(string Name, string Luid, long DedicatedMemory);

        public static List<Gpu> List()
        {
            var result = new List<Gpu>();

            try
            {
                var id = typeof(IDXGIFactory1).GUID;

                if (CreateDXGIFactory1(ref id, out var factory) < 0)
                    return result;

                for (uint i = 0; factory.EnumAdapters1(i, out var adapter) >= 0; i++)
                {
                    adapter.GetDesc1(out var desc);
                    Marshal.ReleaseComObject(adapter);

                    const uint DXGI_ADAPTER_FLAG_SOFTWARE = 2;

                    if ((desc.Flags & DXGI_ADAPTER_FLAG_SOFTWARE) == 0)
                        result.Add(new Gpu(desc.Description.Trim(), $"luid_0x{desc.LuidHigh:X8}_0x{desc.LuidLow:X8}", (long)desc.DedicatedVideoMemory));
                }

                Marshal.ReleaseComObject(factory);
            }
            catch (Exception ex)
            {
                App.Logger.WriteException("GpuInfo::List", ex);
            }

            return result;
        }

        /// <summary>Same as Settings > Display > Graphics > High performance for this exe. Leaves a choice you made yourself alone.</summary>
        public static bool PreferFastGpu(string exePath, bool overwrite = false)
        {
            try
            {
                using var key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\DirectX\UserGpuPreferences");

                if (!overwrite && key.GetValue(exePath) is not null)
                    return true;

                key.SetValue(exePath, "GpuPreference=2;");
                return true;
            }
            catch (Exception ex)
            {
                App.Logger.WriteException("GpuInfo::PreferFastGpu", ex);
                return false;
            }
        }

        [DllImport("dxgi.dll")]
        private static extern int CreateDXGIFactory1(ref Guid id, [MarshalAs(UnmanagedType.Interface)] out IDXGIFactory1 factory);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct AdapterDesc
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
            public uint VendorId, DeviceId, SubSysId, Revision;
            public UIntPtr DedicatedVideoMemory, DedicatedSystemMemory, SharedSystemMemory;
            public uint LuidLow;
            public int LuidHigh;
            public uint Flags;
        }

        // only the methods used have real signatures; the others are there to keep the order right
        [ComImport, Guid("770aae78-f26f-4dba-a829-253c83d1b387"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDXGIFactory1
        {
            void SetPrivateData(); void SetPrivateDataInterface(); void GetPrivateData(); void GetParent();
            void EnumAdapters(); void MakeWindowAssociation(); void GetWindowAssociation(); void CreateSwapChain(); void CreateSoftwareAdapter();
            [PreserveSig] int EnumAdapters1(uint index, [MarshalAs(UnmanagedType.Interface)] out IDXGIAdapter1 adapter);
        }

        [ComImport, Guid("29038f61-3839-4626-91fd-086879011a05"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDXGIAdapter1
        {
            void SetPrivateData(); void SetPrivateDataInterface(); void GetPrivateData(); void GetParent();
            void EnumOutputs(); void GetDesc(); void CheckInterfaceSupport();
            [PreserveSig] int GetDesc1(out AdapterDesc desc);
        }
    }
}
