using System.ComponentModel;
using System.Runtime.InteropServices;
using Gust.Core.Devices;
using Microsoft.Win32.SafeHandles;

namespace Gust.Hid;

/// <summary>
/// One overlapped Windows HID handle. Every wait is bounded: a write waits at most
/// <see cref="WriteTimeoutMs"/>, a read at most its timeout; then the I/O is cancelled with CancelIoEx and
/// given <see cref="CancelGraceMs"/> to finish. I/O that still has not finished is abandoned: its
/// OVERLAPPED, buffer and event are never freed (the kernel may still write to them) and a fresh set is
/// used for the next call. The device queue calls this from its single worker thread.
/// </summary>
public sealed class HidTransport : IHidTransport
{
    public const int WriteTimeoutMs = 250;
    public const int CancelGraceMs = 100;

    /// <summary>Abandoned I/O contexts, kept reachable forever so their event is never finalized under the kernel.</summary>
    private static readonly List<IoContext> Abandoned = [];

    private readonly SafeFileHandle _handle;
    private readonly int _outLen;
    private readonly int _inLen;
    private IoContext? _write;
    private IoContext? _read;
    private bool _disposed;

    /// <summary>Throws <see cref="IOException"/> when the device cannot be opened (unplugged, access denied).</summary>
    public HidTransport(string devicePath, int outputReportLength, int inputReportLength)
    {
        ArgumentException.ThrowIfNullOrEmpty(devicePath);
        ArgumentOutOfRangeException.ThrowIfLessThan(outputReportLength, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(inputReportLength, 1);
        _outLen = outputReportLength;
        _inLen = inputReportLength;
        _handle = Native.CreateFile(devicePath, Native.GenericRead | Native.GenericWrite,
            Native.FileShareRead | Native.FileShareWrite, IntPtr.Zero, Native.OpenExisting, Native.FileFlagOverlapped, IntPtr.Zero);
        if (_handle.IsInvalid)
        {
            int error = Marshal.GetLastPInvokeError();
            _handle.Dispose();
            throw new IOException($"Cannot open HID device {devicePath}: {new Win32Exception(error).Message}", Native.HResultFromWin32(error));
        }
    }

    /// <summary>
    /// Writes one output report (zero-padded to the output report length). Waits at most
    /// <see cref="WriteTimeoutMs"/> (250 ms) for the write; past that, cancels with CancelIoEx, waits at most
    /// <see cref="CancelGraceMs"/> (100 ms) more for the cancel, and returns false. Worst case 350 ms; never
    /// blocks indefinitely.
    /// </summary>
    public bool Write(ReadOnlySpan<byte> report)
    {
        if (_disposed || report.Length > _outLen) return false;
        var ctx = _write ??= new IoContext(_outLen);
        ctx.Prepare();
        ctx.Fill(report);

        if (Native.WriteFile(_handle, ctx.Buffer, _outLen, IntPtr.Zero, ctx.Overlapped))
            return Native.GetOverlappedResult(_handle, ctx.Overlapped, out int done, false) && done > 0;
        if (Marshal.GetLastPInvokeError() != Native.ErrorIoPending) return false;

        if (ctx.Event.WaitOne(WriteTimeoutMs))
            return Native.GetOverlappedResult(_handle, ctx.Overlapped, out int written, false) && written > 0;

        // Timed out (ruled): cancel and report failure, whatever happens next.
        Native.CancelIoEx(_handle, ctx.Overlapped);
        if (!ctx.Event.WaitOne(CancelGraceMs)) Abandon(ref _write);
        return false;
    }

    public ReadResult Read(Span<byte> buffer, int timeoutMs)
    {
        if (_disposed) return new ReadResult(ReadResultKind.Failed, 0);
        var ctx = _read ??= new IoContext(_inLen);
        ctx.Prepare();

        if (!Native.ReadFile(_handle, ctx.Buffer, _inLen, IntPtr.Zero, ctx.Overlapped))
        {
            if (Marshal.GetLastPInvokeError() != Native.ErrorIoPending) return new ReadResult(ReadResultKind.Failed, 0);
            if (!ctx.Event.WaitOne(Math.Max(0, timeoutMs)))
            {
                Native.CancelIoEx(_handle, ctx.Overlapped);
                if (!ctx.Event.WaitOne(CancelGraceMs))
                {
                    Abandon(ref _read);
                    return new ReadResult(ReadResultKind.Stuck, 0);
                }
                // The cancel finished, or a report arrived just before it: keep a report that did arrive.
                return Complete(ctx, buffer, ifNone: ReadResultKind.Timeout);
            }
        }
        return Complete(ctx, buffer, ifNone: ReadResultKind.Failed);
    }

    private ReadResult Complete(IoContext ctx, Span<byte> buffer, ReadResultKind ifNone)
    {
        if (!Native.GetOverlappedResult(_handle, ctx.Overlapped, out int n, false) || n <= 0)
            return new ReadResult(ifNone, 0);
        int len = Math.Min(n, buffer.Length);
        ctx.CopyTo(buffer[..len]);
        return new ReadResult(ReadResultKind.Data, len);
    }

    public void Flush()
    {
        if (!_disposed) Native.HidD_FlushQueue(_handle);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _handle.Dispose();
        // Safe to free: no I/O is ever pending on a context the transport still holds (every call either
        // completes its I/O, or abandons the context before returning). Abandoned contexts are never freed.
        _write?.Free();
        _read?.Free();
        _write = null;
        _read = null;
    }

    private static void Abandon(ref IoContext? ctx)
    {
        if (ctx is not null)
            lock (Abandoned) Abandoned.Add(ctx);
        ctx = null;
    }

    /// <summary>Unmanaged OVERLAPPED + data buffer + manual-reset event for one direction.</summary>
    private sealed class IoContext
    {
        private static readonly int OverlappedSize = Marshal.SizeOf<NativeOverlapped>();
        private readonly int _length;

        public IoContext(int length)
        {
            _length = length;
            Overlapped = Marshal.AllocHGlobal(OverlappedSize);
            Buffer = Marshal.AllocHGlobal(length);
            Event = new ManualResetEvent(false);
        }

        public IntPtr Overlapped { get; private set; }
        public IntPtr Buffer { get; private set; }
        public ManualResetEvent Event { get; }

        public void Prepare()
        {
            Event.Reset();
            var ov = new NativeOverlapped { EventHandle = Event.SafeWaitHandle.DangerousGetHandle() };
            Marshal.StructureToPtr(ov, Overlapped, fDeleteOld: false);
        }

        public void Fill(ReadOnlySpan<byte> report)
        {
            var target = Span;
            report.CopyTo(target);
            target[report.Length..].Clear();
        }

        public void CopyTo(Span<byte> destination) => Span[..destination.Length].CopyTo(destination);

        /// <summary>The unmanaged buffer, used in place: hundreds of reports go through it each second.</summary>
        private unsafe Span<byte> Span => new((void*)Buffer, _length);

        public void Free()
        {
            if (Overlapped != IntPtr.Zero) Marshal.FreeHGlobal(Overlapped);
            if (Buffer != IntPtr.Zero) Marshal.FreeHGlobal(Buffer);
            Overlapped = IntPtr.Zero;
            Buffer = IntPtr.Zero;
            Event.Dispose();
        }
    }

    internal static class Native
    {
        public const uint GenericRead = 0x80000000;
        public const uint GenericWrite = 0x40000000;
        public const uint FileShareRead = 0x1;
        public const uint FileShareWrite = 0x2;
        public const uint OpenExisting = 3;
        public const uint FileFlagOverlapped = 0x40000000;
        public const int ErrorIoPending = 997;

        public static int HResultFromWin32(int error) => error <= 0 ? error : unchecked((int)(((uint)error & 0xFFFF) | 0x80070000));

        [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
        public static extern SafeFileHandle CreateFile(string fileName, uint desiredAccess, uint shareMode,
            IntPtr securityAttributes, uint creationDisposition, uint flagsAndAttributes, IntPtr templateFile);

        [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool WriteFile(SafeFileHandle file, IntPtr buffer, int bytesToWrite, IntPtr bytesWritten, IntPtr overlapped);

        [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool ReadFile(SafeFileHandle file, IntPtr buffer, int bytesToRead, IntPtr bytesRead, IntPtr overlapped);

        [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetOverlappedResult(SafeFileHandle file, IntPtr overlapped, out int bytesTransferred,
            [MarshalAs(UnmanagedType.Bool)] bool wait);

        [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool CancelIoEx(SafeFileHandle file, IntPtr overlapped);

        [DllImport("hid.dll", SetLastError = true, ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.U1)]
        public static extern bool HidD_FlushQueue(SafeFileHandle device);
    }
}
