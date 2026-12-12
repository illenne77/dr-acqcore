#pragma once

#include <cstddef>
#include <cstdint>

#include "acq/image_buffer.h"

namespace acq {

// 좌우 표시 글자(L 또는 R) 하나를 영상에 새길 때의 조건.
// 좌표는 화소 격자의 연속 좌표다: 화소 (i, j)는 [i, i+1) × [j, j+1)을 덮는다.
struct MarkerSpec {
    char letter = 'L';            // 'L' 또는 'R'
    double centerX = 0.0;         // 글자 상자의 중심
    double centerY = 0.0;
    double height = 0.0;          // 글자 높이(화소). 8 이상
    std::uint16_t value = 65535;  // 글자 값. 테두리는 그 반대(65535 - value)로 그린다
};

// 글자 획의 굵기와 테두리 굵기(글자 높이에 대한 비율). 화면에서 같은 모양을 그릴 때 쓴다.
constexpr double kMarkerStrokeRatio = 0.14;
constexpr double kMarkerOutlineRatio = 0.26;

// 글자 모양: 한 줄로 이어 그리는 꺾은선의 꼭짓점. 좌표는 글자 상자 기준(세로 0..1, 가로 0..markerAspect).
// xy에는 x0, y0, x1, y1, ... 순서로 쓰고, 쓴 꼭짓점 수를 돌려준다. capacity는 xy에 담을 수 있는 꼭짓점 수다.
// xy가 nullptr이면 필요한 꼭짓점 수만 돌려준다. 오류: InvalidArgument(모르는 글자, 모자란 capacity).
std::size_t markerOutline(char letter, double* xy, std::size_t capacity);

// 글자 상자의 가로(세로를 1로 볼 때).
double markerAspect(char letter);

// 영상에 글자를 새긴다: 테두리(반대 값)를 먼저, 글자를 그 위에 그린다. 영상 밖으로 나간 부분은 잘린다.
// 오류: InvalidArgument(빈 영상, 모르는 글자, 높이가 8 미만이거나 유한하지 않은 값).
void drawMarker(ImageBuffer& image, const MarkerSpec& spec);

} // namespace acq
