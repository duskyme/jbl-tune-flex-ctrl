using JblTuneFlexCtrl.Core.Model;
using JblTuneFlexCtrl.Core.Protocol;

namespace JblTuneFlexCtrl.Tests;

public class FramingTests
{
    [Fact]
    public void Standard_frame_uses_one_byte_length()
    {
        Assert.Equal("AA 25 01 00", Hex.Format(TuneFlex2Commands.GetBattery().Encode()));
        Assert.Equal("AA 11 00", Hex.Format(TuneFlex2Commands.GetDeviceInfo().Encode()));
    }

    [Fact]
    public void Feature_frames_use_two_byte_length()
    {
        Assert.Equal("AA 06 03 00 01 00 0C", Hex.Format(TuneFlex2Commands.GetSpatial().Encode()));
        Assert.Equal("AA 06 03 00 01 00 20", Hex.Format(TuneFlex2Commands.GetSafeSound().Encode()));
    }

    [Fact]
    public void Assembler_splits_and_reassembles_notifications()
    {
        var asm = new FrameAssembler();
        var bytes = Hex.Parse("AA 91 07 12 01 01 02 00 03 00 AA 25 0D 01 00 00 0A 1E 00 4E 10 0E 78 0E CC 0C");
        var frames = new List<HarmanFrame>();
        frames.AddRange(asm.Push(bytes.AsSpan(0, 7)));
        Assert.Empty(frames);
        frames.AddRange(asm.Push(bytes.AsSpan(7, 10)));
        frames.AddRange(asm.Push(bytes.AsSpan(17)));
        Assert.Equal(2, frames.Count);
        Assert.Equal(Op.NoiseControl, frames[0].Cmd);
        Assert.Equal(Op.Battery, frames[1].Cmd);
    }

    [Fact]
    public void Assembler_parses_wide_feature_reply()
    {
        var frames = new FrameAssembler().Push(Hex.Parse("AA 06 06 00 02 00 0C 02 01 03"));
        var f = Assert.Single(frames);
        Assert.True(f.WideLength);
        Assert.Equal(6, f.Payload.Length);
    }

    [Fact]
    public void Assembler_resyncs_on_garbage()
    {
        var frames = new FrameAssembler().Push(Hex.Parse("00 11 22 AA 91 01 13"));
        Assert.Single(frames);
    }
}

public class CommandVectorTests
{
    [Theory]
    [InlineData(NoiseMode.Anc, "AA 91 07 10 01 01 02 00 03 00")]
    [InlineData(NoiseMode.AmbientAware, "AA 91 07 10 01 00 02 01 03 00")]
    [InlineData(NoiseMode.TalkThru, "AA 91 07 10 01 00 02 00 03 01")]
    [InlineData(NoiseMode.Off, "AA 91 01 13")]
    public void Noise_mode(NoiseMode mode, string expected) =>
        Assert.Equal(expected, Hex.Format(TuneFlex2Commands.SetNoiseMode(mode).Encode()));

    [Fact]
    public void Anc_level() =>
        Assert.Equal("AA 91 03 20 04 05", Hex.Format(TuneFlex2Commands.SetAncLevel(5).Encode()));

    [Theory]
    [InlineData(0)]
    [InlineData(8)]
    public void Anc_level_out_of_range_throws(int level) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => TuneFlex2Commands.SetAncLevel(level));

    [Theory]
    [InlineData(SpatialMode.Movie, "AA 06 06 00 00 00 0C 02 01 01")]
    [InlineData(SpatialMode.Music, "AA 06 06 00 00 00 0C 02 01 02")]
    [InlineData(SpatialMode.Game, "AA 06 06 00 00 00 0C 02 01 03")]
    [InlineData(SpatialMode.Off, "AA 06 06 00 00 00 0C 02 00 01")]
    public void Spatial(SpatialMode mode, string expected) =>
        Assert.Equal(expected, Hex.Format(TuneFlex2Commands.SetSpatial(mode).Encode()));

    [Fact]
    public void Safe_sound()
    {
        Assert.Equal("AA 06 05 00 00 00 20 01 01", Hex.Format(TuneFlex2Commands.SetSafeSound(true).Encode()));
        Assert.Equal("AA 06 05 00 00 00 20 01 00", Hex.Format(TuneFlex2Commands.SetSafeSound(false).Encode()));
    }

    [Theory]
    [InlineData(SmartAvMode.Normal, "AA 80 09 00 C5 00 2E 00 18 01 FF FF")]
    [InlineData(SmartAvMode.Audio, "AA 80 09 00 00 01 2E 00 18 01 FF FF")]
    [InlineData(SmartAvMode.Video, "AA 80 09 00 C5 00 2E 00 78 00 FF FF")]
    public void Smart_av(SmartAvMode mode, string expected)
    {
        var f = TuneFlex2Commands.SetSmartAv(mode);
        Assert.Equal(expected, Hex.Format(f.Encode()));
        Assert.True(TuneFlex2Commands.NeedsWriteWithoutResponse(f));
        Assert.False(TuneFlex2Commands.NeedsWriteWithoutResponse(TuneFlex2Commands.GetSmartAv()));
    }

    [Fact]
    public void Find_my_buds()
    {
        Assert.Equal("AA 23 03 00 01 FF", Hex.Format(TuneFlex2Commands.FindMyBuds(1, TuneFlex2Commands.Unchanged).Encode()));
        Assert.Equal("AA 23 03 00 00 00", Hex.Format(TuneFlex2Commands.FindMyBuds(0, 0).Encode()));
    }
}

