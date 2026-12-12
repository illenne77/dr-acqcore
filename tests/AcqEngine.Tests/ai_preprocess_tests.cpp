#include <vector>

#include "acq/ai_preprocess.h"
#include "test_support.h"

using acq::AiInputSpec;
using acq::ErrorCode;
using acq::ImageBuffer;

namespace {

std::vector<float> run(const ImageBuffer& image, const AiInputSpec& spec) {
    std::vector<float> out(static_cast<std::size_t>(spec.size) * static_cast<std::size_t>(spec.size));
    acq::aiPreprocess(image, spec, out.data(), out.size());
    return out;
}

AiInputSpec spec(int size, double low, double high, bool invert = false) {
    AiInputSpec s;
    s.size = size;
    s.low = low;
    s.high = high;
    s.invert = invert;
    return s;
}

} // namespace

TEST(AiPreprocess, MapsLowAndHighToTheEndsOfTheRange) {
    // low → -1024, 가운데 → 0, high → +1024.
    EXPECT_FLOAT_EQ(run(test::uniform(4, 4, 0), spec(2, 0, 1000))[0], -1024.0f);
    EXPECT_FLOAT_EQ(run(test::uniform(4, 4, 500), spec(2, 0, 1000))[0], 0.0f);
    EXPECT_FLOAT_EQ(run(test::uniform(4, 4, 1000), spec(2, 0, 1000))[0], 1024.0f);
    // 4분의 1 지점: (250 / 1000 * 2 - 1) * 1024 = -512.
    EXPECT_FLOAT_EQ(run(test::uniform(4, 4, 250), spec(2, 0, 1000))[0], -512.0f);
}

TEST(AiPreprocess, InvertFlipsTheSign) {
    EXPECT_FLOAT_EQ(run(test::uniform(4, 4, 250), spec(2, 0, 1000, true))[0], 512.0f);
    EXPECT_FLOAT_EQ(run(test::uniform(4, 4, 0), spec(2, 0, 1000, true))[0], 1024.0f);
}

TEST(AiPreprocess, ValuesOutsideTheWindowAreClipped) {
    EXPECT_FLOAT_EQ(run(test::uniform(4, 4, 5000), spec(2, 1000, 2000))[0], 1024.0f);
    EXPECT_FLOAT_EQ(run(test::uniform(4, 4, 10), spec(2, 1000, 2000))[0], -1024.0f);
}

TEST(AiPreprocess, DownscaleAveragesEachBlock) {
    // 4×4를 2×2로: 출력 화소 하나가 입력 2×2의 평균이다.
    // 왼쪽 위 블록은 0, 0, 1000, 1000 → 평균 500 → 0.
    const ImageBuffer image = test::generate(4, 4, [](int x, int y) {
        return static_cast<std::uint16_t>((x < 2 && y < 2) ? (y == 0 ? 0 : 1000) : 1000);
    });
    const std::vector<float> out = run(image, spec(2, 0, 1000));
    EXPECT_NEAR(out[0], 0.0f, 1e-3f);
    EXPECT_NEAR(out[1], 1024.0f, 1e-3f);
    EXPECT_NEAR(out[2], 1024.0f, 1e-3f);
    EXPECT_NEAR(out[3], 1024.0f, 1e-3f);
}

TEST(AiPreprocess, WideImageKeepsOnlyTheCentreSquare) {
    // 8×4에서 가운데 4×4(x = 2..5)만 쓴다. 바깥 열은 0, 가운데는 1000.
    const ImageBuffer image = test::generate(8, 4, [](int x, int) {
        return static_cast<std::uint16_t>((x >= 2 && x <= 5) ? 1000 : 0);
    });
    for (float value : run(image, spec(2, 0, 1000))) {
        EXPECT_FLOAT_EQ(value, 1024.0f);
    }
}

TEST(AiPreprocess, TallImageKeepsOnlyTheCentreSquare) {
    // 4×10에서 가운데 4×4(y = 3..6)만 쓴다.
    const ImageBuffer image = test::generate(4, 10, [](int, int y) {
        return static_cast<std::uint16_t>((y >= 3 && y <= 6) ? 0 : 1000);
    });
    for (float value : run(image, spec(2, 0, 1000))) {
        EXPECT_FLOAT_EQ(value, -1024.0f);
    }
}

TEST(AiPreprocess, SameSizeKeepsEveryPixel) {
    const ImageBuffer image = test::generate(3, 3, [](int x, int y) {
        return static_cast<std::uint16_t>((y * 3 + x) * 100);
    });
    const std::vector<float> out = run(image, spec(3, 0, 800));
    for (int i = 0; i < 9; ++i) {
        EXPECT_NEAR(out[static_cast<std::size_t>(i)], (i * 100.0 / 800.0 * 2.0 - 1.0) * 1024.0, 1e-3);
    }
}

TEST(AiPreprocess, RejectsBadArguments) {
    const ImageBuffer image = test::uniform(4, 4, 1);
    std::vector<float> out(4);
    test::expectError(ErrorCode::InvalidArgument, [&] { acq::aiPreprocess(ImageBuffer(), spec(2, 0, 1), out.data(), 4); });
    test::expectError(ErrorCode::InvalidArgument, [&] { acq::aiPreprocess(image, spec(0, 0, 1), out.data(), 0); });
    test::expectError(ErrorCode::InvalidArgument, [&] { acq::aiPreprocess(image, spec(2, 5, 5), out.data(), 4); });
    test::expectError(ErrorCode::InvalidArgument, [&] { acq::aiPreprocess(image, spec(2, 0, 1), nullptr, 4); });
    test::expectError(ErrorCode::InvalidArgument, [&] { acq::aiPreprocess(image, spec(2, 0, 1), out.data(), 3); });
}
