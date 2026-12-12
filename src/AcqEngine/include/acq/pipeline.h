#pragma once

#include <vector>

#include "acq/calibration.h"
#include "acq/image_buffer.h"

namespace acq {

// 단계별 켜기·끄기와 파라미터.
struct PipelineConfig {
    bool offsetEnabled = true;  // 1. 오프셋 보정(다크 프레임 빼기)
    bool gainEnabled = true;    // 2. 게인 보정(플랫 필드)
    bool defectEnabled = true;  // 3. 불량 화소 보정
    bool denoiseEnabled = true; // 4. 노이즈 저감(양방향 필터)
    bool enhanceEnabled = true; // 5. 다중 대역 대비 향상(라플라시안 피라미드)

    int denoiseDiameter = 5;          // 필터 창 지름(화소). 1..15
    double denoiseSigmaColor = 120.0; // 화소 값 차이에 대한 시그마(16비트 값 단위). > 0
    double denoiseSigmaSpace = 2.0;   // 거리에 대한 시그마(화소). > 0

    int enhanceLevels = 4;           // 피라미드 단 수. 1..8. 영상이 작으면 자동으로 줄인다
    double enhanceDetailGain = 1.5;  // 세부 대역에 곱하는 값. 1이면 원본 그대로. 0..10
};

// 진행률과 취소 확인. 엔진은 process()를 부른 스레드에서만 이 인터페이스를 부른다.
class IProgressSink {
public:
    virtual ~IProgressSink() = default;
    // 단계 하나가 끝날 때마다 불린다. completed는 끝난 단계 수, total은 켜진 단계 수.
    virtual void onStageCompleted(int completed, int total, const char* stageName) = 0;
    // 단계를 시작하기 전마다 불린다. true면 EngineError(Cancelled)로 멈춘다.
    virtual bool isCancelled() = 0;
};

struct StageTiming {
    const char* name;    // 프로그램이 끝날 때까지 유효한 문자열
    double milliseconds;
};

// 1~5단계를 차례로 돌려 16비트 처리 영상을 만든다.
// 객체 하나를 여러 스레드에서 동시에 쓰지 않는다.
class Pipeline {
public:
    const PipelineConfig& config() const noexcept { return config_; }
    // 파라미터가 범위 밖이면 EngineError(InvalidArgument).
    void setConfig(const PipelineConfig& config);

    // input을 처리해 output에 쓴다. output은 필요하면 다시 할당된다. input과 같은 객체여도 된다.
    // calibration은 호출 동안만 쓰고 보관하지 않는다. 1~3단계가 모두 꺼져 있으면 nullptr이어도 된다.
    // 오류: InvalidArgument(빈 입력), CalibrationMissing, SizeMismatch, Cancelled, Internal.
    void process(const ImageBuffer& input, ImageBuffer& output,
                 const CalibrationSet* calibration = nullptr, IProgressSink* sink = nullptr);

    // 마지막 process()에서 실제로 돈 단계와 걸린 시간.
    const std::vector<StageTiming>& lastTimings() const noexcept { return timings_; }

private:
    PipelineConfig config_;
    std::vector<StageTiming> timings_;
};

} // namespace acq
