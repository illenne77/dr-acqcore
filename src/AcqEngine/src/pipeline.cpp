#include "acq/pipeline.h"

#include <algorithm>
#include <chrono>
#include <cmath>

#include <opencv2/core.hpp>
#include <opencv2/imgproc.hpp>

#include "acq/error.h"

namespace acq {

namespace {

// ImageBuffer의 메모리를 그대로 보는 cv::Mat(복사 없음). 읽기 전용으로만 쓴다.
cv::Mat viewOf(const ImageBuffer& buffer) {
    return cv::Mat(buffer.height(), buffer.width(), CV_16UC1,
                   const_cast<std::uint16_t*>(buffer.data()), buffer.strideBytes());
}

cv::Mat toFloat(const ImageBuffer& buffer) {
    cv::Mat result;
    viewOf(buffer).convertTo(result, CV_32F);
    return result;
}

// 1. 오프셋 보정: 다크 프레임을 빼고 음수는 0으로 자른다.
void applyOffset(cv::Mat& image, const CalibrationSet& calibration) {
    image -= toFloat(calibration.dark());
    cv::max(image, 0.0, image);
}

// 2. 게인 보정: 화소마다 (플랫의 평균 / 그 화소의 플랫 값)을 곱한다.
//    다크가 있으면 플랫에서도 다크를 뺀다. 플랫 값이 1 이하인 화소는 그대로 둔다(불량 화소 보정의 몫).
void applyGain(cv::Mat& image, const CalibrationSet& calibration) {
    cv::Mat flat = toFloat(calibration.flat());
    if (calibration.hasDark()) {
        flat -= toFloat(calibration.dark());
    }
    const cv::Mat valid = flat > 1.0;
    if (cv::countNonZero(valid) == 0) {
        throw EngineError(ErrorCode::InvalidArgument, "플랫 프레임에 쓸 수 있는 화소가 없습니다.");
    }
    const double mean = cv::mean(flat, valid)[0];
    flat.setTo(mean, ~valid); // 0으로 나누지 않게, 못 쓰는 화소의 게인을 1로 만든다
    cv::Mat gain;
    cv::divide(mean, flat, gain);
    cv::multiply(image, gain, image);
}

// 3. 불량 화소 보정: 주변의 정상 화소 평균으로 채운다. 3x3에 정상 화소가 없으면 창을 7x7까지 넓힌다.
void applyDefects(cv::Mat& image, const CalibrationSet& calibration) {
    const std::vector<std::uint8_t>& map = calibration.defectMap();
    const int width = image.cols;
    const int height = image.rows;
    const cv::Mat source = image.clone();
    for (int y = 0; y < height; ++y) {
        const std::uint8_t* mapRow = map.data() + static_cast<std::size_t>(y) * static_cast<std::size_t>(width);
        float* out = image.ptr<float>(y);
        for (int x = 0; x < width; ++x) {
            if (mapRow[x] == 0) {
                continue;
            }
            for (int radius = 1; radius <= 3; ++radius) {
                double sum = 0.0;
                int count = 0;
                for (int ny = std::max(0, y - radius); ny <= std::min(height - 1, y + radius); ++ny) {
                    const std::uint8_t* neighborMap = map.data() + static_cast<std::size_t>(ny) * static_cast<std::size_t>(width);
                    const float* neighbor = source.ptr<float>(ny);
                    for (int nx = std::max(0, x - radius); nx <= std::min(width - 1, x + radius); ++nx) {
                        if (neighborMap[nx] == 0) {
                            sum += neighbor[nx];
                            ++count;
                        }
                    }
                }
                if (count > 0) {
                    out[x] = static_cast<float>(sum / count);
                    break;
                }
            }
        }
    }
}

// 4. 노이즈 저감: 양방향 필터. 값이 비슷한 이웃끼리만 평균해 에지를 남긴다.
void applyDenoise(cv::Mat& image, const PipelineConfig& config) {
    cv::Mat filtered;
    cv::bilateralFilter(image, filtered, config.denoiseDiameter,
                        config.denoiseSigmaColor, config.denoiseSigmaSpace, cv::BORDER_REFLECT_101);
    image = filtered;
}

// 5. 다중 대역 대비 향상: 라플라시안 피라미드로 나눠 세부 대역에 게인을 곱하고 다시 합친다.
void applyEnhance(cv::Mat& image, const PipelineConfig& config) {
    int levels = config.enhanceLevels;
    while (levels > 0 && (std::min(image.cols, image.rows) >> levels) < 2) {
        --levels;
    }
    if (levels == 0) {
        return;
    }
    std::vector<cv::Mat> gaussian;
    gaussian.push_back(image);
    for (int i = 0; i < levels; ++i) {
        cv::Mat down;
        cv::pyrDown(gaussian.back(), down);
        gaussian.push_back(down);
    }
    cv::Mat current = gaussian.back(); // 가장 낮은 대역은 그대로 둔다
    for (int i = levels - 1; i >= 0; --i) {
        cv::Mat up;
        cv::pyrUp(current, up, gaussian[static_cast<std::size_t>(i)].size());
        const cv::Mat detail = gaussian[static_cast<std::size_t>(i)] - up;
        current = up + detail * config.enhanceDetailGain;
    }
    image = current;
}

void requireCalibration(const PipelineConfig& config, const ImageBuffer& input, const CalibrationSet* calibration) {
    const bool needsDark = config.offsetEnabled;
    const bool needsFlat = config.gainEnabled;
    const bool needsMap = config.defectEnabled;
    if (!needsDark && !needsFlat && !needsMap) {
        return;
    }
    if (calibration == nullptr ||
        (needsDark && !calibration->hasDark()) ||
        (needsFlat && !calibration->hasFlat()) ||
        (needsMap && !calibration->hasDefectMap())) {
        throw EngineError(ErrorCode::CalibrationMissing, "켜진 보정 단계에 필요한 보정 데이터가 없습니다.");
    }
    if (calibration->width() != input.width() || calibration->height() != input.height()) {
        throw EngineError(ErrorCode::SizeMismatch, "영상과 보정 데이터의 크기가 다릅니다.");
    }
}

} // namespace

void Pipeline::setConfig(const PipelineConfig& config) {
    const bool ok =
        config.denoiseDiameter >= 1 && config.denoiseDiameter <= 15 &&
        config.denoiseSigmaColor > 0.0 && std::isfinite(config.denoiseSigmaColor) &&
        config.denoiseSigmaSpace > 0.0 && std::isfinite(config.denoiseSigmaSpace) &&
        config.enhanceLevels >= 1 && config.enhanceLevels <= 8 &&
        config.enhanceDetailGain >= 0.0 && config.enhanceDetailGain <= 10.0;
    if (!ok) {
        throw EngineError(ErrorCode::InvalidArgument, "파이프라인 파라미터가 허용 범위 밖입니다.");
    }
    config_ = config;
}

void Pipeline::process(const ImageBuffer& input, ImageBuffer& output,
                       const CalibrationSet* calibration, IProgressSink* sink) {
    timings_.clear();
    if (input.empty()) {
        throw EngineError(ErrorCode::InvalidArgument, "입력 영상이 비어 있습니다.");
    }
    requireCalibration(config_, input, calibration);

    struct Stage {
        const char* name;
        bool enabled;
    };
    const Stage stages[] = {
        {"offset", config_.offsetEnabled},
        {"gain", config_.gainEnabled},
        {"defect", config_.defectEnabled},
        {"denoise", config_.denoiseEnabled},
        {"enhance", config_.enhanceEnabled},
    };
    int total = 0;
    for (const Stage& stage : stages) {
        total += stage.enabled ? 1 : 0;
    }

    try {
        cv::Mat image = toFloat(input);
        int completed = 0;
        for (int index = 0; index < 5; ++index) {
            if (!stages[index].enabled) {
                continue;
            }
            if (sink != nullptr && sink->isCancelled()) {
                throw EngineError(ErrorCode::Cancelled, "처리가 취소됐습니다.");
            }
            const auto started = std::chrono::steady_clock::now();
            switch (index) {
            case 0: applyOffset(image, *calibration); break;
            case 1: applyGain(image, *calibration); break;
            case 2: applyDefects(image, *calibration); break;
            case 3: applyDenoise(image, config_); break;
            default: applyEnhance(image, config_); break;
            }
            const std::chrono::duration<double, std::milli> elapsed = std::chrono::steady_clock::now() - started;
            timings_.push_back(StageTiming{stages[index].name, elapsed.count()});
            ++completed;
            if (sink != nullptr) {
                sink->onStageCompleted(completed, total, stages[index].name);
            }
        }

        ImageBuffer result(input.width(), input.height());
        cv::Mat resultView = viewOf(result);
        image.convertTo(resultView, CV_16U); // 반올림하고 0..65535로 자른다
        output = std::move(result);
    } catch (const cv::Exception& e) {
        throw EngineError(ErrorCode::Internal, std::string("영상 처리 중 내부 오류: ") + e.what());
    }
}

} // namespace acq
