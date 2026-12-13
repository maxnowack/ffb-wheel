using FfbWheel.IForce;

namespace FfbWheel.Core.Tests;

public class IForceProtocolTests
{
    private static string Hex(IForcePacket packet) => Convert.ToHexString(packet.ToWireFormat());

    [Fact]
    public void Effect_core_layout()
    {
        var packet = IForceProtocol.Effect(
            channel: 3,
            waveform: IForceWaveform.Constant,
            axes: IForceProtocol.AxesDirectional,
            durationMs: 1000,
            direction: 0x40,
            triggerIntervalMs: 0,
            modifier1Address: 0x0000,
            modifier2Address: 0x0002,
            delayMs: 0);

        Assert.Equal("01" + "0300" + "20" + "E803" + "40" + "0000" + "0000" + "0200" + "0000", Hex(packet));
    }

    [Fact]
    public void Magnitude_layout() =>
        Assert.Equal("03100040", Hex(IForceProtocol.Magnitude(0x0010, 64)));

    [Fact]
    public void Period_layout() =>
        Assert.Equal("04040064F640FA00", Hex(IForceProtocol.Period(0x0004, 100, -10, 0x40, 250)));

    [Fact]
    public void Condition_layout() =>
        Assert.Equal(
            "05" + "0800" + "32" + "CE" + "0CFE" + "E803" + "64" + "64",
            Hex(IForceProtocol.Condition(0x0008, 50, -50, -500, 1000, 100, 100)));

    [Fact]
    public void Envelope_layout() =>
        Assert.Equal("02020064003" + "2C8000A", Hex(IForceProtocol.Envelope(2, 100, 50, 200, 10)));

    [Fact]
    public void Play_commands()
    {
        Assert.Equal("41050101", Hex(IForceProtocol.Start(5)));
        Assert.Equal("41050000", Hex(IForceProtocol.Stop(5)));
        Assert.Equal("41054103", Hex(IForceProtocol.StartRepeated(5, 3)));
        Assert.Equal("41050101", Hex(IForceProtocol.StartRepeated(5, 1)));
    }

    [Fact]
    public void Gain_is_capped_below_0x80() =>
        Assert.Equal("437F", Hex(IForceProtocol.Gain(200)));

    [Fact]
    public void AutoCenter_sets_strength_then_enables()
    {
        var packets = IForceProtocol.AutoCenter(30).Select(Hex).ToArray();
        Assert.Equal(["40031E", "400401"], packets);

        var off = IForceProtocol.AutoCenter(0).Select(Hex).ToArray();
        Assert.Equal(["400300", "400400"], off);
    }

    [Fact]
    public void Packets_for_same_memory_block_share_a_coalesce_key()
    {
        Assert.Equal(
            IForceProtocol.Magnitude(4, 1).CoalesceKey,
            IForceProtocol.Magnitude(4, 99).CoalesceKey);
        Assert.NotEqual(
            IForceProtocol.Magnitude(4, 1).CoalesceKey,
            IForceProtocol.Magnitude(6, 1).CoalesceKey);
    }
}

public class IForceReportParserTests
{
    [Fact]
    public void Parses_wheel_report()
    {
        var report = Assert.IsType<IForceInputReport>(
            IForceReportParser.Parse(Convert.FromHexString("03" + "0001" + "00" + "FF" + "00" + "05" + "2A")));

        Assert.Equal(0x03, report.ReportId);
        Assert.Equal(256, report.Axis0);
        Assert.Equal(0x00, report.Byte2);
        Assert.Equal(0xFF, report.Byte3);
        Assert.Equal(0xA05, report.Buttons);
        Assert.Equal(2, report.Hat);
    }

    [Fact]
    public void Hat_above_7_means_centered()
    {
        var report = Assert.IsType<IForceInputReport>(
            IForceReportParser.Parse(Convert.FromHexString("03" + "0000" + "FF" + "FF" + "00" + "00" + "F0")));
        Assert.Equal(-1, report.Hat);
    }

    [Fact]
    public void Parses_joystick_report_with_negative_axis()
    {
        var report = Assert.IsType<IForceInputReport>(
            IForceReportParser.Parse(Convert.FromHexString("01" + "80F8" + "0004" + "7F" + "01" + "00")));

        Assert.Equal(-1920, report.Axis0);
        Assert.Equal(1024, report.Axis1);
        Assert.Equal(0x7F, report.Byte4);
        Assert.Equal(1, report.Buttons);
    }

    [Fact]
    public void Parses_status_report()
    {
        var status = Assert.IsType<IForceStatusReport>(
            IForceReportParser.Parse(Convert.FromHexString("02" + "02" + "83" + "00" + "1000")));

        Assert.True(status.DeadmanSwitch);
        Assert.Equal(3, status.Channel);
        Assert.True(status.IsPlaying);
        Assert.Equal([(ushort)0x0010], status.UpdatedAddresses);
    }

    [Fact]
    public void Ignores_short_and_unknown_packets()
    {
        Assert.Null(IForceReportParser.Parse([0x03, 0x00]));
        Assert.Null(IForceReportParser.Parse([0x77, 0x00, 0x00]));
        Assert.Null(IForceReportParser.Parse([]));
    }
}
