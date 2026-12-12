#pragma once

#include <cstdint>
#include <functional>

#include <gtest/gtest.h>

#include "acq/error.h"
#include "acq/image_buffer.h"

namespace test {

// 모든 화소가 같은 값인 영상.
inline acq::ImageBuffer uniform(int width, int height, std::uint16_t value) {
    acq::ImageBuffer image(width, height);
    for (std::size_t i = 0; i < image.pixelCount(); ++i) {
        image.data()[i] = value;
    }
    return image;
}

// f(x, y)로 채운 영상.
inline acq::ImageBuffer generate(int width, int height, const std::function<std::uint16_t(int, int)>& f) {
    acq::ImageBuffer image(width, height);
    for (int y = 0; y < height; ++y) {
        for (int x = 0; x < width; ++x) {
            image.row(y)[x] = f(x, y);
        }
    }
    return image;
}

// action이 주어진 코드의 EngineError를 던지는지 본다.
inline void expectError(acq::ErrorCode expected, const std::function<void()>& action) {
    try {
        action();
        ADD_FAILURE() << "EngineError가 나오지 않았습니다.";
    } catch (const acq::EngineError& e) {
        EXPECT_EQ(static_cast<int>(e.code()), static_cast<int>(expected)) << e.what();
    }
}

} // namespace test
