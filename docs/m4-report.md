# M4 완료 보고: ONNX AI 미리보기

- 날짜: 2026-12-12
- 상태: 승인됨(2026-12-12). CI 통과

## 완료 조건

| 조건 | 몫 | 결과 | 확인 방법 |
| --- | --- | --- | --- |
| 기준 영상 점수가 PyTorch 결과와 허용 오차 안 | Claude | 통과. 14개 소견 모두 차이 0.00001 미만(허용 0.001) | 통합 시험 `AiReferenceTests`. 전처리는 엔진(브리지 경유), 추론은 ONNX Runtime |
| 추론 실패·모델 없음이 촬영을 막지 않음 | Claude | 통과 | `AiPreviewTests`(실패, 뜻밖의 예외, 모델 없음, 늦은 추론 뒤 전송). 화면 조작으로도 확인 |
| 전처리 GoogleTest, 브리지 누수 카운터 0 | Claude | 통과 | `ai_preprocess_tests.cpp` 8개, `AiInputTests` 5개 |
| 뷰모델에 점수 목록, "참고용" 문구, 모델 이름, 추론 시간 | Claude | 통과 | `AiPreviewTests` |
| 화면 확인 | 사람 | 사용자가 M4를 승인함(2026-12-12). 화면을 직접 봤는지는 따로 받지 않음. Claude는 화면 조작으로 확인(아래) | 화면 조작 |
| 가중치 이용 조건 미확인 사항 | 사람 | 미확인인 채로 승인됨. 원문 확인은 M5 전까지로 넘김 | ADR-0002 "남은 일", `docs/open-questions.md` |
| 푸시 뒤 CI 통과 | 사람 | 통과 (3분 2초). CI에는 모델이 없어 점수 대조 시험은 지나감 | GitHub Actions 실행 48940315002, 커밋 `4184232` |

## 만든 것

