#include "acq/version.h"

#include <string>

#include <opencv2/core/utility.hpp>

namespace acq {

const char* engineVersion() noexcept {
    return "0.1.0";
}

const char* imagingBackendVersion() noexcept {
    // 함수 안 정적 변수: 첫 호출에서 한 번만 만들고 스레드에 안전하다.
    static const std::string version = cv::getVersionString();
    return version.c_str();
}

} // namespace acq
