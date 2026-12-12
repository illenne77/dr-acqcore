# ADR-0003: 보정·처리 알고리즘과 출처

- 상태: 채택 (M1)
- 날짜: 2026-12-12

## 결정

엔진의 여섯 단계를 공개 문헌에 나온 일반적인 방법으로 구현합니다. 특정 제조사의 방식이나 이전 직장의 코드를 따르지 않습니다.

| 단계 | 방법 | 구현 | 출처 |
| --- | --- | --- | --- |
| 1. 오프셋 | 다크 프레임을 빼고 음수는 0으로 자름 | 직접 구현 | 평판 디텍터 보정의 표준 절차(아래 1) |
| 2. 게인 | 화소마다 `플랫 평균 / 플랫 값`을 곱함. 다크가 있으면 플랫에서도 뺌 | 직접 구현 | 플랫 필드 보정(아래 1) |
| 3. 불량 화소 | 지도에 표시된 화소를 주변 정상 화소의 평균으로 채움. 3×3에 정상 화소가 없으면 7×7까지 넓힘 | 직접 구현 | 이웃 보간(일반적인 방법) |
| 4. 노이즈 저감 | 양방향 필터 | OpenCV `bilateralFilter` | 아래 2 |
| 5. 다중 대역 대비 향상 | 라플라시안 피라미드로 나눠 세부 대역에 게인을 곱하고 다시 합침 | OpenCV `pyrDown`·`pyrUp` | 아래 3, 4 |
| 6. 표시 | W/L 선형 변환으로 8비트 LUT를 만듦 | 직접 구현 | 아래 5 |

## 출처

1. J. A. Seibert, J. M. Boone, K. K. Lindfors, "Flat-field correction technique for digital detectors", Proc. SPIE Medical Imaging, 1998.
2. C. Tomasi, R. Manduchi, "Bilateral filtering for gray and color images", ICCV, 1998.
3. P. J. Burt, E. H. Adelson, "The Laplacian pyramid as a compact image code", IEEE Transactions on Communications, 1983.
4. P. Vuylsteke, E. Schoeters, "Multiscale image contrast amplification (MUSICA)", Proc. SPIE Medical Imaging, 1994.
5. DICOM PS3.3, C.11.2.1.2 "Window Center and Window Width"(선형 VOI LUT 식).

서지 정보(저자, 제목, 연도)는 원문과 다시 대조하지 않았습니다(미확인). 공개 전(M5)에 확인합니다.

## 단순하게 둔 것

- 게인 보정은 플랫 한 장으로 하는 1점 보정입니다. 조사량별 다점 보정이나 비선형 보정은 하지 않습니다.
- 대비 향상은 모든 세부 대역에 같은 게인을 곱합니다. 대역별 게인이나 진폭에 따라 달라지는 비선형 게인(4번 문헌의 방식)은 넣지 않았습니다.
- 불량 화소 지도는 밖에서 받습니다. 다크·플랫에서 불량 화소를 찾아내는 일은 M3의 보정 마법사에서 다룹니다.
- 파라미터 기본값(시그마, 단 수, 게인)은 합성 영상으로 정한 값이고 임상 영상으로 조정한 값이 아닙니다.

## 확인 방법

단계마다 합성 영상에 대한 기대 값을 손으로 계산해 GoogleTest로 견줍니다(`tests/AcqEngine.Tests/pipeline_tests.cpp`, `display_tests.cpp`).
