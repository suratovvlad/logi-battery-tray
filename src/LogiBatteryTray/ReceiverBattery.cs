using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace LogiBatteryWinUI;

internal sealed class ReceiverBattery : IDisposable
{
    private const byte SoftwareId = 0x0B;
    private const uint OpenExisting = 3;
    private const uint ShareReadWrite = 3;
    private const uint Overlapped = 0x40000000;
    private const uint GenericRead = 0x80000000;
    private const uint GenericWrite = 0x40000000;
    private const int ReportSize = 20;
    private static readonly Regex LogitechUsb = new(@"^\\\\\?\\HID#VID_046D&PID_([0-9A-F]{4})", RegexOptions.IgnoreCase);
    private static readonly Regex CollectionSuffix = new(@"&Col[0-9A-F]{2}(?=#)|&[0-9A-F]{4}(?=#\{)", RegexOptions.IgnoreCase);
    private static readonly HashSet<int> LightspeedIds = new() { 0xc539, 0xc53a, 0xc53d, 0xc53f, 0xc541, 0xc545, 0xc547, 0xc54d };

    [StructLayout(LayoutKind.Sequential)]
    private struct Caps
    {
        internal ushort Usage, UsagePage, InputLength, OutputLength, FeatureLength;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 27)] internal ushort[] Rest;
    }

    [DllImport("hid.dll")]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool HidD_GetPreparsedData(SafeFileHandle device, out IntPtr data);

    [DllImport("hid.dll")]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool HidD_FreePreparsedData(IntPtr data);

    [DllImport("hid.dll")]
    private static extern int HidP_GetCaps(IntPtr data, out Caps caps);

    [DllImport("hid.dll")]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool HidD_GetProductString(SafeFileHandle device, [Out] byte[] buffer, uint size);

    private sealed record Endpoint(string Path, string Group, Connection Connection, string Product,
        byte Report, ushort InputLength, ushort OutputLength);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Get_Device_Interface_List_Size(out uint size, ref Guid guid, string device, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Get_Device_Interface_List(ref Guid guid, string device,
        [Out] char[] buffer, uint size, uint flags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string path, uint access, uint share,
        IntPtr security, uint disposition, uint flags, IntPtr template);

    private readonly ReportChannel longChannel;
    private readonly ReportChannel shortChannel;
    private byte softwareId = SoftwareId;

    private sealed class ReportChannel : IDisposable
    {
        internal readonly FileStream Reader;
        internal readonly FileStream Writer;
        internal readonly byte[] Input;
        internal Task<int> Pending;
        internal readonly Endpoint Endpoint;

        private ReportChannel(Endpoint endpoint, SafeFileHandle reader, SafeFileHandle writer)
        {
            Endpoint = endpoint;
            Reader = new FileStream(reader, FileAccess.Read, 1, true);
            Writer = new FileStream(writer, FileAccess.Write, 1);
            Input = new byte[endpoint.InputLength];
        }

        internal static ReportChannel TryOpen(Endpoint endpoint)
        {
            if (endpoint == null)
                return null;
            SafeFileHandle reader = Open(endpoint.Path, GenericRead, Overlapped);
            SafeFileHandle writer = Open(endpoint.Path, GenericWrite, 0);
            if (!reader.IsInvalid && !writer.IsInvalid)
                return new ReportChannel(endpoint, reader, writer);

            reader.Dispose();
            writer.Dispose();
            return null;
        }

        public void Dispose()
        {
            Reader.Dispose();
            Writer.Dispose();
        }
    }

    private ReceiverBattery(ReportChannel longChannel, ReportChannel shortChannel)
    {
        this.longChannel = longChannel;
        this.shortChannel = shortChannel;
    }

    private static string[] Paths()
    {
        var hid = new Guid("4D1E55B2-F16F-11CF-88CB-001111000030");
        uint size;
        if (CM_Get_Device_Interface_List_Size(out size, ref hid, null, 0) != 0 || size == 0)
            return new string[0];
        var buffer = new char[size];
        if (CM_Get_Device_Interface_List(ref hid, null, buffer, size, 0) != 0)
            return new string[0];
        return new string(buffer).Split(new[] { '\0' }, StringSplitOptions.RemoveEmptyEntries);
    }

    internal static IList<BatteryDevice> Read()
    {
        var readings = new List<BatteryDevice>();
        var interfaces = Paths().Select(DescribeEndpoint).OfType<Endpoint>()
            .GroupBy(endpoint => endpoint.Group, StringComparer.OrdinalIgnoreCase);
        foreach (var group in interfaces)
        {
            try
            {
                var longChannel = ReportChannel.TryOpen(group.FirstOrDefault(e => e.Report == 0x11));
                var shortChannel = ReportChannel.TryOpen(group.FirstOrDefault(e => e.Report == 0x10));
                using var receiver = new ReceiverBattery(longChannel, shortChannel);
                Endpoint endpoint = (longChannel ?? shortChannel)?.Endpoint;
                if (endpoint == null)
                    continue;

                int count = readings.Count;
                for (byte slot = 1; slot <= 6; slot++)
                {
                    var reading = receiver.ReadSlot(endpoint, slot);
                    if (reading != null)
                        readings.Add(reading);
                }
                if (endpoint.Connection == Connection.Lightspeed && readings.Count == count)
                {
                    var reading = receiver.ReadSlot(endpoint, 0xff);
                    if (reading != null)
                        readings.Add(reading);
                }
            }
            catch (IOException error)
            {
                Debug.WriteLine(error.Message);
            }
            catch (UnauthorizedAccessException error)
            {
                Debug.WriteLine(error.Message);
            }
        }
        return readings;
    }

    private static Endpoint DescribeEndpoint(string path)
    {
        Match match = LogitechUsb.Match(path);
        if (!match.Success)
            return null;
        int pid = Convert.ToInt32(match.Groups[1].Value, 16);
        using SafeFileHandle handle = Open(path, 0, 0);
        if (handle.IsInvalid || !HidD_GetPreparsedData(handle, out IntPtr data))
            return null;

        Caps caps;
        try
        {
            if (HidP_GetCaps(data, out caps) != 0x00110000 || caps.UsagePage < 0xff00)
                return null;
        }
        finally
        {
            HidD_FreePreparsedData(data);
        }

        int usage = caps.Usage & 0xff;
        int required = usage == 1 ? 7 : usage == 2 ? ReportSize : 0;
        if (required == 0 || caps.InputLength < required || caps.OutputLength < required)
            return null;

        var nameBuffer = new byte[256];
        string product = HidD_GetProductString(handle, nameBuffer, (uint)nameBuffer.Length)
            ? Encoding.Unicode.GetString(nameBuffer).TrimEnd('\0') : "";
        Connection? connection = pid switch
        {
            0xc52b or 0xc532 => Connection.Unifying,
            0xc548 => Connection.Bolt,
            _ when LightspeedIds.Contains(pid) || product.Contains("LIGHTSPEED", StringComparison.OrdinalIgnoreCase) => Connection.Lightspeed,
            _ when product.Contains("Logi Bolt", StringComparison.OrdinalIgnoreCase) => Connection.Bolt,
            _ => null
        };
        if (!connection.HasValue)
            return null;

        string group = path.Contains("&Col", StringComparison.OrdinalIgnoreCase) ? CollectionSuffix.Replace(path, "") : path;
        return new Endpoint(path, group, connection.Value, product,
            usage == 1 ? (byte)0x10 : (byte)0x11, caps.InputLength, caps.OutputLength);
    }

    private static SafeFileHandle Open(string path, uint access, uint flags)
    {
        if (path == null)
            return new SafeFileHandle(IntPtr.Zero, true);

        SafeFileHandle handle = CreateFile(path, access, ShareReadWrite, IntPtr.Zero,
            OpenExisting, flags, IntPtr.Zero);
        int error = Marshal.GetLastWin32Error();
        if (handle.IsInvalid)
            Debug.WriteLine((access == GenericRead ? "Read" : "Write") + " open error: " + error);
        return handle;
    }

    private BatteryDevice ReadSlot(Endpoint endpoint, byte slot)
    {
        bool bolt = endpoint.Connection == Connection.Bolt;
        byte[] pairing = slot == 0xff ? null : ReceiverInfo((byte)(bolt ? 0x50 + slot : 0x20 + slot - 1));
        if (pairing?.Length < 12)
            pairing = null;
        if (pairing == null && endpoint.Connection != Connection.Lightspeed)
            return null;

        DeviceKind? kind = pairing == null ? null : (pairing[bolt ? 5 : 11] & 0xf) switch
        {
            1 or 3 => DeviceKind.Keyboard, 2 or 8 => DeviceKind.Mouse, _ => null
        };
        string name = "";
        string model = "";
        if (pairing != null)
        {
            int product = bolt ? (pairing[7] << 8) | pairing[6] : (pairing[7] << 8) | pairing[8];
            model = product.ToString("X4");
            byte[] codename = ReceiverInfo((byte)(bolt ? 0x60 + slot : 0x40 + slot - 1), bolt ? (byte)1 : (byte)0);
            if (codename != null && codename.Length >= 7)
            {
                int offset = bolt ? 7 : 6;
                name = Encoding.UTF8.GetString(codename, offset, Math.Min(codename[offset - 1], codename.Length - offset)).TrimEnd('\0');
            }
        }

        if (!kind.HasValue || name.Length == 0)
        {
            byte nameFeature = FindFeature(slot, 0x0005);
            if (!kind.HasValue && nameFeature != 0)
            {
                byte[] liveKind = Query(slot, nameFeature, 2);
                kind = liveKind?[4] switch
                {
                    0 or 2 => DeviceKind.Keyboard, 3 or 5 => DeviceKind.Mouse, _ => null
                };
            }
            if (name.Length == 0 && nameFeature != 0)
                name = ReadName(slot, nameFeature);
        }
        if (name.Length == 0 && slot == 0xff)
            name = endpoint.Product;
        kind ??= BluetoothBattery.GuessKind(name);
        if (!kind.HasValue)
            return null;

        string id = $"{endpoint.Group.ToUpperInvariant()}:{slot:X2}:{model}";
        return new BatteryDevice(id, name.Length == 0 ? $"Logitech {kind} ({model})" : name,
            kind.Value, endpoint.Connection, ReadCharge(slot));
    }

    private byte[] ReceiverInfo(byte register, byte parameter = 0) => Exchange(0xff, 0x83, 0xb5, register, parameter);

    private BatteryReading? ReadCharge(byte slot)
    {
        byte unified = FindFeature(slot, 0x1004);
        byte[] capabilities = unified == 0 ? null : Query(slot, unified, 0);
        byte[] status = capabilities == null ? null : Query(slot, unified, 1);
        if (status != null)
        {
            int? percentage = (capabilities[5] & 2) != 0 && status[4] <= 100 ? status[4] : null;
            ChargeLevel level = status[5] switch
            {
                1 => ChargeLevel.Critical, 2 => ChargeLevel.Low, 4 => ChargeLevel.Good, 8 => ChargeLevel.Full, _ => ChargeLevel.Unknown
            };
            if (percentage.HasValue || level != ChargeLevel.Unknown)
                return new BatteryReading(percentage, level, Charging: status[6] is 1 or 2 or 4);
        }

        byte levelFeature = FindFeature(slot, 0x1000);
        byte[] levelReport = levelFeature == 0 ? null : Query(slot, levelFeature, 0);
        if (levelReport != null && levelReport[4] is > 0 and <= 100)
            return new BatteryReading(levelReport[4], Charging: levelReport[6] is 1 or 2 or 4);

        byte voltageFeature = FindFeature(slot, 0x1001);
        byte[] voltage = voltageFeature == 0 ? null : Query(slot, voltageFeature, 0);
        if (voltage != null)
        {
            int millivolts = (voltage[4] << 8) | voltage[5];
            bool charging = (voltage[6] & 0x80) != 0;
            if ((voltage[6] & 0x20) != 0)
                return new BatteryReading(null, ChargeLevel.Critical, Charging: charging);
            if (millivolts is >= 3000 and <= 4500)
                return new BatteryReading(EstimateLithiumCharge(millivolts), Estimated: true, Charging: charging);
        }

        byte[] legacy = Exchange(slot, 0x81, 0x0d, 0, 0);
        if (legacy != null && legacy[4] <= 100)
            return new BatteryReading(legacy[4], Charging: (legacy[6] & 0xf0) == 0x50);
        legacy = Exchange(slot, 0x81, 0x07, 0, 0);
        ChargeLevel legacyLevel = legacy?[4] switch
        {
            1 => ChargeLevel.Critical, 3 => ChargeLevel.Low, 5 => ChargeLevel.Good, 7 => ChargeLevel.Full, _ => ChargeLevel.Unknown
        };
        return legacyLevel == ChargeLevel.Unknown ? null : new BatteryReading(null, legacyLevel, Charging: (legacy[5] & 0x21) == 0x21);
    }

    // Generic tool-battery voltage curve. Model-specific fuel gauges take precedence.
    private static int EstimateLithiumCharge(int millivolts)
    {
        ReadOnlySpan<int> volts = [3399, 3650, 3738, 3824, 3913, 4030];
        ReadOnlySpan<int> levels = [0, 7, 25, 50, 75, 100];
        for (int i = 1; i < volts.Length; i++)
            if (millivolts <= volts[i])
                return Math.Max(0, levels[i - 1] + (millivolts - volts[i - 1]) *
                    (levels[i] - levels[i - 1]) / (volts[i] - volts[i - 1]));
        return 100;
    }

    private string ReadName(byte slot, byte feature)
    {
        byte[] size = feature == 0 ? null : Query(slot, feature, 0);
        if (size == null || size[4] == 0 || size[4] > 64)
            return "";

        var name = new List<byte>(size[4]);
        while (name.Count < size[4])
        {
            byte[] part = Query(slot, feature, 1, (byte)name.Count);
            if (part == null)
                break;
            int count = Math.Min(part.Length - 4, size[4] - name.Count);
            name.AddRange(part.AsSpan(4, count).ToArray());
        }
        return Encoding.UTF8.GetString(name.ToArray()).TrimEnd('\0');
    }

    private byte FindFeature(byte slot, ushort feature)
    {
        byte[] response = Query(slot, 0, 0, (byte)(feature >> 8), (byte)feature);
        return response == null ? (byte)0 : response[4];
    }

    private byte[] Query(byte slot, byte feature, byte function, byte first = 0, byte second = 0)
    {
        byte address = NextAddress(function);
        byte[] response = Exchange(slot, feature, address, first, second);
        if (response == null && shortChannel != null && longChannel != null)
            response = Exchange(slot, feature, NextAddress(function), first, second, true);
        return response;
    }

    private byte NextAddress(byte function)
    {
        byte address = (byte)((function << 4) | softwareId);
        softwareId = softwareId == 0x0F ? (byte)0x08 : (byte)(softwareId + 1);
        return address;
    }

    private byte[] Exchange(byte slot, byte feature, byte address, byte first, byte second, bool forceLong = false)
    {
        ReportChannel sender = forceLong ? longChannel : shortChannel ?? longChannel;
        var output = new byte[sender.Endpoint.OutputLength];
        output[0] = sender.Endpoint.Report;
        output[1] = slot;
        output[2] = feature;
        output[3] = address;
        output[4] = first;
        output[5] = second;
        sender.Writer.Write(output, 0, output.Length);
        sender.Writer.Flush();

        var elapsed = Stopwatch.StartNew();
        ReportChannel[] channels = longChannel != null && shortChannel != null
            ? new[] { longChannel, shortChannel } : new[] { sender };
        while (elapsed.ElapsedMilliseconds < 350)
        {
            foreach (ReportChannel channel in channels)
            {
                if (channel.Pending == null)
                    channel.Pending = channel.Reader.ReadAsync(channel.Input, 0, channel.Input.Length);
            }
            int remaining = Math.Max(0, 350 - (int)elapsed.ElapsedMilliseconds);
            var candidates = new Task[channels.Length + 1];
            for (int index = 0; index < channels.Length; index++)
                candidates[index] = channels[index].Pending;
            candidates[channels.Length] = Task.Delay(remaining);
            int completed = Array.IndexOf(candidates, Task.WhenAny(candidates).GetAwaiter().GetResult());
            if (completed == channels.Length)
                break;

            ReportChannel source = channels[completed];
            int count = source.Pending.GetAwaiter().GetResult();
            source.Pending = null;
            byte[] input = source.Input;
            if (count < 7 || (input[0] != 0x10 && input[0] != 0x11) || input[1] != slot)
                continue;
            if (input[2] == feature && input[3] == address)
            {
                if (slot == 0xFF && feature == 0x83 && input[4] != first)
                    continue;

                int reportLength = input[0] == 0x10 ? 7 : ReportSize;
                return input[..Math.Min(count, reportLength)];
            }
            if ((input[2] == 0xFF || input[2] == 0x8F) && input[3] == feature && input[4] == address)
            {
                return null;
            }
        }
        return null;
    }

    public void Dispose()
    {
        longChannel?.Dispose();
        shortChannel?.Dispose();
    }
}
