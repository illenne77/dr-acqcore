#include "CalibrationStore.h"

#include "acq/calibration.h"

#include "Interop.h"

using namespace System;

namespace AcqBridge {

CalibrationStore::CalibrationStore() : native_(new acq::CalibrationSet()) {}

CalibrationStore::~CalibrationStore() {
    this->!CalibrationStore();
}

CalibrationStore::!CalibrationStore() {
    acq::CalibrationSet* owned = native_;
    native_ = nullptr;
    delete owned;
}

acq::CalibrationSet* CalibrationStore::Native() {
    if (native_ == nullptr) {
        throw gcnew ObjectDisposedException("CalibrationStore");
    }
    return native_;
}

void CalibrationStore::SetDark(ManagedImage^ dark) {
    if (dark == nullptr) {
        throw gcnew ArgumentNullException("dark");
    }
    acq::CalibrationSet* set = Native();
    acq::ImageBuffer* image = dark->Native();
    ACQ_BRIDGE_TRY
    set->setDark(*image);
    ACQ_BRIDGE_END
    GC::KeepAlive(dark);
    GC::KeepAlive(this);
}

void CalibrationStore::SetFlat(ManagedImage^ flat) {
    if (flat == nullptr) {
        throw gcnew ArgumentNullException("flat");
    }
    acq::CalibrationSet* set = Native();
    acq::ImageBuffer* image = flat->Native();
    ACQ_BRIDGE_TRY
    set->setFlat(*image);
    ACQ_BRIDGE_END
    GC::KeepAlive(flat);
    GC::KeepAlive(this);
}

void CalibrationStore::SetDefectMap(array<Byte>^ map, int width, int height) {
    if (map == nullptr) {
        throw gcnew ArgumentNullException("map");
    }
    acq::CalibrationSet* set = Native();
    if (map->Length == 0 || map->LongLength != static_cast<long long>(width) * height) {
        throw gcnew ArgumentException("map의 길이가 width * height와 다릅니다.", "map");
    }
    pin_ptr<Byte> pinned = &map[0];
    ACQ_BRIDGE_TRY
    set->setDefectMap(pinned, width, height);
    ACQ_BRIDGE_END
    GC::KeepAlive(this);
}

void CalibrationStore::Clear() {
    Native()->clear();
    GC::KeepAlive(this);
}

bool CalibrationStore::HasDark::get() {
    bool result = Native()->hasDark();
    GC::KeepAlive(this);
    return result;
}

bool CalibrationStore::HasFlat::get() {
    bool result = Native()->hasFlat();
    GC::KeepAlive(this);
    return result;
}

bool CalibrationStore::HasDefectMap::get() {
    bool result = Native()->hasDefectMap();
    GC::KeepAlive(this);
    return result;
}

void CalibrationStore::Save(String^ path) {
    acq::CalibrationSet* set = Native();
    std::wstring nativePath = Detail::ToWide(path);
    ACQ_BRIDGE_TRY
    set->save(nativePath);
    ACQ_BRIDGE_END
    GC::KeepAlive(this);
}

void CalibrationStore::Load(String^ path) {
    acq::CalibrationSet* set = Native();
    std::wstring nativePath = Detail::ToWide(path);
    ACQ_BRIDGE_TRY
    set->load(nativePath);
    ACQ_BRIDGE_END
    GC::KeepAlive(this);
}

} // namespace AcqBridge
