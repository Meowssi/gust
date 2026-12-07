using System.Runtime.InteropServices;

namespace Gust.Sensors;

/// <summary>
/// GPU core temperature through NVIDIA's management library (<c>nvml.dll</c>, installed in System32 with the
/// driver), which works from a service before login. Every failure returns null; nothing here throws.
/// </summary>
public sealed class NvmlGpu : IDisposable
{
    private const int Success = 0;
    private const int TemperatureGpu = 0; // NVML_TEMPERATURE_GPU

    private readonly object _lock = new();
    private readonly IntPtr _device;
    private bool _disposed;

    private NvmlGpu(IntPtr device) => _device = device;

    /// <summary>Initialises NVML and takes GPU 0. Null when the library is missing or any call fails.</summary>
    public static NvmlGpu? TryOpen()
    {
        try
        {
            if (Native.nvmlInit_v2() != Success) return null;
            if (Native.nvmlDeviceGetHandleByIndex_v2(0, out var device) != Success)
            {
                Native.nvmlShutdown();
                return null;
            }
            return new NvmlGpu(device);
        }
        catch (Exception) // missing DLL, missing entry point, wrong image, or anything else: no NVML
        {
            return null;
        }
    }

    /// <summary>GPU core temperature in °C, or null when the read fails or this object is disposed.</summary>
    public double? ReadCoreC()
    {
        lock (_lock)
        {
            if (_disposed) return null;
            try
            {
                return Native.nvmlDeviceGetTemperature(_device, TemperatureGpu, out uint celsius) == Success ? celsius : null;
            }
            catch (Exception)
            {
                return null; // a failed read is no reading; it never escapes onto the sensor thread
            }
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            try { Native.nvmlShutdown(); } catch (Exception) { /* shutting down is best effort */ }
        }
    }

    private static class Native
    {
        // System32 only: the service runs as LocalSystem and must never load nvml.dll from a PATH folder.
        private const string Library = "nvml.dll";

        [DllImport(Library, ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern int nvmlInit_v2();

        [DllImport(Library, ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out IntPtr device);

        [DllImport(Library, ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern int nvmlDeviceGetTemperature(IntPtr device, int sensorType, out uint temp);

        [DllImport(Library, ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern int nvmlShutdown();
    }
}
