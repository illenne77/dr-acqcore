#include <gtest/gtest.h>

// vcpkg의 gtest_main은 자동 링크 대상이 아니라서 main을 직접 둔다.
int main(int argc, char** argv) {
    ::testing::InitGoogleTest(&argc, argv);
    return RUN_ALL_TESTS();
}
