using System.Text;
using JblTuneFlexCtrl.Core.Model;

namespace JblTuneFlexCtrl.Core.Protocol;

/// <summary>Folds incoming frames (replies and unsolicited notifications) into a <see cref="DeviceState"/>.</summary>
public static class StateReducer
{
    public static DeviceState Apply(DeviceState state, HarmanFrame frame) => frame.Cmd switch
    {
        Op.Battery => ApplyBattery(state, frame.Payload),
        Op.NoiseControl => ApplyNoise(state, frame.Payload),
        Op.Feature => ApplyFeature(state, frame.Payload),
        Op.SmartAv => ApplySmartAv(state, frame.Payload),
        Op.DeviceInfoReply => ApplyDeviceInfo(state, frame.Payload),
        Op.Eq => ApplyEq(state, frame.Payload),
        _ => state,
    };

    // payload: 01 Lchg Rchg L% R% Cchg C% ...
    private static DeviceState ApplyBattery(DeviceState s, byte[] p)
    {
        if (p.Length < 7) return s;
        return s with
        {
            Left = BatteryInfo.From(p[1], p[3]),
            Right = BatteryInfo.From(p[2], p[4]),
            Case = BatteryInfo.From(p[5], p[6]),
        };
    }

    // payload: <sub> then (id,value) pairs. 0x11/0x12 = mode flags (1 ANC, 2 AA, 3 TT), 0x21/0x22 = level (id 4).
    private static DeviceState ApplyNoise(DeviceState s, byte[] p)
    {
        if (p.Length < 1) return s;
        switch (p[0])
        {
            case 0x11 or 0x12:
            {
                var pairs = Pairs(p);
                bool on(byte id) => pairs.TryGetValue(id, out var v) && v != 0;
                NoiseMode mode = on(1) ? NoiseMode.Anc : on(2) ? NoiseMode.AmbientAware : on(3) ? NoiseMode.TalkThru : NoiseMode.Off;
                return s with { Noise = mode };
            }
            case 0x21 or 0x22:
            {
                var pairs = Pairs(p);
                return pairs.TryGetValue(4, out var lvl) && lvl is >= 1 and <= 7 ? s with { AncLevel = lvl } : s;
            }
            default:
                return s;
        }
    }

    private static Dictionary<byte, byte> Pairs(byte[] p)
    {
        var d = new Dictionary<byte, byte>();
        for (int i = 1; i + 1 < p.Length; i += 2) d[p[i]] = p[i + 1];
        return d;
    }

    // payload: <op> then records of [cap_hi cap_lo len data...]
    private static DeviceState ApplyFeature(DeviceState s, byte[] p)
    {
        if (p.Length < 1 || p[0] != 0x02) return s;
        int i = 1;
        while (i + 3 <= p.Length)
        {
            ushort cap = (ushort)((p[i] << 8) | p[i + 1]);
            int len = p[i + 2];
            i += 3;
            if (i + len > p.Length) break;
            var data = p.AsSpan(i, len);
            i += len;

            if (cap == TuneFlex2Commands.CapSpatial && data.Length >= 2)
            {
                var scene = data[1] is >= 1 and <= 3 ? (SpatialMode)data[1] : SpatialMode.Movie;
                s = s with { Spatial = data[0] != 0 ? scene : SpatialMode.Off };
            }
            else if (cap == TuneFlex2Commands.CapSafeSound && data.Length >= 1)
            {
                s = s with { SafeSound = data[0] != 0 };
            }
        }
        return s;
    }

    private static DeviceState ApplyEq(DeviceState s, byte[] p)
    {
        if (EqCodec.TryDecodeReply(p) is not { } curve) return s;
        return curve.Category == EqPresets.Design ? s with { DesignEq = curve } : s with { Eq = curve };
    }

    // payload: 02 aac:u16 sbc:u16 lat1:u16 lat2:u16 (little-endian)
    private static DeviceState ApplySmartAv(DeviceState s, byte[] p)
    {
        if (p.Length < 7 || p[0] != 0x02) return s;
        ushort aac = (ushort)(p[1] | (p[2] << 8));
        ushort lat1 = (ushort)(p[5] | (p[6] << 8));
        var mode = lat1 == 0x0078 ? SmartAvMode.Video
                 : aac == 0x0100 ? SmartAvMode.Audio
                 : SmartAvMode.Normal;
        return s with { SmartAv = mode };
    }

    // Best effort: name (16 bytes, NUL padded) then PID (u16 LE). Layout confirmed against hardware by the CLI probe.
    private static DeviceState ApplyDeviceInfo(DeviceState s, byte[] p)
    {
        if (p.Length < 18) return s;
        var name = Encoding.UTF8.GetString(p, 0, 16).TrimEnd('\0', ' ');
        ushort pid = (ushort)(p[16] | (p[17] << 8));
        return s with { Name = string.IsNullOrWhiteSpace(name) ? s.Name : name, ProductId = pid };
    }
}
