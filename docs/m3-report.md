# M3 완료 보고: DICOM, 보정, 검토 화면

- 날짜: 2026-12-12
- 상태: 승인됨(2026-12-12). CI 통과

## 완료 조건

| 조건 | 몫 | 결과 | 확인 방법 |
| --- | --- | --- | --- |
| DX 파일에 속성 표(`docs/dx-attributes.md`)의 속성이 모두 있음 | Claude | 통과 | `DxImageBuilderTests`(속성별 theory 포함) |
| 시험 안 SCP로 워크리스트 조회와 C-STORE 왕복 | Claude | 통과 | `DicomNetworkTests`(`LoopbackPacs`, 실제 TCP 루프백) |
| 전송 실패 시 대기열에 남고, 다시 열어도 이어짐 | Claude | 통과 | `SendQueueTests`, 통합 시험(거절 → 대기열 → 다시 보내기) |
| 촬영부터 DX 파일 생성·전송까지 한 번에 | Claude | 통과 | 통합 시험. 가상 PACS가 받은 파일을 다시 읽어 확인 |
| 보정 마법사의 다크·플랫이 다음 촬영에 적용 | Claude | 통과 | 통합 시험(게인·불량 화소 단계가 실행되고 저장·불러오기 뒤에도 같음) |
| 로그 화면 뷰모델에 전이 기록이 보임 | Claude | 통과 | `M3ViewModelTests` |
| `dciodvfy`로 DX 파일 오류 0 | 사람 | 통과(사용자 허락으로 Claude가 실행). 오류 0, 경고 0 | 아래 "외부 도구 검증" |
| Orthanc에서 워크리스트 조회와 전송 | 사람 | 통과(사용자 허락으로 Claude가 실행) | 아래 "외부 도구 검증" |
| dicom-viewcore로 파일이 열림 | 사람 | 확인됨(2026-12-12, 사용자) | 사용자가 확인했다고 알려 줌. 세부 내용은 받지 않음 |
| 화면 확인(검토, 보정, 로그) | 사람 | 확인됨(2026-12-12, 사용자). Claude도 화면 조작으로 확인(아래) | 화면 조작 |
| 푸시 뒤 CI 통과 | 사람 | 통과 (2분 40초) | GitHub Actions 실행 48935994493, 커밋 `6750b3e` |

## 만든 것

- `AcqCore.Dicom`(fo-dicom 5.2.6): `DxImageBuilder`(DX For Presentation), `WorklistClient`(C-FIND), `StoreClient`(C-STORE), `SendQueue`(파일로 남는 대기열), `LoopbackPacs`(시험과 시뮬레이터가 쓰는 프로세스 안 SCP), `DicomPixelReader`.
- 앱 워크플로우: Review → Sending → Done → Idle. 전송 실패는 오류 상태가 아니고, 파일을 대기열에 남긴 채 Done으로 갑니다. 상태 막대에 "미전송 n건"이 보입니다.
- 검토 화면: 창 중심·너비 슬라이더, 자동 창, 흑백 반전, 처리 단계 5개 켜고 끄기(받아 둔 원시 영상으로 다시 처리), 처리 전 영상 보기, 저장하고 전송, 미전송 다시 보내기, 다음 검사.
- 보정 화면: 다크 → 플랫 → 불량 화소 지도 순서의 마법사, 불량 화소 지도 그림, 보정 데이터 저장·불러오기·지우기.
- 로그 화면: 시각·분류·내용 표, 분류별 거르기, 지우기.
- 시뮬레이터: "피사체 치움"(플랫 촬영용), 공개 흉부 영상을 원래 크기(1760×2140)로 읽어 원시 영상의 바탕으로 쓰기, 가상 PACS와 "저장 거절" 스위치, `--write-worklist <폴더>`(Orthanc용 `.wl` 파일 쓰기).
- `tools/Get-TestData.ps1`과 `tools/checksums.sha256`: TCIA COVID-19-AR의 CR 1장을 받아 체크섬을 확인합니다. 영상은 커밋하지 않습니다.
- 문서: `docs/dx-attributes.md`, ADR-0003에 "보정 데이터 얻기" 절, README(실행 방법, 출처와 라이선스).

## 시험 결과

PC: AMD Ryzen AI 5 330, Windows 11. Debug와 Release 각각 빌드(경고 0, 오류 0) 뒤 실행. Debug 1회, Release 3회 반복, 실패 없음. dciodvfy 지적을 고친 뒤 Debug와 Release에서 1회씩 다시 돌렸고, 아래 건수는 그때 값입니다.

