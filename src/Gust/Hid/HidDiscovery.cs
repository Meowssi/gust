using System.Runtime.InteropServices;
using Gust.Core.Devices;
using Gust.Core.Devices.Thermaltake;
using Gust.Core.Time;
using Microsoft.Win32.SafeHandles;

namespace Gust.Hid;

/// <summary>
/// Finds Thermaltake controllers among the present HID interfaces (SetupAPI, HID class GUID). Each
/// interface is opened with no read/write access just to read its VID/PID and report lengths, so
/// enumeration never needs the access an exclusive device (keyboard, mouse) would refuse.
/// </summary>
public sealed class HidDiscovery : IControllerDiscovery
{
    public IReadOnlyList<ControllerInfo> Enumerate()
    {
        var found = new List<ControllerInfo>();
        Native.HidD_GetHidGuid(out var hidGuid);
        IntPtr set = Native.SetupDiGetClassDevs(ref hidGuid, IntPtr.Zero, IntPtr.Zero, Native.DigcfPresent | Native.DigcfDeviceInterface);
        if (set == Native.InvalidHandle) return found;
        try
        {
            for (uint index = 0; ; index++)
            {
                var iface = new Native.SpDeviceInterfaceData { CbSize = Marshal.SizeOf<Native.SpDeviceInterfaceData>() };
                if (!Native.SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref hidGuid, index, ref iface)) break;
                if (TryDescribe(set, ref iface) is { } info) found.Add(info);
            }
        }
        finally
        {
            Native.SetupDiDestroyDeviceInfoList(set);
        }
        found.Sort((a, b) => a.ProductId != b.ProductId ? a.ProductId.CompareTo(b.ProductId) : string.CompareOrdinal(a.Key, b.Key));
        return found;
    }

    /// <summary>Throws <see cref="IOException"/> when the device cannot be opened (unplugged, access denied).</summary>
    public IFanController Open(ControllerInfo info, bool sendInit)
    {
        ArgumentNullException.ThrowIfNull(info);
        var queue = new DeviceQueue(
            () => new HidTransport(info.DevicePath, info.OutputReportLength, info.InputReportLength),
            new SystemClock(),
            info.InputReportLength);
        return new TtController(info, queue, sendInit);
    }

    /// <summary>
    /// A USB device's path names its maker (<c>\\?\hid#vid_264a&amp;pid_...</c>). Another maker's keyboard or mouse is not opened just to ask;
    /// this runs every 5 s. A path without that text is still opened and asked.
    /// </summary>
    private static bool IsOtherMaker(string path) =>
        path.Contains("vid_", StringComparison.OrdinalIgnoreCase)
        && !path.Contains($"vid_{TtFamilies.VendorId:x4}", StringComparison.OrdinalIgnoreCase);

    private static ControllerInfo? TryDescribe(IntPtr set, ref Native.SpDeviceInterfaceData iface)
    {
        var devInfo = new Native.SpDevinfoData { CbSize = Marshal.SizeOf<Native.SpDevinfoData>() };
        Native.SetupDiGetDeviceInterfaceDetail(set, ref iface, IntPtr.Zero, 0, out int required, IntPtr.Zero);
        if (required <= 0) return null;

        string? path;
        IntPtr detail = Marshal.AllocHGlobal(required);
        try
        {
            // SP_DEVICE_INTERFACE_DETAIL_DATA_W.cbSize is the fixed part: 8 on 64-bit, 6 on 32-bit.
            Marshal.WriteInt32(detail, IntPtr.Size == 8 ? 8 : 6);
            if (!Native.SetupDiGetDeviceInterfaceDetail(set, ref iface, detail, required, out _, ref devInfo)) return null;
            path = Marshal.PtrToStringUni(detail + 4);
        }
        finally
        {
            Marshal.FreeHGlobal(detail);
        }
        if (string.IsNullOrEmpty(path) || IsOtherMaker(path)) return null;

        using var handle = HidTransport.Native.CreateFile(path, 0, HidTransport.Native.FileShareRead | HidTransport.Native.FileShareWrite,
            IntPtr.Zero, HidTransport.Native.OpenExisting, 0, IntPtr.Zero);
        if (handle.IsInvalid) return null;

        var attributes = new Native.HiddAttributes { Size = Marshal.SizeOf<Native.HiddAttributes>() };
        if (!Native.HidD_GetAttributes(handle, ref attributes)) return null;
        if (TtFamilies.Classify(attributes.VendorId, attributes.ProductId) is not { } kind) return null;

        if (!Native.HidD_GetPreparsedData(handle, out IntPtr preparsed)) return null;
        Native.HidpCaps caps;
        try
        {
            if (Native.HidP_GetCaps(preparsed, out caps) != Native.HidpStatusSuccess) return null;
        }
        finally
        {
            Native.HidD_FreePreparsedData(preparsed);
        }
        // A collection with no output or input report cannot carry commands or replies.
        if (caps.OutputReportByteLength == 0 || caps.InputReportByteLength == 0) return null;

        var key = InstanceId(set, ref devInfo);
        if (key is null) return null;

        return new ControllerInfo(key, path, attributes.ProductId, kind.Family, kind.Tested,
            caps.OutputReportByteLength, caps.InputReportByteLength);
    }

    /// <summary>The HID interface's devnode instance id, e.g. <c>HID\VID_264A&amp;PID_2260\7&amp;...&amp;0000</c>.</summary>
    private static string? InstanceId(IntPtr set, ref Native.SpDevinfoData devInfo)
    {
        var buffer = new char[1024];
        if (!Native.SetupDiGetDeviceInstanceId(set, ref devInfo, buffer, buffer.Length, out int required)) return null;
        int length = Array.IndexOf(buffer, '\0');
        if (length < 0) length = Math.Min(Math.Max(required - 1, 0), buffer.Length);
        return length == 0 ? null : new string(buffer, 0, length);
    }

    private static class Native
    {
        public const uint DigcfPresent = 0x2;
        public const uint DigcfDeviceInterface = 0x10;
        public const int HidpStatusSuccess = 0x00110000;
        public static readonly IntPtr InvalidHandle = new(-1);

        [StructLayout(LayoutKind.Sequential)]
        public struct SpDeviceInterfaceData
        {
            public int CbSize;
            public Guid InterfaceClassGuid;
            public int Flags;
            public IntPtr Reserved;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct SpDevinfoData
        {
            public int CbSize;
            public Guid ClassGuid;
            public int DevInst;
            public IntPtr Reserved;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct HiddAttributes
        {
            public int Size;
            public ushort VendorId;
            public ushort ProductId;
            public ushort VersionNumber;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct HidpCaps
        {
            public ushort Usage;
            public ushort UsagePage;
            public ushort InputReportByteLength;
            public ushort OutputReportByteLength;
            public ushort FeatureReportByteLength;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)]
            public ushort[] Reserved;
            public ushort NumberLinkCollectionNodes;
            public ushort NumberInputButtonCaps;
            public ushort NumberInputValueCaps;
            public ushort NumberInputDataIndices;
            public ushort NumberOutputButtonCaps;
            public ushort NumberOutputValueCaps;
            public ushort NumberOutputDataIndices;
            public ushort NumberFeatureButtonCaps;
            public ushort NumberFeatureValueCaps;
            public ushort NumberFeatureDataIndices;
        }

        [DllImport("hid.dll", ExactSpelling = true)]
        public static extern void HidD_GetHidGuid(out Guid hidGuid);

        [DllImport("hid.dll", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.U1)]
        public static extern bool HidD_GetAttributes(SafeFileHandle device, ref HiddAttributes attributes);

        [DllImport("hid.dll", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.U1)]
        public static extern bool HidD_GetPreparsedData(SafeFileHandle device, out IntPtr preparsedData);

        [DllImport("hid.dll", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.U1)]
        public static extern bool HidD_FreePreparsedData(IntPtr preparsedData);

        [DllImport("hid.dll", ExactSpelling = true)]
        public static extern int HidP_GetCaps(IntPtr preparsedData, out HidpCaps capabilities);

        [DllImport("setupapi.dll", EntryPoint = "SetupDiGetClassDevsW", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
        public static extern IntPtr SetupDiGetClassDevs(ref Guid classGuid, IntPtr enumerator, IntPtr parent, uint flags);

        [DllImport("setupapi.dll", SetLastError = true, ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr devInfo, ref Guid interfaceClassGuid,
            uint memberIndex, ref SpDeviceInterfaceData interfaceData);

        [DllImport("setupapi.dll", EntryPoint = "SetupDiGetDeviceInterfaceDetailW", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr set, ref SpDeviceInterfaceData interfaceData,
            IntPtr detail, int detailSize, out int requiredSize, IntPtr devInfo);

        [DllImport("setupapi.dll", EntryPoint = "SetupDiGetDeviceInterfaceDetailW", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr set, ref SpDeviceInterfaceData interfaceData,
            IntPtr detail, int detailSize, out int requiredSize, ref SpDevinfoData devInfo);

        [DllImport("setupapi.dll", EntryPoint = "SetupDiGetDeviceInstanceIdW", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetupDiGetDeviceInstanceId(IntPtr set, ref SpDevinfoData devInfo,
            [Out] char[] instanceId, int instanceIdSize, out int requiredSize);

        [DllImport("setupapi.dll", SetLastError = true, ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
    }
}
