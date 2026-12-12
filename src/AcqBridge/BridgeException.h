#pragma once

namespace AcqBridge {

/// <summary>엔진 오류 코드. 값은 네이티브 acq::ErrorCode와 같다.</summary>
public enum class BridgeErrorCode {
    InvalidArgument = 1,
    SizeMismatch = 2,
    CalibrationMissing = 3,
    Io = 4,
    Cancelled = 5,
    Internal = 6,
};

/// <summary>네이티브 엔진의 오류를 .NET으로 옮긴 예외. 오류 코드와 메시지를 그대로 전달한다.</summary>
public ref class BridgeException sealed : System::Exception {
public:
    BridgeException(BridgeErrorCode code, System::String^ message)
        : System::Exception(message), code_(code) {}

    property BridgeErrorCode ErrorCode {
        BridgeErrorCode get() { return code_; }
    }

private:
    BridgeErrorCode code_;
};

} // namespace AcqBridge
