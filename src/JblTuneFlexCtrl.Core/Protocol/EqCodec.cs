using System.Buffers.Binary;
using JblTuneFlexCtrl.Core.Model;

namespace JblTuneFlexCtrl.Core.Protocol;

/// <summary>
/// Command 0xA2 payloads (the "a2_q10" path: Q is one byte in tenths).
/// Layout after the sub-byte: category, calibration f32, sample rate kHz, left gain f32, right gain f32, band count,
/// then per band: type u8, gain f32, frequency f32, Q u8. Floats are little-endian.
/// </summary>
public static class EqCodec
{
    public const byte SubRead = 0x01;
    public const byte SubReply = 0x02;
    public const byte SubWrite = 0x00;
    public const byte SubReplyQ10 = 0x04;
    public const byte SubWriteQ10 = 0x03;

    private const int HeaderLength = 16;
    private const int BandLength = 10;

    public static byte[] EncodeWrite(EqCurve curve)
    {
        var p = new byte[HeaderLength + BandLength * curve.Bands.Count];
        p[0] = SubWriteQ10;
        p[1] = (byte)curve.Category;
        WriteFloat(p, 2, curve.Calibration);
        p[6] = EqCurve.SampleRateKhz;
        WriteFloat(p, 7, curve.LeftGainDb);
        WriteFloat(p, 11, curve.RightGainDb);
        p[15] = (byte)curve.Bands.Count;
        int o = HeaderLength;
        foreach (var b in curve.Bands)
        {
            p[o] = (byte)b.Type;
            WriteFloat(p, o + 1, b.GainDb);
            WriteFloat(p, o + 5, b.FrequencyHz);
            p[o + 9] = (byte)Math.Clamp((int)Math.Round(b.Q * 10), 1, 255);
            o += BandLength;
        }
        return p;
    }

    public static EqCurve? TryDecodeReply(ReadOnlySpan<byte> p)
    {
        if (p.Length < HeaderLength || p[0] is not (SubReply or SubReplyQ10)) return null;
        int count = p[15];
        if (count == 0 || p.Length < HeaderLength + BandLength * count) return null;
        float qScale = p[0] == SubReplyQ10 ? 0.1f : 1f;

        var bands = new EqBand[count];
        int o = HeaderLength;
        for (int i = 0; i < count; i++, o += BandLength)
        {
            bands[i] = new EqBand((EqBandType)p[o], FrequencyHz: ReadFloat(p, o + 5), GainDb: ReadFloat(p, o + 1), Q: p[o + 9] * qScale);
        }
        return new EqCurve(p[1], ReadFloat(p, 2), ReadFloat(p, 7), ReadFloat(p, 11), bands);
    }

    private static void WriteFloat(byte[] buf, int offset, float v) =>
        BinaryPrimitives.WriteSingleLittleEndian(buf.AsSpan(offset), v);

    private static float ReadFloat(ReadOnlySpan<byte> buf, int offset) =>
        BinaryPrimitives.ReadSingleLittleEndian(buf.Slice(offset));
}

/// <summary>
/// Headroom calibration JBL's app sends with every EQ write on BES models: designs each band as a biquad at 48 kHz,
/// compares the peak of the earbuds' design EQ alone against design + new curve over 4096 points up to 24 kHz.
/// Ported from the description in PairFree's protocol notes; no design EQ known means -1.
/// </summary>
public static class EqCalibration
{
    private const int Points = 4096;
    private const double SampleRate = 48000.0;

    public static float Calculate(EqCurve? design, EqCurve next)
    {
        if (design is null) return -1f;

        double designPeak = double.NegativeInfinity, combinedPeak = double.NegativeInfinity;
        for (int i = 0; i < Points; i++)
        {
            double w = Math.PI * i / Points;
            double d = Magnitude(design.Bands, w);
            double c = d * Magnitude(next.Bands, w);
            designPeak = Math.Max(designPeak, d);
            combinedPeak = Math.Max(combinedPeak, c);
        }

        double designDb = 20 * Math.Log10(designPeak);
        double combinedDb = 20 * Math.Log10(combinedPeak);
        if (combinedDb <= designDb + 0.001) return 0f;

        double calib = combinedDb + 1.0;
        // The design EQ already attenuates by |left gain| dB; only a boost beyond that headroom is compensated.
        return Math.Abs(design.LeftGainDb) >= calib ? 0f : (float)calib;
    }

    private static double Magnitude(IReadOnlyList<EqBand> bands, double w)
    {
        double m = 1;
        foreach (var b in bands) m *= BiquadMagnitude(b, w);
        return m;
    }

    private static double BiquadMagnitude(EqBand band, double w)
    {
        double a = Math.Pow(10, band.GainDb / 40.0);
        double w0 = 2 * Math.PI * band.FrequencyHz / SampleRate;
        double cos = Math.Cos(w0), sin = Math.Sin(w0);
        double q = band.Q <= 0 ? 1 : band.Q;
        double alpha = sin / (2 * q);

        double b0, b1, b2, a0, a1, a2;
        switch (band.Type)
        {
            case EqBandType.LowShelf:
            {
                double s = 2 * Math.Sqrt(a) * alpha;
                b0 = a * ((a + 1) - (a - 1) * cos + s);
                b1 = 2 * a * ((a - 1) - (a + 1) * cos);
                b2 = a * ((a + 1) - (a - 1) * cos - s);
                a0 = (a + 1) + (a - 1) * cos + s;
                a1 = -2 * ((a - 1) + (a + 1) * cos);
                a2 = (a + 1) + (a - 1) * cos - s;
                break;
            }
            case EqBandType.HighShelf:
            {
                double s = 2 * Math.Sqrt(a) * alpha;
                b0 = a * ((a + 1) + (a - 1) * cos + s);
                b1 = -2 * a * ((a - 1) + (a + 1) * cos);
                b2 = a * ((a + 1) + (a - 1) * cos - s);
                a0 = (a + 1) - (a - 1) * cos + s;
                a1 = 2 * ((a - 1) - (a + 1) * cos);
                a2 = (a + 1) - (a - 1) * cos - s;
                break;
            }
            default:
                b0 = 1 + alpha * a;
                b1 = -2 * cos;
                b2 = 1 - alpha * a;
                a0 = 1 + alpha / a;
                a1 = -2 * cos;
                a2 = 1 - alpha / a;
                break;
        }

        var z1 = new System.Numerics.Complex(Math.Cos(-w), Math.Sin(-w));
        var z2 = z1 * z1;
        var num = b0 + b1 * z1 + b2 * z2;
        var den = a0 + a1 * z1 + a2 * z2;
        return num.Magnitude / den.Magnitude;
    }
}
