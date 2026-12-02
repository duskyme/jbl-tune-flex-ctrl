namespace JblTuneFlexCtrl.Core.Protocol;

public static class Op
{
    public const byte Feature = 0x06;
    public const byte DeviceInfoRequest = 0x11;
    public const byte DeviceInfoReply = 0x12;
    public const byte FindMyBuds = 0x23;
    public const byte Battery = 0x25;
    public const byte NoiseControl = 0x91;
    public const byte SmartAv = 0x80;
    public const byte Eq = 0xA2;
}

public static class GattIds
{
    public const string Service = "65786365-6c70-6f69-6e74-2e636f6d0000";
    public const string Notify = "65786365-6c70-6f69-6e74-2e636f6d0001";
    public const string Write = "65786365-6c70-6f69-6e74-2e636f6d0002";

    public const ushort TuneFlex2Pid = 0x210E;
}

public class SafetyException(string message) : InvalidOperationException(message);

/// <summary>
/// Hard blocklist: commands that can reset, power off, flash firmware or otherwise damage state.
/// Everything that goes out on the wire passes through <see cref="EnsureAllowed"/>.
/// </summary>
public static class Safety
{
    public static readonly IReadOnlyDictionary<byte, string> Blocked = new Dictionary<byte, string>
    {
        [0x13] = "analytics",
        [0x15] = "analytics",
        [0x95] = "factory reset",
        [0x97] = "power off",
        [0xAA] = "preserve settings",
        [0xF0] = "firmware update",
    };

    public static bool IsBlocked(byte cmd) => Blocked.ContainsKey(cmd);

    public static void EnsureAllowed(ReadOnlySpan<byte> frame)
    {
        if (frame.Length < 3 || frame[0] != HarmanFrame.Start)
            throw new SafetyException("Refusing to send: not a Harman Protocol 3 frame (expected 0xAA CMD LEN ...).");
        if (Blocked.TryGetValue(frame[1], out var why))
            throw new SafetyException($"Refusing to send command 0x{frame[1]:X2} ({why}) - on the safety blocklist.");
    }
}
