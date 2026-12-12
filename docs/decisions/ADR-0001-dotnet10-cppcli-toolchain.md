# ADR-0001: .NET 10과 C++/CLI 빌드 도구

- 상태: 채택 (M0)
- 날짜: 2026-12-12

## 결정

- 대상 프레임워크는 .NET 10(LTS)입니다.
- 브리지는 C++/CLI(`/clr:netcore`, vcxproj의 `CLRSupport=NetCore`)로 만들고 Visual Studio 2026(MSVC 14.5x)으로 빌드합니다.
- 솔루션은 `AcqCore.slnx` 하나이고 MSBuild로 빌드합니다. 플랫폼은 x64 하나입니다.
- 네이티브 의존성(OpenCV, GoogleTest)은 vcpkg 매니페스트(`vcpkg.json`)로 받고, 트리플릿은 `x64-windows-static-md`입니다.

## 이유

- .NET 8과 9는 2026-11-10에 지원이 끝났습니다. .NET 10은 2028년 11월까지 지원됩니다.
- C++/CLI 프로젝트는 `dotnet build`로 빌드되지 않아 MSBuild가 필요합니다.
- `/clr`로 빌드한 DLL은 동적 CRT(`/MD`)를 써야 하므로, 정적 라이브러리도 `/MD`로 맞춘 트리플릿을 씁니다.
- vcpkg 설치는 `AcqEngine` 프로젝트에서만 돌리고(`VcpkgManifestInstall`), 다른 C++ 프로젝트는 같은 `vcpkg_installed` 폴더를 읽습니다. 병렬 빌드에서 설치가 겹치지 않게 하려는 것입니다.

## 확인한 것

확인 결과는 `docs/m0-report.md`에 적습니다.

## 견준 대안

- P/Invoke: C API를 따로 만들어야 하고, 객체 수명과 예외 변환을 C# 쪽에서 손으로 맞춰야 합니다.
- COM: 등록과 배포가 무겁습니다.
- C++/CLI: 네이티브 객체의 소유, 예외 변환, 스레드 규칙을 한 프로젝트에 모을 수 있습니다. 대신 Windows와 MSVC에 묶입니다.
