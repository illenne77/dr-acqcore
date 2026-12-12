# M1 계획: 엔진과 브리지

- 기간 추정: 약 4일
- 시작: 2026-12-12

## 목표

영상 한 장을 C++ 엔진으로 보정·처리하고, C++/CLI 브리지를 거쳐 C#에서 받아 WPF 비트맵에 복사 없이 그리는 경로를 만듭니다. 화면과 장비는 아직 없습니다.

## 할 일

1. 엔진 타입: `ImageBuffer`, `CalibrationSet`, `PipelineConfig`, `Pipeline`, `IProgressSink`, `EngineError`
2. 엔진 단계 1~5: 오프셋, 게인, 불량 화소, 노이즈 저감(양방향 필터), 다중 대역 대비 향상(라플라시안 피라미드)
3. 엔진 단계 6: W/L과 LUT로 8비트 표시 영상 만들기(`renderToGray8`)
4. 브리지 타입: `ManagedImage`, `ProcessingPipeline`, `CalibrationStore`, `BridgeException`
5. 브리지 규칙: 소유와 해제, `pin_ptr`, 진행률 이벤트, 취소, 예외 변환
6. 시험: 엔진 단계별 GoogleTest, 브리지 xUnit(누수, 예외, 취소, `WriteableBitmap` 렌더)
7. ADR-0003: 보정·처리 알고리즘의 공개 문헌 출처

## 완료 조건

Claude 몫(시험으로 확인):

- [x] 엔진 단계별 GoogleTest가 통과한다
- [x] 브리지 시험에서 해제 뒤 누수 카운터가 0이다
- [x] 네이티브 예외가 `BridgeException`으로 바뀐다
- [x] `WriteableBitmap`에 복사 없이 그린 결과가 엔진 직접 호출 결과와 화소 단위로 같다
- [x] 공개 헤더가 `/clr`에서 컴파일된다(브리지 빌드로 확인)

사람 몫 관문:

- [ ] 푸시 뒤 CI 통과(푸시는 사용자가 요청할 때만 함)
- [ ] 브리지의 메모리 소유 규칙과 공개 API 모양 검토

## 설계서와 달라질 수 있는 점

- `Pipeline::process`에 보정 데이터와 진행률 싱크를 인자로 더합니다. 파이프라인이 보정 데이터의 포인터를 보관하지 않게 하려는 것입니다.
- 취소는 `BridgeException`이 아니라 .NET의 `OperationCanceledException`으로 올립니다.
