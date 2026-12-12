#include "acq/display.h"

#include <algorithm>
#include <array>
#include <cmath>
#include <vector>

#include "acq/error.h"

namespace acq {

namespace {

// DICOM PS3.3 C.11.2.1.2의 선형 VOI LUT 식으로 16비트 → 8비트 표를 만든다.
std::array<std::uint8_t, 65536> buildLut(const WindowLevel& wl) {
    std::array<std::uint8_t, 65536> lut{};
    const double lower = wl.center - 0.5 - (wl.width - 1.0) / 2.0;
    const double upper = wl.center - 0.5 + (wl.width - 1.0) / 2.0;
    for (int value = 0; value < 65536; ++value) {
        double out;
        if (value <= lower) {
            out = 0.0;
        } else if (value > upper) {
            out = 255.0;
        } else {
            out = ((value - (wl.center - 0.5)) / (wl.width - 1.0) + 0.5) * 255.0;
        }
        int level = static_cast<int>(std::floor(out + 0.5));
        level = std::clamp(level, 0, 255);
        lut[static_cast<std::size_t>(value)] = static_cast<std::uint8_t>(wl.invert ? 255 - level : level);
    }
    return lut;
}

} // namespace

void renderToGray8(const ImageBuffer& source, const WindowLevel& windowLevel,
                   std::uint8_t* dst, std::size_t dstStrideBytes) {
    if (source.empty()) {
        throw EngineError(ErrorCode::InvalidArgument, "그릴 영상이 비어 있습니다.");
    }
    if (dst == nullptr || dstStrideBytes < static_cast<std::size_t>(source.width())) {
        throw EngineError(ErrorCode::InvalidArgument, "그릴 곳의 포인터나 줄 간격이 잘못됐습니다.");
    }
    if (!(windowLevel.width >= 1.0) || !std::isfinite(windowLevel.width) || !std::isfinite(windowLevel.center)) {
        throw EngineError(ErrorCode::InvalidArgument, "창 너비는 1 이상이어야 합니다.");
    }
    const std::array<std::uint8_t, 65536> lut = buildLut(windowLevel);
    const int width = source.width();
    for (int y = 0; y < source.height(); ++y) {
        const std::uint16_t* in = source.row(y);
        std::uint8_t* out = dst + static_cast<std::size_t>(y) * dstStrideBytes;
        for (int x = 0; x < width; ++x) {
            out[x] = lut[in[x]];
        }
    }
}

WindowLevel autoWindowLevel(const ImageBuffer& source) {
    if (source.empty()) {
        throw EngineError(ErrorCode::InvalidArgument, "영상이 비어 있습니다.");
    }
    std::vector<std::size_t> histogram(65536, 0);
    const std::uint16_t* pixels = source.data();
    const std::size_t count = source.pixelCount();
    for (std::size_t i = 0; i < count; ++i) {
        ++histogram[pixels[i]];
    }
    const std::size_t lowTarget = count / 100;          // 1%
    const std::size_t highTarget = count - count / 100; // 99%
    int low = 0;
    int high = 65535;
    std::size_t seen = 0;
    bool lowFound = false;
    for (int value = 0; value < 65536; ++value) {
        seen += histogram[static_cast<std::size_t>(value)];
        if (!lowFound && seen > lowTarget) {
            low = value;
            lowFound = true;
        }
        if (seen >= highTarget) {
            high = value;
            break;
        }
    }
    WindowLevel result;
    result.center = (low + high) / 2.0 + 0.5;
    result.width = std::max(1.0, static_cast<double>(high - low) + 1.0);
    return result;
}

} // namespace acq
