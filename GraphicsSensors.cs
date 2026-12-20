using System.Runtime.InteropServices;


namespace MeuFPS;

internal readonly record struct AdapterSample(long Id, string Name, bool? Integrated, ulong? Capacity,
    ulong? Resident, double? Temperature, double? MHz, double? Warning);

internal static class GraphicsSensors
{
    // Windows SDK dxcore_interface.h. Keep COM slots in declaration order.
    [ComImport, Guid("78ee5945-c36e-4b13-a669-005dd11c0f06"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFactory
    {
        void CreateAdapterList(uint count, in Guid filter, in Guid iid, out IAdapters list);
    }
    [ComImport, Guid("526c7776-40e9-459b-b711-f32ad76dfc28"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAdapters
    {
        void GetAdapter(uint index, in Guid iid, out IAdapter adapter);
        [PreserveSig] uint Count();
    }
    [ComImport, Guid("f0db4c7f-fe5a-42a2-bd62-f2a6cf6fc83e"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAdapter
    {
        [PreserveSig] byte Valid();
        [PreserveSig] byte Attribute(in Guid id);
        [PreserveSig] byte Supports(uint key);
        [PreserveSig] int Property(uint key, nuint size, IntPtr data);
        [PreserveSig] int Size(uint key, out nuint size);
        [PreserveSig] byte SupportsState(uint key);
        [PreserveSig] int Query(uint key, nuint inputSize, in long input, nuint size, out Usage usage);
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct Usage { public ulong Committed, Resident; }

    [DllImport("dxcore.dll", PreserveSig = false), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern void DXCoreCreateAdapterFactory(in Guid iid, out IFactory factory);

    // d3dkmthk.h: physical adapter 0, engine 0. Only use the matching Windows LUID.
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct Open { public long Luid; public uint Handle; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Query { public uint Handle, Type; public IntPtr Data; public uint Size; }
    [DllImport("gdi32.dll")] private static extern int D3DKMTOpenAdapterFromLuid(ref Open request);
    [DllImport("gdi32.dll")] private static extern int D3DKMTQueryAdapterInfo(ref Query query);
    [DllImport("gdi32.dll")] private static extern int D3DKMTCloseAdapter(in uint handle);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhOpenQueryW(string? source, nuint data, out IntPtr query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhAddEnglishCounterW(IntPtr query, string path, nuint data, out IntPtr counter);
    [DllImport("pdh.dll")] private static extern uint PdhCollectQueryData(IntPtr query);
    [DllImport("pdh.dll")] private static extern uint PdhCloseQuery(IntPtr query);
    [StructLayout(LayoutKind.Explicit)]
    private struct CounterValue
    {
        [FieldOffset(0)] public uint Status;
        [FieldOffset(8)] public long Bytes;
    }
    [DllImport("pdh.dll")]
    private static extern uint PdhGetFormattedCounterValue(IntPtr counter, uint format, IntPtr type, out CounterValue value);

    private static ulong? DedicatedBytes(long luid)
    {
        if (PdhOpenQueryW(null, 0, out var query) != 0) return null;
        try
        {
            var instance = $"luid_0x{(uint)(luid >> 32):x8}_0x{(uint)luid:x8}_phys_0";
            if (PdhAddEnglishCounterW(query, $@"\GPU Adapter Memory({instance})\Dedicated Usage", 0, out var counter) != 0 ||
                PdhCollectQueryData(query) != 0 ||
                PdhGetFormattedCounterValue(counter, 0x400, IntPtr.Zero, out var result) != 0 ||
                result.Status > 1 || result.Bytes < 0) return null;
            return (ulong)result.Bytes;
        }
        finally { PdhCloseQuery(query); }
    }

    internal static AdapterSample[] Read()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041)) return [];
        var result = new List<AdapterSample>();
        IFactory? factory = null;
        IAdapters? list = null;
        try
        {
            DXCoreCreateAdapterFactory(typeof(IFactory).GUID, out factory);
            factory.CreateAdapterList(1, new Guid("8c47866b-7583-450d-f0f0-6bada895af4b"), typeof(IAdapters).GUID, out list);
            var count = list.Count();
            for (uint i = 0; i < count; i++)
            {
                IAdapter? adapter = null;
                var buffer = Marshal.AllocHGlobal(4096);
                try
                {
                    list.GetAdapter(i, typeof(IAdapter).GUID, out adapter);
                    bool Get(uint key, nuint bytes) => adapter.Supports(key) != 0 && adapter.Property(key, bytes, buffer) == 0;
                    if (!Get(11, 1) || Marshal.ReadByte(buffer) == 0 || !Get(0, 8)) continue;
                    var luid = Marshal.ReadInt64(buffer);
                    bool? integrated = Get(12, 1) ? Marshal.ReadByte(buffer) != 0 : null;
                    ulong? capacity = Get(7, 8) ? (ulong)Marshal.ReadInt64(buffer) : null;
                    var name = adapter.Size(2, out var size) == 0 && size is > 0 and <= 4096 && Get(2, size)
                        ? Marshal.PtrToStringUTF8(buffer, (int)size)?.TrimEnd('\0') : null;
                    ulong? used = adapter.SupportsState(2) != 0 && adapter.Query(2, 8, 0L, 16, out var usage) == 0
                        ? usage.Resident : DedicatedBytes(luid);
                    double? temp = null, mhz = null, warning = null;
                    var open = new Open { Luid = luid };
                    if (Environment.Is64BitProcess && D3DKMTOpenAdapterFromLuid(ref open) == 0)
                    {
                        try
                        {
                            bool Fetch(uint type, uint length)
                            {
                                for (var n = 0; n < length; n += 8) Marshal.WriteInt64(buffer, n, 0);
                                var q = new Query { Handle = open.Handle, Type = type, Data = buffer, Size = length };
                                return D3DKMTQueryAdapterInfo(ref q) == 0;
                            }
                            if (Fetch(61, 56) && Marshal.ReadInt64(buffer, 8) > 0) mhz = Marshal.ReadInt64(buffer, 8) / 1e6;
                            if (Fetch(62, 64) && Marshal.ReadInt32(buffer, 56) is > 0 and < 2000)
                                temp = Marshal.ReadInt32(buffer, 56) / 10d;
                            if (Fetch(63, 40) && Marshal.ReadInt32(buffer, 32) is > 300 and < 2000)
                                warning = Marshal.ReadInt32(buffer, 32) / 10d;
                        }
                        finally { D3DKMTCloseAdapter(open.Handle); }
                    }
                    result.Add(new(luid, name ?? "GPU", integrated, capacity, used, temp, mhz, warning));
                }
                catch (COMException) { }
                finally
                {
                    Marshal.FreeHGlobal(buffer);
                    if (adapter != null) Marshal.ReleaseComObject(adapter);
                }
            }
        }
        catch (Exception ex) when (ex is COMException or DllNotFoundException or EntryPointNotFoundException or InvalidCastException) { }
        finally
        {
            if (list != null) Marshal.ReleaseComObject(list);
            if (factory != null) Marshal.ReleaseComObject(factory);
        }
        return result.ToArray();
    }
}
