# dr-acqcore

촬영부터 DICOM 전송까지, X-ray 장비 소프트웨어의 핵심 흐름을 한 저장소로 보여 주는 데모입니다.
앱 표시 이름은 **AcqCore Studio**입니다.

> **진단용이 아닙니다.** 포트폴리오·교육용 데모이며 임상에 쓸 수 없습니다.
> 실제 장비에는 연결되지 않고 가상 시뮬레이터로만 동작합니다. 의료기기 허가나 인증이 없습니다.

## 지금 상태

M2(장비와 워크플로우)까지 만들었습니다. C++ 엔진과 C++/CLI 브리지, 가상 디텍터·제너레이터, 촬영 상태 기계와 WPF 화면이 있습니다. 검사를 고르고 촬영 단추를 누르면 합성 팬텀 영상을 받아 처리해 보여 줍니다. DICOM과 AI는 아직 없습니다. 장비 프로토콜은 `docs/protocol.md`에 있습니다.

## 구조

| 프로젝트 | 언어 | 역할 |
| --- | --- | --- |
| `AcqEngine` | C++20 (정적 라이브러리) | 보정·영상처리 엔진. .NET을 모름 |
| `AcqBridge` | C++/CLI (.NET 10) | 네이티브와 관리 코드가 만나는 유일한 곳 |
| `AcqCore.Devices` | C# | 장비 프로토콜 |
| `AcqCore.Ai` | C# | ONNX 추론 |
| `AcqCore.Dicom` | C# | DICOM 저장·전송 |
| `AcqCore.App` | C# WPF | MVVM 앱 |
| `AcqCore.Simulators` | C# WPF | 가상 디텍터·제너레이터 |

## 빌드

필요한 것: Windows, Visual Studio 2026(C++ 데스크톱 개발, .NET 데스크톱 개발, C++/CLI 지원, vcpkg 구성 요소), .NET 10.

```powershell
msbuild AcqCore.slnx -restore -m -p:Configuration=Debug -p:Platform=x64
```

C++/CLI 프로젝트가 있어 `dotnet build`로는 빌드되지 않습니다. 첫 빌드는 vcpkg가 OpenCV를 빌드하느라 오래 걸립니다.

## 시험

```powershell
artifacts\bin\AcqEngine.Tests\Debug\AcqEngine.Tests.exe
```

```powershell
Get-ChildItem tests -Filter *.csproj -Recurse | ForEach-Object { dotnet test $_.FullName --no-build -c Debug -p:Platform=x64 }
```

## 문서

- `docs/decisions/`: 주요 결정 기록(ADR)
- `docs/mN-plan.md`, `docs/mN-report.md`: 마일스톤별 계획과 완료 보고
- `docs/open-questions.md`: 아직 정하지 못한 것

## 출처와 라이선스

쓰는 공개 자료(영상, 모델)의 출처와 라이선스는 받는 시점에 이 절에 적습니다. M0에는 아직 없습니다.

- OpenCV (Apache-2.0), GoogleTest (BSD-3-Clause): vcpkg로 받습니다.
