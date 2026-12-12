using System.Text.Json;
using FellowOakDicom;
using FellowOakDicom.Network;
using FellowOakDicom.Network.Client;

namespace AcqCore.Dicom;

/// <summary>Modality Worklist C-FIND로 예약된 검사 목록을 받는다.</summary>
public static class WorklistClient
{
    public static async Task<IReadOnlyList<WorklistEntry>> QueryAsync(DicomEndpoint endpoint, CancellationToken cancellationToken = default)
    {
        var entries = new List<WorklistEntry>();
        DicomStatus? failure = null;
        DicomCFindRequest request = DicomCFindRequest.CreateWorklistQuery();
        // 받고 싶은 속성을 빈 값으로 넣는다.
        request.Dataset.AddOrUpdate(DicomTag.StudyInstanceUID, "");
        request.Dataset.AddOrUpdate(DicomTag.AccessionNumber, "");
        request.Dataset.AddOrUpdate(DicomTag.PatientBirthDate, "");
        request.Dataset.AddOrUpdate(DicomTag.PatientSex, "");
        request.Dataset.AddOrUpdate(DicomTag.RequestedProcedureDescription, "");
        request.OnResponseReceived = (_, response) =>
        {
            if (response.Status == DicomStatus.Pending && response.Dataset is not null)
            {
                entries.Add(ToEntry(response.Dataset));
            }
            else if (response.Status.State is DicomState.Failure or DicomState.Cancel)
            {
                failure = response.Status;
            }
        };
        try
        {
            IDicomClient client = DicomClientFactory.Create(endpoint.Host, endpoint.Port, false, endpoint.CallingAeTitle, endpoint.CalledAeTitle);
            await client.AddRequestAsync(request).ConfigureAwait(false);
            await client.SendAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            throw new DicomTransferException($"워크리스트 조회 실패 ({endpoint.Host}:{endpoint.Port}): {e.Message}", e);
        }
        if (failure is not null)
        {
            throw new DicomTransferException($"워크리스트 조회 실패: {failure}");
        }
        return entries;
    }

    private static WorklistEntry ToEntry(DicomDataset ds)
    {
        string description = ds.GetSingleValueOrDefault(DicomTag.RequestedProcedureDescription, "");
        if (description.Length == 0 && ds.TryGetSequence(DicomTag.ScheduledProcedureStepSequence, out DicomSequence steps) && steps.Items.Count > 0)
        {
            description = steps.Items[0].GetSingleValueOrDefault(DicomTag.ScheduledProcedureStepDescription, "");
        }
        return new WorklistEntry
        {
            AccessionNumber = ds.GetSingleValueOrDefault(DicomTag.AccessionNumber, ""),
            PatientId = ds.GetSingleValueOrDefault(DicomTag.PatientID, ""),
            PatientName = ds.GetSingleValueOrDefault(DicomTag.PatientName, ""),
            PatientBirthDate = ds.GetSingleValueOrDefault(DicomTag.PatientBirthDate, ""),
            PatientSex = ds.GetSingleValueOrDefault(DicomTag.PatientSex, ""),
            StudyInstanceUid = ds.GetSingleValueOrDefault(DicomTag.StudyInstanceUID, ""),
            ProcedureDescription = description,
        };
    }
}

/// <summary>C-STORE로 파일 하나를 보낸다.</summary>
public static class StoreClient
{
    /// <summary>성공이 아니면 <see cref="DicomTransferException"/>을 던진다.</summary>
    public static async Task SendAsync(DicomEndpoint endpoint, string path, CancellationToken cancellationToken = default)
    {
        DicomStatus? status = null;
        try
        {
            var request = new DicomCStoreRequest(path)
            {
                OnResponseReceived = (_, response) => status = response.Status,
            };
            IDicomClient client = DicomClientFactory.Create(endpoint.Host, endpoint.Port, false, endpoint.CallingAeTitle, endpoint.CalledAeTitle);
            await client.AddRequestAsync(request).ConfigureAwait(false);
            await client.SendAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            throw new DicomTransferException($"전송 실패 ({endpoint.Host}:{endpoint.Port}): {e.Message}", e);
        }
        if (status is null)
        {
            // 상대가 이 SOP Class나 전송 구문을 받지 않으면 응답 없이 끝난다.
            throw new DicomTransferException("전송 실패: 상대가 응답하지 않았습니다(SOP Class나 전송 구문을 받지 않음).");
        }
        if (status.State != DicomState.Success)
        {
            throw new DicomTransferException($"전송 실패: {status}");
        }
    }
}

/// <summary>
/// 보내지 못한 파일의 대기열. 목록을 파일(queue.json)로 남겨 앱을 다시 켜도 이어 보낸다.
/// </summary>
public sealed class SendQueue
{
    private readonly string _listPath;
    private readonly object _gate = new();
    private readonly List<string> _paths;

    public SendQueue(string directory)
    {
        Directory.CreateDirectory(directory);
        _listPath = Path.Combine(directory, "queue.json");
        _paths = Load();
    }

    public int Count
    {
        get { lock (_gate) { return _paths.Count; } }
    }

    public IReadOnlyList<string> Paths
    {
        get { lock (_gate) { return _paths.ToArray(); } }
    }

    public void Enqueue(string path)
    {
        lock (_gate)
        {
            if (!_paths.Contains(path, StringComparer.OrdinalIgnoreCase))
            {
                _paths.Add(path);
                Save();
            }
        }
    }

    /// <summary>
    /// 대기열의 파일을 차례로 보낸다. 성공한 것은 대기열에서 빼고, 실패하면 거기서 멈춘다.
    /// 없어진 파일은 대기열에서 뺀다. 보낸 건수를 돌려준다.
    /// </summary>
    public async Task<int> SendAllAsync(Func<string, Task> send)
    {
        int sent = 0;
        foreach (string path in Paths)
        {
            if (File.Exists(path))
            {
                try
                {
                    await send(path).ConfigureAwait(false);
                    sent++;
                }
                catch (DicomTransferException)
                {
                    break;
                }
            }
            lock (_gate)
            {
                _paths.Remove(path);
                Save();
            }
        }
        return sent;
    }

    private List<string> Load()
    {
        try
        {
            return File.Exists(_listPath)
                ? JsonSerializer.Deserialize<List<string>>(File.ReadAllText(_listPath)) ?? []
                : [];
        }
        catch (JsonException)
        {
            return []; // 깨진 목록은 버린다. 파일 자체는 저장 폴더에 남아 있다.
        }
    }

    private void Save()
    {
        string temp = _listPath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(_paths));
        File.Move(temp, _listPath, overwrite: true);
    }
}
