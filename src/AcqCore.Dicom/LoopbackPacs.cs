using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text;
using FellowOakDicom;
using FellowOakDicom.Network;
using Microsoft.Extensions.Logging;

namespace AcqCore.Dicom;

/// <summary>
/// 시험과 시연에 쓰는 작은 DICOM 서버(SCP). 워크리스트 C-FIND에 답하고 C-STORE로 온 영상을 받는다.
/// 진짜 PACS가 아니다: 받은 것을 메모리에만 두고, 조회 조건은 보지 않고 목록 전체를 돌려준다.
/// </summary>
public sealed class LoopbackPacs : IDisposable
{
    private readonly IDicomServer _server;
    private readonly List<DicomDataset> _received = [];

    public LoopbackPacs(int port, IEnumerable<WorklistEntry> worklist, string aeTitle = "SIMPACS")
    {
        AeTitle = aeTitle;
        Worklist = worklist.ToArray();
        Port = port != 0 ? port : FreePort();
        _server = DicomServerFactory.Create<Service>(Port, userState: this);
    }

    public int Port { get; }
    public string AeTitle { get; }
    public IReadOnlyList<WorklistEntry> Worklist { get; }
    /// <summary>true로 두면 C-STORE를 실패로 답한다(전송 실패 시험용).</summary>
    public bool RejectStore { get; set; }

    public IReadOnlyList<DicomDataset> Received
    {
        get { lock (_received) { return _received.ToArray(); } }
    }

    /// <summary>영상을 하나 받을 때마다 올라온다. 아무 스레드에서나 올라온다.</summary>
    public event Action<DicomDataset>? Stored;
    public event Action<string>? Log;

    public DicomEndpoint Endpoint => new("127.0.0.1", Port, AeTitle);

    public void Dispose() => _server.Dispose();

    /// <summary>워크리스트 한 건을 C-FIND 응답(또는 Orthanc 워크리스트 파일)에 쓰는 데이터셋으로 만든다.</summary>
    public static DicomDataset ToWorklistDataset(WorklistEntry entry)
    {
        var step = new DicomDataset
        {
            { DicomTag.Modality, "DX" },
            { DicomTag.ScheduledStationAETitle, "ACQCORE" },
            { DicomTag.ScheduledProcedureStepStartDate, DateTime.Today },
            { DicomTag.ScheduledProcedureStepStartTime, "090000" },
            { DicomTag.ScheduledProcedureStepDescription, entry.ProcedureDescription },
            { DicomTag.ScheduledProcedureStepID, entry.AccessionNumber },
        };
        return new DicomDataset
        {
            { DicomTag.SpecificCharacterSet, "ISO_IR 192" },
            { DicomTag.AccessionNumber, entry.AccessionNumber },
            { DicomTag.PatientName, entry.PatientName },
            { DicomTag.PatientID, entry.PatientId },
            { DicomTag.PatientBirthDate, entry.PatientBirthDate },
            { DicomTag.PatientSex, entry.PatientSex },
            { DicomTag.StudyInstanceUID, entry.StudyInstanceUid },
            { DicomTag.RequestedProcedureDescription, entry.ProcedureDescription },
            { DicomTag.RequestedProcedureID, entry.AccessionNumber },
            new DicomSequence(DicomTag.ScheduledProcedureStepSequence, step),
        };
    }

    /// <summary>Orthanc 워크리스트 플러그인이 읽는 .wl 파일(DICOM Part 10)로 저장한다.</summary>
    public static void SaveWorklistFile(WorklistEntry entry, string path)
    {
        DicomDataset dataset = ToWorklistDataset(entry);
        // 워크리스트 데이터셋에는 SOP Class가 없어서, 빈 파일을 만들고 메타 정보를 직접 채운다.
        var file = new DicomFile();
        file.Dataset.Add(dataset);
        file.FileMetaInfo.MediaStorageSOPClassUID = DicomUID.ModalityWorklistInformationModelFind;
        file.FileMetaInfo.MediaStorageSOPInstanceUID = DicomUIDGenerator.GenerateDerivedFromUUID();
        file.FileMetaInfo.TransferSyntax = DicomTransferSyntax.ExplicitVRLittleEndian;
        file.Save(path);
    }

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private void OnStored(DicomDataset dataset)
    {
        lock (_received)
        {
            _received.Add(dataset);
        }
        Stored?.Invoke(dataset);
    }

    private void Write(string message) => Log?.Invoke(message);

    private sealed class Service(INetworkStream stream, Encoding fallbackEncoding, ILogger logger, DicomServiceDependencies dependencies)
        : DicomService(stream, fallbackEncoding, logger, dependencies), IDicomServiceProvider, IDicomCStoreProvider, IDicomCFindProvider
    {
        private LoopbackPacs Owner => (LoopbackPacs)UserState;

        public Task OnReceiveAssociationRequestAsync(DicomAssociation association)
        {
            foreach (DicomPresentationContext context in association.PresentationContexts)
            {
                // 비압축 전송 구문만 받는다.
                context.AcceptTransferSyntaxes(DicomTransferSyntax.ExplicitVRLittleEndian, DicomTransferSyntax.ImplicitVRLittleEndian);
            }
            Owner.Write($"PACS: {association.CallingAE} 연결");
            return SendAssociationAcceptAsync(association);
        }

        public Task OnReceiveAssociationReleaseRequestAsync() => SendAssociationReleaseResponseAsync();

        public void OnReceiveAbort(DicomAbortSource source, DicomAbortReason reason)
        {
        }

        public void OnConnectionClosed(Exception? exception)
        {
        }

        public Task<DicomCStoreResponse> OnCStoreRequestAsync(DicomCStoreRequest request)
        {
            if (Owner.RejectStore)
            {
                Owner.Write("PACS: 저장 거절(주입)");
                return Task.FromResult(new DicomCStoreResponse(request, DicomStatus.ProcessingFailure));
            }
            Owner.OnStored(request.Dataset);
            Owner.Write($"PACS: 영상 받음 ({request.Dataset.GetSingleValueOrDefault(DicomTag.AccessionNumber, "")}, " +
                        $"{request.Dataset.GetSingleValueOrDefault(DicomTag.Columns, (ushort)0)}×{request.Dataset.GetSingleValueOrDefault(DicomTag.Rows, (ushort)0)})");
            return Task.FromResult(new DicomCStoreResponse(request, DicomStatus.Success));
        }

        public Task OnCStoreRequestExceptionAsync(string tempFileName, Exception e) => Task.CompletedTask;

        public async IAsyncEnumerable<DicomCFindResponse> OnCFindRequestAsync(DicomCFindRequest request)
        {
            await Task.Yield();
            foreach (WorklistEntry entry in Owner.Worklist)
            {
                yield return new DicomCFindResponse(request, DicomStatus.Pending) { Dataset = ToWorklistDataset(entry) };
            }
            Owner.Write($"PACS: 워크리스트 {Owner.Worklist.Count}건 응답");
            yield return new DicomCFindResponse(request, DicomStatus.Success);
        }
    }
}
