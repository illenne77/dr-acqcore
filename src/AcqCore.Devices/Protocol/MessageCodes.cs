using System.Buffers.Binary;

namespace AcqCore.Devices.Protocol;

/// <summary>
/// 이 데모용으로 새로 정한 메시지 코드. 실제 제조사 프로토콜과 무관하다.
/// 요청 코드에 0x40을 더한 것이 응답 코드이고, 0x80 이상은 장비가 스스로 보내는 이벤트다.
/// </summary>
public static class MessageCodes
{
    public const byte ResponseBit = 0x40;
    public const byte EventBase = 0x80;

    // 공통
    public const byte GetStatus = 0x01;

    // 디텍터 요청
    public const byte DetectorPrepare = 0x10;
    public const byte DetectorArm = 0x11;
    public const byte DetectorAcquireDark = 0x12;

    // 제너레이터 요청
    public const byte GeneratorSetTechnique = 0x20; // 내용: kV×10 (u16), mAs×10 (u16)
    public const byte GeneratorPrep = 0x21;
    public const byte GeneratorExpose = 0x22;

    // 디텍터 이벤트
    public const byte DetectorReady = 0x90;
    public const byte DetectorImageStart = 0x91; // 내용: 프레임 번호 (u32), 종류 (u8)
    public const byte DetectorImageEnd = 0x92;   // 내용: 프레임 번호 (u32)
    public const byte DetectorError = 0x9F;      // 내용: 오류 코드 (u8)

    // 제너레이터 이벤트
    public const byte GeneratorReady = 0xA0;
    public const byte GeneratorExposureStart = 0xA1;
    public const byte GeneratorExposureEnd = 0xA2;
    public const byte GeneratorInterlock = 0xAF; // 내용: 인터록 코드 (u8)

    public static byte ResponseTo(byte requestCode) => (byte)(requestCode | ResponseBit);
}

/// <summary>응답 내용의 첫 바이트.</summary>
public enum ResultCode : byte
{
    Ok = 0,
    InvalidState = 1,
    BadArgument = 2,
    UnknownCommand = 3,
}

public enum FrameKind : byte
{
    Exposure = 0,
    Dark = 1,
}

/// <summary>영상 채널의 머리 20바이트: "AIMG" | 너비 u16 | 높이 u16 | 비트 수 u8 | 종류 u8 | 예약 u16 | 프레임 번호 u32 | 화소 바이트 수 u32.</summary>
public readonly record struct ImageHeader(int Width, int Height, int BitsStored, FrameKind Kind, uint FrameNumber, uint PayloadBytes)
{
    public const int Size = 20;
    private static ReadOnlySpan<byte> Magic => "AIMG"u8;

    public void Write(Span<byte> destination)
    {
        Magic.CopyTo(destination);
        BinaryPrimitives.WriteUInt16LittleEndian(destination[4..], (ushort)Width);
        BinaryPrimitives.WriteUInt16LittleEndian(destination[6..], (ushort)Height);
        destination[8] = (byte)BitsStored;
        destination[9] = (byte)Kind;
        BinaryPrimitives.WriteUInt16LittleEndian(destination[10..], 0);
        BinaryPrimitives.WriteUInt32LittleEndian(destination[12..], FrameNumber);
        BinaryPrimitives.WriteUInt32LittleEndian(destination[16..], PayloadBytes);
    }

    public static bool TryParse(ReadOnlySpan<byte> source, out ImageHeader header)
    {
        header = default;
        if (source.Length < Size || !source[..4].SequenceEqual(Magic))
        {
            return false;
        }
        int width = BinaryPrimitives.ReadUInt16LittleEndian(source[4..]);
        int height = BinaryPrimitives.ReadUInt16LittleEndian(source[6..]);
        uint payloadBytes = BinaryPrimitives.ReadUInt32LittleEndian(source[16..]);
        if (width == 0 || height == 0 || payloadBytes != (uint)(width * height * 2) || source[9] > 1)
        {
            return false;
        }
        header = new ImageHeader(width, height, source[8], (FrameKind)source[9],
            BinaryPrimitives.ReadUInt32LittleEndian(source[12..]), payloadBytes);
        return true;
    }
}
