#include "acq/calibration.h"

#include <cstring>
#include <filesystem>
#include <fstream>
#include <utility>

#include "acq/error.h"

namespace acq {

namespace {

// 파일 형식: 머리(FileHeader) 뒤에 다크, 플랫, 불량 화소 지도가 차례로 온다(있는 것만). 리틀 엔디언.
const char kMagic[8] = {'A', 'C', 'Q', 'C', 'A', 'L', '0', '1'};

struct FileHeader {
    char magic[8];
    std::int32_t width;
    std::int32_t height;
    std::uint8_t hasDark;
    std::uint8_t hasFlat;
    std::uint8_t hasDefects;
    std::uint8_t reserved;
};

void writeBytes(std::ofstream& out, const void* data, std::size_t size) {
    out.write(static_cast<const char*>(data), static_cast<std::streamsize>(size));
}

void readBytes(std::ifstream& in, void* data, std::size_t size) {
    in.read(static_cast<char*>(data), static_cast<std::streamsize>(size));
    if (!in) {
        throw EngineError(ErrorCode::Io, "보정 파일이 중간에 끊겼습니다.");
    }
}

} // namespace

void CalibrationSet::requireSize(int width, int height) {
    if (width < 1 || height < 1 || width > ImageBuffer::kMaxDimension || height > ImageBuffer::kMaxDimension) {
        throw EngineError(ErrorCode::InvalidArgument, "보정 데이터의 크기가 잘못됐습니다.");
    }
    if (!empty() && (width != width_ || height != height_)) {
        throw EngineError(ErrorCode::SizeMismatch, "보정 데이터끼리 크기가 다릅니다.");
    }
}

void CalibrationSet::setDark(const ImageBuffer& dark) {
    ImageBuffer keep = std::move(dark_); // 자기 자신을 뺀 나머지와 크기를 견준다
    try {
        requireSize(dark.width(), dark.height());
    } catch (...) {
        dark_ = std::move(keep);
        throw;
    }
    dark_ = dark.clone();
    width_ = dark.width();
    height_ = dark.height();
}

void CalibrationSet::setFlat(const ImageBuffer& flat) {
    ImageBuffer keep = std::move(flat_);
    try {
        requireSize(flat.width(), flat.height());
    } catch (...) {
        flat_ = std::move(keep);
        throw;
    }
    flat_ = flat.clone();
    width_ = flat.width();
    height_ = flat.height();
}

void CalibrationSet::setDefectMap(const std::uint8_t* map, int width, int height) {
    if (map == nullptr) {
        throw EngineError(ErrorCode::InvalidArgument, "불량 화소 지도가 비어 있습니다.");
    }
    std::vector<std::uint8_t> keep = std::move(defects_);
    defects_.clear();
    try {
        requireSize(width, height);
    } catch (...) {
        defects_ = std::move(keep);
        throw;
    }
    defects_.assign(map, map + static_cast<std::size_t>(width) * static_cast<std::size_t>(height));
    width_ = width;
    height_ = height;
}

void CalibrationSet::clear() noexcept {
    dark_ = ImageBuffer();
    flat_ = ImageBuffer();
    defects_.clear();
    width_ = 0;
    height_ = 0;
}

void CalibrationSet::save(const std::wstring& path) const {
    std::ofstream out(std::filesystem::path(path), std::ios::binary | std::ios::trunc);
    if (!out) {
        throw EngineError(ErrorCode::Io, "보정 파일을 쓰려고 열지 못했습니다.");
    }
    FileHeader header{};
    std::memcpy(header.magic, kMagic, sizeof(kMagic));
    header.width = width_;
    header.height = height_;
    header.hasDark = hasDark() ? 1 : 0;
    header.hasFlat = hasFlat() ? 1 : 0;
    header.hasDefects = hasDefectMap() ? 1 : 0;
    writeBytes(out, &header, sizeof(header));
    if (hasDark()) {
        writeBytes(out, dark_.data(), dark_.pixelCount() * sizeof(std::uint16_t));
    }
    if (hasFlat()) {
        writeBytes(out, flat_.data(), flat_.pixelCount() * sizeof(std::uint16_t));
    }
    if (hasDefectMap()) {
        writeBytes(out, defects_.data(), defects_.size());
    }
    out.flush();
    if (!out) {
        throw EngineError(ErrorCode::Io, "보정 파일을 쓰지 못했습니다.");
    }
}

void CalibrationSet::load(const std::wstring& path) {
    std::ifstream in(std::filesystem::path(path), std::ios::binary);
    if (!in) {
        throw EngineError(ErrorCode::Io, "보정 파일을 열지 못했습니다.");
    }
    FileHeader header{};
    readBytes(in, &header, sizeof(header));
    if (std::memcmp(header.magic, kMagic, sizeof(kMagic)) != 0) {
        throw EngineError(ErrorCode::Io, "보정 파일 형식이 아닙니다.");
    }
    const bool any = header.hasDark || header.hasFlat || header.hasDefects;
    if (any && (header.width < 1 || header.height < 1 ||
                header.width > ImageBuffer::kMaxDimension || header.height > ImageBuffer::kMaxDimension)) {
        throw EngineError(ErrorCode::Io, "보정 파일의 크기 정보가 잘못됐습니다.");
    }

    // 다 읽은 뒤에 바꿔 넣어, 실패해도 기존 내용이 남게 한다.
    CalibrationSet loaded;
    if (header.hasDark) {
        ImageBuffer dark(header.width, header.height);
        readBytes(in, dark.data(), dark.pixelCount() * sizeof(std::uint16_t));
        loaded.dark_ = std::move(dark);
    }
    if (header.hasFlat) {
        ImageBuffer flat(header.width, header.height);
        readBytes(in, flat.data(), flat.pixelCount() * sizeof(std::uint16_t));
        loaded.flat_ = std::move(flat);
    }
    if (header.hasDefects) {
        loaded.defects_.resize(static_cast<std::size_t>(header.width) * static_cast<std::size_t>(header.height));
        readBytes(in, loaded.defects_.data(), loaded.defects_.size());
    }
    if (any) {
        loaded.width_ = header.width;
        loaded.height_ = header.height;
    }
    *this = std::move(loaded);
}

} // namespace acq
