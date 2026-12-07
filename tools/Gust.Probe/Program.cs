using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Gust.Core.Devices;
using Gust.Core.Devices.Thermaltake;
using Gust.Core.Time;
using Gust.Hid;
using Gust.Sensors;

namespace Gust.Probe;

/// <summary>
/// Hardware probe for the Thermaltake controllers. Talks to the raw HID handle (except save100, which goes
/// through <see cref="TtController.SaveAllAt100Async"/>, the only path allowed to save) and prints every
/// reply byte in hex. Never writes a speed below 40%, and never saves any value except through save100.
/// </summary>
internal static class Program
{
    private const int MinPercent = 40;
    private const int ReplyWindowMs = 250;
    private static readonly string[] ThermaltakeProcesses = ["TTRGBPlus", "TTRGBPLUSGUI_V3", "Thermaltake Tool"];
    private static readonly SystemClock Clock = new();

    private static int Main(string[] args)
    {
        if (args.Length == 0) return Usage();
        string command = args[0].ToLowerInvariant();
        if (command == "list") return List();
        if (command == "temps") return Temps();
        if (command == "board") return Board();
        if (command == "boardseq") return BoardSequence(args);
        if (command == "boardhold") return BoardHold(args);
        if (command == "boarddefault") return BoardDefault(args);

        if (command is not ("read" or "init" or "set" or "light" or "save100")) return Usage();
        if (args.Length < 2 || !TryParsePid(args[1], out ushort pid)) return Usage();

        // Every write command refuses while Thermaltake's own software is running.
        if (ThermaltakeRunning()) return 1;

        var controllers = new HidDiscovery().Enumerate().Where(c => c.ProductId == pid).ToList();
        if (controllers.Count == 0)
        {
            Console.WriteLine($"No controller with pid 0x{pid:X4}.");
            return 2;
        }

        switch (command)
        {
            case "read":
                return ForEach(controllers, Read);
            case "init":
                return ForEach(controllers, (info, t) => { Exchange(info, t, TtProtocol.Init(info.OutputReportLength), stopOnMatch: false); return 0; });
            case "set":
                if (args.Length != 4 || !int.TryParse(args[2], out int port) || !int.TryParse(args[3], out int percent)) return Usage();
                if (port < 1 || port > TtFamilies.PortCount) return Usage();
                if (percent < MinPercent || percent > 100)
                {
                    Console.WriteLine($"Refused: speed must be {MinPercent}-100%.");
                    return 1;
                }
                return ForEach(controllers, (info, t) => Set(info, t, port, percent));
            case "light":
                if (args.Length != 6 || !int.TryParse(args[2], out int lightPort)
                    || !byte.TryParse(args[3], out byte r) || !byte.TryParse(args[4], out byte g) || !byte.TryParse(args[5], out byte b)) return Usage();
                if (lightPort < 1 || lightPort > TtFamilies.PortCount) return Usage();
                return ForEach(controllers, (info, t) => Light(info, t, lightPort, new Rgb(r, g, b)));
            case "save100":
                return SaveAll100(controllers);
            default:
                return Usage();
        }
    }

    private static int Usage()
    {
        Console.WriteLine("""
            Usage (pid in hex, e.g. 2260):
              list
              read <pid>                       read all five ports (no Init)
              init <pid>                       send Init (FE 33)
              set <pid> <port> <percent>       percent 40-100; reads the port back for 3 s
              light <pid> <port> <r> <g> <b>   one direct-mode frame, all LEDs one colour
              save100 <pid>                    every port to 100, read back, save only if all 100
              temps                            one temperature snapshot as JSON (reads only)
              board                            motherboard and GPU fan, control and temperature sensors (reads only)
              boardseq <controlId> <default|close> <p1> [p2 ...]
                                               each percent (70-100) held 5 s with readings; then default = hand back
                                               and read 5 s, close = close the library, reopen and read 5 s
                                               (close is refused for a header named like a pump)
              every board write command refuses while Thermaltake's software is running
              boardhold <controlId> <percent>  sets 70-100 and exits without closing the library (the value stays)
              boarddefault <controlId>         hands the control back to the hardware, reads 5 s, exits without closing
            """);
        return 1;
    }

