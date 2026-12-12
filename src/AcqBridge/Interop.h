#pragma once

// 브리지 안에서만 쓰는 도우미. 관리 코드에 노출하지 않는다.

#include <exception>
#include <string>

#include "acq/error.h"

#include "BridgeException.h"

namespace AcqBridge {
namespace Detail {

// 엔진 메시지(UTF-8)를 관리 문자열로 바꾼다.
System::String^ FromUtf8(const char* text);

// 관리 문자열을 호출 동안만 고정해 std::wstring으로 복사한다.
std::wstring ToWide(System::String^ text);

BridgeException^ Translate(const acq::EngineError& error);
BridgeException^ Translate(const std::exception& error);

} // namespace Detail
} // namespace AcqBridge

// 공개 메서드에서 네이티브 호출을 감싼다. 네이티브 예외가 관리 코드로 그대로 새지 않게 한다.
// catch (...)는 쓰지 않는다. /clr에서는 관리 예외까지 잡아 버리기 때문이다.
#define ACQ_BRIDGE_TRY try {
#define ACQ_BRIDGE_END                                           \
    }                                                            \
    catch (const acq::EngineError& acqError_) {                  \
        throw ::AcqBridge::Detail::Translate(acqError_);         \
    }                                                            \
    catch (const std::exception& stdError_) {                    \
        throw ::AcqBridge::Detail::Translate(stdError_);         \
    }
