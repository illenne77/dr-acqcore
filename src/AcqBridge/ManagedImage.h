#pragma once

namespace acq {
class ImageBuffer;
}

namespace AcqBridge {

/// <summary>표시용 창(Window Center / Window Width).</summary>
public value struct WindowLevel {
    property double Center;
    property double Width;
    property bool Invert;

    WindowLevel(double center, double width) {
        Center = center;
        Width = width;
        Invert = false;
    }
};

/// <summary>
/// 네이티브 16비트 영상 한 장을 소유한다. Dispose와 종료자가 같은 해제 함수를 부르고, 두 번 해제하지 않는다.
/// 객체 하나를 여러 스레드에서 동시에 쓰지 않는다. 쓰는 동안 다른 스레드에서 Dispose하지 않는다.
/// </summary>
public ref class ManagedImage sealed {
public:
    /// <summary>0으로 채운 영상을 만든다.</summary>
    ManagedImage(int width, int height);

    /// <summary>관리 배열(행 우선, width*height개)을 복사해 영상을 만든다.</summary>
    static ManagedImage^ FromPixels(array<System::UInt16>^ pixels, int width, int height);

    ~ManagedImage();

    property int Width { int get(); }
    property int Height { int get(); }
    property bool IsDisposed { bool get() { return native_ == nullptr; } }

    /// <summary>화소를 새 관리 배열로 복사한다.</summary>
    array<System::UInt16>^ ToArray();

    /// <summary>화소 값의 1%와 99% 지점으로 창을 잡는다.</summary>
    WindowLevel AutoWindowLevel();

    /// <summary>
    /// W/L을 적용한 8비트 영상을 buffer에 바로 쓴다(복사 없음). WriteableBitmap(Gray8)의 BackBuffer를 넘긴다.
    /// buffer는 호출 동안 유효해야 하고, Height * stride 바이트 이상이어야 한다.
    /// </summary>
    void RenderTo(System::IntPtr buffer, int stride, WindowLevel windowLevel);

    /// <summary>W/L을 적용한 8비트 영상을 새 관리 배열로 돌려준다(줄 간격은 Width).</summary>
    array<System::Byte>^ RenderToArray(WindowLevel windowLevel);

    /// <summary>
    /// AI 모델 입력을 만든다: 가운데 정사각형 → [low, high]를 [-1024, 1024]로 → size × size.
    /// 결과는 새 관리 배열(size * size개, 행 순서)이다. 그 위에 바로 텐서를 만들 수 있다.
    /// </summary>
    array<float>^ ToAiInput(int size, double low, double high, bool invert);

    /// <summary>
    /// 방향을 바꾼 새 영상을 만든다. 먼저 좌우로 뒤집고(flipHorizontal), 그다음 시계 방향으로 90도씩 quarterTurnsCw번(0..3) 돌린다.
    /// 이 영상은 그대로 남는다. 돌려받은 영상은 부른 쪽이 Dispose한다.
    /// </summary>
    ManagedImage^ Reorient(int quarterTurnsCw, bool flipHorizontal);

    /// <summary>화소를 복사한 새 영상을 만든다. 돌려받은 영상은 부른 쪽이 Dispose한다.</summary>
    ManagedImage^ Clone();

    /// <summary>
    /// 좌우 표시 글자('L' 또는 'R')를 이 영상에 새긴다. 좌표는 화소 격자의 연속 좌표이고 글자 상자의 중심이다.
    /// 글자는 value로, 테두리는 그 반대 값으로 그린다. 높이는 8화소 이상.
    /// </summary>
    void DrawMarker(System::Char letter, double centerX, double centerY, double height, System::UInt16 value);

    /// <summary>Dispose되지 않아 종료자가 네이티브 영상을 대신 해제한 횟수. 누수 감지에 쓴다.</summary>
    static property long long FinalizerReleaseCount { long long get(); }

    /// <summary>엔진에 지금 살아 있는 네이티브 영상 수(보정 데이터가 가진 것 포함).</summary>
    static property long long LiveNativeCount { long long get(); }

internal:
    // 네이티브 영상의 소유권을 넘겨받는다.
    explicit ManagedImage(acq::ImageBuffer* owned);

    // 해제됐으면 ObjectDisposedException.
    acq::ImageBuffer* Native();

protected:
    !ManagedImage();

private:
    void Release();

    acq::ImageBuffer* native_;
    static long long finalizerReleases_ = 0;
};

/// <summary>
/// 좌우 표시 글자의 모양. 엔진이 영상에 새기는 것과 같은 꺾은선이라, 화면에서 같은 모양으로 그릴 수 있다.
/// </summary>
public ref class MarkerShape abstract sealed {
public:
    /// <summary>꺾은선의 꼭짓점(x0, y0, x1, y1, ...). 글자 상자 기준: 세로 0..1, 가로 0..Aspect.</summary>
    static array<double>^ Outline(System::Char letter);

    /// <summary>글자 상자의 가로(세로를 1로 볼 때).</summary>
    static double Aspect(System::Char letter);

    /// <summary>글자 획의 굵기(글자 높이에 대한 비율).</summary>
    static property double StrokeRatio { double get(); }

    /// <summary>테두리 굵기(글자 높이에 대한 비율).</summary>
    static property double OutlineRatio { double get(); }
};

} // namespace AcqBridge
