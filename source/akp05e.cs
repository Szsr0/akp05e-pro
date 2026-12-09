using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

internal static partial class Program
{
    private const uint ReadAccess = 0x80000000;
    private const uint WriteAccess = 0x40000000;
    private const int PayloadSize = 1024;
    private const int RetryMs = 1500;
    private const int KeepAliveMs = 10000;
    private static readonly ManualResetEvent Stop = new ManualResetEvent(false);
    private static readonly Dictionary<string, ushort> NamedKeys = new Dictionary<string, ushort>(StringComparer.OrdinalIgnoreCase)
    {
        {"CTRL", 0xA2}, {"ALT", 0xA4}, {"SHIFT", 0xA0}, {"WIN", 0x5B},
        {"ENTER", 0x0D}, {"SPACE", 0x20}, {"TAB", 9}, {"ESC", 0x1B}, {"BACKSPACE", 8},
        {"PAGEUP", 0x21}, {"PAGEDOWN", 0x22}, {"END", 0x23}, {"HOME", 0x24},
        {"LEFT", 0x25}, {"UP", 0x26}, {"RIGHT", 0x27}, {"DOWN", 0x28},
        {"INSERT", 0x2D}, {"DELETE", 0x2E},
        {"MUTE", 0xAD}, {"VOLUME_DOWN", 0xAE}, {"VOLUME_UP", 0xAF},
        {"NEXT_TRACK", 0xB0}, {"PREV_TRACK", 0xB1}, {"PLAY_PAUSE", 0xB3}
    };

    private static int Main(string[] args)
    {
        Console.CancelKeyPress += delegate(object sender, ConsoleCancelEventArgs e) {
            e.Cancel = true;
            Stop.Set();
        };
        try
        {
            switch (args.Length == 0 ? "" : args[0])
            {
                case "info":
                    if (args.Length == 1) return Enumerate(true) != null ? 0 : 2;
                    break;
                case "version":
                    if (args.Length == 1) return Listen(4, true, false, false);
                    break;
                case "listen":
                case "probe":
                    bool active = args[0] == "probe";
                    bool wake = active && args.Length == 3 && args[2] == "wake";
                    int seconds = 30;
                    if ((args.Length == 1 || ((args.Length == 2 || wake) && int.TryParse(args[1], out seconds)))
                        && seconds >= 1 && seconds <= 3600)
                        return Listen(seconds, false, active, wake);
                    break;
                case "check":
                case "run":
                    bool wakeOnConnect = args[0] == "run" && args.Length == 3 && args[2] == "wake";
                    if (args.Length == 2 || wakeOnConnect)
                    {
                        Dictionary<int, ushort[]> bindings = ReadBindings(args[1]);
                        Console.WriteLine("Shortcuts loaded: {0}", bindings.Count);
                        if (args[0] == "run")
                        {
                            Console.WriteLine("Waiting for AKP05E Pro. Ctrl+C stops.");
                            Run(() => bindings, wakeOnConnect, Stop, (connected, error) => {
                                if (connected) Console.WriteLine("Connected.");
                                else if (error != null) Console.Error.WriteLine(error + " Retrying.");
                            });
                        }
                        return 0;
                    }
                    break;
                case "image":
                    int slot;
                    if (args.Length == 3 && int.TryParse(args[1], out slot) && slot >= 1 && slot <= 15 && slot != 5)
                        return SendImage(slot, args[2]);
                    break;
            }
            Console.WriteLine("akp05e.exe info | version | listen [seconds]");
            Console.WriteLine("akp05e.exe probe [seconds] [wake]");
            Console.WriteLine("akp05e.exe check bindings.txt");
            Console.WriteLine("akp05e.exe run bindings.txt [wake]");
            Console.WriteLine("akp05e.exe image <wire slot> <rotated JPEG>");
            return args.Length == 0 ? 0 : 1;
        }
        catch (Exception e)
        {
            if (!(e is IOException || e is FormatException || e is UnauthorizedAccessException
                || e is ArgumentException || e is NotSupportedException)) throw;
            Console.Error.WriteLine(e.Message);
            return 2;
        }
    }

