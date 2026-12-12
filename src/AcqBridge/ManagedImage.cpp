#include "ManagedImage.h"

#include <cstring>

#include "acq/ai_preprocess.h"
#include "acq/display.h"
#include "acq/image_buffer.h"
#include "acq/marker.h"
#include "acq/orientation.h"

#include "Interop.h"

using namespace System;

namespace AcqBridge {

namespace {

acq::WindowLevel ToNative(WindowLevel windowLevel) {
    acq::WindowLevel native;
    native.center = windowLevel.Center;
    native.width = windowLevel.Width;
    native.invert = windowLevel.Invert;
    return native;
}

} // namespace

ManagedImage::ManagedImage(int width, int height) : native_(nullptr) {
    ACQ_BRIDGE_TRY
    native_ = new acq::ImageBuffer(width, height);
    ACQ_BRIDGE_END
}

ManagedImage::ManagedImage(acq::ImageBuffer* owned) : native_(owned) {}

ManagedImage^ ManagedImage::FromPixels(array<UInt16>^ pixels, int width, int height) {
    if (pixels == nullptr) {
        throw gcnew ArgumentNullException("pixels");
    }
    ManagedImage^ image = gcnew ManagedImage(width, height); // 크기가 잘못되면 여기서 BridgeException
    if (pixels->LongLength != static_cast<long long>(width) * height) {
        delete image;
        throw gcnew ArgumentException("pixels의 길이가 width * height와 다릅니다.", "pixels");
    }
    // 관리 배열은 이 호출 동안만 고정한다. 고정한 포인터를 밖에 보관하지 않는다.
    pin_ptr<UInt16> pinned = &pixels[0];
    std::memcpy(image->native_->data(), pinned, image->native_->pixelCount() * sizeof(std::uint16_t));
    return image;
}

ManagedImage::~ManagedImage() {
    Release();
    // C++/CLI가 여기서 GC::SuppressFinalize(this)를 넣는다.
}

ManagedImage::!ManagedImage() {
    if (native_ != nullptr) {
        // Dispose 없이 버려진 객체다. 해제는 하되, 시험이 알아챌 수 있게 센다.
        System::Threading::Interlocked::Increment(finalizerReleases_);
    }
    Release();
}

void ManagedImage::Release() {
    acq::ImageBuffer* owned = native_;
    native_ = nullptr;
    delete owned; // nullptr이면 아무 일도 하지 않는다
}

acq::ImageBuffer* ManagedImage::Native() {
    if (native_ == nullptr) {
        throw gcnew ObjectDisposedException("ManagedImage");
    }
    return native_;
}

int ManagedImage::Width::get() {
    return Native()->width();
}

int ManagedImage::Height::get() {
    return Native()->height();
}

array<UInt16>^ ManagedImage::ToArray() {
    acq::ImageBuffer* image = Native();
    array<UInt16>^ result = gcnew array<UInt16>(static_cast<int>(image->pixelCount()));
    pin_ptr<UInt16> pinned = &result[0];
    std::memcpy(pinned, image->data(), image->pixelCount() * sizeof(std::uint16_t));
    GC::KeepAlive(this); // 네이티브 호출 도중 종료자가 돌지 않게 한다
    return result;
}

WindowLevel ManagedImage::AutoWindowLevel() {
    acq::ImageBuffer* image = Native();
    acq::WindowLevel native;
    ACQ_BRIDGE_TRY
    native = acq::autoWindowLevel(*image);
    ACQ_BRIDGE_END
    GC::KeepAlive(this);
    WindowLevel result(native.center, native.width);
    result.Invert = native.invert;
    return result;
}

void ManagedImage::RenderTo(IntPtr buffer, int stride, WindowLevel windowLevel) {
    acq::ImageBuffer* image = Native();
    if (stride < 1) {
        throw gcnew ArgumentOutOfRangeException("stride");
    }
    ACQ_BRIDGE_TRY
    acq::renderToGray8(*image, ToNative(windowLevel),
                       static_cast<std::uint8_t*>(buffer.ToPointer()), static_cast<std::size_t>(stride));
    ACQ_BRIDGE_END
    GC::KeepAlive(this);
}

array<Byte>^ ManagedImage::RenderToArray(WindowLevel windowLevel) {
    acq::ImageBuffer* image = Native();
    array<Byte>^ result = gcnew array<Byte>(static_cast<int>(image->pixelCount()));
    pin_ptr<Byte> pinned = &result[0];
    ACQ_BRIDGE_TRY
    acq::renderToGray8(*image, ToNative(windowLevel), pinned, static_cast<std::size_t>(image->width()));
    ACQ_BRIDGE_END
    GC::KeepAlive(this);
    return result;
}

array<float>^ ManagedImage::ToAiInput(int size, double low, double high, bool invert) {
    acq::ImageBuffer* image = Native();
    if (size < 1 || size > 4096) {
        throw gcnew ArgumentOutOfRangeException("size");
    }
    array<float>^ result = gcnew array<float>(size * size);
    // 관리 배열은 이 호출 동안만 고정한다. 엔진이 여기에 바로 쓴다(중간 복사 없음).
    pin_ptr<float> pinned = &result[0];
    acq::AiInputSpec spec;
    spec.size = size;
    spec.low = low;
    spec.high = high;
    spec.invert = invert;
    ACQ_BRIDGE_TRY
    acq::aiPreprocess(*image, spec, pinned, static_cast<std::size_t>(result->Length));
    ACQ_BRIDGE_END
    GC::KeepAlive(this);
    return result;
}

ManagedImage^ ManagedImage::Reorient(int quarterTurnsCw, bool flipHorizontal) {
    acq::ImageBuffer* image = Native();
    if (quarterTurnsCw < 0 || quarterTurnsCw > 3) {
        throw gcnew ArgumentOutOfRangeException("quarterTurnsCw");
    }
    acq::Orientation orientation;
    orientation.quarterTurnsCw = quarterTurnsCw;
    orientation.flipHorizontal = flipHorizontal;
    acq::ImageBuffer* created = nullptr;
    ACQ_BRIDGE_TRY
    created = new acq::ImageBuffer(acq::reorient(*image, orientation));
    ACQ_BRIDGE_END
    GC::KeepAlive(this);
    return gcnew ManagedImage(created);
}

ManagedImage^ ManagedImage::Clone() {
    acq::ImageBuffer* image = Native();
    acq::ImageBuffer* created = nullptr;
    ACQ_BRIDGE_TRY
    created = new acq::ImageBuffer(image->clone());
    ACQ_BRIDGE_END
    GC::KeepAlive(this);
    return gcnew ManagedImage(created);
}

namespace {

// 'L'과 'R'만 엔진으로 넘긴다. 그 밖의 글자는 엔진이 모르는 글자로 거절하게 0을 넘긴다.
char narrowLetter(System::Char letter) {
    return letter == L'L' ? 'L' : letter == L'R' ? 'R' : '\0';
}

} // namespace

void ManagedImage::DrawMarker(System::Char letter, double centerX, double centerY, double height, System::UInt16 value) {
    acq::ImageBuffer* image = Native();
    acq::MarkerSpec spec;
    spec.letter = narrowLetter(letter);
    spec.centerX = centerX;
    spec.centerY = centerY;
    spec.height = height;
    spec.value = value;
    ACQ_BRIDGE_TRY
    acq::drawMarker(*image, spec);
    ACQ_BRIDGE_END
    GC::KeepAlive(this);
}

array<double>^ MarkerShape::Outline(System::Char letter) {
    const char narrow = narrowLetter(letter);
    std::size_t count = 0;
    ACQ_BRIDGE_TRY
    count = acq::markerOutline(narrow, nullptr, 0);
    ACQ_BRIDGE_END
    array<double>^ result = gcnew array<double>(static_cast<int>(count) * 2);
    pin_ptr<double> pinned = &result[0];
    ACQ_BRIDGE_TRY
    acq::markerOutline(narrow, pinned, count);
    ACQ_BRIDGE_END
    return result;
}

double MarkerShape::Aspect(System::Char letter) {
    const char narrow = narrowLetter(letter);
    double aspect = 0.0;
    ACQ_BRIDGE_TRY
    aspect = acq::markerAspect(narrow);
    ACQ_BRIDGE_END
    return aspect;
}

double MarkerShape::StrokeRatio::get() {
    return acq::kMarkerStrokeRatio;
}

double MarkerShape::OutlineRatio::get() {
    return acq::kMarkerOutlineRatio;
}

long long ManagedImage::FinalizerReleaseCount::get() {
    return System::Threading::Interlocked::Read(finalizerReleases_);
}

long long ManagedImage::LiveNativeCount::get() {
    return acq::ImageBuffer::liveCount();
}

} // namespace AcqBridge
