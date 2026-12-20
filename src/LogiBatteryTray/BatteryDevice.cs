using System;

namespace LogiBatteryWinUI;

internal enum DeviceKind { Mouse, Keyboard }
internal enum Connection { Unifying, Bolt, Lightspeed, Bluetooth }
internal enum ChargeLevel { Unknown, Critical, Low, Good, Full }

internal readonly record struct BatteryReading(int? Percent, ChargeLevel Level = ChargeLevel.Unknown,
    bool Estimated = false, bool Charging = false)
{
    internal bool IsLow => Level is ChargeLevel.Critical or ChargeLevel.Low || Percent is <= App.LowBatteryPercent;

    internal string Text => (Percent is int percent ? (Estimated ? "~" : "") + percent + "%"
        : Level == ChargeLevel.Unknown ? "No reading" : Level.ToString()) + (Charging ? " · Charging" : "");

    internal int? IconFill => Percent ?? (Level switch
    {
        ChargeLevel.Critical => 8, ChargeLevel.Low => 18, ChargeLevel.Good => 66, ChargeLevel.Full => 100, _ => null
    });
}

internal sealed record BatteryDevice(string Id, string Name, DeviceKind Kind, Connection Connection,
    BatteryReading? Reading = null, bool IsLastKnown = false)
{
    internal string ConnectionName => Connection == Connection.Lightspeed ? "LIGHTSPEED" : Connection.ToString();
    internal string ReadingText => (Reading?.Text ?? "No reading") + (IsLastKnown ? " · Last known" : "");
}
