namespace JblTuneFlexCtrl.Core.Protocol;

/// <summary>
/// One Harman Protocol 3 frame: <c>[0xAA][CMD][LEN][PAYLOAD]</c>.
/// Commands <c>0x06</c> and <c>0xA2</c> use a 2-byte little-endian length on the wire.
/// </summary>
public sealed record HarmanFrame(byte Cmd, byte[] Payload, bool WideLength = false)
{
    public const byte Start = 0xAA;

    public static bool UsesWideLength(byte cmd) => cmd is Op.Feature or Op.Eq;

    public static HarmanFrame Create(byte cmd, params byte[] payload) =>
        new(cmd, payload, UsesWideLength(cmd));

    public byte[] Encode()
    {
        int headerLen = WideLength ? 4 : 3;
        if (!WideLength && Payload.Length > byte.MaxValue)
            throw new InvalidOperationException("Payload too long for a 1-byte length frame.");

        var buf = new byte[headerLen + Payload.Length];
        buf[0] = Start;
        buf[1] = Cmd;
        if (WideLength)
        {
            buf[2] = (byte)(Payload.Length & 0xFF);
            buf[3] = (byte)(Payload.Length >> 8);
        }
        else
        {
            buf[2] = (byte)Payload.Length;
        }
        Payload.CopyTo(buf, headerLen);
        return buf;
    }

    public override string ToString() => Hex.Format(Encode());
}

/// <summary>Reassembles frames from a stream of GATT notifications (resyncs on 0xAA).</summary>
public sealed class FrameAssembler
{
    private readonly List<byte> _buf = new();

    public IReadOnlyList<HarmanFrame> Push(ReadOnlySpan<byte> data)
    {
        _buf.AddRange(data.ToArray());
        var frames = new List<HarmanFrame>();

        while (true)
        {
            int start = _buf.IndexOf(HarmanFrame.Start);
            if (start < 0) { _buf.Clear(); break; }
            if (start > 0) _buf.RemoveRange(0, start);
            if (_buf.Count < 3) break;

            byte cmd = _buf[1];
            bool wide = HarmanFrame.UsesWideLength(cmd);
            int headerLen = wide ? 4 : 3;
            if (_buf.Count < headerLen) break;

            int len = wide ? _buf[2] | (_buf[3] << 8) : _buf[2];
            if (len > 512)
            {
                _buf.RemoveAt(0);
                continue;
            }
            if (_buf.Count < headerLen + len) break;

            var payload = _buf.GetRange(headerLen, len).ToArray();
            _buf.RemoveRange(0, headerLen + len);
            frames.Add(new HarmanFrame(cmd, payload, wide));
        }

        return frames;
    }

    public void Reset() => _buf.Clear();
}

public static class Hex
{
    public static string Format(ReadOnlySpan<byte> data) => Convert.ToHexString(data) is { Length: > 0 } s
        ? string.Join(' ', Enumerable.Range(0, s.Length / 2).Select(i => s.Substring(i * 2, 2)))
        : string.Empty;

    public static byte[] Parse(string text)
    {
        var cleaned = new string(text.Where(Uri.IsHexDigit).ToArray());
        if (cleaned.Length % 2 != 0) throw new FormatException("Odd number of hex digits.");
        return Convert.FromHexString(cleaned);
    }
}
