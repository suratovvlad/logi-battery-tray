using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Storage.Streams;

namespace LogiBatteryWinUI;

internal static class BluetoothBattery
{
    private static readonly Guid Device = new("A45C254E-DF1C-4EFD-8020-67D146A850E0");
    private static readonly Guid ConnectionProperties = new("83DA6326-97A6-4088-9453-A1923F573B29");
    private static readonly Guid Bluetooth = new("2BD67D8B-8BEB-48D5-87E0-6CDA3428040A");
    private static readonly Guid Battery = new("104EA319-6EE2-4701-BD47-8DDBF425BBE5");
    private static readonly Guid Container = new("8C7ED206-3F8A-4827-B3AB-AE9E1FAEFC6C");
    private static readonly Regex Vendor = new(@"VID(?:_|&(?:00|02|01)?)046D(?=[^0-9A-F]|$)", RegexOptions.IgnoreCase);
    private static readonly Regex Root = new(@"^BTH(?:LE|ENUM)\\Dev_([0-9A-F]{12})\\", RegexOptions.IgnoreCase);
    private static readonly Regex Keyboards = new(@"\b(keyboard|keys|k\d{3}|g\d{3}\s+(?:tkl|keyboard)|pop keys|wave keys)\b", RegexOptions.IgnoreCase);
    private static readonly Regex Mice = new(@"\b(mouse|trackball|m\d{3}|mx (master|anywhere|vertical|ergo)|lift|superlight)\b", RegexOptions.IgnoreCase);

