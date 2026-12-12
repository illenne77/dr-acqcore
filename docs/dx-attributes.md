# DX 파일에 넣는 속성

`AcqCore.Dicom`의 `DxImageBuilder`가 만드는 Digital X-Ray Image(For Presentation) 파일의 속성 표입니다.
시험(`tests/AcqCore.Dicom.Tests/DicomTests.cs`)이 이 표의 속성이 모두 있는지 확인합니다.

- SOP Class: Digital X-Ray Image Storage - For Presentation (`1.2.840.10008.5.1.4.1.1.1.1`)
- 전송 구문: Explicit VR Little Endian, 비압축
- 화소: MONOCHROME2, 16비트(Bits Allocated 16, Bits Stored 16, High Bit 15), 부호 없음

**검증**: `dciodvfy`(dicom3tools 1.00 snapshot 20261125)로 앱이 만든 파일 3개(정면 PA, 측면, 반전을 끈 정면)를 확인해 오류 0, 경고 0이었습니다(2026-12-12). 모듈 이름은 DICOM PS3.3의 DX IOD를 기억에 따라 적었고 원문과 한 줄씩 대조하지는 않았습니다(미확인). 코드 값은 PS3.16의 CID 4010, CID 4031 원문에서 확인했습니다.

| 모듈 | 속성 | 태그 | 값 |
| --- | --- | --- | --- |
| SOP Common | Specific Character Set | (0008,0005) | `ISO_IR 192`(UTF-8) |
| SOP Common | SOP Class UID | (0008,0016) | DX For Presentation |
| SOP Common | SOP Instance UID | (0008,0018) | UUID에서 만든 `2.25.…` |
| Patient | Patient's Name, ID, Birth Date, Sex | (0010,0010) (0010,0020) (0010,0030) (0010,0040) | 워크리스트 값 |
| General Study | Study Instance UID | (0020,000D) | 워크리스트 값. 없으면 새로 만듦 |
| General Study | Study Date, Time | (0008,0020) (0008,0030) | 촬영 시각 |
| General Study | Referring Physician's Name | (0008,0090) | 빈 값 |
| General Study | Study ID | (0020,0010) | 접수 번호(16자까지) |
| General Study | Accession Number | (0008,0050) | 워크리스트 값 |
| General Study | Study Description | (0008,1030) | 워크리스트의 검사 설명 |
| General Series | Modality | (0008,0060) | `DX` |
| General Series | Series Instance UID, Series Number | (0020,000E) (0020,0011) | 새 UID, 1 |
| DX Series | Presentation Intent Type | (0008,0068) | `FOR PRESENTATION` |
| General Equipment | Manufacturer, Model Name | (0008,0070) (0008,1090) | `dr-acqcore (demo)`, `AcqCore Studio` |
| General Image | Instance Number | (0020,0013) | 1부터 |
| General Image | Content Date, Time | (0008,0023) (0008,0033) | 촬영 시각 |
| General Image | Acquisition Date, Time | (0008,0022) (0008,0032) | 촬영 시각 |
| General Image | Patient Orientation | (0020,0020) | PA·AP는 `L\F`, 측면은 `P\F` |
| DX Image | Image Type | (0008,0008) | `DERIVED\PRIMARY\` |
| DX Image | Burned In Annotation | (0028,0301) | `NO` |
| DX Image | Lossy Image Compression | (0028,2110) | `00` |
| DX Image | Pixel Intensity Relationship | (0028,1040) | `LIN` |
| DX Image | Pixel Intensity Relationship Sign | (0028,1041) | 반전해 저장하면 −1, 아니면 +1 |
| DX Image | Rescale Intercept, Slope, Type | (0028,1052) (0028,1053) (0028,1054) | 0, 1, `US` |
| DX Image | Presentation LUT Shape | (2050,0020) | `IDENTITY` |
| DX Image | Window Center, Width | (0028,1050) (0028,1051) | 검토 화면에서 정한 값 |
| DX Image | Derivation Description | (0008,2111) | 켠 처리 단계 이름. 없으면 넣지 않음 |
| DX Anatomy Imaged | Image Laterality | (0020,0062) | `U` |
| DX Anatomy Imaged | Anatomic Region Sequence | (0008,2218) | 흉부면 (816094009, SCT, "Chest"). 모르는 부위면 빈 시퀀스 |
| DX Anatomy Imaged | Body Part Examined | (0018,0015) | 워크리스트 값(`CHEST`) |
| DX Positioning | Positioner Type | (0018,1508) | `NONE` |
| DX Positioning | View Position | (0018,5101) | 정의된 용어(`PA`, `AP`, `LL`, `RL` 등)일 때만. `LAT`은 넣지 않음 |
| DX Positioning | View Code Sequence | (0054,0220) | PA (272479007), AP (399348003), 측면 (399067008). 모두 SCT |
| DX Detector | Detector Type | (0018,7004) | `SCINTILLATOR` |
| DX Detector | Imager Pixel Spacing | (0018,1164) | 0.15\0.15 (가상 디텍터의 값) |
| X-Ray Acquisition | KVP | (0018,0060) | 촬영 조건. 0이면 넣지 않음 |
| X-Ray Acquisition | Exposure in µAs | (0018,1153) | mAs × 1000. 0이면 넣지 않음 |
| Acquisition Context | Acquisition Context Sequence | (0040,0555) | 빈 시퀀스 |
| Image Pixel | Samples per Pixel, Photometric Interpretation | (0028,0002) (0028,0004) | 1, `MONOCHROME2` |
| Image Pixel | Rows, Columns | (0028,0010) (0028,0011) | 영상 크기 |
| Image Pixel | Bits Allocated, Bits Stored, High Bit | (0028,0100) (0028,0101) (0028,0102) | 16, 16, 15 |
| Image Pixel | Pixel Representation | (0028,0103) | 0 |
| Image Pixel | Pixel Data | (7FE0,0010) | 16비트 화소 |

## 정한 것

- **흑백 반전**: 디텍터 신호는 공기가 밝습니다. 검토 화면에서 "흑백 반전"을 켜면(기본) 뼈가 밝게 보이고, 저장할 때 화소 값을 `65535 − v`로 뒤집고 창 중심도 같이 뒤집습니다. 그래서 파일은 늘 MONOCHROME2 + IDENTITY이고, 뷰어가 따로 뒤집지 않아도 화면에서 본 대로 보입니다. Pixel Intensity Relationship Sign이 방향을 알려 줍니다.
- **Burned In Annotation**: 앱은 영상에 글자를 그려 넣지 않습니다. 공개 흉부 영상을 바탕으로 쓰면 원본에 있던 방향 표지(R, AP 같은 글자)가 화소에 남지만, 환자를 알아볼 정보가 아니어서 `NO`로 둡니다.
- **빈 값으로 둔 것**: Referring Physician's Name, Acquisition Context Sequence. 데모에는 넣을 값이 없습니다.
- **dciodvfy가 지적해 고친 것**: 빈 Anatomic Region Sequence(부위를 아는데 비어 있음), Positioner Type 빠짐, View Code Sequence 없음, Study ID 빈 값, DX IOD에 없는 Number of Frames(fo-dicom이 넣음), View Position의 `LAT`(정의된 용어가 아님).
- **넣지 않은 것**: 조사량(DAP), 그리드, 필터, 콜리메이터 속성. 가상 장비에 해당 값이 없습니다.