public class StateParsingTests
{
    private static DeviceState Apply(DeviceState s, string hex)
    {
        foreach (var f in new FrameAssembler().Push(Hex.Parse(hex))) s = StateReducer.Apply(s, f);
        return s;
    }

    [Fact]
    public void Battery_reply_with_unknown_slot()
    {
        // left in case reports 0x7F; right 30%; case 78% charging
        var s = Apply(new DeviceState(), "AA 25 0D 01 00 00 7F 1E 01 4E 10 0E 78 0E CC 0C");
        Assert.Null(s.Left.Percent);
        Assert.Equal(30, s.Right.Percent);
        Assert.Equal(78, s.Case.Percent);
        Assert.True(s.Case.Charging);
    }

    [Theory]
    [InlineData("AA 91 07 12 01 01 02 00 03 00", NoiseMode.Anc)]
    [InlineData("AA 91 07 12 01 00 02 01 03 00", NoiseMode.AmbientAware)]
    [InlineData("AA 91 07 12 01 00 02 00 03 01", NoiseMode.TalkThru)]
    [InlineData("AA 91 07 12 01 00 02 00 03 00", NoiseMode.Off)]
    public void Noise_notification(string hex, NoiseMode expected) =>
        Assert.Equal(expected, Apply(new DeviceState(), hex).Noise);

    [Fact]
    public void Anc_level_reply() =>
        Assert.Equal(6, Apply(new DeviceState(), "AA 91 03 22 04 06").AncLevel);

    [Fact]
    public void Spatial_and_safesound_replies()
    {
        var s = Apply(new DeviceState(), "AA 06 06 00 02 00 0C 02 01 03");
        Assert.Equal(SpatialMode.Game, s.Spatial);
        s = Apply(s, "AA 06 05 00 02 00 20 01 01");
        Assert.True(s.SafeSound);
        s = Apply(s, "AA 06 06 00 02 00 0C 02 00 03");
        Assert.Equal(SpatialMode.Off, s.Spatial);
    }

    [Theory]
    [InlineData("AA 80 09 02 C5 00 2E 00 18 01 FF FF", SmartAvMode.Normal)]
    [InlineData("AA 80 09 02 00 01 2E 00 18 01 FF FF", SmartAvMode.Audio)]
    [InlineData("AA 80 09 02 C5 00 2E 00 78 00 FF FF", SmartAvMode.Video)]
    public void Smart_av_reply(string hex, SmartAvMode expected) =>
        Assert.Equal(expected, Apply(new DeviceState(), hex).SmartAv);
}

public class SafetyTests
{
    [Theory]
    [InlineData(0x13)]
    [InlineData(0x15)]
    [InlineData(0x95)]
    [InlineData(0x97)]
    [InlineData(0xAA)]
    [InlineData(0xF0)]
    public void Blocked_commands_are_refused(int cmd) =>
        Assert.Throws<SafetyException>(() => Safety.EnsureAllowed(new byte[] { 0xAA, (byte)cmd, 0x00 }));

    [Fact]
    public void Malformed_frames_are_refused() =>
        Assert.Throws<SafetyException>(() => Safety.EnsureAllowed(new byte[] { 0x01, 0x25, 0x00 }));

    [Fact]
    public void Verified_commands_pass()
    {
        foreach (var f in new[]
        {
            TuneFlex2Commands.GetBattery(), TuneFlex2Commands.SetNoiseMode(NoiseMode.Anc),
            TuneFlex2Commands.SetSpatial(SpatialMode.Music), TuneFlex2Commands.SetSmartAv(SmartAvMode.Video),
            TuneFlex2Commands.FindMyBuds(1, 1),
        })
            Safety.EnsureAllowed(f.Encode());
    }
}