    private sealed class Dock
    {
        internal string Path;
        internal int InputSize;
        internal int OutputSize;
    }

    private static Dock Enumerate(bool verbose)
    {
        Guid hid;
        HidD_GetHidGuid(out hid);
        IntPtr devices = SetupDiGetClassDevs(ref hid, IntPtr.Zero, IntPtr.Zero, 0x12);
        if (devices == new IntPtr(-1)) throw new IOException("HID enumeration failed: " + Marshal.GetLastWin32Error());
        Dock selected = null;
        try
        {
            for (uint index = 0; ; index++)
            {
                var entry = new DeviceInterface { Size = Marshal.SizeOf(typeof(DeviceInterface)) };
                if (!SetupDiEnumDeviceInterfaces(devices, IntPtr.Zero, ref hid, index, ref entry)) break;
                uint required;
                SetupDiGetDeviceInterfaceDetail(devices, ref entry, IntPtr.Zero, 0, out required, IntPtr.Zero);
                if (required < 8 || required > 65536) continue;
                IntPtr detail = Marshal.AllocHGlobal((int)required);
                string path;
                try
                {
                    Marshal.WriteInt32(detail, IntPtr.Size == 8 ? 8 : 6);
                    if (!SetupDiGetDeviceInterfaceDetail(devices, ref entry, detail, required, out required, IntPtr.Zero)) continue;
                    path = Marshal.PtrToStringUni(IntPtr.Add(detail, 4));
                }
                finally { Marshal.FreeHGlobal(detail); }
                if (path.IndexOf("vid_0300&pid_3013", StringComparison.OrdinalIgnoreCase) < 0) continue;
                HidCaps caps;
                using (SafeFileHandle handle = OpenHandle(path, 0))
                {
                    if (handle.IsInvalid)
                    {
                        if (verbose) Console.Error.WriteLine("HID metadata open failed: {0}", Marshal.GetLastWin32Error());
                        continue;
                    }
                    IntPtr parsed;
                    if (!HidD_GetPreparsedData(handle, out parsed)) continue;
                    try { if (HidP_GetCaps(parsed, out caps) != 0x00110000) continue; }
                    finally { HidD_FreePreparsedData(parsed); }
                }
                if (verbose)
                    Console.WriteLine("0300:3013 usage={0:X4}:{1:X4} input={2} output={3} feature={4}",
                                      caps.UsagePage, caps.Usage, caps.InputSize, caps.OutputSize, caps.FeatureSize);
                if (selected == null && caps.UsagePage == 0xFFA0 && caps.Usage == 1
                    && caps.InputSize >= 12 && caps.OutputSize == PayloadSize + 1)
                    selected = new Dock { Path = path, InputSize = caps.InputSize, OutputSize = caps.OutputSize };
            }
        }
        finally { SetupDiDestroyDeviceInfoList(devices); }
        return selected;
    }

    private static SafeFileHandle OpenHandle(string path, uint access)
    {
        return CreateFile(path, access, 3, IntPtr.Zero, 3, access == 0 ? 0u : 0x40000000u, IntPtr.Zero);
    }

    private static SafeFileHandle Connect(Dock dock, bool write)
    {
        SafeFileHandle handle = OpenHandle(dock.Path, ReadAccess | (write ? WriteAccess : 0));
        if (handle.IsInvalid)
        {
            int error = Marshal.GetLastWin32Error();
            handle.Dispose();
            throw new IOException("Vendor HID open failed: " + error);
        }
        return handle;
    }

    private static Dock RequireDock()
    {
        Dock dock = Enumerate(true);
        if (dock == null) throw new IOException("AKP05E Pro vendor HID not available.");
        return dock;
    }

