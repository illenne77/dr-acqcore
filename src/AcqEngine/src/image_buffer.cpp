#include "acq/image_buffer.h"

#include <atomic>
#include <cstring>
#include <utility>

#include "acq/error.h"

namespace acq {

namespace {
std::atomic<long long> g_liveCount{0};
}

ImageBuffer::ImageBuffer(int width, int height) {
    if (width < 1 || height < 1 || width > kMaxDimension || height > kMaxDimension) {
        throw EngineError(ErrorCode::InvalidArgument, "영상 크기가 허용 범위(1..16384) 밖입니다.");
    }
    width_ = width;
    height_ = height;
    data_ = std::make_unique<std::uint16_t[]>(pixelCount()); // 0으로 초기화된다
    g_liveCount.fetch_add(1, std::memory_order_relaxed);
}

ImageBuffer::~ImageBuffer() {
    reset();
}

ImageBuffer::ImageBuffer(ImageBuffer&& other) noexcept
    : width_(std::exchange(other.width_, 0)),
      height_(std::exchange(other.height_, 0)),
      data_(std::move(other.data_)) {}

ImageBuffer& ImageBuffer::operator=(ImageBuffer&& other) noexcept {
    if (this != &other) {
        reset();
        width_ = std::exchange(other.width_, 0);
        height_ = std::exchange(other.height_, 0);
        data_ = std::move(other.data_);
    }
    return *this;
}

ImageBuffer ImageBuffer::clone() const {
    if (empty()) {
        return ImageBuffer();
    }
    ImageBuffer copy(width_, height_);
    std::memcpy(copy.data(), data(), pixelCount() * sizeof(std::uint16_t));
    return copy;
}

long long ImageBuffer::liveCount() noexcept {
    return g_liveCount.load(std::memory_order_relaxed);
}

void ImageBuffer::reset() noexcept {
    if (data_) {
        data_.reset();
        g_liveCount.fetch_sub(1, std::memory_order_relaxed);
    }
    width_ = 0;
    height_ = 0;
}

} // namespace acq