public class ControllerTests
{
    internal sealed class FakeLink : IGattLink
    {
        public List<(byte[] Data, bool NoResp)> Writes { get; } = new();
        public bool IsConnected => true;
        public event Action<byte[]>? DataReceived;
        public event Action<bool>? ConnectionChanged { add { } remove { } }
        public Task WriteAsync(byte[] data, bool withoutResponse, CancellationToken ct = default)
        {
            Writes.Add((data, withoutResponse));
            return Task.CompletedTask;
        }
        public void Push(string hex) => DataReceived?.Invoke(Hex.Parse(hex));
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Fact]
    public async Task Blocked_raw_send_never_reaches_the_link()
    {
        var link = new FakeLink();
        var ctl = new TuneFlexController(link) { InterCommandDelay = TimeSpan.Zero };
        await Assert.ThrowsAsync<SafetyException>(() => ctl.SendRawAsync(new byte[] { 0xAA, 0x95, 0x00 }));
        Assert.Empty(link.Writes);
    }

    [Fact]
    public async Task Smart_av_set_uses_write_without_response()
    {
        var link = new FakeLink();
        var ctl = new TuneFlexController(link) { InterCommandDelay = TimeSpan.Zero };
        await ctl.SendAsync(TuneFlex2Commands.SetSmartAv(SmartAvMode.Video));
        Assert.True(link.Writes.Single().NoResp);
    }

    [Fact]
    public void Notifications_update_state_and_raise_event()
    {
        var link = new FakeLink();
        var ctl = new TuneFlexController(link);
        DeviceState? seen = null;
        ctl.StateChanged += s => seen = s;
        link.Push("AA 91 07 12 01 01 02 00 03 00");
        Assert.Equal(NoiseMode.Anc, seen?.Noise);
        Assert.Equal(1, ctl.FramesReceived);
    }
}

public class EqTests
{
    // Captured from a Tune Flex 2 (2026-12-02): design EQ (202) and EQ in use (255, the "Bass" preset).
    private const string DesignReply = "AA A2 74 00 04 CA 00 00 00 00 00 00 00 A0 C0 00 00 A0 C0 0A 01 00 00 00 C0 00 00 A0 41 0A 00 00 00 80 BF 00 00 A0 42 08 01 00 00 C0 C0 00 00 16 43 08 01 00 00 20 C1 00 00 A5 43 05 01 00 00 C0 C0 00 00 48 44 07 01 00 00 E0 C0 00 80 D4 44 06 01 00 00 C0 40 00 80 3B 45 0A 01 00 00 80 40 00 00 7A 45 14 01 00 00 20 C1 00 40 9C 45 0A 01 00 00 80 C0 00 00 E1 45 14";
    private const string CurrentReply = "AA A2 74 00 04 03 00 00 00 00 30 00 00 00 00 00 00 00 00 0A 01 00 00 80 40 00 00 00 42 0A 01 00 00 80 40 00 00 80 42 0A 01 00 00 40 40 00 00 FA 42 0A 01 00 00 20 40 00 00 7A 43 0A 01 00 00 00 3F 00 00 FA 43 0A 01 00 00 00 00 00 00 7A 44 0A 01 00 00 00 00 00 00 FA 44 0A 01 00 00 00 00 00 00 7A 45 0A 01 00 00 00 00 00 00 FA 45 0A 01 00 00 00 00 00 00 7A 46 0A";

    private static DeviceState Apply(DeviceState s, string hex)
    {
        foreach (var f in new FrameAssembler().Push(Hex.Parse(hex))) s = StateReducer.Apply(s, f);
        return s;
    }

    [Fact]
    public void Eq_read_requests_use_one_byte_length()
    {
        Assert.Equal("AA A2 02 01 CA", Hex.Format(TuneFlex2Commands.GetEq(EqPresets.Design).Encode()));
        Assert.Equal("AA A2 02 01 FF", Hex.Format(TuneFlex2Commands.GetEq(EqPresets.Current).Encode()));
    }

    [Fact]
    public void Current_eq_reply_decodes_to_bass_preset()
    {
        var s = Apply(new DeviceState(), CurrentReply);
        Assert.NotNull(s.Eq);
        Assert.Equal(3, s.Eq!.Category);
        Assert.Equal(10, s.Eq.Bands.Count);
        Assert.Equal(EqPresets.ByCategory(3)!.Gains, s.Eq.Gains());
        Assert.Equal(EqPresets.BandFrequencies, s.Eq.Bands.Select(b => b.FrequencyHz));
        Assert.All(s.Eq.Bands, b => Assert.Equal(1f, b.Q, 3));
        Assert.Null(s.DesignEq);
    }