    private static int Transfer(SafeFileHandle device, byte[] report, bool write, int timeout, WaitHandle cancellation = null, WaitHandle refresh = null)
    {
        WaitHandle stop = cancellation ?? Stop;
        if (stop.WaitOne(0)) return 0;
        using (var completed = new ManualResetEvent(false))
        {
            var state = new IoState { Event = completed.SafeWaitHandle.DangerousGetHandle() };
            IntPtr operation = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(IoState)));
            try
            {
                Marshal.StructureToPtr(state, operation, false);
                GCHandle pinned = GCHandle.Alloc(report, GCHandleType.Pinned);
                try
                {
                    uint count;
                    IntPtr buffer = pinned.AddrOfPinnedObject();
                    bool done = write ? WriteFile(device, buffer, (uint)report.Length, out count, operation)
                                      : ReadFile(device, buffer, (uint)report.Length, out count, operation);
                    if (done) return Transferred(count, write);
                    int error = Marshal.GetLastWin32Error();
                    if (error != 997) throw IoError(write, error);
                    var pending = refresh == null ? new[] { stop, completed } : new[] { stop, completed, refresh };
                    if (WaitHandle.WaitAny(pending, timeout) != 1)
                    {
                        CancelIoEx(device, operation);
                        bool finished = GetOverlappedResult(device, operation, out count, true);
                        int completionError = Marshal.GetLastWin32Error();
                        if (finished && !stop.WaitOne(0)) return Transferred(count, write);
                        if (!finished && completionError != 995) throw IoError(write, completionError);
                        return 0;
                    }
                    if (!GetOverlappedResult(device, operation, out count, false))
                        throw IoError(write, Marshal.GetLastWin32Error());
                    return Transferred(count, write);
                }
                finally { pinned.Free(); }
            }
            finally { Marshal.FreeHGlobal(operation); }
        }
    }

    private static IOException IoError(bool write, int error)
    {
        return new IOException(string.Format("HID {0} failed: {1}", write ? "write" : "read", error));
    }

    private static int Transferred(uint count, bool write)
    {
        if (!write && count == 0) throw new IOException("HID returned an empty read.");
        return (int)count;
    }

    private static void Write(SafeFileHandle device, byte[] report, WaitHandle stop = null)
    {
        if (Transfer(device, report, true, RetryMs, stop) != report.Length)
            throw new IOException("HID output was interrupted or incomplete.");
    }

    private static byte[] Command(Dock dock, string opcode)
    {
        byte[] report = new byte[dock.OutputSize];
        Encoding.ASCII.GetBytes("CRT", 0, 3, report, 1);
        Encoding.ASCII.GetBytes(opcode, 0, opcode.Length, report, 6);
        return report;
    }

    private static void Wake(Dock dock, SafeFileHandle device, WaitHandle stop = null)
    {
        Write(device, Command(dock, "DIS"), stop);
        byte[] brightness = Command(dock, "LIG");
        brightness[11] = 70;
        Write(device, brightness, stop);
        Console.WriteLine("Sent CRT DIS + CRT LIG (70%).");
    }

    private static void KeepAlive(Dock dock, SafeFileHandle device, Stopwatch clock, ref long nextPing, WaitHandle stop = null)
    {
        if (clock.ElapsedMilliseconds < nextPing) return;
        Write(device, Command(dock, "CONNECT"), stop);
        nextPing = clock.ElapsedMilliseconds + KeepAliveMs;
    }

    private static ushort[] MatchShortcut(byte[] report, int count, Dictionary<int, ushort[]> bindings)
    {
        int id = BindingReportId(report, count);
        ushort[] keys;
        return id != 0 && bindings.TryGetValue(id, out keys) ? keys : null;
    }

    private static int BindingReportId(byte[] report, int count)
    {
        if (count < 12 || report[0] != 0 || report[1] != 'A' || report[2] != 'C'
            || report[3] != 'K' || report[4] != 0 || report[5] != 0
            || report[6] != 'O' || report[7] != 'K' || report[8] != 0
            || report[9] != 0 || report[10] == 0) return 0;
        return report[10] * 256 + report[11];
    }

    private static int Listen(int seconds, bool version, bool active, bool wake)
    {
        Dock dock = RequireDock();
        int received = 0;
        bool foundVersion = false;
        using (SafeFileHandle device = Connect(dock, version || active))
        {
            if (wake) Wake(dock, device);
            if (version)
            {
                Write(device, Command(dock, "VER"));
                Console.WriteLine("Sent CRT VER. Waiting for reply.");
            }
            else
            {
                Console.WriteLine(active ? "Sending CRT CONNECT at startup and every 10 s." : "Listening without sending commands.");
                Console.WriteLine("Operate the buttons, dials and touch strip now.");
            }
            byte[] report = new byte[dock.InputSize];
            var clock = Stopwatch.StartNew();
            long deadline = seconds * 1000L;
            long nextPing = 0;
            while (!Stop.WaitOne(0) && clock.ElapsedMilliseconds < deadline)
            {
                if (active) KeepAlive(dock, device, clock, ref nextPing);
                long nextEvent = active ? Math.Min(deadline, nextPing) : deadline;
                int remaining = (int)Math.Max(0, nextEvent - clock.ElapsedMilliseconds);
                if (remaining == 0) continue;
                int count = Transfer(device, report, false, remaining);
                if (count == 0) continue;
                received++;
                int shown = Math.Min(count - 1, 36);
                var ascii = new StringBuilder(shown);
                for (int i = 1; i <= shown; i++) ascii.Append(report[i] >= 32 && report[i] < 127 ? (char)report[i] : '.');
                string input = count >= 12 ? string.Format(" code={0:X2} state={1:X2}", report[10], report[11]) : "";
                Console.WriteLine("{0} ms in {1} B id={2:X2}{3} hex={4} ascii={5}", clock.ElapsedMilliseconds,
                                  count - 1, report[0], input, BitConverter.ToString(report, 1, shown), ascii);
                if (version && count > 4 && report[1] == 'V' && report[3] == '.')
                {
                    foundVersion = true;
                    break;
                }
            }
        }
        Console.WriteLine("Reports: {0}", received);
        return version && !foundVersion ? 3 : 0;
    }

    private static int SendImage(int slot, string path)
    {
        byte[] jpeg;
        using (var file = File.OpenRead(path))
        {
            if (file.Length < 4 || file.Length > 65535) throw new IOException("Expected a JPEG of 4 to 65535 bytes.");
            jpeg = new BinaryReader(file).ReadBytes((int)file.Length);
        }
        if (jpeg.Length < 4 || jpeg[0] != 0xFF || jpeg[1] != 0xD8
            || jpeg[jpeg.Length - 2] != 0xFF || jpeg[jpeg.Length - 1] != 0xD9)
            throw new IOException("Invalid JPEG markers.");
        Dock dock = RequireDock();
        using (SafeFileHandle device = Connect(dock, true))
            WriteImage(dock, device, slot, jpeg, null);
        Console.WriteLine("HID output sent to slot {0}.", slot);
        return 0;
    }

    private static void WriteImage(Dock dock, SafeFileHandle device, int slot, byte[] jpeg, WaitHandle stop)
    {
        byte[] header = Command(dock, "BAT");
        header[11] = (byte)(jpeg.Length >> 8);
        header[12] = (byte)jpeg.Length;
        header[13] = (byte)slot;
        Write(device, header, stop);
        for (int offset = 0; offset < jpeg.Length; offset += PayloadSize)
        {
            byte[] chunk = new byte[dock.OutputSize];
            Buffer.BlockCopy(jpeg, offset, chunk, 1, Math.Min(PayloadSize, jpeg.Length - offset));
            Write(device, chunk, stop);
        }
        Write(device, Command(dock, "STP"), stop);
    }

    internal static ushort KeyCode(string key)
    {
        ushort named;
        if (NamedKeys.TryGetValue(key, out named)) return named;
        key = key.ToUpperInvariant();
        ushort vk;
        if (key.Length == 5 && key.StartsWith("VK_", StringComparison.Ordinal)
            && ushort.TryParse(key.Substring(3), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out vk)
            && vk > 0 && vk < 255) return vk;
        if (key.Length == 1 && ((key[0] >= 'A' && key[0] <= 'Z') || (key[0] >= '0' && key[0] <= '9')))
            return key[0];
        int function;
        if (key.Length > 1 && key[0] == 'F' && int.TryParse(key.Substring(1), NumberStyles.None, CultureInfo.InvariantCulture, out function)
            && function >= 1 && function <= 24) return (ushort)(0x6F + function);
        return 0;
    }

    private static Dictionary<int, ushort[]> ReadBindings(string path)
    {
        var tokens = ReadBindingTokens(path);
        if (tokens.Count == 0) throw new FormatException("No shortcuts configured.");
        return CompileBindings(tokens);
    }

    internal static Dictionary<int, string[]> ReadBindingTokens(string path)
    {
        var bindings = new Dictionary<int, string[]>();
        int number = 0;
        foreach (string raw in File.ReadLines(path))
        {
            number++;
            int comment = raw.IndexOf('#');
            string line = comment < 0 ? raw : raw.Substring(0, comment);
            string[] fields = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length == 0) continue;
            byte code, state;
            if (fields.Length < 3 || fields.Length > 7 || fields[0].Length != 2 || fields[1].Length != 2
                || !byte.TryParse(fields[0], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out code)
                || !byte.TryParse(fields[1], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out state)
                || code == 0 || bindings.ContainsKey(code * 256 + state))
                throw new FormatException("Invalid or duplicate binding at line " + number);
            var keys = new string[fields.Length - 2];
            for (int i = 0; i < keys.Length; i++)
            {
                keys[i] = fields[i + 2].ToUpperInvariant();
                if (KeyCode(keys[i]) == 0) throw new FormatException("Unknown key at line " + number + ": " + keys[i]);
            }
            bindings.Add(code * 256 + state, keys);
        }
        return bindings;
    }

    internal static Dictionary<int, ushort[]> CompileBindings(Dictionary<int, string[]> tokens)
    {
        var bindings = new Dictionary<int, ushort[]>(tokens.Count);
        foreach (KeyValuePair<int, string[]> entry in tokens)
            bindings.Add(entry.Key, Array.ConvertAll(entry.Value, KeyCode));
        return bindings;
    }

    internal static void Run(Func<Dictionary<int, ushort[]>> bindings, bool wakeOnConnect, WaitHandle stop, Action<bool, string> status)
    {
        while (!stop.WaitOne(0))
        {
            try
            {
                Dock dock = Enumerate(false);
                if (dock != null)
                {
                    using (SafeFileHandle device = Connect(dock, true))
                    {
                        if (wakeOnConnect) Wake(dock, device, stop);
                        byte[] report = new byte[dock.InputSize];
                        var clock = Stopwatch.StartNew();
                        long nextPing = 0;
                        KeepAlive(dock, device, clock, ref nextPing, stop);
                        status(true, null);
                        while (!stop.WaitOne(0))
                        {
                            KeepAlive(dock, device, clock, ref nextPing, stop);
                            int count = Transfer(device, report, false, (int)Math.Max(0, nextPing - clock.ElapsedMilliseconds), stop);
                            if (count < 12) continue;
                            ushort[] keys = MatchShortcut(report, count, bindings());
                            if (keys != null && !stop.WaitOne(0)) Press(keys);
                        }
                    }
                }
            }
            catch (IOException e)
            {
                if (!stop.WaitOne(0)) status(false, e.Message);
            }
            stop.WaitOne(RetryMs);
        }
    }

    internal static void Press(ushort[] keys)
    {
        var input = new Input[keys.Length * 2];
        for (int i = 0; i < keys.Length; i++)
        {
            ushort key = keys[i];
            uint flags = key == 0x5B || (key >= 0x21 && key <= 0x28) || key == 0x2D || key == 0x2E
                      || (key >= 0xAD && key <= 0xB3) || (MapVirtualKey(key, 4) & 0xFF00) == 0xE000 ? 1u : 0u;
            input[i] = new Input { Type = 1, Key = key, Flags = flags };
            input[input.Length - 1 - i] = new Input { Type = 1, Key = key, Flags = flags | 2 };
        }
        int size = Marshal.SizeOf(typeof(Input));
        uint sent = SendInput((uint)input.Length, input, size);
        if (sent == input.Length) return;
        int remaining = Math.Min((int)sent, input.Length - (int)sent);
        if (remaining > 0)
        {
            var release = new Input[remaining];
            Array.Copy(input, input.Length - remaining, release, 0, remaining);
            SendInput((uint)remaining, release, size);
        }
        Console.Error.WriteLine("Windows sent {0}/{1} keystroke events.", sent, input.Length);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DeviceInterface { internal int Size; internal Guid Class; internal uint Flags; internal IntPtr Reserved; }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoState
    {
        internal IntPtr Internal;
        internal IntPtr InternalHigh;
        internal uint Offset;
        internal uint OffsetHigh;
        internal IntPtr Event;
    }

    [StructLayout(LayoutKind.Explicit, Size = 64)]
    private struct HidCaps
    {
        [FieldOffset(0)] internal ushort Usage;
        [FieldOffset(2)] internal ushort UsagePage;
        [FieldOffset(4)] internal ushort InputSize;
        [FieldOffset(6)] internal ushort OutputSize;
        [FieldOffset(8)] internal ushort FeatureSize;
    }

    // Windows x64 INPUT with KEYBDINPUT at byte 8 and the union sized for MOUSEINPUT.
    [StructLayout(LayoutKind.Explicit, Size = 40)]
    private struct Input
    {
        [FieldOffset(0)] internal uint Type;
        [FieldOffset(8)] internal ushort Key;
        [FieldOffset(12)] internal uint Flags;
    }

    [DllImport("hid.dll")] private static extern void HidD_GetHidGuid(out Guid guid);
    [DllImport("hid.dll")] [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool HidD_GetPreparsedData(SafeFileHandle device, out IntPtr parsed);
    [DllImport("hid.dll")] [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool HidD_FreePreparsedData(IntPtr parsed);
    [DllImport("hid.dll")] private static extern int HidP_GetCaps(IntPtr parsed, out HidCaps caps);
    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr SetupDiGetClassDevs(ref Guid guid, IntPtr enumerator, IntPtr window, uint flags);
    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiEnumDeviceInterfaces(IntPtr devices, IntPtr device, ref Guid guid, uint index, ref DeviceInterface entry);
    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr devices, ref DeviceInterface entry, IntPtr detail, uint size, out uint required, IntPtr device);
    [DllImport("setupapi.dll")] private static extern bool SetupDiDestroyDeviceInfoList(IntPtr devices);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CancelIoEx(SafeFileHandle file, IntPtr overlapped);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ReadFile(SafeFileHandle file, IntPtr buffer, uint requested, out uint actual, IntPtr overlapped);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool WriteFile(SafeFileHandle file, IntPtr buffer, uint requested, out uint actual, IntPtr overlapped);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetOverlappedResult(SafeFileHandle file, IntPtr overlapped, out uint actual, bool wait);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, Input[] inputs, int size);
    [DllImport("user32.dll")] private static extern uint MapVirtualKey(uint code, uint conversion);
}
