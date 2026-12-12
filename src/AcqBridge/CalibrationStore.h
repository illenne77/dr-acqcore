#pragma once

#include "ManagedImage.h"

namespace acq {
class CalibrationSet;
}

namespace AcqBridge {

/// <summary>
/// 다크·플랫 프레임과 불량 화소 지도 묶음. 넣는 데이터는 복사해서 보관하므로,
/// 넘긴 ManagedImage는 호출 뒤에 바로 Dispose해도 된다.
/// </summary>
public ref class CalibrationStore sealed {
public:
    CalibrationStore();
    ~CalibrationStore();

    void SetDark(ManagedImage^ dark);
    void SetFlat(ManagedImage^ flat);
    /// <summary>map은 width*height 바이트이고, 0이 아닌 값이 불량 화소다.</summary>
    void SetDefectMap(array<System::Byte>^ map, int width, int height);
    void Clear();

    property bool HasDark { bool get(); }
    property bool HasFlat { bool get(); }
    property bool HasDefectMap { bool get(); }

    void Save(System::String^ path);
    void Load(System::String^ path);

internal:
    acq::CalibrationSet* Native();

protected:
    !CalibrationStore();

private:
    acq::CalibrationSet* native_;
};

} // namespace AcqBridge
