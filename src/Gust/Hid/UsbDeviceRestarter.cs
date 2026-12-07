using System.Diagnostics;
using System.Runtime.InteropServices;
using Gust.Core.Devices;
using Gust.Core.Devices.Thermaltake;

namespace Gust.Hid;

/// <summary>
/// Restarts the USB device that a controller's HID device sits on, with <c>pnputil /restart-device</c>
/// (the same command that brought frozen Riing Quads back by hand, 2026-12-05). Needs admin rights, which
/// the service has (LocalSystem). Only a Thermaltake USB device (<c>USB\VID_264A&amp;...</c>) is ever restarted.
/// </summary>
public sealed class UsbDeviceRestarter : IDeviceRestarter
{
    private const int CrSuccess = 0;
    private const int MaxDeviceIdLength = 200;
    private static readonly TimeSpan PnputilTimeout = TimeSpan.FromSeconds(30);
    private readonly Action<string>? _detail;

    /// <param name="detail">Optional sink for what was run and what it printed.</param>
    public UsbDeviceRestarter(Action<string>? detail = null) => _detail = detail;

    public bool Restart(string controllerKey)
    {
        ArgumentException.ThrowIfNullOrEmpty(controllerKey);
        var usbId = ParentId(controllerKey);
        if (usbId is null)
        {
            _detail?.Invoke($"USB restart: no parent device found for {controllerKey}");
            return false;
        }
        if (!usbId.StartsWith($"USB\\VID_{TtFamilies.VendorId:X4}&", StringComparison.OrdinalIgnoreCase))
        {
            _detail?.Invoke($"USB restart: refused, parent of {controllerKey} is {usbId} (not a Thermaltake USB device)");
            return false;
        }
        return RunPnputil(usbId);
    }

    private static string? ParentId(string hidInstanceId)
    {
        if (CM_Locate_DevNodeW(out uint node, hidInstanceId, 0) != CrSuccess) return null;
        if (CM_Get_Parent(out uint parent, node, 0) != CrSuccess) return null;
        var buffer = new char[MaxDeviceIdLength + 1];
        if (CM_Get_Device_IDW(parent, buffer, (uint)buffer.Length, 0) != CrSuccess) return null;
        var end = Array.IndexOf(buffer, '\0');
        return new string(buffer, 0, end < 0 ? buffer.Length : end);
    }

    private bool RunPnputil(string usbId)
    {
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "pnputil.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        psi.ArgumentList.Add("/restart-device");
        psi.ArgumentList.Add(usbId);
        try
        {
            using var p = Process.Start(psi);
            if (p is null) return false;
            var stdout = p.StandardOutput.ReadToEndAsync();
            var stderr = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(PnputilTimeout))
            {
                try { p.Kill(); } catch (InvalidOperationException) { } catch (System.ComponentModel.Win32Exception) { }
                _detail?.Invoke($"USB restart: pnputil /restart-device {usbId} did not finish in {PnputilTimeout.TotalSeconds:0} s");
                return false;
            }
            var text = (stdout.Result + " " + stderr.Result).ReplaceLineEndings(" ").Trim();
            _detail?.Invoke($"USB restart: pnputil /restart-device {usbId} -> exit code {p.ExitCode}; {text}");
            return p.ExitCode == 0;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            _detail?.Invoke($"USB restart: pnputil could not run ({ex.Message})");
            return false;
        }
    }

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int CM_Locate_DevNodeW(out uint devInst, string deviceId, uint flags);

    [DllImport("cfgmgr32.dll", ExactSpelling = true)]
    private static extern int CM_Get_Parent(out uint parent, uint devInst, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int CM_Get_Device_IDW(uint devInst, [Out] char[] buffer, uint bufferLen, uint flags);
}
