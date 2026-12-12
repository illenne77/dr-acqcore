using AcqCore.Dicom;
using FellowOakDicom;

namespace AcqCore.Simulators;

/// <summary>시연용 자료: 가상 PACS의 워크리스트와, 내려받은 공개 영상의 위치.</summary>
public static class SampleData
{
    /// <summary>tools/Get-TestData.ps1이 내려받는 곳(저장소 기준).</summary>
    public const string SourceImageRelativePath = @"testdata\downloaded\chest.dcm";

    /// <summary>가상 PACS가 돌려주는 워크리스트. 이름은 모두 지어낸 것이다.</summary>
    public static IReadOnlyList<WorklistEntry> Worklist() =>
    [
        Entry("ACC-1001", "DEMO-101", "DEMO^DELTA", "19700101", "F", "CHEST PA"),
        Entry("ACC-1002", "DEMO-102", "DEMO^ECHO", "19850615", "M", "CHEST AP"),
        Entry("ACC-1003", "DEMO-103", "DEMO^FOXTROT", "19921130", "O", "CHEST LAT"),
        Entry("ACC-1004", "DEMO-104", "DEMO^GOLF", "20010320", "F", "CHEST PA"),
    ];

    /// <summary>실행 파일 폴더에서 위로 올라가며 내려받은 공개 영상을 찾는다. 없으면 null.</summary>
    public static string? FindSourceImage()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        for (int depth = 0; directory is not null && depth < 8; depth++, directory = directory.Parent)
        {
            string candidate = Path.Combine(directory.FullName, SourceImageRelativePath);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }
        return null;
    }

    /// <summary>Orthanc 워크리스트 플러그인이 읽는 .wl 파일을 폴더에 쓴다. 쓴 파일 수를 돌려준다.</summary>
    public static int WriteWorklistFiles(string directory)
    {
        Directory.CreateDirectory(directory);
        IReadOnlyList<WorklistEntry> entries = Worklist();
        foreach (WorklistEntry entry in entries)
        {
            LoopbackPacs.SaveWorklistFile(entry, Path.Combine(directory, entry.AccessionNumber + ".wl"));
        }
        return entries.Count;
    }

    private static WorklistEntry Entry(string accession, string id, string name, string birthDate, string sex, string procedure) => new()
    {
        AccessionNumber = accession,
        PatientId = id,
        PatientName = name,
        PatientBirthDate = birthDate,
        PatientSex = sex,
        StudyInstanceUid = DicomUIDGenerator.GenerateDerivedFromUUID().UID,
        ProcedureDescription = procedure,
    };
}