    [Fact]
    public void Design_eq_reply_is_kept_separately()
    {
        var s = Apply(new DeviceState(), DesignReply);
        Assert.Null(s.Eq);
        Assert.Equal(EqPresets.Design, s.DesignEq!.Category);
        Assert.Equal(-5f, s.DesignEq.LeftGainDb);
        Assert.Equal(EqBandType.LowShelf, s.DesignEq.Bands[1].Type);
        Assert.Equal(7200f, s.DesignEq.Bands[9].FrequencyHz);
        Assert.Equal(0.8f, s.DesignEq.Bands[1].Q, 3);
    }

    [Fact]
    public void Preset_write_roundtrips_through_the_reply_layout()
    {
        var bass = EqPresets.ByCategory(3)!;
        var frame = TuneFlex2Commands.SetEq(bass.ToCurve());
        var bytes = frame.Encode();
        Assert.Equal("AA A2 74 00 03 03 00 00 00 00 30", Hex.Format(bytes.AsSpan(0, 11)));
        Assert.Equal(4 + 116, bytes.Length);

        // The reply the buds sent for this preset is the write with sub-byte 04 instead of 03.
        var reply = Hex.Parse(CurrentReply);
        Assert.Equal(reply.Length, bytes.Length);
        reply[4] = 0x03;
        Assert.Equal(reply, bytes);
    }

    [Fact]
    public void Custom_curve_uses_category_230_and_clamps_and_rounds_to_half_db()
    {
        var curve = TuneFlex2Commands.CustomCurve(new float[] { 9, -9, 0.26f, 0, 0, 0, 0, 0, 0, 0 }, 0f);
        Assert.Equal(230, curve.Category);
        Assert.Equal(new float[] { 6, -6, 0.5f, 0, 0, 0, 0, 0, 0, 0 }, curve.Gains());
        Assert.Equal(0xE6, TuneFlex2Commands.SetEq(curve).Payload[1]);
    }

    [Fact]
    public void Eq_gain_out_of_range_is_rejected()
    {
        var bands = EqPresets.BandFrequencies.Select(f => EqBand.Peak(f, 7f)).ToArray();
        Assert.Throws<ArgumentOutOfRangeException>(() => TuneFlex2Commands.SetEq(new EqCurve(230, 0, 0, 0, bands)));
    }

    [Fact]
    public void Eq_frames_pass_the_safety_check()
    {
        Safety.EnsureAllowed(TuneFlex2Commands.GetEq(255).Encode());
        Safety.EnsureAllowed(TuneFlex2Commands.SetEq(EqPresets.All[1].ToCurve()).Encode());
    }

    [Fact]
    public void Calibration_is_minus_one_without_design_eq() =>
        Assert.Equal(-1f, EqCalibration.Calculate(null, EqPresets.All[2].ToCurve()));

    [Fact]
    public void Calibration_is_zero_for_a_flat_or_cut_only_curve()
    {
        var design = Apply(new DeviceState(), DesignReply).DesignEq;
        Assert.Equal(0f, EqCalibration.Calculate(design, EqPresets.All[0].ToCurve()));
        Assert.Equal(0f, EqCalibration.Calculate(design, EqPresets.ByCategory(7)!.ToCurve()));
    }

    [Fact]
    public void Calibration_is_zero_when_design_eq_headroom_covers_the_boost()
    {
        // The buds reported calibration 0 for the Bass preset (design EQ left gain -5 dB).
        var design = Apply(new DeviceState(), DesignReply).DesignEq;
        foreach (var p in EqPresets.All) Assert.Equal(0f, EqCalibration.Calculate(design, p.ToCurve()));
    }

    [Fact]
    public void Calibration_is_positive_when_a_boost_lands_on_the_design_peak()
    {
        var design = Apply(new DeviceState(), DesignReply).DesignEq;
        var gains = new float[] { 0, 0, 0, 0, 0, 0, 6, 6, 0, 0 };
        Assert.True(EqCalibration.Calculate(design, TuneFlex2Commands.CustomCurve(gains, 0f)) > 3f);
    }

    [Fact]
    public async Task Controller_sets_preset_then_reads_back()
    {
        var link = new ControllerTests.FakeLink();
        var ctl = new TuneFlexController(link) { InterCommandDelay = TimeSpan.Zero };
        await ctl.SetEqPresetAsync(EqPresets.ByCategory(6)!);
        Assert.Equal(2, link.Writes.Count);
        Assert.Equal(0xA2, link.Writes[0].Data[1]);
        Assert.Equal("AA A2 02 01 FF", Hex.Format(link.Writes[1].Data));
    }
}
