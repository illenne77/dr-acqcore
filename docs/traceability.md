# 추적표와 위험 목록 (견본)

요구사항이 어느 설계 요소에서 구현되고 어느 시험으로 확인되는지 잇는 표입니다. IEC 62304가 요구하는 추적성을 어떤 모양으로 적는지 보여 주는 견본이고, 실제 인허가 문서가 아닙니다. 이 소프트웨어는 의료기기가 아니며 안전 등급을 매기지 않았습니다.

- 요구사항은 설계서의 범위(1장)와 마일스톤 완료 조건(10장)에서 뽑았습니다.
- 시험 이름은 저장소에 있는 것만 적었습니다. "화면 조작"은 자동 시험이 아니고 마일스톤 보고서에 기록한 확인입니다.

## 요구사항 → 설계 → 시험

| ID | 요구사항 | 설계 요소 | 시험 |
| --- | --- | --- | --- |
| R-01 | 워크리스트에서 검사를 고른다 | `WorklistClient`(C-FIND), `WorklistViewModel`, 상태 Idle → PatientSelected | `DicomNetworkTests`, 통합 `Worklist_query_turns_server_entries_into_studies`, `ViewModelTests` |
| R-02 | 촬영 명령 하나로 영상을 받아 처리하고 검토 상태가 된다 | `AcquisitionWorkflow`, `DetectorClient`, `GeneratorClient`, `ProcessingPipeline` | 통합 `One_expose_command_receives_and_processes_an_image`, `AcquisitionWorkflowTests` |
| R-03 | 허용된 상태 전이만 일어난다 | `WorkflowStateMachine`의 전이 표 | `WorkflowStateMachineTests` |
| R-04 | 장비 프레임이 잘리거나 깨져도 바르게 다룬다 | 프레임 파서, CRC-16(`docs/protocol.md`) | `FrameTests` |
| R-05 | 장비 응답 지연·끊김·인터록은 오류 상태가 되고, 확인 뒤 복귀한다 | `DeviceConnection`(시간 초과, 재시도, 끊김 감지), 상태 Fault | `DeviceConnectionTests`, 통합 `Injected_interlock_…`, `Injected_image_drop_…`, `Injected_slow_response_…`, `Simulator_shutdown_is_detected_as_a_fault` |
| R-06 | 오프셋·게인·불량 화소 보정과 노이즈 저감·대비 향상을 단계별로 한다 | `acq::Pipeline`, `acq::CalibrationSet`(ADR-0003) | GoogleTest `Pipeline`, `Calibration` |
| R-07 | 보정 마법사로 얻은 다크·플랫·불량 화소 지도가 다음 촬영에 적용된다 | `CalibrationViewModel`, `CalibrationMath`, `CalibrationStore` | `CalibrationWorkflowTests`, `CalibrationMathTests`, 통합 `Calibration_from_the_wizard_is_applied_to_the_next_exposure` |
| R-08 | 네이티브 메모리가 새지 않는다 | `ManagedImage`의 소유와 해제(ADR-0004) | `LeakTests`, GoogleTest `ImageBuffer` |
| R-09 | 네이티브 예외가 관리 코드로 그대로 새지 않는다 | 브리지의 예외 변환, `BridgeException` | `ExceptionTests` |
| R-10 | 영상을 창(W/L)에 맞춰 화면에 복사 없이 그린다 | `acq::renderToGray8`, `ManagedImage.RenderTo`, `ProcessedImageView` | GoogleTest `Display`, `RenderTests` |
| R-11 | 검토 화면에서 창과 처리 단계를 바꾸면 다시 처리한다 | `ReviewViewModel`, `AcquisitionWorkflow.SetOptionsAsync` | `ReprocessTests`, `M3ViewModelTests` |
| R-12 | DX 파일에 정한 속성이 모두 들어간다 | `DxImageBuilder`(`docs/dx-attributes.md`) | `DxImageBuilderTests`. 외부 도구 `dciodvfy` 오류 0(M3 보고서) |
| R-13 | 저장한 파일을 PACS로 보낸다 | `StoreClient`(C-STORE), `DicomService` | `DicomNetworkTests`, 통합 `Send_saves_a_DX_file_and_the_PACS_receives_it`, `Public_chest_image_in_its_original_size_goes_from_exposure_to_PACS` |
| R-14 | 전송에 실패한 파일은 대기열에 남고 다시 보낼 수 있다 | `SendQueue`(파일로 남음) | `SendQueueTests`, `SendWorkflowTests`, 통합 `Rejected_transfer_stays_queued_and_goes_out_on_retry` |
| R-15 | AI 입력을 모델이 학습한 전처리와 같게 만든다 | `acq::aiPreprocess`, `ManagedImage.ToAiInput`(ADR-0005) | GoogleTest `AiPreprocess`, `AiInputTests` |
| R-16 | AI 점수가 원래 모델(PyTorch)과 허용 오차 안에서 같다 | `ChestClassifier`, `tools/export-model.py`, `tools/ai-reference.json` | 통합 `Reference_image_scores_match_PyTorch_within_tolerance`(모델 파일이 있을 때만), `ChestClassifierTests` |
| R-17 | AI가 늦거나 실패해도 촬영과 전송을 막지 않는다 | `AiPreviewViewModel`(상태 기계 밖), `IAiPreviewService` | `AiPreviewTests`, 통합 `Service_without_a_model_reports_unavailable_and_fails_softly` |
| R-18 | AI 결과에는 늘 "참고용, 진단용 아님"과 모델 이름이 함께 보인다 | `AiPreviewViewModel.Disclaimer`, 검토 화면의 AI 미리보기 칸 | `AiPreviewTests`, 화면 조작(M4 보고서) |
| R-19 | 전이와 오류가 로그에 남고 화면에서 볼 수 있다 | `EventLog`, `EventLogViewModel` | `M3ViewModelTests`, `AcquisitionWorkflowTests` |
| R-20 | 화면과 문서에 "진단용 아님"을 밝힌다 | 창 제목, 상태 막대, README | 화면 조작(M2~M4 보고서). 자동 시험 없음 |
| R-21 | 검토 화면에서 영상을 확대·이동하고 마우스로 창을 조절한다. 영상 데이터는 바뀌지 않는다 | `ImageViewport`, `ViewMath` | `ViewMathTests`, 화면 조작(M6 계획서의 진행 기록) |
| R-22 | 영상을 90도씩 돌리고 뒤집을 수 있고, 저장한 DX 파일의 화소·크기·Patient Orientation이 그 결과와 맞다 | `acq::reorient`, `ManagedImage.Reorient`, `ImageOrientation`, `AcquisitionWorkflow.ReorientAsync`, `DxImageBuilder.PatientOrientationFor` | GoogleTest `Orientation`, `ReorientTests`, `OrientationTests`, `OrientationAttributeTests` |
| R-23 | 좌우 표시(L/R)를 놓고 옮기고 지울 수 있고, 저장한 DX 파일의 화소에 화면과 같은 자리·크기로 새겨진다 | `acq::drawMarker`, `ManagedImage.DrawMarker`, `MarkerShape`, `ImageMarker`, `AcquisitionWorkflow.SetMarker` | GoogleTest `Marker`, 브리지·앱의 `MarkerTests`, 화면 조작(M6 계획서: 저장 파일을 그림으로 바꿔 화면과 견줌) |
| R-24 | AI 활성 지도가 원래 모델(PyTorch)로 계산한 값과 허용 오차 안에서 같다 | `tools/export-model.py`의 `cam` 출력, `ChestClassifier`(ADR-0007) | 통합 `Reference_image_scores_match_PyTorch_within_tolerance`(모델 파일이 있을 때만), `ChestClassifierTests` |
| R-25 | 활성 지도는 화면에만 그리고 "상대값, 병변 위치 아님"을 함께 보인다. 지도가 없는 모델 파일이면 그 표시만 꺼진다 | `AiPreviewViewModel`(`Overlay`, `OverlayText`), `CamMath`, `ImageViewport` | `AiOverlayTests`, 화면 조작(M6 계획서) |