| 시험 | 건수 | 결과 |
| --- | --- | --- |
| 엔진 GoogleTest | 37 | 통과 (벤치마크 1건은 꺼 둠) |
| `AcqBridge.Tests` | 29 | 통과 |
| `AcqCore.Devices.Tests` | 20 | 통과 |
| `AcqCore.Dicom.Tests` | 63 | 통과 |
| `AcqCore.App.Tests` | 77 | 통과 |
| `AcqCore.IntegrationTests` | 12 | 통과 (약 9초). 공개 영상이 없으면 그 시험 1건은 아무것도 하지 않고 통과로 끝남 |
| `AcqCore.Ai.Tests` | 1 | 통과 (뼈대) |

## 측정

같은 PC, 공개 흉부 영상 1760×2140(16비트, 7.2 MB), 시뮬레이터와 가상 PACS는 같은 PC의 루프백.

| 항목 | Release (시험, 1회) | Debug (화면 조작, 2회) |
| --- | --- | --- |
| 촬영 단추 → 검토 | 415 ms | 약 1.4초 (로그 시각 차이) |
| 처리 단계: offset / gain / defect / denoise / enhance | 5 / 23 / 7 / 45 / 19 ms | 38~50 / 84~85 / 5~6 / 340~412 / 53~56 ms |
| DX 저장 + C-STORE | 371 ms | 239 ms (성공 1회) |
| 보정(다크 2장, 플랫 2장, 불량 화소 지도) | 1049 ms | 재지 않음 |

Release 값은 `PublicImageTests`가 출력한 값입니다. 횟수가 1~2회여서 대푯값으로 쓰기는 이릅니다. 영상 전송만 따로 잰 값은 없습니다.

## 화면 확인 (2026-12-12, Claude)

확인 방법: Debug 빌드의 시뮬레이터와 앱을 띄우고 단추를 눌러 화면을 캡처했습니다. 보정 마법사와 워크리스트 조회·검사 선택은 마우스 클릭으로, 그 뒤는 UI 자동화(단추 호출)로 조작했습니다. 각 1회입니다.

| 조작 | 결과 |
| --- | --- |
| 보정 탭: 다크 받기 → 피사체 치움 → 플랫 받기 | 상태 3개가 차례로 켜짐. "불량 화소 973개 (1760×2140)", 지도에 흰 점이 보임 |
| 보정 데이터 저장 → 지우기 → 불러오기 | 지우면 "불량 화소 지도 없음", 불러오면 다시 973개 |
| 워크리스트 조회 | 가상 PACS의 검사 4건으로 바뀌고 제목이 "DICOM 워크리스트"로 바뀜 |
| 검사 선택 → 준비 → 촬영 | 흉부 영상이 뼈가 밝게 보임. 단계 5개 시간이 모두 표시됨 |
| 흑백 반전 끄기, 창 슬라이더, 단계 끄기 | 영상이 바로 바뀌고 로그에 "다시 처리"가 남음 |
| 처리 전 영상 보기 | "처리 전 영상" 표시, "저장하고 전송"이 꺼짐 |
| 저장하고 전송 | 단계 "완료". 시뮬레이터에 "받은 영상 1장", `data\dicom`에 7.5 MB 파일 |
| PACS 거절 켜고 전송 | "미전송 1건", 단계는 "완료". 거절을 끄고 "미전송 다시 보내기" → 미전송 0건, 받은 영상 2장 |
| 로그 탭, 분류를 DICOM으로 | 6줄만 남음 |

화면에서 찾은 것과 처리:

| 찾은 것 | 처리 |
| --- | --- |
| 워크리스트 항목의 접근성 이름이 레코드 전체 문자열로 읽힘 | 접수 번호를 읽게 고침. 다시 띄워 접수 번호로 항목이 골라지는 것을 확인 |
| 단계를 켜고 끄면 손으로 맞춘 창이 자동 창으로 돌아감 | 그대로 둠. 단계에 따라 값 범위가 크게 달라져서 새 영상마다 자동 창으로 시작하게 한 동작입니다 |
| 공개 영상에 원본의 방향 표지(R, AP 등)가 화소로 남아 있음 | 그대로 둠. 이유는 `docs/dx-attributes.md` |

## 외부 도구 검증 (2026-12-12, Claude)

사용자 허락을 받아 dicom3tools와 Orthanc 이미지를 내려받아 돌렸습니다. 각 1회입니다.

**dciodvfy** (dicom3tools 1.00 snapshot 20261125, dclunie.com의 윈도우 실행 파일. 저장소 밖 임시 폴더에 받음)

| 대상 | 결과 |
| --- | --- |
| 처음 만든 파일 2개 | 오류 2건(빈 Anatomic Region Sequence, Positioner Type 빠짐), 경고 4건(Study ID, View Code Sequence, Number of Frames와 그에 따른 확장 SOP Class 경고) |
| 고친 뒤 정면(PA, 반전 끔)과 측면 | 오류 0. 측면에 경고 1건(View Position `LAT`은 정의된 용어가 아님) |
| 다시 고친 뒤 측면 | 오류 0, 경고 0 |

