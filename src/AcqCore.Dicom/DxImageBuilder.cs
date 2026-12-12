using System.Globalization;
using System.Runtime.InteropServices;
using FellowOakDicom;
using FellowOakDicom.Imaging;
using FellowOakDicom.IO.Buffer;

namespace AcqCore.Dicom;

/// <summary>
/// 처리한 16비트 영상을 Digital X-Ray Image(For Presentation)로 만든다.
/// 넣는 속성과 그 이유는 docs/dx-attributes.md에 표로 적었다.
/// 형식: Explicit VR Little Endian 비압축, MONOCHROME2, 16비트.
/// </summary>
public static class DxImageBuilder
{
    public const string Manufacturer = "dr-acqcore (demo)";
    public const string ModelName = "AcqCore Studio";

    /// <summary>View Position (0018,5101)의 정의된 용어. dciodvfy가 이 밖의 값을 경고한다.</summary>
    private static readonly HashSet<string> ViewPositionTerms = ["AP", "PA", "LL", "RL", "RLD", "LLD", "RLO", "LLO"];

    public static DicomDataset Build(DxImageInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);
        if (info.Width <= 0 || info.Height <= 0 || info.Pixels.Length != info.Width * info.Height)
        {
            throw new ArgumentException("화소 수가 너비 × 높이와 다릅니다.", nameof(info));
        }
        WorklistEntry study = info.Study;
        string studyUid = string.IsNullOrWhiteSpace(study.StudyInstanceUid)
            ? DicomUIDGenerator.GenerateDerivedFromUUID().UID
            : study.StudyInstanceUid;
        string date = info.AcquisitionTime.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        string time = info.AcquisitionTime.ToString("HHmmss", CultureInfo.InvariantCulture);

        var ds = new DicomDataset(DicomTransferSyntax.ExplicitVRLittleEndian);

        // SOP Common
        ds.Add(DicomTag.SpecificCharacterSet, "ISO_IR 192");
        ds.Add(DicomTag.SOPClassUID, DicomUID.DigitalXRayImageStorageForPresentation);
        ds.Add(DicomTag.SOPInstanceUID, DicomUIDGenerator.GenerateDerivedFromUUID());

        // Patient
        ds.Add(DicomTag.PatientName, study.PatientName);
        ds.Add(DicomTag.PatientID, study.PatientId);
        ds.Add(DicomTag.PatientBirthDate, study.PatientBirthDate);
        ds.Add(DicomTag.PatientSex, study.PatientSex);

        // General Study
        ds.Add(DicomTag.StudyInstanceUID, studyUid);
        ds.Add(DicomTag.StudyDate, date);
        ds.Add(DicomTag.StudyTime, time);
        ds.Add(DicomTag.ReferringPhysicianName, "");
        // DICOMDIR을 만들 때 쓰인다. 따로 받는 값이 없어 접수 번호를 쓴다(SH, 16자까지).
        ds.Add(DicomTag.StudyID, study.AccessionNumber.Length > 16 ? study.AccessionNumber[..16] : study.AccessionNumber);
        ds.Add(DicomTag.AccessionNumber, study.AccessionNumber);
        ds.Add(DicomTag.StudyDescription, study.ProcedureDescription);

        // General Series, DX Series
        ds.Add(DicomTag.Modality, "DX");
        ds.Add(DicomTag.SeriesInstanceUID, DicomUIDGenerator.GenerateDerivedFromUUID());
        ds.Add(DicomTag.SeriesNumber, 1);
        ds.Add(DicomTag.PresentationIntentType, "FOR PRESENTATION");

        // General Equipment
        ds.Add(DicomTag.Manufacturer, Manufacturer);
        ds.Add(DicomTag.ManufacturerModelName, ModelName);

