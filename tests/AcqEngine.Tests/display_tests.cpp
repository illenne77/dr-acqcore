#include <vector>

#include "acq/display.h"
#include "test_support.h"

using acq::ErrorCode;
using acq::ImageBuffer;
using acq::WindowLevel;

namespace {

std::vector<std::uint8_t> render(const ImageBuffer& image, const WindowLevel& wl) {
    std::vector<std::uint8_t> out(image.pixelCount());
    acq::renderToGray8(image, wl, out.data(), static_cast<std::size_t>(image.width()));
    return out;
}

} // namespace

TEST(Display, LinearWindowMapsEndsAndMiddle) {
    // 창: 가운데 2048, 너비 4096 → 0..4095가 0..255로 펴진다.
    ImageBuffer image(5, 1);
    image.row(0)[0] = 0;
    image.row(0)[1] = 2048;
    image.row(0)[2] = 4095;
    image.row(0)[3] = 5000;  // 창 위
    image.row(0)[4] = 1024;
    WindowLevel wl;
    wl.center = 2048;
    wl.width = 4096;

    const std::vector<std::uint8_t> out = render(image, wl);
    EXPECT_EQ(out[0], 0);
    EXPECT_EQ(out[1], 128);
    EXPECT_EQ(out[2], 255);
    EXPECT_EQ(out[3], 255);
    EXPECT_EQ(out[4], 64);
}

TEST(Display, InvertFlipsBrightness) {
    ImageBuffer image(2, 1);
    image.row(0)[0] = 0;
    image.row(0)[1] = 65535;
    WindowLevel wl;
    wl.invert = true;
    const std::vector<std::uint8_t> out = render(image, wl);
    EXPECT_EQ(out[0], 255);
    EXPECT_EQ(out[1], 0);
}

TEST(Display, WidthOneIsAThreshold) {
    ImageBuffer image(2, 1);
    image.row(0)[0] = 99;
    image.row(0)[1] = 100;
    WindowLevel wl;
    wl.center = 100;
    wl.width = 1;
    const std::vector<std::uint8_t> out = render(image, wl);
    EXPECT_EQ(out[0], 0);
    EXPECT_EQ(out[1], 255);
}

TEST(Display, RespectsDestinationStride) {
    // 줄 간격이 너비보다 넓으면 남는 바이트는 건드리지 않는다.
    const ImageBuffer image = test::uniform(3, 2, 65535);
    std::vector<std::uint8_t> out(2 * 8, 7);
    acq::renderToGray8(image, WindowLevel(), out.data(), 8);
    for (int y = 0; y < 2; ++y) {
        for (int x = 0; x < 8; ++x) {
            EXPECT_EQ(out[static_cast<std::size_t>(y * 8 + x)], x < 3 ? 255 : 7) << "x=" << x << " y=" << y;
        }
    }
}

TEST(Display, RejectsBadArguments) {
    const ImageBuffer image = test::uniform(4, 4, 1);
    std::vector<std::uint8_t> out(16);
    test::expectError(ErrorCode::InvalidArgument, [&] { acq::renderToGray8(image, WindowLevel(), nullptr, 4); });
    test::expectError(ErrorCode::InvalidArgument, [&] { acq::renderToGray8(image, WindowLevel(), out.data(), 3); });
    test::expectError(ErrorCode::InvalidArgument, [&] { acq::renderToGray8(ImageBuffer(), WindowLevel(), out.data(), 4); });
    WindowLevel bad;
    bad.width = 0.5;
    test::expectError(ErrorCode::InvalidArgument, [&] { acq::renderToGray8(image, bad, out.data(), 4); });
}

TEST(Display, AutoWindowCoversMostOfTheHistogram) {
    // 값이 1000..1999에 고르게 퍼진 영상에 튀는 화소 하나.
    ImageBuffer image = test::generate(100, 10, [](int x, int y) { return static_cast<std::uint16_t>(1000 + x * 10 + y); });
    image.row(0)[0] = 60000;
    const WindowLevel wl = acq::autoWindowLevel(image);
    EXPECT_NEAR(wl.center, 1500, 30);
    EXPECT_NEAR(wl.width, 1000, 40);

    const WindowLevel flat = acq::autoWindowLevel(test::uniform(4, 4, 500));
    EXPECT_GE(flat.width, 1.0);
    EXPECT_NEAR(flat.center, 500, 1);
}
