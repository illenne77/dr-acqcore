using FellowOakDicom;
using FellowOakDicom.Imaging;

namespace AcqCore.Dicom.Tests;

internal static class Sample
{
    public static readonly WorklistEntry Entry = new()
    {
        AccessionNumber = "ACC-T1",
        PatientId = "ID-T1",
        PatientName = "TEST^ONE",
        PatientBirthDate = "19800101",
        PatientSex = "O",
        StudyInstanceUid = "1.2.826.0.1.3680043.8.498.1",
        ProcedureDescription = "CHEST PA",
    };

    public static DxImageInfo Image(int width = 8, int height = 6)
    {
        var pixels = new ushort[width * height];
        for (int i = 0; i < pixels.Length; i++)
        {
            pixels[i] = (ushort)(i * 1000);
        }
        return new DxImageInfo
        {
            Study = Entry,
            Width = width,
            Height = height,
            Pixels = pixels,
            WindowCenter = 20000,
            WindowWidth = 30000,
            Kilovolts = 110,
            MilliampereSeconds = 4,
            ProcessingDescription = "offset, gain, defect, denoise, enhance",
        };
    }

    public static string TempDirectory()
    {
        string path = Path.Combine(Path.GetTempPath(), "acqcore-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
}

public class DxImageBuilderTests
{
    /// <summary>docs/dx-attributes.md의 표에서 Type 1과 2인 속성. 값이 비어도 되는 것(Type 2)은 있기만 하면 된다.</summary>
    public static TheoryData<string> RequiredTags => new()
    {
        "SOPClassUID", "SOPInstanceUID", "PatientName", "PatientID", "PatientBirthDate", "PatientSex",
        "StudyInstanceUID", "StudyDate", "StudyTime", "ReferringPhysicianName", "StudyID", "AccessionNumber",
        "Modality", "SeriesInstanceUID", "SeriesNumber", "PresentationIntentType", "Manufacturer",
        "ImageType", "InstanceNumber", "PatientOrientation", "BurnedInAnnotation", "LossyImageCompression",
        "PixelIntensityRelationship", "PixelIntensityRelationshipSign", "RescaleIntercept", "RescaleSlope", "RescaleType",
        "PresentationLUTShape", "WindowCenter", "WindowWidth", "ImageLaterality", "AnatomicRegionSequence",
        "PositionerType", "ViewCodeSequence", "DetectorType", "ImagerPixelSpacing", "AcquisitionContextSequence",
        "SamplesPerPixel", "PhotometricInterpretation", "Rows", "Columns", "BitsAllocated", "BitsStored", "HighBit",
        "PixelRepresentation", "PixelData",
    };

    [Theory]
    [MemberData(nameof(RequiredTags))]
    public void Dataset_has_the_required_DX_attribute(string keyword)
    {
        DicomDataset ds = DxImageBuilder.Build(Sample.Image());
        DicomTag tag = DicomDictionary.Default[keyword];
        Assert.True(ds.Contains(tag), $"{keyword} 없음");
    }

    [Fact]
    public void Dataset_is_a_DX_for_presentation_image_in_the_expected_format()
    {
        DicomDataset ds = DxImageBuilder.Build(Sample.Image());

        Assert.Equal(DicomUID.DigitalXRayImageStorageForPresentation, ds.GetSingleValue<DicomUID>(DicomTag.SOPClassUID));
        Assert.Equal(DicomTransferSyntax.ExplicitVRLittleEndian, ds.InternalTransferSyntax);
        Assert.Equal("DX", ds.GetString(DicomTag.Modality));
        Assert.Equal("FOR PRESENTATION", ds.GetString(DicomTag.PresentationIntentType));
        Assert.Equal("MONOCHROME2", ds.GetString(DicomTag.PhotometricInterpretation));
        Assert.Equal("IDENTITY", ds.GetString(DicomTag.PresentationLUTShape));
        Assert.Equal(16, ds.GetSingleValue<ushort>(DicomTag.BitsAllocated));
        Assert.Equal(16, ds.GetSingleValue<ushort>(DicomTag.BitsStored));
        Assert.Equal(15, ds.GetSingleValue<ushort>(DicomTag.HighBit)); // High Bit = Bits Stored − 1
        Assert.Equal(0, ds.GetSingleValue<ushort>(DicomTag.PixelRepresentation));
        Assert.Equal(1.0, ds.GetSingleValue<double>(DicomTag.RescaleSlope));
        Assert.Equal(0.0, ds.GetSingleValue<double>(DicomTag.RescaleIntercept));
    }

    [Fact]
    public void Worklist_values_and_technique_go_into_the_tags()
    {
        DicomDataset ds = DxImageBuilder.Build(Sample.Image());

        Assert.Equal("TEST^ONE", ds.GetString(DicomTag.PatientName));
        Assert.Equal("ID-T1", ds.GetString(DicomTag.PatientID));
        Assert.Equal("ACC-T1", ds.GetString(DicomTag.AccessionNumber));
        Assert.Equal(Sample.Entry.StudyInstanceUid, ds.GetString(DicomTag.StudyInstanceUID));
        Assert.Equal(110.0, ds.GetSingleValue<double>(DicomTag.KVP));
        Assert.Equal(4000, ds.GetSingleValue<int>(DicomTag.ExposureInuAs));
        Assert.Equal(20000.0, ds.GetSingleValue<double>(DicomTag.WindowCenter));
        Assert.Equal(30000.0, ds.GetSingleValue<double>(DicomTag.WindowWidth));
        Assert.Equal("CHEST", ds.GetString(DicomTag.BodyPartExamined));
        Assert.Equal("PA", ds.GetString(DicomTag.ViewPosition));
    }

    /// <summary>dciodvfy가 지적한 것들: 부위·방향 코드, Positioner Type, Study ID, DX IOD에 없는 Number of Frames.</summary>
    [Fact]
    public void Dataset_carries_the_codes_dciodvfy_asks_for()
    {
        DicomDataset ds = DxImageBuilder.Build(Sample.Image());

        DicomDataset region = Assert.Single(ds.GetSequence(DicomTag.AnatomicRegionSequence).Items);
        Assert.Equal("816094009", region.GetString(DicomTag.CodeValue)); // PS3.16 CID 4031 Chest
        Assert.Equal("SCT", region.GetString(DicomTag.CodingSchemeDesignator));
        DicomDataset view = Assert.Single(ds.GetSequence(DicomTag.ViewCodeSequence).Items);
        Assert.Equal("272479007", view.GetString(DicomTag.CodeValue)); // PS3.16 CID 4010 postero-anterior
        Assert.Equal("NONE", ds.GetString(DicomTag.PositionerType));
        Assert.Equal("ACC-T1", ds.GetString(DicomTag.StudyID));
        Assert.False(ds.Contains(DicomTag.NumberOfFrames));
    }

    [Fact]
    public void A_view_that_is_not_a_defined_term_is_kept_only_as_a_code()
    {
        DicomDataset ds = DxImageBuilder.Build(Sample.Image() with { ViewPosition = "LAT" });

        Assert.False(ds.Contains(DicomTag.ViewPosition)); // "LAT"는 View Position의 정의된 용어가 아니다
        DicomDataset view = Assert.Single(ds.GetSequence(DicomTag.ViewCodeSequence).Items);
        Assert.Equal("399067008", view.GetString(DicomTag.CodeValue)); // PS3.16 CID 4010 lateral
    }

    [Fact]
    public void Series_and_instance_UIDs_are_new_2_25_UIDs_each_time()
    {
        DicomDataset a = DxImageBuilder.Build(Sample.Image());
        DicomDataset b = DxImageBuilder.Build(Sample.Image());

        Assert.StartsWith("2.25.", a.GetString(DicomTag.SOPInstanceUID));
        Assert.StartsWith("2.25.", a.GetString(DicomTag.SeriesInstanceUID));
        Assert.NotEqual(a.GetString(DicomTag.SOPInstanceUID), b.GetString(DicomTag.SOPInstanceUID));
    }

    [Fact]
    public void Missing_study_UID_is_generated()
    {
        DxImageInfo info = Sample.Image() with { Study = Sample.Entry with { StudyInstanceUid = "" } };
        Assert.StartsWith("2.25.", DxImageBuilder.Build(info).GetString(DicomTag.StudyInstanceUID));
    }

    [Fact]
    public void Wrong_pixel_count_is_rejected()
    {
        DxImageInfo info = Sample.Image() with { Width = 9 };
        Assert.Throws<ArgumentException>(() => DxImageBuilder.Build(info));
    }

    [Fact]
    public async Task Saved_file_reads_back_with_the_same_pixels()
    {
        string directory = Sample.TempDirectory();
        try
        {
            DxImageInfo info = Sample.Image(7, 5); // 홀수 크기
            string path = Path.Combine(directory, "a.dcm");
            string uid = await DxImageBuilder.SaveAsync(info, path);

            DicomFile file = await DicomFile.OpenAsync(path);
            Assert.Equal(uid, file.FileMetaInfo.MediaStorageSOPInstanceUID.UID);
            Assert.Equal(DicomTransferSyntax.ExplicitVRLittleEndian, file.FileMetaInfo.TransferSyntax);
            DicomPixelReader.Gray16Image read = DicomPixelReader.ReadGray16(path);
            Assert.Equal((7, 5), (read.Width, read.Height));
            Assert.Equal(info.Pixels, read.Pixels);
            Assert.False(read.IsMonochrome1);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }
}

public class DicomNetworkTests
{
    [Fact]
    public async Task Worklist_query_returns_the_entries_of_the_server()
    {
        using var pacs = new LoopbackPacs(0, [Sample.Entry, Sample.Entry with { AccessionNumber = "ACC-T2", ProcedureDescription = "CHEST LAT" }]);

        IReadOnlyList<WorklistEntry> entries = await WorklistClient.QueryAsync(pacs.Endpoint);

        Assert.Equal(2, entries.Count);
        Assert.Equal(Sample.Entry, entries[0]);
        Assert.Equal("CHEST LAT", entries[1].ProcedureDescription);
    }

    [Fact]
    public async Task Worklist_query_fails_with_a_transfer_exception_when_no_server_listens()
    {
        using var pacs = new LoopbackPacs(0, []);
        DicomEndpoint endpoint = pacs.Endpoint;
        pacs.Dispose();

        await Assert.ThrowsAsync<DicomTransferException>(() => WorklistClient.QueryAsync(endpoint));
    }

    [Fact]
    public async Task Store_sends_the_file_uncompressed_with_its_pixels()
    {
        string directory = Sample.TempDirectory();
        try
        {
            using var pacs = new LoopbackPacs(0, []);
            DxImageInfo info = Sample.Image();
            string path = Path.Combine(directory, "a.dcm");
            string uid = await DxImageBuilder.SaveAsync(info, path);

            await StoreClient.SendAsync(pacs.Endpoint, path);

            DicomDataset received = Assert.Single(pacs.Received);
            Assert.Equal(uid, received.GetString(DicomTag.SOPInstanceUID));
            // 전송 구문 협상 뒤에도 화소가 비압축으로 그대로 간다.
            Assert.False(received.InternalTransferSyntax.IsEncapsulated);
            byte[] bytes = DicomPixelData.Create(received).GetFrame(0).Data;
            Assert.Equal(info.Pixels.Length * 2, bytes.Length);
            Assert.Equal(info.Pixels[5], BitConverter.ToUInt16(bytes, 10));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task Store_failure_status_becomes_a_transfer_exception()
    {
        string directory = Sample.TempDirectory();
        try
        {
            using var pacs = new LoopbackPacs(0, []) { RejectStore = true };
            string path = Path.Combine(directory, "a.dcm");
            await DxImageBuilder.SaveAsync(Sample.Image(), path);

            await Assert.ThrowsAsync<DicomTransferException>(() => StoreClient.SendAsync(pacs.Endpoint, path));
            Assert.Empty(pacs.Received);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void Worklist_file_for_Orthanc_reads_back()
    {
        string directory = Sample.TempDirectory();
        try
        {
            string path = Path.Combine(directory, "a.wl");
            LoopbackPacs.SaveWorklistFile(Sample.Entry, path);

            DicomDataset ds = DicomFile.Open(path).Dataset;
            Assert.Equal("ACC-T1", ds.GetString(DicomTag.AccessionNumber));
            Assert.Equal("DX", ds.GetSequence(DicomTag.ScheduledProcedureStepSequence).Items[0].GetString(DicomTag.Modality));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }
}

public class SendQueueTests
{
    [Fact]
    public async Task Failed_send_stays_in_the_queue_and_survives_reopening()
    {
        string directory = Sample.TempDirectory();
        try
        {
            string a = Path.Combine(directory, "a.dcm");
            string b = Path.Combine(directory, "b.dcm");
            File.WriteAllText(a, "a");
            File.WriteAllText(b, "b");
            var queue = new SendQueue(directory);
            queue.Enqueue(a);
            queue.Enqueue(b);
            queue.Enqueue(a); // 같은 파일은 한 번만

            int sent = await queue.SendAllAsync(_ => throw new DicomTransferException("서버 없음"));
            Assert.Equal(0, sent);
            Assert.Equal(2, queue.Count);

            // 앱을 다시 켠 것처럼 새로 연다.
            var reopened = new SendQueue(directory);
            Assert.Equal([a, b], reopened.Paths);

            var order = new List<string>();
            sent = await reopened.SendAllAsync(path => { order.Add(path); return Task.CompletedTask; });
            Assert.Equal(2, sent);
            Assert.Equal([a, b], order);
            Assert.Equal(0, new SendQueue(directory).Count);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task Sending_stops_at_the_first_failure_and_keeps_the_rest()
    {
        string directory = Sample.TempDirectory();
        try
        {
            string a = Path.Combine(directory, "a.dcm");
            string b = Path.Combine(directory, "b.dcm");
            File.WriteAllText(a, "a");
            File.WriteAllText(b, "b");
            var queue = new SendQueue(directory);
            queue.Enqueue(a);
            queue.Enqueue(b);

            int sent = await queue.SendAllAsync(path =>
                path == b ? throw new DicomTransferException("거절") : Task.CompletedTask);

            Assert.Equal(1, sent);
            Assert.Equal([b], queue.Paths);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task Files_that_no_longer_exist_are_dropped_from_the_queue()
    {
        string directory = Sample.TempDirectory();
        try
        {
            var queue = new SendQueue(directory);
            queue.Enqueue(Path.Combine(directory, "gone.dcm"));

            int sent = await queue.SendAllAsync(_ => Task.CompletedTask);

            Assert.Equal(0, sent);
            Assert.Equal(0, queue.Count);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task Queued_file_is_delivered_once_the_server_accepts_again()
    {
        string directory = Sample.TempDirectory();
        try
        {
            using var pacs = new LoopbackPacs(0, []) { RejectStore = true };
            string path = Path.Combine(directory, "a.dcm");
            await DxImageBuilder.SaveAsync(Sample.Image(), path);
            var queue = new SendQueue(directory);
            queue.Enqueue(path);

            Assert.Equal(0, await queue.SendAllAsync(p => StoreClient.SendAsync(pacs.Endpoint, p)));
            pacs.RejectStore = false;
            Assert.Equal(1, await queue.SendAllAsync(p => StoreClient.SendAsync(pacs.Endpoint, p)));

            Assert.Single(pacs.Received);
            Assert.Equal(0, queue.Count);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }
}
