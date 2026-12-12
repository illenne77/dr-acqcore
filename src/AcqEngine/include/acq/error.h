#pragma once

#include <stdexcept>
#include <string>

namespace acq {

// 엔진 오류 코드. 브리지의 BridgeErrorCode와 값이 같아야 한다.
enum class ErrorCode : int {
    InvalidArgument = 1,    // 크기·파라미터·포인터가 잘못됨
    SizeMismatch = 2,       // 영상과 보정 데이터의 크기가 다름
    CalibrationMissing = 3, // 켜진 단계에 필요한 보정 데이터가 없음
    Io = 4,                 // 파일을 읽거나 쓰지 못함
    Cancelled = 5,          // 진행률 싱크가 취소를 알림
    Internal = 6,           // 그 밖의 내부 오류
};

// 엔진이 던지는 유일한 예외 타입. 메시지는 UTF-8이다.
class EngineError : public std::runtime_error {
public:
    EngineError(ErrorCode code, const std::string& message)
        : std::runtime_error(message), code_(code) {}

    ErrorCode code() const noexcept { return code_; }

private:
    ErrorCode code_;
};

} // namespace acq
