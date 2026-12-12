#pragma once

#include <cstddef>

#include "acq/image_buffer.h"

namespace acq {

// AI 모델 입력을 만드는 방법. 값의 뜻은 흉부 분류 모델(TorchXRayVision)의 전처리와 같다.
struct AiInputSpec {
    int size = 224;         // 출력 한 변의 화소 수. 1..4096
    double low = 0.0;       // 이 값이 -1024가 된다
    double high = 65535.0;  // 이 값이 +1024가 된다. low보다 커야 한다
    bool invert = false;    // true면 밝기를 뒤집는다(공기가 밝은 영상을 뼈가 밝게)
};

// 영상을 모델 입력으로 바꾼다.
//  1) 가운데에서 짧은 변 길이의 정사각형을 자른다.
//  2) [low, high]를 [-1024, 1024]로 선형 변환하고 범위 밖은 자른다. invert면 부호를 뒤집는다.
//  3) size × size로 줄인다(면적 평균).
// out에는 size * size개의 float를 행 순서로 쓴다. outCount는 그 개수와 같아야 한다.
// 오류: InvalidArgument.
void aiPreprocess(const ImageBuffer& source, const AiInputSpec& spec, float* out, std::size_t outCount);

} // namespace acq
