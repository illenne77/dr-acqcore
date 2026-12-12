# 구조

계층과 경계, 그리고 메모리·스레드·예외 규칙을 한곳에 모았습니다. 결정의 이유는 `decisions/`의 ADR에 있습니다.

## 계층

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

실선은 호출 방향, 점선은 네트워크 연결입니다.

| 경계 | 규칙 |
| --- | --- |
| 엔진 | .NET을 모릅니다. 공개 헤더(`include/acq`)에 OpenCV 타입과 `<thread>`·`<mutex>`·`<future>`가 없습니다 |
| 브리지 | 네이티브 타입과 관리 타입이 함께 나오는 유일한 곳입니다 |
| 앱 | 네이티브 타입을 모릅니다. 영상은 `IProcessedImage`, 서비스는 인터페이스로만 씁니다 |
| 장비·AI·DICOM | 모두 C#이고 서로를 참조하지 않습니다. 앱의 워크플로우가 묶습니다 |
| 시뮬레이터 | 앱과 다른 프로세스입니다. 앱은 포트 번호와 프로토콜(`protocol.md`)만 압니다 |

## 촬영 한 번의 흐름

```mermaid
stateDiagram-v2
    [*] --> Idle
    Idle --> PatientSelected: 검사 선택
    PatientSelected --> Ready: 장비 준비
    Ready --> Exposing: 촬영
    Exposing --> Processing: 영상 수신
    Processing --> Review: 처리 끝
    Review --> Ready: 재촬영
    Review --> Sending: 저장하고 전송
    Sending --> Done: 전송 끝(실패하면 대기열)
    Sending --> Review: 파일 저장 실패
    Done --> Idle: 다음 검사
    Idle --> Calibrating: 보정
    Calibrating --> Idle
    Fault --> Idle: 확인하고 재연결
```

- 검사 닫기(PatientSelected, Ready, Review → Idle)와 장비 오류(어느 상태에서든 → Fault)는 그림에서 뺐습니다.
- 상태는 `WorkflowStateMachine`만 바꿉니다. 표에 없는 전이는 거절합니다.
- AI 미리보기는 이 상태 기계 밖에 있습니다. Review에 새 영상이 생기면 따로 분석하고, 늦거나 실패해도 전이를 막지 않습니다.

## 검토 도구가 바꾸는 것

Review 상태에서 쓰는 도구는 "보는 방법만 바꾸는 것"과 "저장할 영상을 바꾸는 것"으로 나뉩니다.

| 도구 | 바꾸는 것 | 저장 파일 |
| --- | --- | --- |
| 줌, 팬, 화면 맞춤 | 화면의 변환만(`ImageViewport`) | 영향 없음 |
| 창(W/L), 흑백 반전 | 그릴 때의 창 | Window Center·Width, 반전은 화소에 반영(M3) |
| 회전, 뒤집기 | 영상 자체. 엔진이 새 영상을 만들고 앞의 것은 해제 | 화소, Rows·Columns, Patient Orientation |
| 좌우 표시(L/R) | 워크플로우가 든 좌표만. 화면에는 겹쳐 그림 | 저장할 때 사본에 새김. 검토 중인 영상은 그대로 |
| AI 히트맵·윤곽선 | 화면의 겹침 그림만 | 넣지 않음 |

- 방향은 "먼저 좌우로 뒤집고, 시계 방향으로 90도씩 0~3번"의 여덟 가지 중 하나로 엔진·브리지·앱·DICOM이 같은 뜻으로 씁니다. 처리 단계를 바꿔 다시 처리하면 겹친 방향을 다시 적용합니다.
- 좌우 표시의 글자 모양(꺾은선)은 엔진에 한 벌만 있고, 화면은 브리지로 그 좌표를 받아 그립니다. 그래서 화면과 파일의 모양이 같습니다.
- AI 활성 지도는 ONNX 그래프의 두 번째 출력입니다. 앱은 7×7 격자를 받아 색과 윤곽선만 계산합니다(ADR-0007).

## 메모리

