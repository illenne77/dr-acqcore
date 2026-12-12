#pragma once

// AcqEngine 공개 헤더.
// 규칙: 이 폴더의 헤더는 /clr에서도 컴파일되어야 한다.
// OpenCV 타입과 스레드 관련 표준 헤더(<thread>, <mutex>, <future>)를 넣지 않는다.

namespace acq {

// 엔진 버전 문자열. 프로그램이 끝날 때까지 유효하다.
const char* engineVersion() noexcept;

// 엔진이 내부에서 쓰는 영상 라이브러리(OpenCV)의 버전 문자열.
// 엔진이 그 라이브러리와 제대로 링크됐는지 확인하는 데 쓴다.
const char* imagingBackendVersion() noexcept;

} // namespace acq
