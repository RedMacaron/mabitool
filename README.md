# MabiTool

마비노기용 개인 도구. 네 가지 기능만 다룬다.

| 기능 | 하는 일 |
|---|---|
| 블랙박스 | 게임 화면과 소리를 10초 조각으로 계속 쌓아 두고, 타임라인에서 원하는 시간대를 돌려 보거나 구간을 MP4로 저장 |
| Vulkan(DXVK) | 공식 GitHub 릴리스를 받아 검증한 뒤 게임 폴더의 `d3d9_dxvk.dll` 교체 |
| 패스트핑 | 현재 네트워크 어댑터의 `TcpAckFrequency` / `TCPNoDelay` 변경 |
| 프로세스 우선순위 | 마비노기가 실행 중인 동안 다른 프로그램을 '보통 미만'으로 낮추고 끝나면 복구 (Windows, Nexon, 이 도구와 직접 제외한 프로그램은 그대로) |

## 실행과 빌드

.NET 10 SDK가 필요하다.

```powershell
dotnet publish src/MabiTool -c Release -o publish
.\publish\MabiTool.exe
```

다른 PC에서 쓸 배포판은 다음으로 만든다. .NET까지 넣은 exe 하나와 설명서가 `dist/MabiTool.zip`에 묶인다.

```powershell
.\build-portable.ps1
```

## 업데이트

설정의 **프로그램 정보**에서 한다. 실행 중인 exe는 덮어쓸 수 없으므로, 받아 둔 새 exe가 이전 프로그램이 끝나기를 기다렸다가 제자리에 복사하고 다시 켠다(`Core/Updater.cs`). 실패하면 이전 버전이 그대로 남고 다시 켜진다.

- **업데이트 확인**: GitHub Releases의 최신 배포판을 받아 SHA-256과 버전을 확인한 뒤 교체한다. 켤 때와 12시간마다 새 버전이 있는지만 알아보고, 설치는 버튼을 눌러야 한다. 로그인 없이 받으므로 저장소가 공개되어 있어야 한다.
- **파일로 업데이트**: 가지고 있는 `MabiTool.zip`을 골라 교체한다.

새 버전을 내려면 태그를 올린다. GitHub Actions(`.github/workflows/release.yml`)가 빌드해 Releases에 올린다. 버전은 태그를 따른다.

```powershell
git tag v1.4.0
git push origin v1.4.0
```

왼쪽 메뉴로 대시보드, 블랙박스, 패스트핑, DXVK 최적화, 프로세스 우선순위, 설정을 오간다. 대시보드에서도 녹화 시작·중지, 빠른 저장, 기능별 스위치를 바로 쓸 수 있다. DXVK 카드의 스위치는 자동 업데이트를 켜고 끈다. 화면의 CPU, RAM, 핑, 파형, 미리보기는 모두 실제로 잰 값이다.

테마, 강조색, 글꼴은 설정에서 바꾼다. 배경색과 강조색은 RGB나 16진수(#RRGGBB)로 넣거나 색 견본을 눌러 팔레트에서 고른다. 설정은 바꾸는 즉시 저장되고, 숫자 칸은 Enter를 누르거나 칸을 벗어날 때 저장된다.

핑은 ICMP로 잰다. 게임 서버는 응답하지 않으므로 서버로 가는 경로에서 응답하는 가장 먼 지점을 재고, 게임이 꺼져 있으면 1.1.1.1을 잰다. 패스트핑은 TCP 응답을 미루지 않게 하는 설정이라 이 숫자는 달라지지 않는다.

창을 닫으면 트레이로 숨고 녹화는 계속된다. 설정에서 X를 누르면 완전히 종료하도록 바꿀 수 있다. 종료할 때는 녹화를 멈추고 우선순위를 되돌리며, 패스트핑도 해제한다(설정에서 끌 수 있음). DXVK 파일은 그대로 둔다.

## 블랙박스 조작

| 조작 | 동작 |
|---|---|
| 타임라인 클릭·드래그 | 해당 시각으로 이동 |
| 휠 / Shift+휠 / 오른쪽 드래그 | 확대·축소 / 좌우 이동 |
| Space, ←, → | 재생·일시정지, 5초 이동 |
| I, O | 구간 시작, 끝 (양쪽 손잡이를 끌어 조절) |
| Ctrl+Shift+F10 | 최근 N초 저장 (게임 중에도 동작) |

## 저장 폴더

기본 위치는 여유 공간이 가장 큰 드라이브의 `MabiTool` 폴더이고 설정에서 바꿀 수 있다.

| 폴더 | 내용 | 자동 삭제 |
|---|---|---|
| `Ring` | 계속 쌓이는 10초 조각. 타임라인이 읽는 원본 | 보관 시간이나 용량을 넘으면 오래된 것부터 |
| `Clips` | 직접 저장한 완성 영상 | 안 함 |

## 로그

`%LOCALAPPDATA%\MabiTool\log.txt`에 기록하고 2MB가 넘으면 `log.txt.old`로 넘긴다. 설정의 **진단 파일 저장**은 로그, 설정, 상태, Windows와 DXVK의 오류 기록을 zip 하나로 묶는다.

## 구조

```
Recording/
  RecorderService      게임 창을 기다렸다가 세션을 시작·재시작
  RecordingSession     WGC 캡처 → 고정 fps로 인코딩, 조각 교체
  VideoConverter       BGRA → NV12 (GPU)
  ChunkPipeline        별도 스레드에서 인코더에 넣고 조각 교체
  ChunkWriter          Media Foundation 하드웨어 H.264 → 메모리 안의 MP4
  ProcessAudioCapture  WASAPI 프로세스 루프백 → PCM 조각
  RingStore            순환 폴더와 한도 관리
  ClipExporter         구간 저장 (영상은 재인코딩하지 않음)
```

알아 둘 점:

- 조각 이름은 `v_<세션 시작 Unix ms>_<시작>_<끝>.mp4`이고 시작·끝은 100ns 단위다. 별도 색인 파일은 없다.
- 조각 MP4에는 소리가 없다. 소리는 `a_*.pcm`에 따로 있고 저장할 때 AAC로 합친다. 조각마다 AAC로 나누면 이음매에서 소리가 끊기기 때문이다.
- 새 인코더에 처음 넣을 때 길게는 0.7초쯤 막히는 일이 있다. 화면을 모으는 스레드와 인코더에 넣는 스레드(`ChunkPipeline`)가 나뉘어 있어 60fps에서 약 0.9초까지는 잃지 않는다. 막히면 로그에 남긴다.
- 조각은 메모리에서 완성한 뒤 파일로 한 번에 쓰므로 디스크가 몇 초 느려져도 녹화에는 영향이 없다.
- 다음 조각의 인코더를 미리 만들고 이전 조각은 다른 스레드에서 마무리하므로 조각 사이에 빠지는 프레임이 없다.
- 게임 프로세스에 주입하거나 메모리를 읽지 않는다.

설정과 로그는 `%LOCALAPPDATA%\MabiTool`에 있다.

화면은 WPF이고 색은 `UI/Appearance.cs`가 배경색과 강조색 하나씩에서 만들어 낸다. 아이콘은 [Lucide](https://lucide.dev)(ISC), 글꼴은 [Pretendard](https://github.com/orioncactus/pretendard)(OFL)이며 라이선스 전문은 `src/MabiTool/Assets`에 있다.

## 검사

`tests/RecorderCheck`는 시각을 막대로 그리고 1초마다 소리를 내는 창을 녹화해 프레임 누락과 싱크를 확인한다.

```powershell
dotnet run --project tests/RecorderCheck -- G:\MabiToolCheck 26
```
