using System.Buffers;
using System.Buffers.Binary;

namespace AcqCore.Devices.Protocol;

/// <summary>제어 채널의 프레임 하나. 형식은 docs/protocol.md에 있다.</summary>
public readonly record struct Frame(byte Code, ReadOnlyMemory<byte> Payload)
{
    public Frame(byte code) : this(code, ReadOnlyMemory<byte>.Empty) { }

    public bool IsEvent => Code >= MessageCodes.EventBase;
}

/// <summary>CRC-16/CCITT-FALSE (다항식 0x1021, 초깃값 0xFFFF).</summary>
public static class Crc16
{
    public static ushort Compute(ReadOnlySpan<byte> data, ushort seed = 0xFFFF)
    {
        ushort crc = seed;
        foreach (byte b in data)
        {
            crc ^= (ushort)(b << 8);
            for (int bit = 0; bit < 8; bit++)
            {
                crc = (crc & 0x8000) != 0 ? (ushort)((crc << 1) ^ 0x1021) : (ushort)(crc << 1);
            }
        }
        return crc;
    }
}

/// <summary>프레임을 바이트로 만든다: 시작(0xA5) | 길이(u16) | 코드 | 내용 | CRC-16. 모두 리틀 엔디언.</summary>
public static class FrameCodec
{
    public const byte StartByte = 0xA5;
    public const int MaxPayloadLength = 4096;
    public const int Overhead = 6; // 시작 1 + 길이 2 + 코드 1 + CRC 2

    public static byte[] Encode(Frame frame)
    {
        if (frame.Payload.Length > MaxPayloadLength)
        {
            throw new ArgumentException("프레임 내용이 너무 깁니다.", nameof(frame));
        }
        int length = 1 + frame.Payload.Length; // 코드 + 내용
        var bytes = new byte[Overhead + frame.Payload.Length];
        bytes[0] = StartByte;
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(1), (ushort)length);
        bytes[3] = frame.Code;
        frame.Payload.Span.CopyTo(bytes.AsSpan(4));
        ushort crc = Crc16.Compute(bytes.AsSpan(1, 2 + length)); // 길이부터 내용 끝까지
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(3 + length), crc);
        return bytes;
    }
}

/// <summary>
/// 바이트 흐름에서 프레임을 꺼낸다. 잘린 프레임은 더 올 때까지 기다리고,
/// 체크섬이 틀리거나 길이가 이상하면 시작 바이트 다음부터 다시 찾는다.
/// </summary>
public sealed class FrameParser
{
    /// <summary>체크섬이 틀려 버린 프레임 수.</summary>
    public long ChecksumErrors { get; private set; }

    /// <summary>프레임에 들지 못해 버린 바이트 수.</summary>
    public long DiscardedBytes { get; private set; }

    /// <summary>
    /// 프레임 하나를 꺼내면 true. buffer는 쓴 만큼 앞이 잘린다.
    /// false면 남은 buffer는 아직 완성되지 않은 프레임의 앞부분(또는 빈 것)이다.
    /// </summary>
    public bool TryRead(ref ReadOnlySequence<byte> buffer, out Frame frame)
    {
        frame = default;
        var reader = new SequenceReader<byte>(buffer);
        while (true)
        {
            long before = reader.Consumed;
            if (!reader.TryAdvanceTo(FrameCodec.StartByte, advancePastDelimiter: false))
            {
                DiscardedBytes += reader.Remaining;
                buffer = buffer.Slice(buffer.End);
                return false;
            }
            DiscardedBytes += reader.Consumed - before;

            SequencePosition frameStart = reader.Position;
            SequenceReader<byte> probe = reader;
            probe.Advance(1);
            if (!probe.TryReadLittleEndian(out short rawLength))
            {
                buffer = buffer.Slice(frameStart);
                return false;
            }
            int length = (ushort)rawLength;
            if (length < 1 || length > FrameCodec.MaxPayloadLength + 1)
            {
                reader.Advance(1);
                DiscardedBytes++;
                continue;
            }
            if (probe.Remaining < length + 2)
            {
                buffer = buffer.Slice(frameStart);
                return false;
            }

            var checked_ = new byte[2 + length]; // 길이 2바이트 + 코드 + 내용
            BinaryPrimitives.WriteUInt16LittleEndian(checked_, (ushort)length);
            probe.TryCopyTo(checked_.AsSpan(2));
            probe.Advance(length);
            probe.TryReadLittleEndian(out short rawCrc);
            if (Crc16.Compute(checked_) != (ushort)rawCrc)
            {
                ChecksumErrors++;
                reader.Advance(1);
                DiscardedBytes++;
                continue;
            }

            frame = new Frame(checked_[2], checked_.AsMemory(3));
            buffer = buffer.Slice(probe.Position);
            return true;
        }
    }
}
