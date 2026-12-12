#include "Interop.h"

#include <vcclr.h>

namespace AcqBridge {
namespace Detail {

System::String^ FromUtf8(const char* text) {
    if (text == nullptr) {
        return System::String::Empty;
    }
    return System::Runtime::InteropServices::Marshal::PtrToStringUTF8(
        System::IntPtr(const_cast<void*>(static_cast<const void*>(text))));
}

std::wstring ToWide(System::String^ text) {
    if (text == nullptr) {
        throw gcnew System::ArgumentNullException("path");
    }
    pin_ptr<const wchar_t> pinned = PtrToStringChars(text);
    return std::wstring(pinned, static_cast<std::size_t>(text->Length));
}

BridgeException^ Translate(const acq::EngineError& error) {
    return gcnew BridgeException(static_cast<BridgeErrorCode>(static_cast<int>(error.code())),
                                 FromUtf8(error.what()));
}

BridgeException^ Translate(const std::exception& error) {
    return gcnew BridgeException(BridgeErrorCode::Internal, FromUtf8(error.what()));
}

} // namespace Detail
} // namespace AcqBridge
