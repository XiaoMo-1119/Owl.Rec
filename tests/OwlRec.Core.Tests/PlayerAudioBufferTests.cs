using OwlRec.App.Services;
using Xunit;

namespace OwlRec.Core.Tests;

public sealed class PlayerAudioBufferTests
{
    private const int PacketBytes = PlayerAudioBuffer.PacketBytes;

    [Fact]
    public void HoldsEnoughPcmToPlayThroughDelayedHostMessages()
    {
        int failures = 0;
        var buffer = new PlayerAudioBuffer(() => failures++);
        var read = new byte[2 * PacketBytes];

        for (byte value = 1; value <= 6; value++)
            Assert.Equal(value == 6, buffer.WritePacket(Packet(value)));

        // The device can keep reading while WebView messages are delayed.
        for (byte value = 1; value <= 5; value++)
            AssertPacket(buffer, read, value);

        Assert.True(buffer.WritePacket(Packet(7)));
        AssertPacket(buffer, read, 6);
        AssertPacket(buffer, read, 7);
        Assert.Equal(0, failures);
    }

    [Fact]
    public void ReportsAnUnrecoverableGapOnlyOnce()
    {
        int failures = 0;
        var buffer = new PlayerAudioBuffer(() => failures++);
        var read = new byte[2 * PacketBytes];
        for (int i = 0; i < 6; i++) buffer.WritePacket(Packet(1));
        for (int i = 0; i < 6; i++) AssertPacket(buffer, read, 1);

        AssertPacket(buffer, read, 0);
        AssertPacket(buffer, read, 0);
        Assert.False(buffer.WritePacket(Packet(2)));
        Assert.Equal(1, failures);
    }

    [Fact]
    public void CanMuteAndReprimeWithoutReportingIntentionalSilence()
    {
        int failures = 0;
        var buffer = new PlayerAudioBuffer(() => failures++);
        var read = new byte[2 * PacketBytes];
        for (int i = 0; i < 6; i++) buffer.WritePacket(Packet(1));

        buffer.Flush();
        AssertPacket(buffer, read, 0);
        for (int i = 0; i < 5; i++)
        {
            Assert.False(buffer.WritePacket(Packet(2)));
            AssertPacket(buffer, read, 0);
        }
        Assert.True(buffer.WritePacket(Packet(2)));
        AssertPacket(buffer, read, 2);
        Assert.Equal(0, failures);
    }

    [Fact]
    public void ReportsExcessiveLatencyBeforeDiscardingQueuedAudio()
    {
        int failures = 0;
        var buffer = new PlayerAudioBuffer(() => failures++);
        for (int i = 0; i < 12; i++) buffer.WritePacket(Packet(1));

        Assert.False(buffer.WritePacket(Packet(2)));
        Assert.False(buffer.WritePacket(Packet(3)));
        Assert.Equal(1, failures);
    }

    private static byte[] Packet(byte value)
    {
        var packet = new byte[PacketBytes];
        Array.Fill(packet, value);
        return packet;
    }

    private static void AssertPacket(PlayerAudioBuffer buffer, byte[] read, byte expected)
    {
        Assert.Equal(PacketBytes, buffer.Read(read, PacketBytes, PacketBytes));
        Assert.Equal(-1, Array.FindIndex(read, PacketBytes, value => value != expected));
    }
}
