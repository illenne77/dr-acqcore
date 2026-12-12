#include "EngineInfo.h"

#include "acq/version.h"

namespace AcqBridge {

System::String^ EngineInfo::Version::get() {
    return gcnew System::String(acq::engineVersion());
}

System::String^ EngineInfo::ImagingBackendVersion::get() {
    return gcnew System::String(acq::imagingBackendVersion());
}

} // namespace AcqBridge
