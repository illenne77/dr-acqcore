#include <algorithm>
#include <vector>

#include "acq/marker.h"
#include "test_support.h"

using acq::ErrorCode;
using acq::ImageBuffer;
using acq::MarkerSpec;

namespace {

constexpr std::uint16_t kBackground = 30000;

MarkerSpec spec(char letter, double x, double y, double height, std::uint16_t value = 65535) {
    MarkerSpec s;
    s.letter = letter;
    s.centerX = x;
    s.centerY = y;
    s.height = height;
    s.value = value;
    return s;
}

struct Box {
    int left = 1 << 30, top = 1 << 30, right = -1, bottom = -1;
    long long count = 0;
};

// 값이 value인 화소가 차지한 범위.
Box boxOf(const ImageBuffer& image, std::uint16_t value) {
    Box box;
    for (int y = 0; y < image.height(); ++y) {
        for (int x = 0; x < image.width(); ++x) {
            if (image.row(y)[x] == value) {
                box.left = std::min(box.left, x);
                box.right = std::max(box.right, x);
                box.top = std::min(box.top, y);
                box.bottom = std::max(box.bottom, y);
                ++box.count;
            }
        }
    }
    return box;
}

} // namespace

TEST(Marker, DrawsTheLetterAroundTheCentreWithAnOutline) {
    ImageBuffer image = test::uniform(400, 300, kBackground);
    acq::drawMarker(image, spec('L', 200, 150, 100));

    // 글자는 중심에서 위아래로 높이의 절반, 좌우로 (가로 비율 0.6 × 높이)의 절반 안에 온다(획 굵기 14만큼 여유).
    const Box letter = boxOf(image, 65535);
    ASSERT_GT(letter.count, 0);
    EXPECT_NEAR(letter.top, 100, 9);
    EXPECT_NEAR(letter.bottom, 200, 9);
    EXPECT_NEAR(letter.left, 170, 9);
    EXPECT_NEAR(letter.right, 230, 9);

    // 테두리는 반대 값(0)이고 글자를 둘러싼다.
    const Box outline = boxOf(image, 0);
    ASSERT_GT(outline.count, 0);
    EXPECT_LT(outline.left, letter.left);
    EXPECT_GT(outline.right, letter.right);
    EXPECT_LT(outline.top, letter.top);
    EXPECT_GT(outline.bottom, letter.bottom);

    // 멀리 떨어진 곳은 그대로다.
    EXPECT_EQ(image.row(10)[10], kBackground);
    EXPECT_EQ(image.row(290)[390], kBackground);
    // L의 오른쪽 위는 비어 있다.
    EXPECT_EQ(image.row(115)[225], kBackground);
}

TEST(Marker, RHasAHeadAndALeg) {
    ImageBuffer image = test::uniform(400, 300, kBackground);
    acq::drawMarker(image, spec('R', 200, 150, 100));
    const Box letter = boxOf(image, 65535);
    EXPECT_NEAR(letter.top, 100, 9);
    EXPECT_NEAR(letter.bottom, 200, 9);
    // 왼쪽 기둥, 위쪽 머리의 오른쪽 끝, 아래쪽 다리의 끝이 글자 값이다. 상자는 x 167..233.
    EXPECT_EQ(image.row(150)[167], 65535);
    EXPECT_EQ(image.row(125)[232], 65535);
    EXPECT_EQ(image.row(196)[231], 65535);
    // 머리 안쪽 구멍은 글자가 아니다.
    EXPECT_NE(image.row(125)[195], 65535);
}

TEST(Marker, ValueAndOutlineSwapForADarkLetter) {
    ImageBuffer image = test::uniform(200, 200, kBackground);
    acq::drawMarker(image, spec('L', 100, 100, 60, 0));
    EXPECT_GT(boxOf(image, 0).count, 0);
    EXPECT_GT(boxOf(image, 65535).count, boxOf(image, 0).count / 4);
    EXPECT_EQ(image.row(100 + 30)[100], 0); // 아래 가로 획의 가운데
}

TEST(Marker, IsClippedAtTheEdgeAndIgnoredFarOutside) {
    ImageBuffer edge = test::uniform(100, 100, kBackground);
    acq::drawMarker(edge, spec('R', 0, 0, 60));
    EXPECT_GT(boxOf(edge, 65535).count, 0);
    EXPECT_EQ(edge.row(99)[99], kBackground);

    ImageBuffer far = test::uniform(100, 100, kBackground);
    acq::drawMarker(far, spec('R', 100000, -100000, 60));
    EXPECT_EQ(boxOf(far, kBackground).count, 100 * 100);
}

TEST(Marker, OutlineVerticesStayInsideTheLetterBox) {
    for (char letter : {'L', 'R'}) {
        const std::size_t count = acq::markerOutline(letter, nullptr, 0);
        ASSERT_GE(count, 3u);
        std::vector<double> xy(count * 2);
        EXPECT_EQ(acq::markerOutline(letter, xy.data(), count), count);
        const double aspect = acq::markerAspect(letter);
        double maxX = 0;
        for (std::size_t i = 0; i < count; ++i) {
            EXPECT_GE(xy[2 * i], 0.0);
            EXPECT_LE(xy[2 * i], aspect);
            EXPECT_GE(xy[2 * i + 1], 0.0);
            EXPECT_LE(xy[2 * i + 1], 1.0);
            maxX = std::max(maxX, xy[2 * i]);
        }
        EXPECT_DOUBLE_EQ(maxX, aspect);
    }
}

TEST(Marker, RejectsBadInput) {
    ImageBuffer image = test::uniform(100, 100, kBackground);
    test::expectError(ErrorCode::InvalidArgument, [&] { acq::drawMarker(image, spec('X', 50, 50, 40)); });
    test::expectError(ErrorCode::InvalidArgument, [&] { acq::drawMarker(image, spec('L', 50, 50, 4)); });
    test::expectError(ErrorCode::InvalidArgument, [&] { acq::drawMarker(image, spec('L', std::nan(""), 50, 40)); });
    test::expectError(ErrorCode::InvalidArgument, [] { ImageBuffer empty; acq::drawMarker(empty, spec('L', 5, 5, 40)); });
    test::expectError(ErrorCode::InvalidArgument, [] { acq::markerOutline('X', nullptr, 0); });
    test::expectError(ErrorCode::InvalidArgument, [] { double xy[2]; acq::markerOutline('R', xy, 1); });
    EXPECT_EQ(boxOf(image, kBackground).count, 100 * 100);
}