- `tools/export-model.py`: TorchXRayVision DenseNet121(`densenet121-res224-nih`) 가중치를 받아 `testdata/downloaded/chest-nih.onnx`로 내보냅니다(opset 17). 소견 이름과 모델 이름을 ONNX 메타데이터에 넣고, 기준 영상의 PyTorch 점수·가중치 체크섬·쓴 패키지 버전을 `tools/ai-reference.json`에 적습니다. 가중치 체크섬이 적어 둔 값과 다르면 멈춥니다.
- 엔진 `acq::aiPreprocess`(`include/acq/ai_preprocess.h`): 가운데 정사각형 자르기 → [low, high]를 [-1024, 1024]로(범위 밖은 자름, 뒤집기 선택) → 224×224로 줄이기(OpenCV `INTER_AREA`). 호출자가 준 float 버퍼에 바로 씁니다. 공개 헤더에 OpenCV 타입은 없습니다.
- 브리지 `ManagedImage.ToAiInput(size, low, high, invert)`: 관리 `float[]`를 호출 동안만 고정해 엔진이 바로 쓰게 합니다.
- `AcqCore.Ai`(ONNX Runtime 1.32.0, CPU): `ChestClassifier.Load`가 모델과 메타데이터를 읽고, `Run`이 `float[]` 위에 `OrtValue.CreateTensorValueFromMemory`로 텐서를 만들어(복사 없음) 추론합니다. 이름 없는 출력 4개는 버립니다.
- 앱: `IAiPreviewService`/`OnnxAiPreviewService`(모델은 처음 쓸 때 작업 스레드에서 읽음)와 `AiPreviewViewModel`. 새 영상이 올 때마다 따로 분석하고, 워크리스트 아래 "AI 미리보기" 칸에 문구("참고용 미리보기입니다. 진단용이 아닙니다."), 모델 이름, 점수 높은 순 목록, 추론 시간과 실행 공급자를 보입니다. 로그에는 `[AI]` 분류로 남깁니다.
- 모델 파일은 실행 파일 옆 `models\chest-nih.onnx`를 먼저 찾고, 없으면 위 폴더로 올라가며 `testdata\downloaded\`를 찾습니다. 없으면 미리보기만 꺼지고 이유를 화면과 로그에 적습니다.

## 설계서와 달라진 점

- 실행 공급자는 CPU만 씁니다(사용자 결정, ADR-0002). DirectML은 넣지 않았습니다.
- Grad-CAM 히트맵(선택 항목)은 만들지 않았습니다.
- 모델 이름과 소견 이름은 별도 파일이 아니라 ONNX 메타데이터에 넣었습니다. 모델 "버전"은 가중치 이름(`densenet121-res224-nih`)과 라이브러리 버전(`torchxrayvision 1.5.7`)으로 적습니다.

## 시험

PC: AMD Ryzen AI 5 330, Windows 11. 모델과 공개 영상이 있는 상태.

| 대상 | 수 | 결과 |
| --- | --- | --- |
| 엔진 GoogleTest | 45 (+ 꺼 둔 벤치마크 1) | 통과 |
| AcqBridge.Tests | 34 | 통과 |
| AcqCore.Ai.Tests | 5 | 통과 |
| AcqCore.App.Tests | 84 | 통과 |
| AcqCore.Dicom.Tests | 63 | 통과 |
| AcqCore.Devices.Tests | 20 | 통과 |
| AcqCore.IntegrationTests | 15 | 통과 |

- Debug 1회, Release 3회 모두 같은 결과였습니다. 빌드 경고는 없습니다.
- 모델 파일을 치운 상태(CI와 같은 조건)로 `AcqCore.Ai.Tests`와 `AcqCore.IntegrationTests`를 Release로 1회 돌려 통과를 확인했습니다. 이때 모델이 필요한 시험 5개는 아무것도 하지 않고 지나갑니다(건너뜀으로 세지 않고 통과로 셉니다).

## 측정

| 항목 | 값 | 조건 | 방법 |
| --- | --- | --- | --- |
| 기준 영상 점수 차(ONNX − PyTorch) | 모든 소견 0.00001 미만 | 공개 영상 1760×2140, 값 범위 전체, Release | 시험 1회(`AiReferenceTests`). PyTorch 값은 소수 6자리로 적어 둔 것 |
| 내보낼 때 ONNX Runtime과 PyTorch 차 | 2.4e-7 | 같은 입력 텐서 | `export-model.py` 출력, 2회 |
| 추론만 | 22~33 ms | 224×224, CPU, Release | 시험 1회 안에서 6번 |
| 전처리 + 추론 | 중앙값 43 ms(35~49) | 1760×2140 → 224, 2번째부터 5번 | 같은 시험 |
| 첫 분석(모델 읽기 포함) | 351 ms | Release | 같은 시험, 1번 |
| 화면의 추론 시간 | 28~30 ms | Debug 앱, 촬영 3번 | 화면 조작(상태 줄과 로그) |

## 화면 확인 (Claude, Debug, UI 자동화로 조작)

- 장비 연결 → 검사 선택 → 준비 → 촬영: "AI 미리보기" 칸에 문구, 모델 이름, 소견 14개와 점수 막대, "추론 28 ms · CPU"가 보였습니다. 스크롤 없이 보입니다(창 1500×1100).
- 저장하고 전송: AI 결과와 상관없이 전송됨.
- 모델 파일을 치우고 다시 실행: 칸에 "모델 파일이 없습니다. tools/export-model.py로 만들면 켜집니다."가 보이고, 촬영과 전송은 그대로 됐습니다.
- 보지 않은 것: 추론 중 창 조절·처리 단계 바꾸기를 손으로 겹쳐 본 것(시험으로만 확인), 작은 창 크기에서의 배치. 창 높이가 낮으면 워크리스트 목록이 두 줄까지 줄어듭니다.

## 알아 둘 것

- 화면의 점수는 기준 영상 점수와 다릅니다. 앱은 시뮬레이터가 잡음과 얼룩을 더한 뒤 처리한 영상을 자동 창(1%~99%)으로 펴서 넣기 때문입니다. 기준 점수 대조는 원본 값 그대로 합니다.
- 공개 영상에는 글자 표식("Portable", "UPRIGHT")이 박혀 있고 모델의 학습 데이터와 장비·처리가 다릅니다. 점수에 임상적 의미를 두지 않습니다.
- 가상 환경과 Python 패키지는 저장소 밖 임시 폴더에 있습니다. 재부팅이나 정리로 사라질 수 있고, 다시 만들려면 README의 순서를 따릅니다.

## 결정 (2026-12-12)

- 사용자가 M4를 승인했습니다.
- 가중치와 NIH 데이터의 이용 조건 원문 확인은 M5 전까지의 열린 질문으로 남깁니다(`docs/open-questions.md`).
