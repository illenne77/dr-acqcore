#pragma once

#include <cstddef>
#include <cstdint>

#include "acq/image_buffer.h"

namespace acq {

// 표시용 창(Window Center / Window Width). 값의 뜻은 DICOM의 선형 VOI LUT와 같다.
struct WindowLevel {
    double center = 32768.0;
    double width = 65536.0; // 1 이상
    bool invert = false;    // true면 밝기를 뒤집는다
};

// 6단계: 16비트 영상에 W/L과 LUT를 적용해 8비트 영상을 dst에 바로 쓴다(중간 복사 없음).
// dst는 높이 * dstStrideBytes 바이트 이상이어야 하고, dstStrideBytes는 너비 이상이어야 한다.
// 오류: InvalidArgument.
void renderToGray8(const ImageBuffer& source, const WindowLevel& windowLevel,
                   std::uint8_t* dst, std::size_t dstStrideBytes);

// 화소 값의 1%와 99% 지점으로 창을 잡는다.
WindowLevel autoWindowLevel(const ImageBuffer& source);

} // namespace acq
