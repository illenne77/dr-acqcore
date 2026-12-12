# M2 완료 보고: 장비와 워크플로우

- 날짜: 2026-12-12
- 상태: 사용자 승인 대기. 커밋과 푸시는 하지 않았습니다.

## 완료 조건

| 조건 | 몫 | 결과 | 확인 방법 |
| --- | --- | --- | --- |
| 프레임 파서가 잘린 프레임, 이어 붙은 프레임, 잘못된 체크섬을 다룸 | Claude | 통과 | `FrameTests` 9건 |
| 요청 시간 초과와 재시도, 끊김 감지, 재연결 | Claude | 통과 | `DeviceConnectionTests` 11건 (메모리 전송 계층) |
| 상태 기계가 허용된 전이만 받음 | Claude | 통과 | `WorkflowStateMachineTests`: 허용 14건 각각, 그 밖의 조합 전부 거절 |
| 촬영 명령 하나로 영상 수신·처리 뒤 Review | Claude | 통과 | 통합 시험 `One_expose_command_receives_and_processes_an_image` |
| 오류 주입 3종이 Fault로 가고 확인 뒤 Idle로 복귀 | Claude | 통과 | 통합 시험 3건. 복귀 뒤 다시 촬영해 Review까지 확인 |
| 시뮬레이터 창과 앱 창에서 촬영 단추로 영상이 보임 | 사람 | 미확인 | 아래 "사람이 볼 것" |
| 푸시 뒤 CI 통과 | 사람 | 미확인 | 푸시 전 |

## 만든 것

- `AcqCore.Devices`: 프레임과 CRC-16, 파서(`System.IO.Pipelines`), `ITransport`와 TCP 구현, `DeviceConnection`(요청·응답, 시간 초과, 재시도, 끊김 감지), `DetectorClient`, `GeneratorClient`. 프로토콜은 `docs/protocol.md`에 적었습니다.
- `AcqCore.Simulators`: `SimulatorHost`(가상 디텍터·제너레이터, 창과 분리), 합성 팬텀, 오류 주입 3종(인터록, 영상 전송 중 끊김, 응답 지연), 상태와 기록을 보여 주는 창.
- `AcqCore.App`: `WorkflowStateMachine`, `AcquisitionWorkflow`, 서비스 인터페이스와 DI, 브리지를 감싼 `BridgeImageProcessingService`, 뷰모델 3개(주 창, 워크리스트, 촬영), `WriteableBitmap`에 바로 그리는 영상 표시 컨트롤.
- 패키지: CommunityToolkit.Mvvm 8.4.2, Microsoft.Extensions.DependencyInjection 10.0.16. 버전은 `dotnet package search`로 확인했습니다. MVVM 소스 생성기는 쓰지 않았습니다.

## 시험 결과

PC: AMD Ryzen AI 5 330, Windows 11. Debug와 Release 각각 빌드 뒤 실행. 경고 0, 오류 0.

| 시험 | 건수 | 결과 |
| --- | --- | --- |
| 엔진 GoogleTest | 37 | 통과 |
| `AcqBridge.Tests` | 29 | 통과 |
| `AcqCore.Devices.Tests` | 20 | 통과 |
| `AcqCore.App.Tests` | 40 | 통과 |
| `AcqCore.IntegrationTests` | 7 | 통과 (약 7초) |
| `AcqCore.Ai.Tests`, `AcqCore.Dicom.Tests` | 각 1 | 통과 (뼈대) |

- 장비·앱·통합 시험은 Debug에서 5번 더 반복했고 실패는 없었습니다.
- 통합 시험은 시뮬레이터를 프로세스 안에 임의 포트로 띄우고, 실제 TCP 클라이언트와 실제 엔진(브리지)을 씁니다. 영상은 256×256입니다.
- 창 시동: 시뮬레이터와 앱 실행 파일을 띄워 5초 뒤에도 창이 응답하고 포트 47001~47003이 열린 것을 확인했습니다. 단추는 누르지 않았습니다.

## 계획과 달라진 점

- 상태 기계에 Review → Idle(검사 닫기) 전이를 넣었습니다. 설계서 5장에는 없습니다. M2에는 전송이 없어, 이 전이가 없으면 Review에서 다음 검사로 갈 길이 없습니다. M3에서 전송이 들어오면 남길지 정해야 합니다.
- 준비 단계에서 다크 프레임을 한 번 받아 오프셋 보정만 켭니다. 게인과 불량 화소 보정은 보정 데이터가 없어 꺼 둡니다(M1 결정대로 앱이 끕니다). 그래서 화면의 영상은 가장자리가 어둡고 불량 화소가 보입니다.
- `Directory.Build.targets`를 새로 넣었습니다. WPF SDK가 암시적 using에서 `System.IO`를 빼서, 모든 C# 프로젝트에 다시 넣습니다.

## 확인하지 못한 것

- 화면 동작 전체: 단추 조작, 영상 표시, 오류 알림 막대, 이벤트 기록 스크롤. 뷰모델까지만 시험했습니다.
- `ProcessedImageView`(BackBuffer에 작업 스레드가 그리는 경로)는 자동 시험이 없습니다.
- 3000×3000급 큰 영상의 전송 시간. 시뮬레이터 기본은 1024×1024입니다.
- 앱이 연결된 채 시뮬레이터를 껐다 켜는 조작. 통합 시험은 시뮬레이터 종료 → Fault까지만 봅니다.
- CI. 통합 시험이 로컬 TCP 포트를 쓰는데, 러너에서 돌려 보지 않았습니다.

## 사람이 볼 것

1. `src\AcqCore.Simulators\bin\Debug\net10.0-windows\AcqCore.Simulators.exe`를 띄웁니다.
2. `src\AcqCore.App\bin\Debug\net10.0-windows\AcqCore.App.exe`를 띄우고 "장비 연결"을 누릅니다.
3. 검사를 고르고 "검사 선택" → "준비" → "촬영". 가운데에 팬텀 영상이 보여야 합니다.
4. 시뮬레이터의 오류 주입 단추를 누른 뒤 촬영하면 빨간 막대에 이유가 보이고, "확인하고 재연결"로 대기 상태로 돌아와야 합니다.

## 결정이 필요한 것

1. Review → Idle(검사 닫기) 전이를 그대로 둘지. 권고: 둡니다. 보내지 않고 닫는 경우는 M3 뒤에도 있습니다.
2. M3에서 화면에 보일 영상 크기. 시뮬레이터 기본 1024×1024를 그대로 쓸지, 공개 흉부 영상의 원래 크기를 쓸지. 권고: 공개 영상의 원래 크기를 쓰고 전송 시간을 잽니다.
