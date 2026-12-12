# ADR-0002: AI 미리보기 모델과 가중치

- 상태: **미정** (사람 몫 관문. M4 착수 전까지 정함)
- 날짜: 2026-12-12

## 정하려는 것

M4의 ONNX 미리보기에 쓸 공개 흉부 X-ray 분류 모델과 그 가중치.

## 후보: TorchXRayVision DenseNet121 (224×224)

2026-12-12에 저장소 README와 `torchxrayvision/models.py`를 읽어 확인한 것입니다.

| 가중치 이름 | 학습 데이터(저장소 표기) | 유효한 출력 |
| --- | --- | --- |
| `densenet121-res224-nih` | NIH chest X-ray8 | 14개(나머지 4개는 빈 이름) |
| `densenet121-res224-all` | nih, pc, chex, mimic_ch, google, openi, rsna | 18개 |
| `densenet121-res224-pc` | PadChest | 일부 |
| `densenet121-res224-chex` | CheXpert | 일부 |
| `densenet121-res224-mimic_nb`, `-mimic_ch` | MIMIC-CXR | 일부 |
| `densenet121-res224-rsna` | RSNA Pneumonia Challenge | 일부 |

- 입력: `xrv.datasets.normalize(img, 255)`로 [-1024, 1024] 범위로 맞춘 뒤, 중앙 자르기와 224 크기 맞추기.
- 출력: 18개. `all` 말고는 학습 데이터에 없는 소견의 출력이 무의미합니다.
- 가중치 파일은 저장소의 GitHub 릴리스(v1) 자산으로 배포됩니다.

## 확인하지 못한 것

- **가중치의 이용 조건**: README와 `models.py`에는 가중치의 라이선스가 적혀 있지 않습니다.
- **코드 라이선스**: README에는 없습니다. 저장소의 LICENSE 파일은 이번에 읽지 못했습니다(설계서에는 Apache 2.0으로 적혀 있음, 미확인).
- **NIH ChestX-ray 데이터셋의 이용 조건**: NIH 보도자료는 403, Box와 Kaggle 페이지는 본문을 읽지 못했습니다.
- PadChest, CheXpert, MIMIC-CXR, RSNA, OpenI의 이용 조건.

## 지금 판단 (Claude의 의견, 결정 아님)

- `nih` 가중치는 데이터셋 하나만 확인하면 되고, `all`은 여러 데이터셋의 조건을 모두 확인해야 합니다. 그래서 확인 부담은 `nih`가 가장 작습니다.
- 이 저장소는 가중치 파일을 커밋하지 않고 사용자가 스크립트로 받게 합니다. 그래도 README에 출처와 조건을 적어야 하므로 조건 확인은 필요합니다.

## 남은 일 (사람 몫)

1. 브라우저에서 NIH ChestX-ray 데이터셋의 이용 조건 원문을 확인합니다.
2. torchxrayvision 저장소의 LICENSE 파일과, 가중치에 대한 관리자 입장을 확인합니다(필요하면 이슈로 문의).
3. 조건이 맞으면 `nih`로 확정하고, 맞지 않으면 다른 공개 모델을 찾습니다.
