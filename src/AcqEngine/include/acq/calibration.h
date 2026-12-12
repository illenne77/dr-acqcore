#pragma once

#include <cstdint>
#include <string>
#include <vector>

#include "acq/image_buffer.h"

namespace acq {

// 다크 프레임, 플랫 프레임, 불량 화소 지도 묶음.
// 넣는 데이터는 모두 복사해서 보관한다. 세 가지의 크기는 서로 같아야 한다.
class CalibrationSet {
public:
    CalibrationSet() = default;

    // 크기가 이미 들어 있는 다른 데이터와 다르면 EngineError(SizeMismatch).
    void setDark(const ImageBuffer& dark);
    void setFlat(const ImageBuffer& flat);
    // map은 width*height 바이트이고, 0이 아닌 값이 불량 화소다.
    void setDefectMap(const std::uint8_t* map, int width, int height);
    void clear() noexcept;

    bool hasDark() const noexcept { return !dark_.empty(); }
    bool hasFlat() const noexcept { return !flat_.empty(); }
    bool hasDefectMap() const noexcept { return !defects_.empty(); }
    bool empty() const noexcept { return !hasDark() && !hasFlat() && !hasDefectMap(); }

    // 들어 있는 데이터의 크기. 비어 있으면 0.
    int width() const noexcept { return width_; }
    int height() const noexcept { return height_; }

    const ImageBuffer& dark() const noexcept { return dark_; }
    const ImageBuffer& flat() const noexcept { return flat_; }
    const std::vector<std::uint8_t>& defectMap() const noexcept { return defects_; }

    // 파일로 저장하고 불러온다. 실패하면 EngineError(Io).
    void save(const std::wstring& path) const;
    void load(const std::wstring& path);

private:
    void requireSize(int width, int height);

    int width_ = 0;
    int height_ = 0;
    ImageBuffer dark_;
    ImageBuffer flat_;
    std::vector<std::uint8_t> defects_;
};

} // namespace acq
