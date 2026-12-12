# ADR-0004: 네이티브 엔진과 WPF 앱 사이는 C++/CLI 브리지 하나

- 상태: 채택 (M1에서 만들고 M5에 기록)
- 날짜: 2026-12-12

## 결정

C++ 엔진(`AcqEngine`)과 C# 앱 사이에 C++/CLI 프로젝트(`AcqBridge`) 하나를 둡니다. 네이티브 타입과 관리 타입이 함께 나오는 코드는 이 프로젝트에만 있습니다. 빌드 도구에 관한 결정은 ADR-0001에 있습니다.

## 견준 방법

| 방법 | 좋은 점 | 걸리는 점 |
| --- | --- | --- |
| P/Invoke | 크로스 플랫폼, `dotnet build`로 빌드됨 | 엔진 위에 C API를 한 겹 더 만들어야 함. 객체 수명과 예외 변환을 C# 쪽에서 손으로 맞춰야 함 |
| COM | 언어 중립 | 등록·배포가 무겁고, 이 크기의 데모에는 과함 |
| C++/CLI | C++ 클래스를 그대로 부르고, 소유·예외·고정(pin)을 한 곳에 모을 수 있음 | Windows와 MSVC에 묶임. `dotnet build`로 빌드되지 않음 |

이 데모는 Windows의 WPF 앱이라 C++/CLI의 제약이 문제가 되지 않습니다. 기존 C++ 엔진을 WPF 화면에서 쓰는 구조를 보여 주는 것이 목적이기도 합니다.

## 브리지가 지키는 규칙

- **소유**: 네이티브 `acq::ImageBuffer`는 `ManagedImage` 하나가 가집니다. `Dispose`가 바로 해제하고, 잊었을 때는 종료자가 해제하면서 횟수를 셉니다(시험이 0인지 봅니다).
- **고정**: 관리 배열은 호출 동안만 `pin_ptr`로 고정합니다. 고정한 포인터를 보관하지 않습니다.
- **복사**: 화면에 그릴 때는 `WriteableBitmap`의 버퍼에, AI 입력은 관리 `float[]`에 엔진이 바로 씁니다. 중간 사본을 만들지 않습니다.
- **예외**: `acq::EngineError`와 `std::exception`은 `BridgeException`(오류 코드 포함)으로 바꿉니다. 취소는 `OperationCanceledException`입니다. `/clr`에서 `catch (...)`는 관리 예외까지 잡으므로 쓰지 않습니다.
- **콜백**: 진행률 처리기에서 난 관리 예외는 네이티브 스택을 지나가지 않게 잡아 두었다가, 처리를 멈춘 뒤 다시 던집니다.
- **헤더**: 엔진의 공개 헤더에는 OpenCV 타입과 `<thread>`·`<mutex>`·`<future>`를 넣지 않습니다. 브리지가 `/clr`로 그 헤더를 컴파일하기 때문입니다.

## 확인

- 누수: `LeakTests`(해제 뒤 살아 있는 네이티브 영상 0, 종료자 해제 횟수 증가 0)
- 예외 변환: `ExceptionTests`
- 복사 없는 그리기: `RenderTests`(엔진 직접 호출 결과와 화소 단위로 같음)
- AI 입력: `AiInputTests`

## 감수하는 것

- 빌드는 Visual Studio 2026의 MSBuild에서만 됩니다. CI도 Windows 러너를 씁니다.
- 브리지 API가 바뀌면 C++/CLI와 C# 양쪽을 고쳐야 합니다. 그래서 브리지의 공개 면을 작게 둡니다(`ManagedImage`, `ProcessingPipeline`, `CalibrationStore`, `EngineInfo`, `BridgeException`).
