using System.Buffers.Binary;

namespace OwlRec.Core.Capture;

/// <summary>
/// Minimal live Matroska framing for the private WGC -> FFmpeg pipe. Raw BGRA alone
/// has no PTS. Timestamp every frame on the PCM stopwatch, independent of both
/// Windows clock corrections and the time FFmpeg spends waiting to read a pipe.
/// The saved TS segments and MP4 files are unchanged.
/// </summary>
internal static class WgcVideoPipe
{
    // One cluster per frame, one keyframe SimpleBlock at relative time zero.
    // 8-byte EBML sizes keep all offsets fixed even for large frames.
    private const ulong SizeMarker = 1UL << 56;
    internal const int PrefixSize = 35;

    // Don't move another full BGRA buffer when WGC hasn't delivered a new image.
    // Keep a short heartbeat for CFR duplication, audio interleaving and segment cuts.
    internal static bool ShouldSend(long nowMs, long lastSentMs, bool changed)
        => lastSentMs < 0 || (nowMs > lastSentMs && (changed || nowMs - lastSentMs >= 66));

    internal static byte[] CreateFrame(int width, int height)
    {
        var frame = new byte[checked(width * height * 4 + PrefixSize)];
        BinaryPrimitives.WriteUInt32BigEndian(frame, 0x1F43B675); // Cluster
        BinaryPrimitives.WriteUInt64BigEndian(frame.AsSpan(4), SizeMarker | (uint)(frame.Length - 12));
        frame[12] = 0xE7; // Timestamp
        frame[13] = 0x88;
        frame[22] = 0xA3; // SimpleBlock
        BinaryPrimitives.WriteUInt64BigEndian(frame.AsSpan(23), SizeMarker | (uint)(frame.Length - 31));
        frame[31] = 0x81; // track 1
        frame[34] = 0x80; // keyframe
        return frame;
    }

    internal static void Stamp(byte[] frame, long elapsedMs)
        => BinaryPrimitives.WriteInt64BigEndian(frame.AsSpan(14), elapsedMs);

    internal static byte[] Header(int width, int height, int fps)
    {
        // V_MS/VFW/FOURCC carries a little-endian BITMAPINFOHEADER. Negative
        // height identifies the top-down rows already supplied by Direct3D.
        var bitmap = new byte[40];
        BinaryPrimitives.WriteInt32LittleEndian(bitmap, bitmap.Length);
        BinaryPrimitives.WriteInt32LittleEndian(bitmap.AsSpan(4), width);
        BinaryPrimitives.WriteInt32LittleEndian(bitmap.AsSpan(8), -height);
        BinaryPrimitives.WriteUInt16LittleEndian(bitmap.AsSpan(12), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(bitmap.AsSpan(14), 32);
        BinaryPrimitives.WriteInt32LittleEndian(bitmap.AsSpan(20), checked(width * height * 4));

        using var stream = new MemoryStream();
        Group(0x1A45DFA3, () => // EBML
        {
            Element(0x4282, "matroska"u8);
            Element(0x4287, [4]);
            Element(0x4285, [2]);
        });
        Id(0x18538067); // live Segment of unknown size
        stream.Write([1, 255, 255, 255, 255, 255, 255, 255]);
        Group(0x1549A966, () => // Info
        {
            Number(0x2AD7B1, 1_000_000); // 1 ms ticks
            Element(0x4D80, "Owl.Rec"u8);
            Element(0x5741, "Owl.Rec"u8);
        });
        Group(0x1654AE6B, () => Group(0xAE, () => // Tracks / TrackEntry
        {
            Element(0xD7, [1]); // TrackNumber
            Element(0x73C5, [1]); // TrackUID
            Element(0x83, [1]); // video
            Element(0x86, "V_MS/VFW/FOURCC"u8);
            Element(0x63A2, bitmap);
            Number(0x23E383, (uint)Math.Round(1_000_000_000d / fps));
            Group(0xE0, () =>
            {
                Number(0xB0, (uint)width);
                Number(0xBA, (uint)height);
            });
        }));
        return stream.ToArray();

        void Id(uint id)
        {
            Span<byte> bytes = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(bytes, id);
            var firstByte = (int)uint.LeadingZeroCount(id) / 8;
            stream.Write(bytes[firstByte..]);
        }

        void Group(uint id, Action children)
        {
            Id(id);
            var pos = stream.Position;
            stream.WriteByte(0);
            children();
            var size = checked((byte)(stream.Position - pos - 1));
            if (size >= 127) throw new InvalidOperationException("WGC header group too large");
            stream.GetBuffer()[pos] = (byte)(0x80 | size);
        }

        void Element(uint id, ReadOnlySpan<byte> data)
        {
            Id(id);
            stream.WriteByte((byte)(0x80 | data.Length));
            stream.Write(data);
        }

        void Number(uint id, uint value)
        {
            Span<byte> data = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(data, value);
            Element(id, data);
        }
    }
}
