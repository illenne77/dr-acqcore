#include <vector>

#include "acq/orientation.h"
#include "test_support.h"

using acq::ErrorCode;
using acq::ImageBuffer;
using acq::Orientation;

namespace {

// 3×2 영상. 값은 10*y + x + 1:
//   1  2  3
//  11 12 13
ImageBuffer sample() {
    return test::generate(3, 2, [](int x, int y) { return static_cast<std::uint16_t>(10 * y + x + 1); });
}

Orientation make(int quarterTurnsCw, bool flipHorizontal) {
    Orientation o;
    o.quarterTurnsCw = quarterTurnsCw;
    o.flipHorizontal = flipHorizontal;
    return o;
}

void expectPixels(const ImageBuffer& image, int width, int height, const std::vector<std::uint16_t>& expected) {
    ASSERT_EQ(image.width(), width);
    ASSERT_EQ(image.height(), height);
    for (int y = 0; y < height; ++y) {
        for (int x = 0; x < width; ++x) {
            EXPECT_EQ(image.row(y)[x], expected[static_cast<std::size_t>(y) * width + x]) << "x=" << x << " y=" << y;
        }
    }
}

} // namespace

TEST(Orientation, IdentityCopiesThePixels) {
    const ImageBuffer source = sample();
    const ImageBuffer result = acq::reorient(source, make(0, false));
    expectPixels(result, 3, 2, {1, 2, 3, 11, 12, 13});
    EXPECT_NE(result.data(), source.data());
}

TEST(Orientation, QuarterTurnClockwisePutsTheLeftEdgeOnTop) {
    // 시계 방향 90도: 왼쪽 열(1, 11)이 아래에서 위 순서로 맨 윗줄이 된다.
    expectPixels(acq::reorient(sample(), make(1, false)), 2, 3, {11, 1, 12, 2, 13, 3});
}

TEST(Orientation, HalfTurnReversesBothDirections) {
    expectPixels(acq::reorient(sample(), make(2, false)), 3, 2, {13, 12, 11, 3, 2, 1});
}

TEST(Orientation, ThreeQuarterTurnsIsAQuarterTurnCounterClockwise) {
    // 반시계 방향 90도: 오른쪽 열(3, 13)이 위에서 아래 순서로 맨 윗줄이 된다.
    expectPixels(acq::reorient(sample(), make(3, false)), 2, 3, {3, 13, 2, 12, 1, 11});
}

TEST(Orientation, HorizontalFlipMirrorsEachRow) {
    expectPixels(acq::reorient(sample(), make(0, true)), 3, 2, {3, 2, 1, 13, 12, 11});
}

TEST(Orientation, FlipIsAppliedBeforeTheRotation) {
    // 먼저 좌우로 뒤집으면 3 2 1 / 13 12 11, 그다음 시계 방향 90도.
    expectPixels(acq::reorient(sample(), make(1, true)), 2, 3, {13, 3, 12, 2, 11, 1});
    // 뒤집고 180도 돌리면 상하 뒤집기와 같다.
    expectPixels(acq::reorient(sample(), make(2, true)), 3, 2, {11, 12, 13, 1, 2, 3});
}

TEST(Orientation, FourQuarterTurnsReturnToTheStart) {
    ImageBuffer image = test::generate(5, 3, [](int x, int y) { return static_cast<std::uint16_t>(100 * y + x); });
    const ImageBuffer original = image.clone();
    for (int i = 0; i < 4; ++i) {
        image = acq::reorient(image, make(1, false));
    }
    ASSERT_EQ(image.width(), 5);
    ASSERT_EQ(image.height(), 3);
    for (std::size_t i = 0; i < image.pixelCount(); ++i) {
        EXPECT_EQ(image.data()[i], original.data()[i]);
    }
}

TEST(Orientation, RejectsAnEmptyImageAndTurnsOutOfRange) {
    test::expectError(ErrorCode::InvalidArgument, [] { acq::reorient(ImageBuffer(), make(0, false)); });
    test::expectError(ErrorCode::InvalidArgument, [] { acq::reorient(sample(), make(4, false)); });
    test::expectError(ErrorCode::InvalidArgument, [] { acq::reorient(sample(), make(-1, false)); });
}
