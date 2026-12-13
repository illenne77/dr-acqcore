# dr-acqcore

촬영부터 DICOM 전송까지, X-ray 장비 소프트웨어의 핵심 흐름을 한 저장소로 보여 주는 데모

앱 표시 이름 **AcqCore Studio**

> **진단용이 아닙니다.** 포트폴리오·교육용 데모이며 임상에 사용 불가능
> 실제 장비에는 연결되지 않고 가상 시뮬레이터로만 동작됨. 의료기기 허가나 인증이 없음.

![시연: 장비 연결부터 촬영, 검토 도구(확대, 회전, 좌우 표시), AI 히트맵, PACS 전송, 로그](docs/media/demo.gif)

화면 속 흉부 영상은 NIH Clinical Center의 ChestX-ray14에서 온 한 장이고, 시뮬레이터가 잡음과 얼룩을 더한 뒤 엔진이 처리함. 출처는 아래 "출처와 라이선스"에 있음.

## 작업 이유

- X-ray 장비 소프트웨어 구조(장비 통신, 보정과 영상처리, 검토, DICOM 전송)를 회사 자산 없이 처음부터 다시 정리하였음.
- C++ 영상처리 엔진을 C++/CLI로 감싸 WPF 화면에서 쓰는 구조를 보여주고 있음. 네이티브 메모리의 소유, 예외 변환, 스레드 규칙을 브리지 한 곳에 모아놓음.
- 실제 장비 없이 돌아가도록 가상 디텍터·제너레이터·PACS를 함께 구성.

미작업: 실제 장비 드라이버, 인허가 대응, 판독 뷰어 기능, MPPS·Storage Commitment, 하나의 스터디에서 다중 촬영 기능.

