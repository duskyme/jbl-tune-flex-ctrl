namespace JblTuneFlexCtrl.Core.Model;

public enum EqBandType : byte { LowShelf = 0, Peak = 1, HighShelf = 2, LowPass = 3, HighPass = 4 }

public readonly record struct EqBand(EqBandType Type, float FrequencyHz, float GainDb, float Q)
{
    public static EqBand Peak(float frequencyHz, float gainDb, float q = 1f) => new(EqBandType.Peak, frequencyHz, gainDb, q);
}

/// <summary>One EQ curve as the earbuds report or accept it (Harman Protocol 3, command 0xA2).</summary>
public sealed record EqCurve(int Category, float Calibration, float LeftGainDb, float RightGainDb, IReadOnlyList<EqBand> Bands)
{
    public const int SampleRateKhz = 48;

    public float[] Gains() => Bands.Select(b => b.GainDb).ToArray();

    public bool SameCurveAs(EqCurve? other) =>
        other is not null && other.Category == Category && other.Bands.Count == Bands.Count &&
        Bands.Zip(other.Bands).All(p => p.First.Type == p.Second.Type &&
            Math.Abs(p.First.GainDb - p.Second.GainDb) < 0.05f &&
            Math.Abs(p.First.FrequencyHz - p.Second.FrequencyHz) < 1f);
}

public sealed record EqPreset(string Name, int Category, IReadOnlyList<float> Gains)
{
    public EqCurve ToCurve(float calibration = 0f) =>
        new(Category, calibration, 0f, 0f, EqPresets.BandFrequencies.Select((f, i) => EqBand.Peak(f, Gains[i])).ToArray());
}

/// <summary>Tune-series presets from JBL Headphones 5.37.10 (standard_preset_eq.json, group "tune"), plus the user's own curve.</summary>
public static class EqPresets
{
    public const int Design = 202;
    public const int Current = 255;
    public const int Custom = 230;
    public const float MinGainDb = -6f;
    public const float MaxGainDb = 6f;

    public static readonly float[] BandFrequencies = { 32, 64, 125, 250, 500, 1000, 2000, 4000, 8000, 16000 };

    public static readonly IReadOnlyList<EqPreset> All = new[]
    {
        new EqPreset("Off", 0, new float[] { 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }),
        new EqPreset("Studio", 7, new float[] { -2, -1, -1, -0.5f, 0, 0, 0, 0, 0, 0 }),
        new EqPreset("Bass", 3, new float[] { 4, 4, 3, 2.5f, 0.5f, 0, 0, 0, 0, 0 }),
        new EqPreset("Club", 6, new float[] { 2, 1.5f, 1, 0, 0, 0, 0, 1, 1, 2 }),
        new EqPreset("Extreme Bass", 9, new float[] { 4, 4.5f, 4.5f, 3.5f, -1, 0, 0, 2, 2, 0 }),
        new EqPreset("Vocal", 2, new float[] { -1.5f, -3, -3, 1, 3.5f, 3.5f, 3, 1.5f, 0, -1.5f }),
        new EqPreset("Jazz", 1, new float[] { 4, 3, 1, 2.5f, -1.5f, -1.5f, 0, 1, 3, 4 }),
    };

    public static EqPreset? ByCategory(int category) => All.FirstOrDefault(p => p.Category == category);

    public static string FrequencyLabel(float hz) => hz >= 1000 ? $"{hz / 1000:0.#}k" : $"{hz:0}";
}
