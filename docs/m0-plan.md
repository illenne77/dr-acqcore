# M0 계획: 뼈대와 CI

- 기간 추정: 약 2일
- 시작: 2026-12-12

## 목표

기능 없이, 모든 계층이 한 번에 빌드되고 시험이 도는 뼈대를 만듭니다. 뒤 단계에서 구조를 바꾸지 않도록 빌드 도구 조합을 여기서 확인합니다.

## 할 일

1. 솔루션(`AcqCore.slnx`)과 프로젝트 7개, 시험 프로젝트 7개
2. C++ 공통 설정(`build/Acq.Cpp.props`)과 vcpkg 매니페스트(OpenCV, GoogleTest)
3. 네이티브 엔진 → C++/CLI 브리지 → C# 시험으로 이어지는 호출 하나(`EngineInfo.Version`)
4. GitHub Actions 워크플로(`windows-2025`, MSBuild, GoogleTest, xUnit, vcpkg 캐시)
5. `CLAUDE.md`, README, ADR-0001(.NET 10과 C++/CLI 도구)
6. AI 가중치 이용 조건 조사와 ADR-0002

## 완료 조건

Claude 몫(시험과 빌드로 확인):

- [x] 솔루션이 사용자 PC에서 Debug와 Release로 빌드된다
- [x] 엔진 GoogleTest와 .NET xUnit 시험이 모두 통과한다
- [x] 빈 C++/CLI 브리지(.NET 10)를 C# 시험이 불러 네이티브 엔진 값을 받는다
- [x] AI 가중치 이용 조건을 조사해 ADR로 남긴다

사람 몫 관문:

- [ ] 첫 커밋과 푸시 뒤 CI가 통과한다(푸시는 사용자가 요청할 때만 함)
- [ ] AI 가중치 이용 조건 원문을 확인해 모델을 정한다(M4 착수 전까지)

## 설계서와 달라진 점

진행하며 생기면 `m0-report.md`의 "달라진 것"에 적습니다.