- 화소는 네이티브 `acq::ImageBuffer`(이동 전용)가 가집니다. 관리 쪽에서는 `ManagedImage` 하나가 그것을 소유합니다.
- `Dispose`가 바로 해제합니다. 잊으면 종료자가 해제하고 횟수를 셉니다. 시험은 이 횟수가 늘지 않는지 봅니다.
- 처리 결과는 늘 새 `ManagedImage`입니다. 입력을 바꾸지 않습니다.
- 관리 배열은 호출 동안만 고정(`pin_ptr`)하고, 고정한 포인터를 보관하지 않습니다.
- 복사하는 곳과 하지 않는 곳:

| 경로 | 복사 |
| --- | --- |
| 장비에서 받은 원시 프레임 → 엔진 | 1번(`ManagedImage.FromPixels`) |
| 엔진 → 화면 | 없음. 엔진이 `WriteableBitmap.BackBuffer`에 바로 씁니다 |
| 엔진 → AI 입력 | 없음. 엔진이 관리 `float[]`에 바로 쓰고, ONNX Runtime이 그 배열 위에 텐서를 만듭니다 |
| 엔진 → DICOM 저장 | 1번(`CopyPixels`). 좌우 표시가 있으면 그 전에 새길 사본을 1번 더 만듭니다(`ManagedImage.Clone`) |
| 회전·뒤집기 | 새 영상 1개. 앞의 영상은 바로 해제합니다 |

- 앱의 `IProcessedImage` 구현은 잠금 하나로 "그리는 중에 해제"를 막습니다. 해제된 뒤의 그리기는 아무것도 하지 않고 false를 돌려줍니다.

## 스레드

- 엔진 호출(처리, 그리기, AI 전처리)과 추론은 작업 스레드에서 합니다. UI 스레드는 기다리지 않습니다.
- 그리기: UI 스레드가 `Lock`으로 버퍼를 잡고, 작업 스레드에서 엔진이 그 자리에 그린 뒤, UI 스레드가 `AddDirtyRect`와 `Unlock`을 부릅니다.
- 장비 이벤트, 워크플로우의 `Changed`, 로그의 `EntryAdded`는 아무 스레드에서나 올라옵니다. 뷰모델은 `IUiDispatcher`로 UI 스레드에 옮겨서 반영합니다.
- 워크플로우와 상태 기계는 각자 잠금 하나로 자기 상태를 지킵니다. 전이 요청이 여러 스레드에서 겹쳐도 한 번에 하나씩 처리합니다.
- 다시 처리(처리 단계 켜고 끄기)와 회전·뒤집기는 같은 잠금으로 한 번에 하나만 돕니다. 다시 처리를 기다리는 동안 설정이 또 바뀌면 마지막 설정만 처리합니다.
- 엔진의 공개 API는 스레드를 만들지 않습니다. 취소는 엔진이 단계를 시작하기 전마다 호출자가 준 확인 함수를 불러서 압니다. 브리지가 여기에 `CancellationToken`을 잇습니다.

## 예외

| 난 곳 | 바뀌는 모양 | 앱의 처리 |
| --- | --- | --- |
| 엔진 `acq::EngineError` | 브리지에서 `BridgeException`(오류 코드, 메시지) | 처리 실패로 기록하고 Fault |
| 엔진 취소 | `OperationCanceledException` | 조용히 그만둠 |
| 진행률 처리기 안의 관리 예외 | 브리지가 잡아 두고 처리를 멈춘 뒤 다시 던짐 | 위와 같음 |
| 장비 시간 초과·끊김·인터록 | `DeviceException`(오류 종류 포함) | Fault. "확인하고 재연결"로 Idle 복귀 |
| DICOM 전송 실패 | 예외를 올리지 않고 false | 파일을 대기열에 남기고 Done. "미전송 n건" 표시 |
| DICOM 파일 저장 실패 | 예외 | Review로 돌아가 다시 보낼 수 있게 함 |
| AI 모델 없음·추론 실패 | `AiException` | 미리보기 칸과 로그에만 적음. 상태를 바꾸지 않음 |

- 네이티브 예외가 관리 코드로 그대로 새지 않습니다. 브리지의 공개 메서드는 모두 변환 매크로로 감쌉니다.
- `/clr`에서 `catch (...)`는 관리 예외까지 잡으므로 쓰지 않습니다.