    [StructLayout(LayoutKind.Sequential)]
    private struct Key
    {
        internal Guid Format;
        internal uint Id;
    }

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Get_Device_ID_List_Size(out uint size, string filter, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Get_Device_ID_List(string filter, [Out] char[] buffer, uint size, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Locate_DevNode(out uint node, string id, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Get_DevNode_Property(uint node, ref Key key, out uint type,
        [Out] byte[] buffer, ref uint size, uint flags);

    internal static async Task<IList<BatteryDevice>> ReadAsync()
    {
        var bluetoothNodes = Nodes("BTHLE").Concat(Nodes("BTHENUM")).ToArray();
        var related = Nodes("BTHLEDevice").Concat(bluetoothNodes).Concat(Nodes("HID").Where(n => Vendor.IsMatch(n.Id)))
            .Select(n => (n.Id, n.Node, ContainerId: Group(n.Node)))
            .Where(n => n.ContainerId != Guid.Empty).ToLookup(n => n.ContainerId);

        var readings = new List<BatteryDevice>();
        foreach (var (id, node) in bluetoothNodes)
        {
            Match match = Root.Match(id);
            if (!match.Success || ReadByte(node, ConnectionProperties, 15) is not > 0)
                continue;

            var peers = related[Group(node)].ToArray();
            if (!peers.Any(n => Vendor.IsMatch(n.Id)) &&
                !IsLogitech(ReadString(node, Bluetooth, 4)) &&
                !peers.Any(n => IsLogitech(ReadString(n.Node, Bluetooth, 4))))
                continue;

            string name = ReadString(node, Device, 14) ?? ReadString(node, Device, 2);
            var classes = peers.Where(n => n.Id.StartsWith("HID\\", StringComparison.OrdinalIgnoreCase))
                .Select(n => ReadString(n.Node, Device, 9)).ToArray();
            bool keyboard = classes.Contains("Keyboard", StringComparer.OrdinalIgnoreCase);
            bool mouse = classes.Contains("Mouse", StringComparer.OrdinalIgnoreCase);
            DeviceKind? kind = keyboard && !mouse ? DeviceKind.Keyboard : mouse && !keyboard ? DeviceKind.Mouse : GuessKind(name);
            byte? charge = ReadByte(node, Battery, 2);
            if (charge is not <= 100)
                charge = peers.Select(n => ReadByte(n.Node, Battery, 2)).FirstOrDefault(value => value is <= 100);
            if ((!kind.HasValue || charge is not <= 100) && id.StartsWith("BTHLE\\", StringComparison.OrdinalIgnoreCase))
            {
                var details = await ReadLowEnergyAsync(Convert.ToUInt64(match.Groups[1].Value, 16), charge is not <= 100);
                kind ??= details.Kind;
                charge ??= details.Charge;
            }
            if (!kind.HasValue)
                continue;

            readings.Add(new BatteryDevice("bt:" + match.Groups[1].Value.ToUpperInvariant(),
                name ?? "Logitech " + kind, kind.Value, Connection.Bluetooth,
                charge is <= 100 ? new BatteryReading(charge.Value) : null));
        }
        return readings;
    }

    private static async Task<(DeviceKind? Kind, byte? Charge)> ReadLowEnergyAsync(ulong address, bool readCharge)
    {
        DeviceKind? kind = null;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        try
        {
            using var peripheral = await BluetoothLEDevice.FromBluetoothAddressAsync(address).AsTask(timeout.Token);
            if (peripheral == null || peripheral.ConnectionStatus != BluetoothConnectionStatus.Connected)
                return default;

            var appearance = peripheral.Appearance;
            if (appearance?.Category == BluetoothLEAppearanceCategories.HumanInterfaceDevice)
            {
                if (appearance.SubCategory == BluetoothLEAppearanceSubcategories.Keyboard)
                    kind = DeviceKind.Keyboard;
                else if (appearance.SubCategory == BluetoothLEAppearanceSubcategories.Mouse)
                    kind = DeviceKind.Mouse;
            }
            if (!readCharge)
                return (kind, null);

            var services = await peripheral.GetGattServicesForUuidAsync(GattServiceUuids.Battery)
                .AsTask(timeout.Token);
            if (services.Status != GattCommunicationStatus.Success)
                return (kind, null);

            try
            {
                foreach (var service in services.Services)
                {
                    var characteristics = await service.GetCharacteristicsForUuidAsync(GattCharacteristicUuids.BatteryLevel)
                        .AsTask(timeout.Token);
                    if (characteristics.Status != GattCommunicationStatus.Success)
                        continue;
                    foreach (var characteristic in characteristics.Characteristics)
                    {
                        var result = await characteristic.ReadValueAsync(BluetoothCacheMode.Uncached).AsTask(timeout.Token);
                        if (result.Status == GattCommunicationStatus.Success && result.Value.Length > 0)
                        {
                            using var reader = DataReader.FromBuffer(result.Value);
                            byte charge = reader.ReadByte();
                            if (charge <= 100)
                                return (kind, charge);
                        }
                    }
                }
            }
            finally
            {
                foreach (var service in services.Services)
                    service.Dispose();
            }
        }
        catch (Exception error) when (error is COMException or UnauthorizedAccessException or OperationCanceledException)
        {
            Debug.WriteLine(error.Message);
        }
        return (kind, null);
    }

    internal static DeviceKind? GuessKind(string name) =>
        string.IsNullOrEmpty(name) ? null : Keyboards.IsMatch(name) ? DeviceKind.Keyboard : Mice.IsMatch(name) ? DeviceKind.Mouse : null;

    private static bool IsLogitech(string text) => text?.StartsWith("Logitech", StringComparison.OrdinalIgnoreCase) == true;

    private static IEnumerable<(string Id, uint Node)> Nodes(string enumerator)
    {
        const uint flags = 0x101; // filter by enumerator, present only
        if (CM_Get_Device_ID_List_Size(out uint size, enumerator, flags) != 0 || size == 0)
            yield break;

        var buffer = new char[size];
        if (CM_Get_Device_ID_List(enumerator, buffer, size, flags) != 0)
            yield break;

        foreach (string id in new string(buffer).Split('\0', StringSplitOptions.RemoveEmptyEntries))
            if (CM_Locate_DevNode(out uint node, id, 0) == 0)
                yield return (id, node);
    }

    private static Guid Group(uint node)
    {
        byte[] bytes = Read(node, Container, 2);
        return bytes?.Length == 16 ? new Guid(bytes) : Guid.Empty;
    }

    private static string ReadString(uint node, Guid format, uint id)
    {
        byte[] bytes = Read(node, format, id);
        return bytes == null ? null : Encoding.Unicode.GetString(bytes).TrimEnd('\0');
    }

    private static byte? ReadByte(uint node, Guid format, uint id)
    {
        byte[] bytes = Read(node, format, id);
        return bytes?.Length == 1 ? bytes[0] : null;
    }

    private static byte[] Read(uint node, Guid format, uint id)
    {
        var key = new Key { Format = format, Id = id };
        var bytes = new byte[512];
        uint size = (uint)bytes.Length;
        return CM_Get_DevNode_Property(node, ref key, out _, bytes, ref size, 0) == 0
            ? bytes[..(int)size] : null;
    }
}
