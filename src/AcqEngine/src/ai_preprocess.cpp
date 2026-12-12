#include "acq/ai_preprocess.h"

#include <algorithm>
#include <cmath>
#include <cstdint>

#include <opencv2/core.hpp>
#include <opencv2/imgproc.hpp>

#include "acq/error.h"

namespace acq {

namespace {

constexpr int kMaxAiSize = 4096;
constexpr double kAiRange = 1024.0; // 모델 입력의 범위는 [-1024, 1024]

} // namespace

void aiPreprocess(const ImageBuffer& source, const AiInputSpec& spec, float* out, std::size_t outCount) {
    if (source.empty()) {
        throw EngineError(ErrorCode::InvalidArgument, "전처리할 영상이 비어 있습니다.");
    }
    if (spec.size < 1 || spec.size > kMaxAiSize) {
        throw EngineError(ErrorCode::InvalidArgument, "AI 입력 크기는 1 이상 4096 이하여야 합니다.");
    }
    if (!std::isfinite(spec.low) || !std::isfinite(spec.high) || !(spec.high > spec.low)) {
        throw EngineError(ErrorCode::InvalidArgument, "AI 입력의 high는 low보다 커야 합니다.");
    }
    const std::size_t expected = static_cast<std::size_t>(spec.size) * static_cast<std::size_t>(spec.size);
    if (out == nullptr || outCount != expected) {
        throw EngineError(ErrorCode::InvalidArgument, "AI 입력 버퍼의 크기가 size * size와 다릅니다.");
    }

    // 1) 가운데 정사각형. 시작 위치는 TorchXRayVision의 XRayCenterCrop과 같은 식이다.
    const int side = std::min(source.width(), source.height());
    const int startX = source.width() / 2 - side / 2;
    const int startY = source.height() / 2 - side / 2;
    const cv::Mat whole(source.height(), source.width(), CV_16UC1,
                        const_cast<std::uint16_t*>(source.data()), source.strideBytes());
    const cv::Mat cropped = whole(cv::Rect(startX, startY, side, side));

    // 2) [low, high] → [-1024, 1024]. 한 번의 선형 변환으로 쓴다: value * scale + shift.
    double scale = 2.0 * kAiRange / (spec.high - spec.low);
    double shift = -spec.low * scale - kAiRange;
    if (spec.invert) {
        scale = -scale;
        shift = -shift;
    }
    cv::Mat normalized;
    cropped.convertTo(normalized, CV_32F, scale, shift);
    cv::max(normalized, -kAiRange, normalized);
    cv::min(normalized, kAiRange, normalized);

    // 3) size × size로. 호출자의 버퍼에 바로 쓴다.
    cv::Mat result(spec.size, spec.size, CV_32F, out);
    cv::resize(normalized, result, cv::Size(spec.size, spec.size), 0.0, 0.0, cv::INTER_AREA);
    if (result.data != reinterpret_cast<const uchar*>(out)) {
        // OpenCV가 버퍼를 다시 잡았다면 크기가 어긋난 것이다. 생길 수 없지만 조용히 넘기지 않는다.
        throw EngineError(ErrorCode::Internal, "AI 입력을 버퍼에 쓰지 못했습니다.");
    }
}

} // namespace acq
