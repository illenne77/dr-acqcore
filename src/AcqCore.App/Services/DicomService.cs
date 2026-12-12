using System.Text.Json;
using AcqCore.Dicom;

namespace AcqCore.App.Services;

/// <summary>DICOM 상대와 저장 폴더. 실행 파일 옆의 acqcore.json이 있으면 그 값을 쓴다.</summary>
public sealed record DicomSettings
{
    // 기본값은 시뮬레이터 창이 띄우는 가상 PACS다. Orthanc는 보통 4242번 포트, AE 제목 ORTHANC를 쓴다.
    public string Host { get; init; } = "127.0.0.1";
    public int Port { get; init; } = 47104;
    public string CalledAeTitle { get; init; } = "SIMPACS";
    public string CallingAeTitle { get; init; } = "ACQCORE";
    /// <summary>DX 파일과 전송 대기열을 두는 폴더.</summary>
    public string OutputDirectory { get; init; } = Path.Combine(AppContext.BaseDirectory, "data", "dicom");

    public DicomEndpoint Endpoint => new(Host, Port, CalledAeTitle, CallingAeTitle);

    public static DicomSettings LoadOrDefault(string path)
    {
        if (!File.Exists(path))
        {
            return new DicomSettings();
        }
        try
        {
            return JsonSerializer.Deserialize<DicomSettings>(File.ReadAllText(path),
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new DicomSettings();
        }
        catch (JsonException)
        {
            return new DicomSettings();
        }
    }
}

/// <summary>워크리스트의 절차 설명에서 촬영 부위·방향과 촬영 조건 기본값을 정한다. 값은 데모용이다.</summary>
public static class ProtocolTable
{
    public static StudyItem ToStudy(WorklistEntry entry)
    {
        string[] words = entry.ProcedureDescription.ToUpperInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        string bodyPart = words.Length > 0 ? words[0] : "CHEST";
        string view = words.Length > 1 ? words[1] : "PA";
        (double kilovolts, double mAs) = view switch
        {
            "AP" => (90.0, 6.3),
            "LAT" => (120.0, 12.5),
            _ => (110.0, 4.0),
        };
        return new StudyItem(entry.AccessionNumber, entry.PatientId, entry.PatientName, bodyPart, view, kilovolts, mAs,
            entry.StudyInstanceUid, entry.PatientBirthDate, entry.PatientSex);
    }

    public static WorklistEntry ToEntry(StudyItem study) => new()
    {
        AccessionNumber = study.AccessionNumber,
        PatientId = study.PatientId,
        PatientName = study.PatientName,
        PatientBirthDate = study.PatientBirthDate,
        PatientSex = study.PatientSex,
        StudyInstanceUid = study.StudyInstanceUid,
        ProcedureDescription = $"{study.BodyPart} {study.ViewPosition}",
    };
}

public sealed class DicomService : IDicomService
{
    private readonly DicomSettings _settings;
    private readonly SendQueue _queue;
    private readonly SemaphoreSlim _sending = new(1, 1); // 대기열은 한 번에 한 곳에서만 보낸다

    public DicomService(DicomSettings settings)
    {
        _settings = settings;
        _queue = new SendQueue(settings.OutputDirectory);
    }

    public int PendingCount => _queue.Count;

    public async Task<IReadOnlyList<StudyItem>> QueryWorklistAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            IReadOnlyList<WorklistEntry> entries = await WorklistClient.QueryAsync(_settings.Endpoint, cancellationToken).ConfigureAwait(false);
            return entries.Select(ProtocolTable.ToStudy).ToArray();
        }
        catch (DicomTransferException e)
        {
            throw new DicomUnavailableException(e.Message, e);
        }
    }

    public async Task<string> SaveAsync(DxSaveRequest request)
    {
        ushort[] pixels = request.Image.CopyPixels();
        WindowSetting window = request.Window;
        if (window.Invert)
        {
            // 화면에서 뒤집어 본 그대로 저장한다: 화소를 뒤집고 MONOCHROME2로 둔다(Presentation LUT는 쓰지 않는다).
            for (int i = 0; i < pixels.Length; i++)
            {
                pixels[i] = (ushort)(ushort.MaxValue - pixels[i]);
            }
            window = window with { Center = ushort.MaxValue - window.Center };
        }
        var info = new DxImageInfo
        {
            Study = ProtocolTable.ToEntry(request.Study),
            Width = request.Image.Width,
            Height = request.Image.Height,
            Pixels = pixels,
            WindowCenter = window.Center,
            WindowWidth = window.Width,
            Inverted = window.Invert,
            BodyPart = request.Study.BodyPart,
            ViewPosition = request.Study.ViewPosition,
            QuarterTurnsCw = request.Orientation.QuarterTurnsCw,
            FlipHorizontal = request.Orientation.FlipHorizontal,
            Kilovolts = request.Kilovolts,
            MilliampereSeconds = request.MilliampereSeconds,
            ProcessingDescription = string.Join(", ", request.Image.StageTimes.Select(t => t.Name)),
        };
        string name = $"{Sanitize(request.Study.AccessionNumber)}_{DateTime.Now:yyyyMMdd_HHmmss_fff}.dcm";
        string path = Path.Combine(_settings.OutputDirectory, name);
        await DxImageBuilder.SaveAsync(info, path).ConfigureAwait(false);
        return path;
    }

    public async Task<bool> SendAsync(string path)
    {
        await _sending.WaitAsync().ConfigureAwait(false);
        try
        {
            await StoreClient.SendAsync(_settings.Endpoint, path).ConfigureAwait(false);
            return true;
        }
        catch (DicomTransferException)
        {
            _queue.Enqueue(path);
            return false;
        }
        finally
        {
            _sending.Release();
        }
    }

    public async Task<int> RetryPendingAsync()
    {
        await _sending.WaitAsync().ConfigureAwait(false);
        try
        {
            return await _queue.SendAllAsync(path => StoreClient.SendAsync(_settings.Endpoint, path)).ConfigureAwait(false);
        }
        finally
        {
            _sending.Release();
        }
    }

    private static string Sanitize(string text)
    {
        char[] invalid = Path.GetInvalidFileNameChars();
        string clean = new(text.Select(c => invalid.Contains(c) ? '_' : c).ToArray());
        return clean.Length > 0 ? clean : "study";
    }
}