        // General Image, DX Image
        ds.Add(DicomTag.ImageType, "DERIVED", "PRIMARY", "");
        ds.Add(DicomTag.InstanceNumber, info.InstanceNumber);
        ds.Add(DicomTag.ContentDate, date);
        ds.Add(DicomTag.ContentTime, time);
        ds.Add(DicomTag.AcquisitionDate, date);
        ds.Add(DicomTag.AcquisitionTime, time);
        ds.Add(DicomTag.PatientOrientation, PatientOrientationFor(info.ViewPosition, info.QuarterTurnsCw, info.FlipHorizontal));
        ds.Add(DicomTag.BurnedInAnnotation, "NO");
        ds.Add(DicomTag.LossyImageCompression, "00");
        ds.Add(DicomTag.PixelIntensityRelationship, "LIN");
        ds.Add(DicomTag.PixelIntensityRelationshipSign, (short)(info.Inverted ? -1 : 1));
        ds.Add(DicomTag.RescaleIntercept, 0m);
        ds.Add(DicomTag.RescaleSlope, 1m);
        ds.Add(DicomTag.RescaleType, "US");
        ds.Add(DicomTag.PresentationLUTShape, "IDENTITY");
        ds.Add(DicomTag.WindowCenter, (decimal)Math.Round(info.WindowCenter, 1));
        ds.Add(DicomTag.WindowWidth, (decimal)Math.Round(Math.Max(1.0, info.WindowWidth), 1));
        if (info.ProcessingDescription.Length > 0)
        {
            ds.Add(DicomTag.DerivationDescription, info.ProcessingDescription);
        }

        // DX Anatomy Imaged, DX Positioning
        ds.Add(DicomTag.ImageLaterality, "U");
        ds.Add(AnatomicRegion(info.BodyPart));
        ds.Add(DicomTag.BodyPartExamined, info.BodyPart);
        ds.Add(DicomTag.PositionerType, "NONE");
        // View Position에는 표준이 정한 용어만 쓴다. 워크리스트의 "LAT" 같은 값은 코드(View Code Sequence)로만 남긴다.
        if (ViewPositionTerms.Contains(info.ViewPosition.ToUpperInvariant()))
        {
            ds.Add(DicomTag.ViewPosition, info.ViewPosition.ToUpperInvariant());
        }
        if (ViewCode(info.ViewPosition) is { } view)
        {
            ds.Add(new DicomSequence(DicomTag.ViewCodeSequence, view));
        }

        // DX Detector
        ds.Add(DicomTag.DetectorType, "SCINTILLATOR");
        ds.Add(DicomTag.ImagerPixelSpacing, (decimal)info.PixelSpacingMm, (decimal)info.PixelSpacingMm);

        // X-Ray Acquisition
        if (info.Kilovolts > 0)
        {
            ds.Add(DicomTag.KVP, (decimal)info.Kilovolts);
        }
        if (info.MilliampereSeconds > 0)
        {
            ds.Add(DicomTag.ExposureInuAs, (int)Math.Round(info.MilliampereSeconds * 1000.0));
        }

        // Acquisition Context
        ds.Add(new DicomSequence(DicomTag.AcquisitionContextSequence));

