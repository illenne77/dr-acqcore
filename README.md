# dr-acqcore

촬영부터 DICOM 전송까지, X-ray 장비 소프트웨어의 핵심 흐름을 한 저장소로 보여 주는 데모입니다.
앱 표시 이름은 **AcqCore Studio**입니다.

> **진단용이 아닙니다.** 포트폴리오·교육용 데모이며 임상에 쓸 수 없습니다.
> 실제 장비에는 연결되지 않고 가상 시뮬레이터로만 동작합니다. 의료기기 허가나 인증이 없습니다.

## 지금 상태

M3(DICOM, 보정, 검토 화면)까지 만들었습니다. 워크리스트에서 검사를 받아 촬영하고, 검토 화면에서 창(W/L)과 처리 단계를 바꿔 본 뒤 DX 파일로 저장해 PACS로 보냅니다. 보정 마법사로 다크·플랫·불량 화소 지도를 얻고, 로그 화면에서 전이 기록을 봅니다. AI 미리보기는 아직 없습니다(M4).

- 장비 프로토콜: `docs/protocol.md`
- DX 파일에 넣는 속성: `docs/dx-attributes.md`

## 실행

시뮬레이터를 먼저 켜고 앱을 켭니다.

```powershell
src\AcqCore.Simulators\bin\Debug\net10.0-windows\AcqCore.Simulators.exe
```

```powershell
src\AcqCore.App\bin\Debug\net10.0-windows\AcqCore.App.exe
```

시뮬레이터에는 가상 디텍터·제너레이터와 가상 PACS(127.0.0.1:47104, AE 제목 `SIMPACS`)가 들어 있습니다. 가상 PACS는 워크리스트 조회(C-FIND)에 가짜 검사 4건을 돌려주고 저장(C-STORE)을 받습니다.

공개 흉부 영상을 바탕으로 쓰려면 한 번 받아 둡니다. 없으면 합성 팬텀으로 동작합니다.

```powershell
.\tools\Get-TestData.ps1
```

다른 PACS(예: Orthanc)로 보내려면 앱 실행 파일 옆에 `acqcore.json`을 둡니다.

```json
{ "Host": "127.0.0.1", "Port": 4242, "CalledAeTitle": "ORTHANC", "CallingAeTitle": "ACQCORE" }
```

Orthanc를 Docker로 띄우는 설정은 `tools/orthanc/`에 있습니다. 워크리스트 파일을 쓰고 띄웁니다.

```powershell
src\AcqCore.Simulators\bin\Debug\net10.0-windows\AcqCore.Simulators.exe --write-worklist tools\orthanc\worklists
```

```powershell
docker compose -f tools\orthanc\docker-compose.yml up -d
```

이 설정은 인증을 끈 데모용이고 포트를 이 PC(127.0.0.1)에만 엽니다.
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

영상과 모델은 저장소에 넣지 않고, 받는 스크립트와 체크섬만 둡니다.

- 흉부 영상(CR 1장): The Cancer Imaging Archive의 COVID-19-AR 컬렉션, CC BY 4.0. Desai S, Baghal A, Wongsurawat T, et al. (2020). DOI: [10.7937/tcia.2020.py71-5978](https://doi.org/10.7937/tcia.2020.py71-5978). 인용 문구 전체는 DOI 쪽의 안내를 따릅니다. 시뮬레이터가 이 영상을 원시 영상의 바탕으로 씁니다(잡음, 게인 얼룩, 불량 화소를 더함).
- fo-dicom 5.2.6 (MS-PL): NuGet으로 받습니다.
- OpenCV (Apache-2.0), GoogleTest (BSD-3-Clause): vcpkg로 받습니다.