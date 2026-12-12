using System.Buffers;
using System.Text;
using AcqCore.Devices.Protocol;

namespace AcqCore.Devices.Tests;

public class FrameTests
{
    private static List<Frame> ReadAll(FrameParser parser, ref ReadOnlySequence<byte> buffer)
    {
        var frames = new List<Frame>();
        while (parser.TryRead(ref buffer, out Frame frame))
        {
            frames.Add(frame);
        }
        return frames;
    }

    private static ReadOnlySequence<byte> Sequence(params byte[][] parts) => new(parts.SelectMany(p => p).ToArray());

    [Fact]
    public void Crc16_matches_the_standard_check_value()
    {
        // CRC-16/CCITT-FALSE의 표준 확인 값: "123456789" → 0x29B1
        Assert.Equal(0x29B1, Crc16.Compute(Encoding.ASCII.GetBytes("123456789")));
    }

    [Fact]
    public void Encode_lays_out_start_length_code_payload_and_crc()
    {
        byte[] bytes = FrameCodec.Encode(new Frame(0x20, new byte[] { 0x4C, 0x04, 0x28, 0x00 }));

        Assert.Equal(10, bytes.Length);
        Assert.Equal(0xA5, bytes[0]);
        Assert.Equal(5, bytes[1] | (bytes[2] << 8)); // 코드 1 + 내용 4, 리틀 엔디언
        Assert.Equal(0x20, bytes[3]);
        Assert.Equal(new byte[] { 0x4C, 0x04, 0x28, 0x00 }, bytes[4..8]);
        ushort crc = Crc16.Compute(bytes.AsSpan(1, 7));
        Assert.Equal(crc, bytes[8] | (bytes[9] << 8));
    }

    [Fact]
    public void Round_trips_frames_with_and_without_payload()
    {
        var parser = new FrameParser();
        ReadOnlySequence<byte> buffer = Sequence(
            FrameCodec.Encode(new Frame(0x10)),
            FrameCodec.Encode(new Frame(0x91, new byte[] { 1, 2, 3, 4, 0 })));

        List<Frame> frames = ReadAll(parser, ref buffer);

        Assert.Equal(2, frames.Count);
        Assert.Equal(0x10, frames[0].Code);
        Assert.True(frames[0].Payload.IsEmpty);
        Assert.False(frames[0].IsEvent);
        Assert.Equal(0x91, frames[1].Code);
        Assert.Equal(new byte[] { 1, 2, 3, 4, 0 }, frames[1].Payload.ToArray());
        Assert.True(frames[1].IsEvent);
        Assert.True(buffer.IsEmpty);
        Assert.Equal(0, parser.DiscardedBytes);
    }

    [Fact]
    public void Truncated_frame_waits_for_the_rest_at_every_cut_point()
    {
        byte[] bytes = FrameCodec.Encode(new Frame(0x22, new byte[] { 9, 8, 7 }));
        for (int cut = 0; cut < bytes.Length; cut++)
        {
            var parser = new FrameParser();
            var buffer = new ReadOnlySequence<byte>(bytes, 0, cut);
            Assert.False(parser.TryRead(ref buffer, out _));
            Assert.Equal(cut, buffer.Length); // 잘린 앞부분은 버리지 않고 남겨 둔다

            // 나머지가 오면 완성된다
            var whole = new ReadOnlySequence<byte>(bytes);
            Assert.True(parser.TryRead(ref whole, out Frame frame));
            Assert.Equal(new byte[] { 9, 8, 7 }, frame.Payload.ToArray());
        }
    }

    [Fact]
    public void Bad_checksum_is_dropped_and_the_next_frame_still_parses()
    {
        byte[] bad = FrameCodec.Encode(new Frame(0x11, new byte[] { 1, 2 }));
        bad[^1] ^= 0xFF;
        byte[] good = FrameCodec.Encode(new Frame(0x12));
        var parser = new FrameParser();
        ReadOnlySequence<byte> buffer = Sequence(bad, good);

        List<Frame> frames = ReadAll(parser, ref buffer);

        Assert.Single(frames);
        Assert.Equal(0x12, frames[0].Code);
        Assert.Equal(1, parser.ChecksumErrors);
    }

    [Fact]
    public void Garbage_between_frames_is_skipped()
    {
        var parser = new FrameParser();
        ReadOnlySequence<byte> buffer = Sequence(
            new byte[] { 0x00, 0x13, 0x37 },
            FrameCodec.Encode(new Frame(0x10)),
            new byte[] { 0xFF, 0xA5, 0x00, 0x00 }, // 시작 바이트처럼 보이지만 길이 0
            FrameCodec.Encode(new Frame(0x21)));

        List<Frame> frames = ReadAll(parser, ref buffer);

        Assert.Equal([0x10, 0x21], frames.Select(f => f.Code));
        Assert.True(parser.DiscardedBytes >= 5);
    }

    [Fact]
    public void Works_when_bytes_arrive_one_at_a_time_across_segments()
    {
        byte[] bytes = Sequence(
            FrameCodec.Encode(new Frame(0x20, new byte[] { 1, 2, 3, 4 })),
            FrameCodec.Encode(new Frame(0xA2))).ToArray();
        var parser = new FrameParser();
        var received = new List<Frame>();
        var pending = new List<byte>();
        foreach (byte b in bytes)
        {
            pending.Add(b);
            var buffer = new ReadOnlySequence<byte>(pending.ToArray());
            while (parser.TryRead(ref buffer, out Frame frame))
            {
                received.Add(frame);
            }
            pending = buffer.ToArray().ToList();
        }
        Assert.Equal([0x20, 0xA2], received.Select(f => f.Code));
    }

    [Fact]
    public void Oversized_payload_is_rejected_when_encoding()
    {
        Assert.Throws<ArgumentException>(() => FrameCodec.Encode(new Frame(0x10, new byte[FrameCodec.MaxPayloadLength + 1])));
    }

    [Fact]
    public void Image_header_round_trips_and_rejects_bad_input()
    {
        var bytes = new byte[ImageHeader.Size];
        new ImageHeader(1024, 768, 16, FrameKind.Dark, 7, 1024 * 768 * 2).Write(bytes);

        Assert.True(ImageHeader.TryParse(bytes, out ImageHeader header));
        Assert.Equal((1024, 768, 16, FrameKind.Dark, 7u), (header.Width, header.Height, header.BitsStored, header.Kind, header.FrameNumber));

        bytes[0] = (byte)'X';
        Assert.False(ImageHeader.TryParse(bytes, out _));
        Assert.False(ImageHeader.TryParse(new byte[5], out _));
    }
}
