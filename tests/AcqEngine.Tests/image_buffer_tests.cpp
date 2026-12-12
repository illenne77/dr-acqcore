#include <utility>

#include "acq/image_buffer.h"
#include "test_support.h"

using acq::ErrorCode;
using acq::ImageBuffer;

TEST(ImageBuffer, NewImageIsZeroFilled) {
    ImageBuffer image(7, 3);
    EXPECT_EQ(image.width(), 7);
    EXPECT_EQ(image.height(), 3);
    EXPECT_EQ(image.strideBytes(), 14u);
    for (std::size_t i = 0; i < image.pixelCount(); ++i) {
        EXPECT_EQ(image.data()[i], 0);
    }
}

TEST(ImageBuffer, RejectsBadSizes) {
    test::expectError(ErrorCode::InvalidArgument, [] { ImageBuffer image(0, 10); });
    test::expectError(ErrorCode::InvalidArgument, [] { ImageBuffer image(10, -1); });
    test::expectError(ErrorCode::InvalidArgument, [] { ImageBuffer image(ImageBuffer::kMaxDimension + 1, 1); });
}

TEST(ImageBuffer, MoveTransfersOwnership) {
    ImageBuffer source = test::uniform(4, 4, 123);
    const std::uint16_t* pixels = source.data();
    ImageBuffer moved(std::move(source));
    EXPECT_TRUE(source.empty()); // NOLINT: 이동 뒤 상태를 일부러 본다
    EXPECT_EQ(source.width(), 0);
    EXPECT_EQ(moved.data(), pixels);
    EXPECT_EQ(moved.row(3)[3], 123);
}

TEST(ImageBuffer, CloneIsIndependent) {
    ImageBuffer source = test::uniform(4, 4, 50);
    ImageBuffer copy = source.clone();
    copy.row(0)[0] = 999;
    EXPECT_EQ(source.row(0)[0], 50);
    EXPECT_NE(source.data(), copy.data());
}

TEST(ImageBuffer, LiveCountFollowsLifetime) {
    const long long before = ImageBuffer::liveCount();
    {
        ImageBuffer a(8, 8);
        ImageBuffer b = a.clone();
        ImageBuffer c(std::move(a)); // 이동은 개수를 바꾸지 않는다
        ImageBuffer empty;           // 빈 버퍼는 세지 않는다
        EXPECT_EQ(ImageBuffer::liveCount(), before + 2);
    }
    EXPECT_EQ(ImageBuffer::liveCount(), before);
}
