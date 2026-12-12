#include <cstdio>
#include <filesystem>
#include <fstream>
#include <vector>

#include "acq/calibration.h"
#include "test_support.h"

using acq::CalibrationSet;
using acq::ErrorCode;

namespace {

std::wstring tempFile(const wchar_t* name) {
    return (std::filesystem::temp_directory_path() / name).wstring();
}

} // namespace

TEST(Calibration, StoresCopies) {
    CalibrationSet set;
    EXPECT_TRUE(set.empty());
    acq::ImageBuffer dark = test::uniform(4, 3, 100);
    set.setDark(dark);
    dark.row(0)[0] = 7; // 원본을 바꿔도 보관본은 그대로
    EXPECT_TRUE(set.hasDark());
    EXPECT_EQ(set.dark().row(0)[0], 100);
    EXPECT_EQ(set.width(), 4);
    EXPECT_EQ(set.height(), 3);
}

TEST(Calibration, RejectsMixedSizes) {
    CalibrationSet set;
    set.setDark(test::uniform(4, 3, 100));
    test::expectError(ErrorCode::SizeMismatch, [&] { set.setFlat(test::uniform(5, 3, 1000)); });
    EXPECT_FALSE(set.hasFlat());
    EXPECT_TRUE(set.hasDark());

    // 같은 종류를 다른 크기로 바꾸는 것은 나머지가 비어 있을 때만 된다.
    set.setDark(test::uniform(8, 8, 100));
    EXPECT_EQ(set.width(), 8);
}

TEST(Calibration, RejectsNullDefectMap) {
    CalibrationSet set;
    test::expectError(ErrorCode::InvalidArgument, [&] { set.setDefectMap(nullptr, 4, 4); });
}

TEST(Calibration, SaveAndLoadRoundTrip) {
    CalibrationSet set;
    set.setDark(test::generate(6, 5, [](int x, int y) { return static_cast<std::uint16_t>(100 + x + y); }));
    set.setFlat(test::generate(6, 5, [](int x, int y) { return static_cast<std::uint16_t>(2000 + x * y); }));
    std::vector<std::uint8_t> map(30, 0);
    map[7] = 1;
    set.setDefectMap(map.data(), 6, 5);

    const std::wstring path = tempFile(L"acq_calibration_roundtrip.acqcal");
    set.save(path);

    CalibrationSet loaded;
    loaded.load(path);
    std::filesystem::remove(path);

    ASSERT_TRUE(loaded.hasDark());
    ASSERT_TRUE(loaded.hasFlat());
    ASSERT_TRUE(loaded.hasDefectMap());
    EXPECT_EQ(loaded.width(), 6);
    EXPECT_EQ(loaded.height(), 5);
    for (std::size_t i = 0; i < 30; ++i) {
        EXPECT_EQ(loaded.dark().data()[i], set.dark().data()[i]);
        EXPECT_EQ(loaded.flat().data()[i], set.flat().data()[i]);
    }
    EXPECT_EQ(loaded.defectMap(), map);
}

TEST(Calibration, LoadFailuresKeepExistingData) {
    CalibrationSet set;
    set.setDark(test::uniform(4, 4, 100));

    test::expectError(ErrorCode::Io, [&] { set.load(tempFile(L"acq_no_such_file.acqcal")); });

    const std::wstring path = tempFile(L"acq_calibration_garbage.acqcal");
    {
        std::ofstream out(std::filesystem::path(path), std::ios::binary);
        out << "this is not a calibration file at all";
    }
    test::expectError(ErrorCode::Io, [&] { set.load(path); });
    std::filesystem::remove(path);

    EXPECT_TRUE(set.hasDark());
    EXPECT_EQ(set.dark().row(0)[0], 100);
}
