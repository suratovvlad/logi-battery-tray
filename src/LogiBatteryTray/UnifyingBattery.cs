using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

internal sealed class UnifyingBattery : IDisposable
{
    private const byte SoftwareId = 0x0B;
    private const uint OpenExisting = 3;
    private const uint ShareReadWrite = 3;
    private const uint Overlapped = 0x40000000;
    private const uint GenericRead = 0x80000000;
    private const uint GenericWrite = 0x40000000;
    private const int ReportSize = 20;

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

        internal ReportChannel(SafeFileHandle reader, SafeFileHandle writer, int length)
        {
            Reader = new FileStream(reader, FileAccess.Read, 1, true);
            Writer = new FileStream(writer, FileAccess.Write, 1);
            Input = new byte[length];
        }

        public void Dispose()
        {
            Reader.Dispose();
            Writer.Dispose();
        }
    }

    private UnifyingBattery(ReportChannel longChannel, ReportChannel shortChannel)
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

    internal static int?[] Read()
    {
        var levels = new int?[2];
        string[] paths = Paths();
        foreach (string path in paths)
        {
            if (path.IndexOf("HID#VID_046D&PID_C52B&MI_02&Col02#", StringComparison.OrdinalIgnoreCase) < 0)
                continue;

            try
            {
                string shortPath = Array.Find(paths, candidate => string.Equals(candidate,
                    ReplaceCollection(path), StringComparison.OrdinalIgnoreCase));
                using (SafeFileHandle readHandle = Open(path, GenericRead, Overlapped))
                using (SafeFileHandle writeHandle = Open(path, GenericWrite, 0))
                using (SafeFileHandle shortRead = Open(shortPath, GenericRead, Overlapped))
                using (SafeFileHandle shortWrite = Open(shortPath, GenericWrite, 0))
                {
                    if (readHandle.IsInvalid || writeHandle.IsInvalid)
                        continue;

                    using (var receiver = new UnifyingBattery(
                        new ReportChannel(readHandle, writeHandle, ReportSize),
                        shortRead.IsInvalid || shortWrite.IsInvalid ? null :
                            new ReportChannel(shortRead, shortWrite, 7)))
                    {
                        for (byte slot = 1; slot <= 6; slot++)
                            receiver.ReadSlot(slot, levels);
                    }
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
        return levels;
    }

    private static string ReplaceCollection(string path)
    {
        int collection = path.IndexOf("Col02#", StringComparison.OrdinalIgnoreCase);
        int suffix = path.IndexOf("&0001#", collection, StringComparison.OrdinalIgnoreCase);
        if (suffix < 0)
            return null;

        return path.Remove(suffix, 5).Insert(suffix, "&0000")
            .Remove(collection, 5).Insert(collection, "Col01");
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

    private void ReadSlot(byte slot, int?[] levels)
    {
        // Pairing information is stored in the receiver and can be read while a device sleeps.
        byte[] pairing = Exchange(0xFF, 0x83, 0xB5, (byte)(0x20 + slot - 1), 0);
        int index = -1;
        if (pairing != null && pairing[4] == 0x20 + slot - 1)
        {
            int product = (pairing[7] << 8) | pairing[8];
            if (product == 0x405E)
                index = 0;
            if (product == 0x4062)
                index = 1;
        }
        if (index < 0)
        {
            string model = ReadName(slot);
            if (model.IndexOf("M720", StringComparison.OrdinalIgnoreCase) >= 0)
                index = 0;
            if (model.IndexOf("K850", StringComparison.OrdinalIgnoreCase) >= 0)
                index = 1;
        }
        if (index < 0)
            return;

        byte legacy = FindFeature(slot, 0x1000);
        byte[] reading = legacy == 0 ? null : Query(slot, legacy, 0);
        if (reading != null && reading[4] > 0 && reading[4] <= 100)
        {
            levels[index] = reading[4];
            return;
        }

        byte unified = FindFeature(slot, 0x1004);
        byte[] capabilities = unified == 0 ? null : Query(slot, unified, 0);
        byte[] status = capabilities == null ? null : Query(slot, unified, 1);
        if (status != null && (capabilities[5] & 2) != 0 && status[4] <= 100)
            levels[index] = status[4];
    }

    private string ReadName(byte slot)
    {
        byte feature = FindFeature(slot, 0x0005);
        byte[] size = feature == 0 ? null : Query(slot, feature, 0);
        if (size == null || size[4] == 0 || size[4] > 64)
            return "";

        var name = new StringBuilder();
        for (byte offset = 0; offset < size[4]; offset += 16)
        {
            byte[] part = Query(slot, feature, 1, offset);
            if (part == null)
                break;
            name.Append(Encoding.UTF8.GetString(part, 4, Math.Min(16, size[4] - offset)));
        }
        return name.ToString();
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
        if (response == null && shortChannel != null)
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
        var output = new byte[sender.Input.Length];
        output[0] = sender == longChannel ? (byte)0x11 : (byte)0x10;
        output[1] = slot;
        output[2] = feature;
        output[3] = address;
        output[4] = first;
        output[5] = second;
        sender.Writer.Write(output, 0, output.Length);
        sender.Writer.Flush();

        var elapsed = Stopwatch.StartNew();
        ReportChannel[] channels = shortChannel == null ? new[] { longChannel } : new[] { longChannel, shortChannel };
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

                var response = new byte[ReportSize];
                Array.Copy(input, response, count);
                return response;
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
        longChannel.Dispose();
        if (shortChannel != null)
            shortChannel.Dispose();
    }
}
