# dr-acqcore

촬영부터 DICOM 전송까지, X-ray 장비 소프트웨어의 핵심 흐름을 한 저장소로 보여 주는 데모입니다.
앱 표시 이름은 **AcqCore Studio**입니다.

> **진단용이 아닙니다.** 포트폴리오·교육용 데모이며 임상에 쓸 수 없습니다.
> 실제 장비에는 연결되지 않고 가상 시뮬레이터로만 동작합니다. 의료기기 허가나 인증이 없습니다.

![시연: 장비 연결부터 촬영, 검토 도구(확대, 회전, 좌우 표시), AI 히트맵, PACS 전송, 로그까지](docs/media/demo.gif)

위 GIF 속 흉부 영상은 The Cancer Imaging Archive의 COVID-19-AR 컬렉션(CC BY 4.0)에서 온 것이고, 시뮬레이터가 잡음과 얼룩을 더한 뒤 엔진이 처리한 모습입니다. GIF를 찍은 뒤 시험 영상을 NIH ChestX-ray14의 한 장으로 바꿨으므로, 지금 `tools\Get-TestData.ps1`로 받아 실행하면 다른 영상이 보입니다. 출처는 아래 "출처와 라이선스"에 있습니다.

## 만든 이유

- X-ray 장비 소프트웨어에서 되풀이되는 구조(장비 통신, 보정과 영상처리, 검토, DICOM 전송)를 회사 자산 없이 처음부터 다시 정리했습니다.
- C++ 영상처리 엔진을 C++/CLI로 감싸 WPF 화면에서 쓰는 구조를 보여 줍니다. 네이티브 메모리의 소유, 예외 변환, 스레드 규칙을 브리지 한 곳에 모았습니다.
- 실제 장비 없이 돌아가도록 가상 디텍터·제너레이터·PACS를 함께 넣었습니다.

하지 않는 것: 실제 장비 드라이버, 인허가 대응, 판독 뷰어 기능, MPPS·Storage Commitment, 한 검사에서 여러 장을 찍는 흐름.

## 지금 상태

M6(검토 도구와 AI 히트맵)까지 만들었습니다.

- **촬영**: 워크리스트에서 검사를 받아 촬영하고, 엔진이 보정과 영상 처리를 합니다.
- **검토**: 휠로 확대, 끌어서 이동, 오른쪽 끌기로 창(W/L) 조절. 90도 회전과 뒤집기, 좌우 표시(L/R), 처리 단계 켜고 끄기.
- **저장과 전송**: DX 파일로 저장해 PACS로 보냅니다. 회전·뒤집기와 좌우 표시는 저장 파일의 화소에 들어갑니다.
- **AI 미리보기**: 공개 흉부 분류 모델의 점수와, 모델이 본 곳을 보이는 히트맵·윤곽선이 "참고용"으로 붙습니다. 화면에만 보이고 저장 파일에는 넣지 않습니다. 모델 파일이 없으면 미리보기만 꺼집니다.
- **보정과 로그**: 보정 마법사로 다크·플랫·불량 화소 지도를 얻고, 로그 화면에서 전이 기록을 봅니다.

판독용 도구(측정, 자유 주석, 여러 영상 배치)는 넣지 않았습니다.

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

### AI 미리보기 모델

모델 파일은 저장소에 없습니다. Python 3으로 한 번 만들어 둡니다. 공개 영상(`tools\Get-TestData.ps1`)이 먼저 있어야 합니다. 가중치(약 27 MB)는 스크립트가 TorchXRayVision의 GitHub 릴리스에서 받습니다.

```powershell
python -m venv .venv
```

```powershell
.venv\Scripts\python -m pip install torch --index-url https://download.pytorch.org/whl/cpu
```

```powershell
.venv\Scripts\python -m pip install torchxrayvision onnx onnxruntime onnxscript pydicom opencv-python-headless
```

```powershell
.venv\Scripts\python tools\export-model.py
```

`testdata\downloaded\chest-nih.onnx`가 생기고, 앱이 이 파일을 찾아 씁니다. 점수는 참고용이고 진단이 아닙니다. 0.5가 모델의 기준점입니다. 내보낼 때 쓴 패키지 버전은 `tools/ai-reference.json`에 있습니다.

히트맵은 class activation map으로 계산합니다. 격자가 7×7이라 위치는 대략이고, 색은 그 지도 안에서의 상대값입니다. 병변의 위치를 뜻하지 않습니다(`docs/decisions/ADR-0007-ai-activation-map.md`). M6 전에 만든 모델 파일에는 이 출력이 없으니 스크립트를 다시 돌립니다.

## 구조

```mermaid
flowchart TD
    App["AcqCore.App<br/>WPF, MVVM, 워크플로우"]
    Devices["AcqCore.Devices<br/>장비 프로토콜"]
    Dicom["AcqCore.Dicom<br/>DX 저장, C-FIND, C-STORE"]
    Ai["AcqCore.Ai<br/>ONNX Runtime 추론"]
    Bridge["AcqBridge<br/>C++/CLI"]
    Engine["AcqEngine<br/>C++20, OpenCV"]
    Sim["AcqCore.Simulators<br/>가상 디텍터·제너레이터·PACS"]

    App --> Devices
    App --> Dicom
    App --> Ai
    App --> Bridge
    Bridge --> Engine
    Devices -. TCP .-> Sim
    Dicom -. DICOM .-> Sim
```