        // Image Pixel
        ds.Add(DicomTag.PhotometricInterpretation, PhotometricInterpretation.Monochrome2.Value);
        ds.Add(DicomTag.BitsAllocated, (ushort)16); // 화소 데이터를 만들기 전에 있어야 한다
        DicomPixelData pixelData = DicomPixelData.Create(ds, true);
        pixelData.SamplesPerPixel = 1;
        pixelData.Width = (ushort)info.Width;
        pixelData.Height = (ushort)info.Height;
        pixelData.BitsStored = 16;
        pixelData.HighBit = 15;
        pixelData.PixelRepresentation = PixelRepresentation.Unsigned;
        pixelData.AddFrame(new MemoryByteBuffer(MemoryMarshal.AsBytes(info.Pixels.AsSpan()).ToArray()));
        // fo-dicom이 프레임을 더하며 넣는 Number of Frames는 DX IOD에 없는 속성이라 뺀다.
        ds.Remove(DicomTag.NumberOfFrames);
        return ds;
    }

    /// <summary>파일로 저장하고 SOP Instance UID를 돌려준다.</summary>
    public static async Task<string> SaveAsync(DxImageInfo info, string path)
    {
        DicomDataset dataset = Build(info);
        string? directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }
        await new DicomFile(dataset).SaveAsync(path).ConfigureAwait(false);
        return dataset.GetSingleValue<string>(DicomTag.SOPInstanceUID);
    }

    /// <summary>
    /// 부위 코드(DICOM PS3.16 CID 4031). 아는 부위는 흉부뿐이고, 모르는 부위는 빈 시퀀스로 둔다.
    /// </summary>
    private static DicomSequence AnatomicRegion(string bodyPart) => bodyPart.ToUpperInvariant() switch
    {
        "CHEST" => new DicomSequence(DicomTag.AnatomicRegionSequence, Code("816094009", "SCT", "Chest")),
        _ => new DicomSequence(DicomTag.AnatomicRegionSequence),
    };

    /// <summary>촬영 방향 코드(DICOM PS3.16 CID 4010). 모르는 방향이면 넣지 않는다.</summary>
    private static DicomDataset? ViewCode(string viewPosition) => viewPosition.ToUpperInvariant() switch
    {
        "PA" => Code("272479007", "SCT", "postero-anterior"),
        "AP" => Code("399348003", "SCT", "antero-posterior"),
        "LAT" => Code("399067008", "SCT", "lateral"),
        "LL" => Code("399173006", "SCT", "left lateral"),
        "RL" => Code("399198007", "SCT", "right lateral"),
        _ => null,
    };

    private static DicomDataset Code(string value, string scheme, string meaning) => new()
    {
        { DicomTag.CodeValue, value },
        { DicomTag.CodingSchemeDesignator, scheme },
        { DicomTag.CodeMeaning, meaning },
    };
    /// <summary>행 방향과 열 방향. 흉부 정면은 환자의 왼쪽이 영상 오른쪽에 온다.</summary>
    private static string[] PatientOrientation(string viewPosition) => viewPosition.ToUpperInvariant() switch
    {
        "PA" or "AP" => ["L", "F"],
        "LAT" or "LL" or "RL" => ["P", "F"],
        _ => ["L", "F"],
    };

    /// <summary>
    /// 영상을 돌리거나 뒤집은 뒤의 Patient Orientation (0020,0020).
    /// 첫 값은 행 방향(영상의 왼쪽 → 오른쪽), 둘째 값은 열 방향(위 → 아래)이 환자의 어느 쪽을 향하는지다.
    /// 적용 순서는 화소와 같다: 먼저 좌우 뒤집기, 그다음 시계 방향 90도씩 quarterTurnsCw번.
    /// </summary>
    public static string[] PatientOrientationFor(string viewPosition, int quarterTurnsCw, bool flipHorizontal)
    {
        string[] start = PatientOrientation(viewPosition);
        string row = start[0];
        string column = start[1];
        if (flipHorizontal)
        {
            row = Opposite(row);
        }
        for (int i = 0; i < ((quarterTurnsCw % 4) + 4) % 4; i++)
        {
            // 시계 방향 90도: 왼쪽 → 오른쪽은 돌리기 전의 아래 → 위, 위 → 아래는 돌리기 전의 왼쪽 → 오른쪽이다.
            (row, column) = (Opposite(column), row);
        }
        return [row, column];
    }

    private static string Opposite(string direction) => direction switch
    {
        "L" => "R",
        "R" => "L",
        "A" => "P",
        "P" => "A",
        "H" => "F",
        "F" => "H",
        _ => direction,
    };
}

/// <summary>DICOM 파일에서 16비트 흑백 화소를 읽는다. 시뮬레이터가 공개 영상을 바탕으로 쓸 때 부른다.</summary>
public static class DicomPixelReader
{
    public sealed record Gray16Image(int Width, int Height, ushort[] Pixels, int BitsStored, bool IsMonochrome1);

    public static Gray16Image ReadGray16(string path)
    {
        DicomDataset ds = DicomFile.Open(path).Dataset;
        DicomPixelData pixelData = DicomPixelData.Create(ds);
        if (pixelData.SamplesPerPixel != 1 || pixelData.BitsAllocated != 16 || pixelData.Syntax.IsEncapsulated)
        {
            throw new NotSupportedException("비압축 16비트 흑백 영상만 읽습니다.");
        }
        byte[] bytes = pixelData.GetFrame(0).Data;
        var pixels = new ushort[pixelData.Width * pixelData.Height];
        MemoryMarshal.Cast<byte, ushort>(bytes.AsSpan(0, pixels.Length * 2)).CopyTo(pixels);
        bool monochrome1 = pixelData.PhotometricInterpretation == PhotometricInterpretation.Monochrome1;
        return new Gray16Image(pixelData.Width, pixelData.Height, pixels, pixelData.BitsStored, monochrome1);
    }
}
