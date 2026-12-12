#pragma once

#include "acq/image_buffer.h"

namespace acq {

// 영상을 놓는 방향. 90도 회전과 뒤집기를 몇 번 겹쳐도 이 여덟 가지 중 하나가 된다.
// 적용 순서: 먼저 좌우로 뒤집고(flipHorizontal), 그다음 시계 방향으로 90도씩 quarterTurnsCw번 돌린다.
struct Orientation {
    int quarterTurnsCw = 0;      // 0..3
    bool flipHorizontal = false;
};

// 방향을 바꾼 새 영상을 돌려준다. 원본은 그대로 둔다. 화소 값은 바뀌지 않고 자리만 옮긴다.
// 90도나 270도면 가로와 세로가 바뀐다.
// 오류: InvalidArgument(빈 영상, quarterTurnsCw가 0..3 밖).
ImageBuffer reorient(const ImageBuffer& source, const Orientation& orientation);

} // namespace acq
