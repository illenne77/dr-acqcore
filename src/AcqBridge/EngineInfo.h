#pragma once

namespace AcqBridge {

/// <summary>네이티브 엔진의 버전 정보. 브리지가 엔진과 링크됐는지 확인하는 데 쓴다.</summary>
public ref class EngineInfo abstract sealed {
public:
    /// <summary>AcqEngine 버전.</summary>
    static property System::String^ Version {
        System::String^ get();
    }

    /// <summary>엔진이 내부에서 쓰는 영상 라이브러리(OpenCV) 버전.</summary>
    static property System::String^ ImagingBackendVersion {
        System::String^ get();
    }
};

} // namespace AcqBridge