판독 뷰어 쪽(측정, 주석, CT/MR, MPR)은 별도 프로젝트 ViewCore에서 다룸. 소스는 비공개이고 쇼케이스만 공개: [dicom-viewcore-showcase](https://github.com/illenne77/dicom-viewcore-showcase)

## 현재 상황

검토 도구와 AI 히트맵까지 구현됨.

- **촬영**: 워크리스트에서 검사를 받아 촬영하고, 엔진이 보정과 영상 처리를 진행.
- **검토**: Wheel Zoom, Pan, 오른쪽 버튼 드래그로 W/L 조절. 90도 회전, Flip, Mirror, L/R Marker, 처리 단계 ON/OFF.
- **저장과 전송**: DX 파일로 저장해 PACS로 전송. 회전, Flip, Mirror, Marker는 저장 파일의 Pixel Data에 적용됨.
- **AI 미리보기**: 공개 흉부 분류 모델의 점수와, 히트맵·윤곽선이 "참고용"으로 보임. 화면에만 보이고 저장 파일에는 미적용. 모델 파일이 없으면 보이지 않음.
- **보정과 로그**: 보정 마법사로 다크·플랫·불량 픽셀 맵을 얻고, 로그 화면에서 전이 기록을 볼 수 있음.

판독용 도구(측정, 주석, 다중 레이아웃)는 구현하지 않음.

- 장비 프로토콜: `docs/protocol.md`
- DX 파일에 넣는 속성: `docs/dx-attributes.md`

## 실행

시뮬레이터를 먼저 실행하고 앱을 실행.

```powershell
src\AcqCore.Simulators\bin\Debug\net10.0-windows\AcqCore.Simulators.exe
```

```powershell
src\AcqCore.App\bin\Debug\net10.0-windows\AcqCore.App.exe
```

시뮬레이터에는 가상 디텍터·제너레이터와 가상 PACS(127.0.0.1:47104, AE 제목 `SIMPACS`)가 들어 있음. 가상 PACS는 워크리스트 조회(C-FIND)에 모의 검사 4건을 돌려주고 저장(C-STORE)을 받음.

공개 흉부 영상을 바탕으로 쓰려면 한 번 받아야함. 없으면 합성 팬텀으로 동작됨.

```powershell
.\tools\Get-TestData.ps1
```

다른 PACS(예: Orthanc)로 보내려면 앱 실행 파일 옆에 `acqcore.json`이 존재해야함.

```json
{ "Host": "127.0.0.1", "Port": 4242, "CalledAeTitle": "ORTHANC", "CallingAeTitle": "ACQCORE" }
```

Orthanc를 Docker로 띄우는 설정은 `tools/orthanc/`에 있음. 워크리스트 파일을 쓰고 띄움.

```powershell
src\AcqCore.Simulators\bin\Debug\net10.0-windows\AcqCore.Simulators.exe --write-worklist tools\orthanc\worklists
```

```powershell
docker compose -f tools\orthanc\docker-compose.yml up -d
```

이 설정은 인증을 끈 데모용이고 포트를 이 PC(127.0.0.1)에만 오픈.

### AI 미리보기 모델

모델 파일은 저장소에 없음. Python 3으로 한 번 생성해야함. 공개 영상(`tools\Get-TestData.ps1`)이 먼저 존재해야함. 가중치(약 27 MB)는 스크립트가 TorchXRayVision의 GitHub 릴리스에서 받음.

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

`testdata\downloaded\chest-nih.onnx`가 생기고, 앱이 이 파일을 찾아서 사용. 점수는 참고용이고 진단이 아님. 0.5가 모델의 기준점. 내보낼 때 쓴 패키지 버전은 `tools/ai-reference.json`에 있음.

히트맵은 class activation map으로 계산. 격자가 7×7이라 위치는 대략적임. 영상 위 표시는 처음에 꺼져 있고, 켜면 그 소견 쪽으로 본 칸만 그리며 점수가 낮을수록 옅게 그려짐. 병변의 위치를 의미하지 않음(`docs/decisions/ADR-0007-ai-activation-map.md`). M6 전에 만든 모델 파일에는 이 출력이 없으니 스크립트를 다시 돌려야함.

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

엔진은 .NET을 모르고 앱은 네이티브 타입을 모름. C++/CLI 브리지를 통해 연동됨. 실선은 호출 방향, 점선은 네트워크 연결. 메모리·스레드·예외 규칙은 `docs/architecture.md`에 있음.
| 프로젝트 | 언어 | 역할 |
| --- | --- | --- |
| `AcqEngine` | C++20 (정적 라이브러리) | 보정·영상처리 엔진 |
| `AcqBridge` | C++/CLI (.NET 10) | 네이티브와 관리 코드 브리지 |
| `AcqCore.Devices` | C# | 장비 프로토콜 |
| `AcqCore.Ai` | C# | ONNX 추론(ONNX Runtime, CPU) |
| `AcqCore.Dicom` | C# | DICOM 저장·전송 |
| `AcqCore.App` | C# WPF | MVVM 앱 |
| `AcqCore.Simulators` | C# WPF | 가상 디텍터·제너레이터·PACS |

## 빌드

필요항목: Windows, Visual Studio 2026(C++ 데스크톱 개발, .NET 데스크톱 개발, C++/CLI 지원, vcpkg 구성 요소), .NET 10.

```powershell
msbuild AcqCore.slnx -restore -m -p:Configuration=Debug -p:Platform=x64
```

C++/CLI 프로젝트가 있어 `dotnet build`로는 빌드되지 않음. 첫 빌드는 vcpkg가 OpenCV를 빌드하여 오래 걸림.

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
- `docs/open-questions.md`: 아직 미정인 항목

## 공개 범위

소스와 문서, 시연 GIF만 공개. 실행 파일은 배포하지 않음(`docs/decisions/ADR-0006-release-scope.md`). 직접 빌드해서 돌려 볼 수 있지만, 진단이나 임상에 쓸 수 없고 실제 장비에는 연결되지 않음.

## 출처와 라이선스

이 저장소의 소스는 MIT 라이선스(`LICENSE`).

영상과 모델은 저장소에 넣지 않고, 받는 스크립트와 체크섬만 존재. 시연 GIF(`docs/media/demo.gif`)에는 아래 흉부 영상을 처리한 화면이 들어 있음.
- 시험 영상(1장): NIH ChestX-ray14의 `00000661_000.png`, NIH Clinical Center 제공(<https://nihcc.app.box.com/v/ChestXray-NIHCC>). 이용에 제한이 없고, 다운로드 사이트 링크·NIH Clinical Center 표기·아래 CVPR 2017 논문 인용을 요구함(같은 사이트의 `FAQ_CHESTXRAY.pdf` Q04, 2026-12-13 확인). 심장비대(Cardiomegaly) 영상이고 같은 사이트의 `BBox_List_2017.csv`에 위치 상자가 있음. `tools\Get-TestData.ps1`이 2 GB 묶음을 흘려 읽어 이 한 장만 남기고 DICOM 파일로 감쌈(8비트 PNG, 1024×1024). 시뮬레이터가 이 영상을 원시 영상의 바탕으로 씀(잡음, 게인 얼룩, 불량 화소를 더함). 이 영상이 아래 모델의 학습에 쓰였는지는 확인하지 못함(NIH의 `test_list.txt`에는 들어 있음).
- 흉부 분류 모델: TorchXRayVision DenseNet121, 가중치 `densenet121-res224-nih`. 코드는 Apache-2.0. 가중치의 이용 조건은 원문을 확인하지 못함(`docs/decisions/ADR-0002-ai-model-weights.md`). Cohen JP et al., "TorchXRayVision: A library of chest X-ray datasets and models", MIDL 2022, [arXiv:2111.00595](https://arxiv.org/abs/2111.00595).
- 가중치의 학습 데이터: NIH ChestX-ray14, NIH Clinical Center 제공(<https://nihcc.app.box.com/v/ChestXray-NIHCC>). Wang X et al., "ChestX-ray8: Hospital-scale Chest X-ray Database and Benchmarks on Weakly-Supervised Classification and Localization of Common Thorax Diseases", CVPR 2017, doi:[10.1109/CVPR.2017.369](https://doi.org/10.1109/CVPR.2017.369).
- 히트맵 계산 방법: Zhou B et al., "Learning Deep Features for Discriminative Localization", CVPR 2016, [arXiv:1512.04150](https://arxiv.org/abs/1512.04150).
- ONNX Runtime 1.32.0 (MIT): NuGet으로 받음.
- fo-dicom 5.2.6 (MS-PL): NuGet으로 받음.
- CommunityToolkit.Mvvm 8.4.2 (MIT), Microsoft.Extensions.DependencyInjection 10.0.16 (MIT): NuGet으로 받음.
- OpenCV (Apache-2.0), GoogleTest (BSD-3-Clause): vcpkg로 받음.
