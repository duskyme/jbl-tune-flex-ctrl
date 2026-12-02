namespace JblTuneFlexCtrl.Core.Model;

public enum NoiseMode { Off, Anc, AmbientAware, TalkThru }

public enum SpatialMode { Off, Movie, Music, Game }

public enum SmartAvMode { Normal, Audio, Video }

public readonly record struct BatteryInfo(int? Percent, bool Charging)
{
    public static BatteryInfo Unknown => new(null, false);

    public static BatteryInfo From(byte chargeFlag, byte percent) =>
        new(percent <= 100 ? percent : null, chargeFlag != 0);
}

public sealed record DeviceState
{
    public string? Name { get; init; }
    public ushort? ProductId { get; init; }
    public string? Firmware { get; init; }

    public BatteryInfo Left { get; init; } = BatteryInfo.Unknown;
    public BatteryInfo Right { get; init; } = BatteryInfo.Unknown;
    public BatteryInfo Case { get; init; } = BatteryInfo.Unknown;

    public NoiseMode? Noise { get; init; }
    public int? AncLevel { get; init; }
    public SpatialMode? Spatial { get; init; }
    public bool? SafeSound { get; init; }
    public SmartAvMode? SmartAv { get; init; }
    public EqCurve? Eq { get; init; }
    public EqCurve? DesignEq { get; init; }
}