    /// <summary>True (and says so) while any Thermaltake process runs: every write command refuses then.</summary>
    private static bool ThermaltakeRunning()
    {
        var running = ThermaltakeProcesses.Where(IsRunning).ToList();
        if (running.Count == 0) return false;
        Console.WriteLine($"Refused: Thermaltake software is running ({string.Join(", ", running)}). Close it first.");
        return true;
    }

    /// <summary>The control or its fan is named like a pump.</summary>
    private static bool IsPump(LibreHardwareMonitor.Hardware.ISensor control, LibreHardwareMonitor.Hardware.ISensor? fan) =>
        control.Name.Contains("pump", StringComparison.OrdinalIgnoreCase) || (fan?.Name.Contains("pump", StringComparison.OrdinalIgnoreCase) ?? false);

    private static bool IsRunning(string processName)
    {
        var processes = Process.GetProcessesByName(processName);
        foreach (var p in processes) p.Dispose();
        return processes.Length > 0;
    }

    private static bool TryParsePid(string text, out ushort pid)
    {
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) text = text[2..];
        return ushort.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out pid);
    }

    private static int List()
    {
        foreach (var c in new HidDiscovery().Enumerate())
            Console.WriteLine($"0x{c.ProductId:X4} {c.Family} {(c.Tested ? "tested" : "untested")} out={c.OutputReportLength} in={c.InputReportLength} key={c.Key}");
        return 0;
    }

    /// <summary>One temperature snapshot as JSON. Reads sensors only; touches no controller.</summary>
    private static int Temps()
    {
        using var source = new LhmTemperatureSource(Clock, log: null);
        var snapshot = source.Read();
        Console.WriteLine(JsonSerializer.Serialize(snapshot, new JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
        return 0;
    }

    /// <summary>
    /// Lists every motherboard and GPU part with its fan, control and temperature sensors, and for each control its mode and
    /// software range. Reads only: never calls SetSoftware or SetDefault. Needs admin (PawnIO) for the board's fan chip.
    /// </summary>
    private static int Board()
    {
        var computer = new LibreHardwareMonitor.Hardware.Computer { IsMotherboardEnabled = true, IsGpuEnabled = true };
        computer.Open();
        try
        {
            foreach (var hw in computer.Hardware) BoardPart(hw, 0);
        }
        finally
        {
            computer.Close();
        }
        return 0;
    }

    private const int BoardMinPercent = 70; // pump-safe: never below 70 on any board or GPU control in the probe

    /// <summary>Writes a sequence of speeds (each 70-100) to one control, reading it and the matching fan every second.</summary>
    private static int BoardSequence(string[] args)
    {
        if (args.Length < 4 || args[2] is not ("default" or "close")) return Usage();
        var steps = new List<int>();
        foreach (var a in args.Skip(3))
        {
            if (!int.TryParse(a, out var p) || p < BoardMinPercent || p > 100)
            {
                Console.WriteLine($"Refused: every percent must be {BoardMinPercent}-100.");
                return 1;
            }
            steps.Add(p);
        }
        if (ThermaltakeRunning()) return 1;
        var id = args[1];
        var computer = new LibreHardwareMonitor.Hardware.Computer { IsMotherboardEnabled = true, IsGpuEnabled = true };
        computer.Open();
        try
        {
            var (control, fan) = FindControl(computer, id);
            if (control?.Control is null)
            {
                Console.WriteLine($"No control sensor {id}.");
                return 2;
            }
            if (args[2] == "close" && IsPump(control, fan))
            {
                // Closing the library writes its own value (40% on this board) to every written control: never to a pump.
                Console.WriteLine($"Refused: {id} looks like a pump header; close mode would leave it at the library's close value. Use default.");
                return 1;
            }
            Sample("before", computer, control, fan, 3);
            foreach (var p in steps)
            {
                control.Control.SetSoftware(p);
                Sample($"set {p}", computer, control, fan, 5);
            }
            if (args[2] == "default")
            {
                control.Control.SetDefault();
                Sample("after SetDefault", computer, control, fan, 5);
            }
            else
            {
                computer.Close();
                computer = new LibreHardwareMonitor.Hardware.Computer { IsMotherboardEnabled = true, IsGpuEnabled = true };
                computer.Open();
                (control, fan) = FindControl(computer, id);
                if (control is not null) Sample("after close and reopen", computer, control, fan, 5);
            }
        }
        finally
        {
            computer.Close();
        }
        return 0;
    }

    /// <summary>Sets one control (70-100) and exits without Close, which on this board would write its own value.</summary>
    private static int BoardHold(string[] args)
    {
        if (args.Length != 3 || !int.TryParse(args[2], out var p)) return Usage();
        if (p < BoardMinPercent || p > 100)
        {
            Console.WriteLine($"Refused: percent must be {BoardMinPercent}-100.");
            return 1;
        }
        if (ThermaltakeRunning()) return 1;
        var computer = new LibreHardwareMonitor.Hardware.Computer { IsMotherboardEnabled = true, IsGpuEnabled = true };
        computer.Open();
        var (control, fan) = FindControl(computer, args[1]);
        if (control?.Control is null) { Console.WriteLine($"No control sensor {args[1]}."); return 2; }
        control.Control.SetSoftware(p);
        Sample($"hold {p}", computer, control, fan, 5);
        return 0; // no Close: the value stays
    }

    /// <summary>Hands one control back to the hardware (SetDefault) and exits without Close.</summary>
    private static int BoardDefault(string[] args)
    {
        if (args.Length != 2) return Usage();
        if (ThermaltakeRunning()) return 1;
        var computer = new LibreHardwareMonitor.Hardware.Computer { IsMotherboardEnabled = true, IsGpuEnabled = true };
        computer.Open();
        var (control, fan) = FindControl(computer, args[1]);
        if (control?.Control is null) { Console.WriteLine($"No control sensor {args[1]}."); return 2; }
        control.Control.SetDefault();
        Sample("default", computer, control, fan, 5);
        return 0;
    }

    private static (LibreHardwareMonitor.Hardware.ISensor? Control, LibreHardwareMonitor.Hardware.ISensor? Fan) FindControl(
        LibreHardwareMonitor.Hardware.Computer computer, string id)
    {
        LibreHardwareMonitor.Hardware.ISensor? control = null, fan = null;
        void Walk(LibreHardwareMonitor.Hardware.IHardware hw)
        {
            hw.Update();
            foreach (var s in hw.Sensors)
                if (s.Identifier.ToString() == id) control = s;
            foreach (var sub in hw.SubHardware) Walk(sub);
        }
        foreach (var hw in computer.Hardware) Walk(hw);
        if (control is not null)
        {
            var fanId = id.Replace("/control/", "/fan/", StringComparison.Ordinal);
            void WalkFan(LibreHardwareMonitor.Hardware.IHardware hw)
            {
                foreach (var s in hw.Sensors)
                    if (s.Identifier.ToString() == fanId) fan = s;
                foreach (var sub in hw.SubHardware) WalkFan(sub);
            }
            foreach (var hw in computer.Hardware) WalkFan(hw);
        }
        return (control, fan);
    }

    private static void Sample(string label, LibreHardwareMonitor.Hardware.Computer computer, LibreHardwareMonitor.Hardware.ISensor control,
        LibreHardwareMonitor.Hardware.ISensor? fan, int seconds)
    {
        for (var i = 0; i < seconds; i++)
        {
            Thread.Sleep(1000);
            foreach (var hw in computer.Hardware) { hw.Update(); foreach (var sub in hw.SubHardware) sub.Update(); }
            Console.WriteLine($"{label} +{i + 1}s: control={control.Value?.ToString("0.0", CultureInfo.InvariantCulture) ?? "null"} mode={control.Control?.ControlMode} " +
                $"fan={fan?.Value?.ToString("0", CultureInfo.InvariantCulture) ?? "n/a"} rpm");
        }
    }

    private static void BoardPart(LibreHardwareMonitor.Hardware.IHardware hw, int depth)
    {
        var pad = new string(' ', depth * 2);
        hw.Update();
        Console.WriteLine($"{pad}{hw.HardwareType} \"{hw.Name}\" id={hw.Identifier}");
        foreach (var s in hw.Sensors)
        {
            if (s.SensorType is not (LibreHardwareMonitor.Hardware.SensorType.Fan or LibreHardwareMonitor.Hardware.SensorType.Control
                or LibreHardwareMonitor.Hardware.SensorType.Temperature)) continue;
            var line = $"{pad}  {s.SensorType} #{s.Index} \"{s.Name}\" id={s.Identifier} value={s.Value?.ToString("0.0", CultureInfo.InvariantCulture) ?? "null"}";
            if (s.Control is { } c)
                line += $" control: mode={c.ControlMode} software={c.SoftwareValue.ToString("0.0", CultureInfo.InvariantCulture)} range={c.MinSoftwareValue}-{c.MaxSoftwareValue} controlId={c.Identifier}";
            Console.WriteLine(line);
        }
        foreach (var sub in hw.SubHardware) BoardPart(sub, depth + 1);
    }

    /// <summary>Runs <paramref name="action"/> on each controller with its own raw handle; returns the worst exit code.</summary>
    private static int ForEach(List<ControllerInfo> controllers, Func<ControllerInfo, HidTransport, int> action)
    {
        int result = 0;
        foreach (var info in controllers)
        {
            Console.WriteLine($"0x{info.ProductId:X4} {info.Key}");
            HidTransport transport;
            try
            {
                transport = new HidTransport(info.DevicePath, info.OutputReportLength, info.InputReportLength);
            }
            catch (IOException e)
            {
                Console.WriteLine($"  open FAILED: {e.Message}");
                result = 2;
                continue;
            }
            using (transport) result = Math.Max(result, action(info, transport));
        }
        return result;
    }

    private static int Read(ControllerInfo info, HidTransport t)
    {
        int result = 0;
        for (int port = 1; port <= TtFamilies.PortCount; port++)
        {
            var reading = ReadPort(info, t, port);
            if (reading is null) result = 2;
        }
        return result;
    }

    private static FanReading? ReadPort(ControllerInfo info, HidTransport t, int port)
    {
        var request = TtProtocol.ReadFan(port, info.OutputReportLength);
        var replies = Exchange(info, t, request, stopOnMatch: true);
        var match = replies.LastOrDefault(r => TtProtocol.Matches(request, r));
        var reading = match is null ? null : TtProtocol.ParseFanReply(match, port);
        Console.WriteLine(reading is { } f
            ? $"  port {port}: {f.SpeedPercent}% {f.Rpm} rpm"
            : $"  port {port}: no reading{(match is not null && match.Length > 3 && match[3] == TtProtocol.NoPort ? " (no such port)" : "")}");
        return reading;
    }

    private static int Set(ControllerInfo info, HidTransport t, int port, int percent)
    {
        var request = TtProtocol.SetSpeed(port, percent, info.OutputReportLength);
        var replies = Exchange(info, t, request, stopOnMatch: false);
        bool acked = replies.Any(r => TtProtocol.IsAck(r, TtProtocol.Set, TtProtocol.Fan));
        Console.WriteLine($"  set port {port} to {percent}%: {(acked ? "acked" : "NOT ACKED")}");

        var start = Clock.Now;
        for (int i = 1; i <= 6; i++)
        {
            Thread.Sleep(500);
            Console.WriteLine($"  read-back +{(Clock.Now - start).TotalMilliseconds:F0} ms after the ack:");
            ReadPort(info, t, port);
        }
        return acked ? 0 : 2;
    }

    private static int Light(ControllerInfo info, HidTransport t, int port, Rgb colour)
    {
        var leds = Enumerable.Repeat(colour, TtFamilies.LedsPerPort(info.Family)).ToArray();
        IReadOnlyList<byte[]> reports = info.Family switch
        {
            ControllerFamily.RiingQuad => [TtProtocol.QuadLighting(port, leds, info.OutputReportLength)],
            ControllerFamily.RiingTrio => TtProtocol.TrioLighting(port, leds, info.OutputReportLength),
            _ => [TtProtocol.PlusLighting(port, leds, info.OutputReportLength)],
        };
        foreach (var report in reports) Exchange(info, t, report, stopOnMatch: false);
        return 0;
    }

    private static int SaveAll100(List<ControllerInfo> controllers)
    {
        int result = 0;
        foreach (var info in controllers)
        {
            Console.WriteLine($"0x{info.ProductId:X4} {info.Key}");
            try
            {
                using var controller = (TtController)new HidDiscovery().Open(info, sendInit: false);
                bool saved = controller.SaveAllAt100Async(CancellationToken.None).GetAwaiter().GetResult();
                Console.WriteLine(saved ? "  saved (every port read back 100%)" : "  REFUSED or not acked: nothing saved");
                if (!saved) result = 2;
            }
            catch (IOException e)
            {
                Console.WriteLine($"  open FAILED: {e.Message}");
                result = 2;
            }
        }
        return result;
    }

    /// <summary>
    /// Flushes, writes one report, then prints every input report that arrives within 250 ms (or until one
    /// matches the request, when <paramref name="stopOnMatch"/>). Returns the replies.
    /// </summary>
    private static List<byte[]> Exchange(ControllerInfo info, HidTransport t, byte[] report, bool stopOnMatch)
    {
        var replies = new List<byte[]>();
        t.Flush();
        bool wrote = t.Write(report);
        Console.WriteLine($"  -> {Hex(report)} : {(wrote ? "written" : "WRITE FAILED")}");
        if (!wrote) return replies;

        var buffer = new byte[info.InputReportLength];
        var start = Clock.Now;
        while (true)
        {
            int left = ReplyWindowMs - (int)(Clock.Now - start).TotalMilliseconds;
            if (left <= 0) break;
            var result = t.Read(buffer, left);
            if (result.Kind != ReadResultKind.Data)
            {
                if (result.Kind != ReadResultKind.Timeout) Console.WriteLine($"  <- read {result.Kind}");
                break;
            }
            var reply = buffer[..result.Length];
            replies.Add(reply);
            Console.WriteLine($"  <- +{(Clock.Now - start).TotalMilliseconds:F0} ms {Hex(reply)}");
            if (stopOnMatch && TtProtocol.Matches(report, reply)) break;
        }
        if (replies.Count == 0) Console.WriteLine($"  <- no reply within {ReplyWindowMs} ms");
        return replies;
    }

    /// <summary>Space-separated hex up to the last non-zero byte, then the total length.</summary>
    private static string Hex(byte[] bytes)
    {
        int last = Array.FindLastIndex(bytes, x => x != 0);
        int shown = Math.Max(last + 1, Math.Min(bytes.Length, 4));
        string hex = string.Join(' ', bytes.Take(shown).Select(x => x.ToString("X2", CultureInfo.InvariantCulture)));
        return shown < bytes.Length ? $"{hex} (+{bytes.Length - shown} zero bytes, {bytes.Length} total)" : $"{hex} ({bytes.Length} total)";
    }
}
