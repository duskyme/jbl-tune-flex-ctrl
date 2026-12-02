using JblTuneFlexCtrl.Core.Model;

namespace JblTuneFlexCtrl.Core.Protocol;

/// <summary>Builders for the verified Tune Flex 2 command set.</summary>
public static class TuneFlex2Commands
{
    public const ushort CapSpatial = 0x000C;
    public const ushort CapSafeSound = 0x0020;

    public static HarmanFrame GetDeviceInfo() => HarmanFrame.Create(Op.DeviceInfoRequest);

    public static HarmanFrame GetBattery() => HarmanFrame.Create(Op.Battery, 0x00);

    public static HarmanFrame GetNoiseMode() => HarmanFrame.Create(Op.NoiseControl, 0x11);

    public static HarmanFrame SetNoiseMode(NoiseMode mode) => mode switch
    {
        NoiseMode.Off => HarmanFrame.Create(Op.NoiseControl, 0x13),
        NoiseMode.Anc => NoiseSet(1, 0, 0),
        NoiseMode.AmbientAware => NoiseSet(0, 1, 0),
        NoiseMode.TalkThru => NoiseSet(0, 0, 1),
        _ => throw new ArgumentOutOfRangeException(nameof(mode)),
    };

    private static HarmanFrame NoiseSet(byte anc, byte aa, byte tt) =>
        HarmanFrame.Create(Op.NoiseControl, 0x10, 0x01, anc, 0x02, aa, 0x03, tt);

    public static HarmanFrame GetAncLevel() => HarmanFrame.Create(Op.NoiseControl, 0x21);

    public static HarmanFrame SetAncLevel(int level)
    {
        if (level is < 1 or > 7) throw new ArgumentOutOfRangeException(nameof(level), "ANC level must be 1..7.");
        return HarmanFrame.Create(Op.NoiseControl, 0x20, 0x04, (byte)level);
    }

    public static HarmanFrame GetFeature(ushort capability) =>
        HarmanFrame.Create(Op.Feature, 0x01, (byte)(capability >> 8), (byte)capability);

    public static HarmanFrame SetFeature(ushort capability, params byte[] data)
    {
        var payload = new byte[4 + data.Length];
        payload[0] = 0x00;
        payload[1] = (byte)(capability >> 8);
        payload[2] = (byte)capability;
        payload[3] = (byte)data.Length;
        data.CopyTo(payload, 4);
        return HarmanFrame.Create(Op.Feature, payload);
    }

    public static HarmanFrame GetSpatial() => GetFeature(CapSpatial);

    public static HarmanFrame SetSpatial(SpatialMode mode) => mode == SpatialMode.Off
        ? SetFeature(CapSpatial, 0x00, 0x01)
        : SetFeature(CapSpatial, 0x01, (byte)(int)mode);

    public static HarmanFrame GetSafeSound() => GetFeature(CapSafeSound);

    public static HarmanFrame SetSafeSound(bool on) => SetFeature(CapSafeSound, on ? (byte)1 : (byte)0);

    public static HarmanFrame GetSmartAv() => HarmanFrame.Create(Op.SmartAv, 0x01);

    public static HarmanFrame SetSmartAv(SmartAvMode mode) => mode switch
    {
        SmartAvMode.Normal => HarmanFrame.Create(Op.SmartAv, 0x00, 0xC5, 0x00, 0x2E, 0x00, 0x18, 0x01, 0xFF, 0xFF),
        SmartAvMode.Audio => HarmanFrame.Create(Op.SmartAv, 0x00, 0x00, 0x01, 0x2E, 0x00, 0x18, 0x01, 0xFF, 0xFF),
        SmartAvMode.Video => HarmanFrame.Create(Op.SmartAv, 0x00, 0xC5, 0x00, 0x2E, 0x00, 0x78, 0x00, 0xFF, 0xFF),
        _ => throw new ArgumentOutOfRangeException(nameof(mode)),
    };

    /// <summary>Ring a bud. 0 = silent, 1 = ring, 0xFF = leave that side unchanged.</summary>
    public static HarmanFrame FindMyBuds(byte left, byte right) =>
        HarmanFrame.Create(Op.FindMyBuds, 0x00, left, right);

    public const byte Unchanged = 0xFF;

    /// <summary>EQ read: 202 = design EQ, 255 = EQ in use, or a preset category. The request uses a 1-byte length.</summary>
    public static HarmanFrame GetEq(int category) =>
        new(Op.Eq, new byte[] { EqCodec.SubRead, (byte)category }, WideLength: false);

    public static HarmanFrame SetEq(EqCurve curve)
    {
        if (curve.Bands.Count is < 1 or > 10) throw new ArgumentOutOfRangeException(nameof(curve), "EQ needs 1..10 bands.");
        foreach (var b in curve.Bands)
            if (b.GainDb is < EqPresets.MinGainDb or > EqPresets.MaxGainDb)
                throw new ArgumentOutOfRangeException(nameof(curve), "EQ band gain must be within +/-6 dB.");
        return HarmanFrame.Create(Op.Eq, EqCodec.EncodeWrite(curve));
    }

    public static EqCurve CustomCurve(IReadOnlyList<float> gainsDb, float calibration)
    {
        if (gainsDb.Count != EqPresets.BandFrequencies.Length) throw new ArgumentException("Expected 10 band gains.", nameof(gainsDb));
        var bands = EqPresets.BandFrequencies.Select((f, i) => EqBand.Peak(f, (float)Math.Round(Math.Clamp(gainsDb[i], EqPresets.MinGainDb, EqPresets.MaxGainDb) * 2) / 2f)).ToArray();
        return new EqCurve(EqPresets.Custom, calibration, 0f, 0f, bands);
    }

    /// <summary>Smart A/V is sent write-without-response because the buds renegotiate the codec link.</summary>
    public static bool NeedsWriteWithoutResponse(HarmanFrame frame) =>
        frame.Cmd == Op.SmartAv && frame.Payload.Length > 0 && frame.Payload[0] == 0x00;
}
