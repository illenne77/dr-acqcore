#pragma once

#include <cstddef>
#include <cstdint>
#include <memory>

namespace acq {

// 16비트 회색조 영상 한 장. 화소 메모리를 혼자 소유한다.
// 복사는 막고 이동만 허용한다. 복사가 필요하면 clone()을 명시해서 부른다.
class ImageBuffer {
public:
    static constexpr int kMaxDimension = 16384;

    // 빈 버퍼. 화소 메모리가 없다.
    ImageBuffer() noexcept = default;

    // 0으로 채운 영상. 크기가 1..kMaxDimension 밖이면 EngineError(InvalidArgument).
    ImageBuffer(int width, int height);

    ~ImageBuffer();

    ImageBuffer(ImageBuffer&& other) noexcept;
    ImageBuffer& operator=(ImageBuffer&& other) noexcept;
    ImageBuffer(const ImageBuffer&) = delete;
    ImageBuffer& operator=(const ImageBuffer&) = delete;

    ImageBuffer clone() const;

    bool empty() const noexcept { return data_ == nullptr; }
    int width() const noexcept { return width_; }
    int height() const noexcept { return height_; }
    // 한 줄의 바이트 수(줄 간격).
    std::size_t strideBytes() const noexcept { return static_cast<std::size_t>(width_) * sizeof(std::uint16_t); }
    std::size_t pixelCount() const noexcept { return static_cast<std::size_t>(width_) * static_cast<std::size_t>(height_); }

    std::uint16_t* data() noexcept { return data_.get(); }
    const std::uint16_t* data() const noexcept { return data_.get(); }
    std::uint16_t* row(int y) noexcept { return data_.get() + static_cast<std::size_t>(y) * static_cast<std::size_t>(width_); }
    const std::uint16_t* row(int y) const noexcept { return data_.get() + static_cast<std::size_t>(y) * static_cast<std::size_t>(width_); }

    // 화소 메모리를 가진 ImageBuffer가 지금 몇 개 살아 있는지. 누수 시험에 쓴다.
    static long long liveCount() noexcept;

private:
    void reset() noexcept;

    int width_ = 0;
    int height_ = 0;
    std::unique_ptr<std::uint16_t[]> data_;
};

} // namespace acq