엔진은 .NET을 모르고 앱은 네이티브 타입을 모릅니다. 둘이 만나는 곳은 C++/CLI 브리지 하나입니다. 실선은 호출 방향, 점선은 네트워크 연결입니다. 메모리·스레드·예외 규칙은 `docs/architecture.md`에 있습니다.
| 프로젝트 | 언어 | 역할 |
| --- | --- | --- |
| `AcqEngine` | C++20 (정적 라이브러리) | 보정·영상처리 엔진. .NET을 모름 |
| `AcqBridge` | C++/CLI (.NET 10) | 네이티브와 관리 코드가 만나는 유일한 곳 |
| `AcqCore.Devices` | C# | 장비 프로토콜 |
| `AcqCore.Ai` | C# | ONNX 추론(ONNX Runtime, CPU) |
| `AcqCore.Dicom` | C# | DICOM 저장·전송 |
| `AcqCore.App` | C# WPF | MVVM 앱 |
| `AcqCore.Simulators` | C# WPF | 가상 디텍터·제너레이터·PACS |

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

- `docs/architecture.md`: 계층과 경계, 메모리·스레드·예외 규칙
- `docs/decisions/`: 주요 결정 기록(ADR). 빌드 도구, AI 모델, 보정 알고리즘 출처, C++/CLI 브리지, 전처리와 추론의 경계, 공개 범위, AI 히트맵
- `docs/traceability.md`: 요구사항 → 설계 → 시험 추적표와 위험 목록(작성 방식 견본)
- `docs/mN-plan.md`, `docs/mN-report.md`: 마일스톤별 계획과 완료 보고
- `docs/open-questions.md`: 아직 정하지 못한 것

## 공개 범위

소스와 문서, 시연 GIF만 공개합니다. 실행 파일은 배포하지 않습니다(`docs/decisions/ADR-0006-release-scope.md`). 직접 빌드해서 돌려 볼 수 있지만, 진단이나 임상에 쓸 수 없고 실제 장비에는 연결되지 않습니다.

## 출처와 라이선스

이 저장소의 소스는 MIT 라이선스입니다(`LICENSE`).

영상과 모델은 저장소에 넣지 않고, 받는 스크립트와 체크섬만 둡니다. 시연 GIF(`docs/media/demo.gif`)에는 아래 흉부 영상을 처리한 화면이 들어 있습니다.
- 시험 영상(1장): NIH ChestX-ray14의 `00000661_000.png`, NIH Clinical Center 제공(<https://nihcc.app.box.com/v/ChestXray-NIHCC>). 이용에 제한이 없고, 다운로드 사이트 링크·NIH Clinical Center 표기·아래 CVPR 2017 논문 인용을 요구합니다(같은 사이트의 `FAQ_CHESTXRAY.pdf` Q04, 2026-12-13 확인). 심장비대(Cardiomegaly) 영상이고 같은 사이트의 `BBox_List_2017.csv`에 위치 상자가 있습니다. `tools\Get-TestData.ps1`이 2 GB 묶음을 흘려 읽어 이 한 장만 남기고 DICOM 파일로 감쌉니다(8비트 PNG, 1024×1024). 시뮬레이터가 이 영상을 원시 영상의 바탕으로 씁니다(잡음, 게인 얼룩, 불량 화소를 더함). 이 영상이 아래 모델의 학습에 쓰였는지는 확인하지 못했습니다(NIH의 `test_list.txt`에는 들어 있습니다).
- 시연 GIF 속 흉부 영상(CR 1장, 예전 시험 영상): The Cancer Imaging Archive의 COVID-19-AR 컬렉션, CC BY 4.0. Desai S, Baghal A, Wongsurawat T, et al. (2020). DOI: [10.7937/tcia.2020.py71-5978](https://doi.org/10.7937/tcia.2020.py71-5978). 인용 문구 전체는 DOI 쪽의 안내를 따릅니다.
- 흉부 분류 모델: TorchXRayVision DenseNet121, 가중치 `densenet121-res224-nih`. 코드는 Apache-2.0입니다. 가중치의 이용 조건은 원문을 확인하지 못했습니다(`docs/decisions/ADR-0002-ai-model-weights.md`). Cohen JP et al., "TorchXRayVision: A library of chest X-ray datasets and models", MIDL 2022, [arXiv:2111.00595](https://arxiv.org/abs/2111.00595).
- 그 가중치의 학습 데이터: NIH ChestX-ray14, NIH Clinical Center 제공(<https://nihcc.app.box.com/v/ChestXray-NIHCC>). Wang X et al., "ChestX-ray8: Hospital-scale Chest X-ray Database and Benchmarks on Weakly-Supervised Classification and Localization of Common Thorax Diseases", CVPR 2017, doi:[10.1109/CVPR.2017.369](https://doi.org/10.1109/CVPR.2017.369).
- 히트맵 계산 방법: Zhou B et al., "Learning Deep Features for Discriminative Localization", CVPR 2016, [arXiv:1512.04150](https://arxiv.org/abs/1512.04150).
- ONNX Runtime 1.32.0 (MIT): NuGet으로 받습니다.
- fo-dicom 5.2.6 (MS-PL): NuGet으로 받습니다.
- CommunityToolkit.Mvvm 8.4.2 (MIT), Microsoft.Extensions.DependencyInjection 10.0.16 (MIT): NuGet으로 받습니다.
- OpenCV (Apache-2.0), GoogleTest (BSD-3-Clause): vcpkg로 받습니다.