#pragma once

#include "CalibrationStore.h"
#include "ManagedImage.h"

namespace acq {
class Pipeline;
}

namespace AcqBridge {

/// <summary>단계별 켜기·끄기와 파라미터. 기본값은 엔진의 기본값과 같다.</summary>
public ref class PipelineOptions sealed {
public:
    PipelineOptions();

    property bool OffsetEnabled;
    property bool GainEnabled;
    property bool DefectEnabled;
    property bool DenoiseEnabled;
    property bool EnhanceEnabled;

    property int DenoiseDiameter;
    property double DenoiseSigmaColor;
    property double DenoiseSigmaSpace;

    property int EnhanceLevels;
    property double EnhanceDetailGain;
};

/// <summary>단계 하나가 끝났다는 알림.</summary>
public ref class StageProgressEventArgs sealed : System::EventArgs {
public:
    StageProgressEventArgs(int completed, int total, System::String^ stageName)
        : completed_(completed), total_(total), stageName_(stageName) {}

    property int Completed { int get() { return completed_; } }
    property int Total { int get() { return total_; } }
    property System::String^ StageName { System::String^ get() { return stageName_; } }

private:
    int completed_;
    int total_;
    System::String^ stageName_;
};

/// <summary>단계 이름과 걸린 시간.</summary>
public value struct StageTiming {
    property System::String^ Name;
    property double Milliseconds;
};

/// <summary>
/// 엔진의 처리 파이프라인(1~5단계). Process는 부른 스레드에서 동기로 돈다. 브리지는 스레드를 만들지 않는다.
/// 객체 하나를 여러 스레드에서 동시에 쓰지 않는다.
/// </summary>
public ref class ProcessingPipeline sealed {
public:
    ProcessingPipeline();
    ~ProcessingPipeline();

    /// <summary>다음 Process 호출에 쓸 설정. 범위 밖 값은 Process에서 BridgeException(InvalidArgument)이 된다.</summary>
    property PipelineOptions^ Options {
        PipelineOptions^ get() { return options_; }
    }

    /// <summary>
    /// input을 처리해 새 영상을 돌려준다. 돌려받은 영상은 호출한 쪽이 Dispose한다.
    /// calibration은 1~3단계가 모두 꺼져 있으면 null이어도 된다.
    /// 취소되면 OperationCanceledException, 엔진 오류는 BridgeException.
    /// </summary>
    ManagedImage^ Process(ManagedImage^ input, CalibrationStore^ calibration,
                          System::Threading::CancellationToken cancellationToken);
    ManagedImage^ Process(ManagedImage^ input, CalibrationStore^ calibration);

    /// <summary>마지막 Process에서 실제로 돈 단계와 걸린 시간.</summary>
    property System::Collections::Generic::IReadOnlyList<StageTiming>^ LastTimings {
        System::Collections::Generic::IReadOnlyList<StageTiming>^ get() { return timings_; }
    }

    /// <summary>
    /// 단계가 끝날 때마다 Process를 부른 스레드에서 올라온다. UI 스레드로 넘기는 것은 받는 쪽의 몫이다.
    /// 처리기가 예외를 던지면 처리를 멈추고 그 예외를 Process가 다시 던진다.
    /// </summary>
    event System::EventHandler<StageProgressEventArgs^>^ ProgressChanged;

internal:
    void RaiseProgress(int completed, int total, System::String^ stageName);

protected:
    !ProcessingPipeline();

private:
    acq::Pipeline* native_;
    PipelineOptions^ options_;
    System::Collections::Generic::IReadOnlyList<StageTiming>^ timings_;
};

} // namespace AcqBridge
