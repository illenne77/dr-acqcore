namespace AcqCore.Dicom;

/// <summary>DICOM 상대(워크리스트 서버나 PACS)의 주소.</summary>
public sealed record DicomEndpoint(string Host, int Port, string CalledAeTitle, string CallingAeTitle = "ACQCORE");

/// <summary>워크리스트(Modality Worklist) 한 건.</summary>
public sealed record WorklistEntry
{
    public required string AccessionNumber { get; init; }
    public required string PatientId { get; init; }
    public required string PatientName { get; init; }
    public string PatientBirthDate { get; init; } = "";
    public string PatientSex { get; init; } = "";
    /// <summary>워크리스트가 준 값. 비어 있으면 저장할 때 새로 만든다.</summary>
    public string StudyInstanceUid { get; init; } = "";
    /// <summary>예약된 절차 설명. 예: "CHEST PA".</summary>
    public string ProcedureDescription { get; init; } = "";
}

/// <summary>DX 파일 하나를 만드는 데 필요한 것.</summary>
public sealed record DxImageInfo
{
    public required WorklistEntry Study { get; init; }
    public required int Width { get; init; }
    public required int Height { get; init; }
    /// <summary>16비트 처리 영상, 행 순서. 길이는 Width × Height.</summary>
    public required ushort[] Pixels { get; init; }
    public required double WindowCenter { get; init; }
    public required double WindowWidth { get; init; }
    /// <summary>
    /// 화소가 뒤집혀 있는지. false면 값이 클수록 X선이 많이 닿은 곳(공기가 밝음),
    /// true면 값이 클수록 X선이 덜 닿은 곳(뼈가 밝음, 흔한 임상 표시)이다.
    /// </summary>
    public bool Inverted { get; init; }
    public string BodyPart { get; init; } = "CHEST";
    public string ViewPosition { get; init; } = "PA";
    /// <summary>
    /// 화소가 디텍터에서 온 방향에서 얼마나 돌아가 있는지: 먼저 좌우로 뒤집고(FlipHorizontal),
    /// 그다음 시계 방향으로 90도씩 QuarterTurnsCw번. Pixels·Width·Height는 이미 돌린 뒤의 것이다.
    /// Patient Orientation을 맞추는 데 쓴다.
    /// </summary>
    public int QuarterTurnsCw { get; init; }
    public bool FlipHorizontal { get; init; }
    public double Kilovolts { get; init; }
    public double MilliampereSeconds { get; init; }
    /// <summary>디텍터 화소 간격(mm). 가상 디텍터의 값이다.</summary>
    public double PixelSpacingMm { get; init; } = 0.15;
    public DateTime AcquisitionTime { get; init; } = DateTime.Now;
    public int InstanceNumber { get; init; } = 1;
    /// <summary>적용한 처리 단계를 사람이 읽게 적은 것. Derivation Description에 들어간다.</summary>
    public string ProcessingDescription { get; init; } = "";
}

/// <summary>DICOM 전송이나 조회가 실패했다.</summary>
public sealed class DicomTransferException(string message, Exception? inner = null) : Exception(message, inner);