고친 내용은 `docs/dx-attributes.md`에 적었고 시험 4건을 더했습니다. 부위·방향 코드 값은 DICOM PS3.16의 CID 4031, CID 4010 원문에서 확인했습니다.

**Orthanc** (`jodogne/orthanc-plugins` 이미지, 로그의 버전 표기는 "mainline (20261117)". 설정은 `tools/orthanc/`)

| 조작 | 결과 |
| --- | --- |
| 시뮬레이터로 `.wl` 파일 4개를 쓰고 Orthanc를 띄움 | 로그에 워크리스트 플러그인 등록, AE 제목 ORTHANC, 포트 4242 |
| 앱(`acqcore.json`으로 Orthanc를 가리킴)에서 워크리스트 조회 | 4건 받음. 시뮬레이터의 가상 PACS에는 요청이 가지 않음 |
| 검사 선택 → 촬영 → 저장하고 전송 | "PACS로 전송함". Orthanc REST로 보니 1건: DEMO^ECHO, ACC-1002, DX For Presentation, 1760×2140 |

- 이미지 안의 플러그인 경로는 `/usr/local/share/orthanc/plugins/`였습니다. 처음에 적은 `/usr/share/…`는 틀려서 고쳤습니다.
- 확인하지 않은 것: Orthanc에 저장된 영상의 Study Instance UID가 워크리스트의 값과 같은지, Orthanc 뷰어에서 영상이 어떻게 보이는지, 인증을 켠 설정.
- 뒷정리: 컨테이너는 내렸고 앱 옆의 `acqcore.json`은 지웠습니다. Docker Desktop은 제가 켠 채로 두었습니다.

## 계획과 달라진 점

- 가상 PACS를 시뮬레이터에 넣었습니다. 계획은 Orthanc만 생각했는데, Docker 없이도 조회와 전송을 눌러 볼 수 있게 했습니다. 앱은 `acqcore.json`으로 다른 PACS를 가리킬 수 있습니다.
- 상태 기계에 `Calibrating` 상태와 전이 3개(`StartCalibration`, `CalibrationCompleted`, 저장 실패 시 Sending → Review인 `SaveFailed`)를 더했습니다. 설계서 5장에는 없습니다.
- 흑백 반전을 기본으로 켜고, 저장할 때 화소를 뒤집어 MONOCHROME2로 씁니다(`docs/dx-attributes.md`).
- 보정 데이터는 앱을 켤 때 자동으로 불러오지 않습니다. 보정 탭에서 불러옵니다.
- 가상 디텍터의 플랫 신호는 mAs와 상관없이 일정합니다. 마법사의 kV·mAs는 제너레이터로만 갑니다.

## 확인하지 못한 것

- DX 속성 표의 모듈 이름은 PS3.3 원문과 대조하지 않았습니다. `dciodvfy`는 통과했습니다.
- 다른 뷰어에서 영상이 어떻게 보이는지(dicom-viewcore, Orthanc 뷰어).
- `tools/Get-TestData.ps1`의 내려받기 단계. 같은 파일이 dicom-viewcore 폴더에 있어 복사해 넣고 체크섬 확인부터 돌렸습니다.
- `ProcessedImageView`와 창 XAML은 여전히 자동 시험이 없습니다. kV·mAs 입력란, 평균할 장수 입력란, 창 크기 바꾸기는 화면에서 건드리지 않았습니다.
- 3000×3000급 영상. 공개 영상 크기(1760×2140)까지만 봤습니다.

## 사람이 볼 것

1. `.\tools\Get-TestData.ps1`은 이미 돌려 둔 상태입니다(`testdata\downloaded\chest.dcm`).
2. `src\AcqCore.Simulators\bin\Debug\net10.0-windows\AcqCore.Simulators.exe`, 이어서 `src\AcqCore.App\bin\Debug\net10.0-windows\AcqCore.App.exe`를 띄우고 "장비 연결".
3. 보정 탭: "다크 받기" → 시뮬레이터에서 "피사체 치움" 켬 → "플랫 받기" → "피사체 치움" 끔.
4. 촬영·검토 탭: "워크리스트 조회" → 검사 선택 → 준비 → 촬영 → 창과 단계를 바꿔 봄 → "저장하고 전송".
5. 만든 파일(`src\AcqCore.App\bin\Debug\net10.0-windows\data\dicom\*.dcm`)을 dicom-viewcore로 엽니다.

## 결정 (2026-12-12)

1. (정해짐, 2026-12-12) `dciodvfy`와 Orthanc 검증은 허락을 받아 Claude가 했습니다.
2. 흑백 반전은 지금대로 둡니다(사용자 결정). 기본으로 켜고, 저장할 때 화소를 뒤집어 MONOCHROME2로 씁니다. MONOCHROME1로 쓰는 대안은 택하지 않았습니다.
