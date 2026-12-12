#include "acq/orientation.h"

#include <cstdint>
#include <cstring>

#include <opencv2/core.hpp>

#include "acq/error.h"

namespace acq {

namespace {

int rotateCode(int quarterTurnsCw) {
    switch (quarterTurnsCw) {
    case 1:
        return cv::ROTATE_90_CLOCKWISE;
    case 2:
        return cv::ROTATE_180;
    default:
        return cv::ROTATE_90_COUNTERCLOCKWISE;
    }
}

} // namespace

ImageBuffer reorient(const ImageBuffer& source, const Orientation& orientation) {
    if (source.empty()) {
        throw EngineError(ErrorCode::InvalidArgument, "방향을 바꿀 영상이 비어 있습니다.");
    }
    if (orientation.quarterTurnsCw < 0 || orientation.quarterTurnsCw > 3) {
        throw EngineError(ErrorCode::InvalidArgument, "회전은 90도 단위로 0번에서 3번까지입니다.");
    }

    const bool swapsSides = orientation.quarterTurnsCw % 2 == 1;
    ImageBuffer result(swapsSides ? source.height() : source.width(), swapsSides ? source.width() : source.height());

    const cv::Mat input(source.height(), source.width(), CV_16UC1,
                        const_cast<std::uint16_t*>(source.data()), source.strideBytes());
    cv::Mat output(result.height(), result.width(), CV_16UC1, result.data(), result.strideBytes());
    const std::uint16_t* const expected = result.data();

    if (orientation.quarterTurnsCw == 0) {
        if (orientation.flipHorizontal) {
            cv::flip(input, output, 1);
        } else {
            input.copyTo(output);
        }
    } else if (orientation.flipHorizontal) {
        cv::Mat flipped;
        cv::flip(input, flipped, 1);
        cv::rotate(flipped, output, rotateCode(orientation.quarterTurnsCw));
    } else {
        cv::rotate(input, output, rotateCode(orientation.quarterTurnsCw));
    }

    // 크기와 형식이 맞으므로 OpenCV는 우리가 준 메모리에 그대로 쓴다. 혹시 새로 잡았다면 옮겨 담는다.
    if (output.data != reinterpret_cast<const unsigned char*>(expected)) {
        for (int y = 0; y < result.height(); ++y) {
            std::memcpy(result.row(y), output.ptr<std::uint16_t>(y), result.strideBytes());
        }
    }
    return result;
}

} // namespace acq
