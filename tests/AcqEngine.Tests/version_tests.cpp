#include <cstring>

#include <gtest/gtest.h>

#include "acq/version.h"

TEST(Version, EngineVersionIsNotEmpty) {
    const char* version = acq::engineVersion();
    ASSERT_NE(version, nullptr);
    EXPECT_GT(std::strlen(version), 0u);
}

// 엔진이 OpenCV와 실제로 링크됐는지 본다.
TEST(Version, ImagingBackendIsOpenCv4) {
    const char* backend = acq::imagingBackendVersion();
    ASSERT_NE(backend, nullptr);
    EXPECT_EQ(std::strncmp(backend, "4.", 2), 0) << "backend version: " << backend;
}
