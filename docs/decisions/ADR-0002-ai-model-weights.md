# ADR-0002: AI 미리보기 모델과 가중치

- 상태: **정함** (2026-12-12, 사용자). 가중치 이용 조건은 아직 미확인(NIH 데이터 이용 조건은 2026-12-13 확인)
- 날짜: 2026-12-12

## 정한 것

1. 모델은 TorchXRayVision의 DenseNet121(224×224), 가중치는 NIH ChestX-ray14로 학습한 `densenet121-res224-nih`를 씁니다.
2. 가중치와 ONNX 파일은 저장소에 넣지 않습니다. `tools/export-model.py`가 가중치를 받아 ONNX로 내보내고, 기준 영상의 PyTorch 점수와 가중치 체크섬을 `tools/ai-reference.json`에 적습니다(이 파일만 커밋).
3. 실행 공급자는 CPU 하나입니다. NuGet은 `Microsoft.ML.OnnxRuntime` 1.32.0만 참조합니다.

## 근거

- `nih` 가중치는 학습 데이터가 하나라 확인할 이용 조건이 가장 적습니다. `all`은 데이터셋 일곱 개의 조건을 모두 봐야 합니다.
- 가중치 파일을 다시 배포하지 않으므로, 이 저장소가 지는 책임은 출처와 인용을 적는 데까지입니다.
- CPU만 쓰는 이유: 224×224 한 장의 추론이 이 PC에서 30 ms 안팎이라 GPU가 필요 없습니다(측정은 `docs/m4-report.md`). 2026-12-12에 `dotnet package search`로 본 최신 판은 `Microsoft.ML.OnnxRuntime` 1.32.0, `Microsoft.ML.OnnxRuntime.DirectML` 1.24.4로 서로 달랐습니다. 두 패키지를 함께 참조했을 때 어떻게 되는지는 확인하지 않았습니다.

## 설계서와 달라진 점

설계서 7장은 DirectML을 먼저 쓰고 안 되면 CPU로 내려가게 했습니다. 이 결정으로 DirectML은 넣지 않습니다. 화면과 로그에는 실행 공급자를 "CPU"로 적습니다.

## 모델에 대해 확인한 것

2026-12-12에 설치한 torchxrayvision 1.5.7의 소스에서 읽었습니다.

- 입력: 1×1×224×224 float. 값 범위는 [-1024, 1024](`xrv.utils.normalize`: `(2 × (값 / 최댓값) − 1) × 1024`). 뼈가 밝은 쪽입니다.
- 전처리: 가운데 정사각형 자르기(`XRayCenterCrop`) 뒤 224로 줄이기(`XRayResizer`). 줄이는 방법은 scikit-image(기본)와 OpenCV `INTER_AREA` 두 가지가 있고, 이 저장소는 엔진이 OpenCV를 쓰므로 뒤쪽에 맞췄습니다.
- 출력: 18개. `nih` 가중치는 14개만 이름이 있고 나머지 4개는 빈 문자열입니다. 빈 출력은 버립니다.
- 점수: sigmoid 뒤 `op_norm`으로 정규화한 값입니다. 0.5가 모델의 기준점입니다.
- ONNX로 내보낼 때 `op_norm`의 불리언 마스크 대입을 `torch.where`로 바꿔 썼습니다. 원래 forward와의 차이는 스크립트가 매번 확인합니다(기준 영상에서 0).

## 출처와 인용

- 코드: TorchXRayVision, Apache License 2.0(저장소의 LICENSE 파일에서 확인. 저작권자 자리는 채워져 있지 않음). Cohen JP et al., "TorchXRayVision: A library of chest X-ray datasets and models", MIDL 2022, arXiv:2111.00595.
- 가중치 파일: 같은 저장소의 GitHub 릴리스 v1 자산 `nih-densenet121-d121-tw-lr001-rot45-tr15-sc15-seed0-best.pt`.
- 학습 데이터: NIH ChestX-ray14. Wang X et al., "ChestX-ray8: Hospital-scale Chest X-ray Database and Benchmarks on Weakly-Supervised Classification and Localization of Common Thorax Diseases", CVPR 2017, doi:10.1109/CVPR.2017.369. 데이터 제공: NIH Clinical Center, https://nihcc.app.box.com/v/ChestXray-NIHCC

## 확인하지 못한 것

- **가중치의 이용 조건**: TorchXRayVision의 README와 `models.py`에 가중치의 라이선스가 따로 적혀 있지 않습니다. 코드 라이선스(Apache 2.0)가 가중치에도 적용되는지는 미확인입니다.
- **NIH ChestX-ray14의 이용 조건 원문**: 확인함(2026-12-13). NIH 다운로드 사이트의 `FAQ_CHESTXRAY.pdf` Q04에 "이용에 제한이 없다. 다만 원래 다운로드 사이트 링크를 달고, NIH Clinical Center를 밝히고, CVPR 2017 논문을 인용하라"는 취지로 적혀 있습니다. 아래는 그 전의 기록입니다: NIH 보도자료는 403, Box와 Kaggle 페이지는 본문을 읽지 못했습니다. 제3자 페이지(Hugging Face의 데이터셋 카드)에는 "이용에 제한이 없고, NIH Clinical Center를 밝히고 위 논문을 인용하라"는 취지로 적혀 있지만 원문으로 확인한 것은 아닙니다.

## 남은 일 (사람 몫)

1. 브라우저에서 NIH ChestX-ray14의 이용 조건 원문을 확인합니다.
2. 가중치에 대한 TorchXRayVision 관리자의 입장을 확인합니다(필요하면 이슈로 문의).
3. 조건이 맞지 않으면 모델을 바꿉니다. 바꿀 곳은 `tools/export-model.py`와 `tools/ai-reference.json`뿐이고, 앱은 ONNX 메타데이터에서 소견 이름을 읽으므로 그대로 둡니다.