## 위험 목록

간단한 견본입니다. 심각도와 발생 가능성은 매기지 않았습니다.

| ID | 위험 | 원인 | 줄이는 방법 | 확인 |
| --- | --- | --- | --- | --- |
| H-01 | 데모를 진단에 쓴다 | 화면이 실제 장비 콘솔처럼 보임 | 창 제목·상태 막대·README·AI 칸에 "진단용 아님". 실행 파일을 배포하지 않음(ADR-0006) | R-18, R-20 |
| H-02 | AI 점수를 진단으로 읽는다 | 점수 목록이 소견 이름과 함께 보임 | "참고용" 문구와 모델 이름을 늘 함께 표시. 기준점(0.5) 설명. 결과를 DICOM에 넣지 않음 | R-18 |
| H-03 | 다른 환자의 정보가 영상에 붙는다 | 검사 선택과 촬영 사이에 상태가 어긋남 | 상태 기계가 검사 선택 없이는 촬영을 받지 않음. DX 속성은 선택한 검사에서만 채움 | R-03, R-12 |
| H-04 | 보정이 잘못 적용된 영상이 나간다 | 보정 데이터가 없거나 크기가 다름 | 엔진이 건너뛰지 않고 오류를 냄. 앱은 데이터가 없는 단계를 끄고 화면에 알림 | R-06, R-07 |
| H-05 | 전송 실패로 영상을 잃는다 | PACS 거절, 네트워크 끊김 | 먼저 파일로 저장하고, 실패하면 대기열에 남겨 다시 보냄. 미전송 건수를 표시 | R-14 |
| H-06 | 장비 오류를 모르고 계속 촬영한다 | 응답 지연, 끊김, 인터록 | 시간 초과와 끊김 감지로 Fault 상태. 확인하기 전에는 촬영 단추가 꺼짐 | R-05 |
| H-07 | 메모리 누수나 네이티브 충돌로 앱이 죽는다 | 네이티브 버퍼 수명, 예외가 경계를 넘음 | 소유를 한 곳에 두고 누수 카운터로 확인. 예외는 브리지에서 변환 | R-08, R-09 |
| H-08 | AI 오류가 촬영 흐름을 막는다 | 모델 없음, 추론 실패, 느린 추론 | AI는 상태 기계 밖에서 따로 돎. 실패는 칸과 로그에만 적음 | R-17 |
| H-09 | 히트맵을 병변의 위치로 읽는다 | 색이 영상 위에 겹쳐 보임 | "병변 위치가 아닙니다" 문구와 범례를 지도와 함께 표시. 처음에는 꺼져 있음. 소견 쪽으로 본 칸만, 점수가 낮으면 옅게 그림. DICOM에 넣지 않음. 한계를 ADR-0007에 적음 | R-25 |
| H-10 | 좌우가 바뀐 영상이 나간다 | 뒤집기, 좌우 표시를 잘못 놓음 | 뒤집어도 표시의 글자는 뒤집히지 않고 몸의 같은 곳을 따라감. Patient Orientation을 화소와 같은 순서로 계산. 표시는 사람이 놓으며 맞는지는 프로그램이 판단하지 않음 | R-22, R-23 |

## 이 표에 없는 것

- 사용성 시험, 성능 요구사항의 합격 기준, 사이버보안 위험 분석은 하지 않았습니다.
- 좌우 표시가 실제 몸의 좌우와 맞는지 확인하는 기능은 없습니다(H-10의 남은 위험).
- 소프트웨어 항목 분해, 문제 해결 절차, 형상 관리 계획 같은 IEC 62304의 다른 산출물은 만들지 않았습니다.