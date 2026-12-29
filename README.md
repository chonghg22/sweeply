# Sweeply

macOS용 작은 청소 앱. 캐시 · 로그 · 휴지통 같은 정크를 찾아 지우고, 큰 파일을 찾고, 앱을 관련 파일과 함께 제거한다(한국어 화면, 어두운 모드 고정). Claude · Cursor 같은 AI 앱에 MCP로 연결해 대화로 스캔 · 정리할 수도 있다.

SwiftUI 네이티브 앱이다. 기본으로 네트워크 요청을 하나도 보내지 않는다. 사용자가 설정에서 **새 버전 확인**을 켰을 때만 새 버전 확인 요청 하나를 보낸다([새 버전 알림](#새-버전-알림)). 분석 · 자동 업데이트 · 텔레메트리가 없고, sudo · 관리자 권한을 쓰지 않는다.

Windows 10 · 11용 미리보기도 있다([Windows (미리보기)](#windows-미리보기)).

> **초기 버전이다.** 파일을 지우는 도구이므로 사용자 책임으로 쓴다. 정리 전에 무엇을 지우는지 확인 창을 꼭 읽고, 중요한 자료는 백업해 둔다. MIT 라이선스로 배포하며 어떤 보증도 하지 않는다.

## 설치

### macOS

```sh
curl -fsSL https://raw.githubusercontent.com/chonghg22/sweeply/main/install.sh | bash
```

- GitHub 최신 릴리스의 `Sweeply.zip`을 받아 sha256을 확인한 뒤 `/Applications/Sweeply.app`에 설치한다. `/Applications`에 쓸 수 없으면 `~/Applications`에 설치한다. sudo는 쓰지 않는다.
- 이미 설치돼 있으면 새 버전으로 바꾼다(업데이트도 같은 명령). Sweeply가 실행 중이면 종료하라고 알리고 멈춘다.
- 설치 위치를 바꾸려면 `SWEEPLY_INSTALL_DIR=~/Apps`처럼 환경변수를 준다.
- AI 앱 연결용 도우미 링크 `~/.local/bin/sweeply-mcp`를 만든다(폴더가 없으면 만든다). 그 자리에 다른 파일이 있으면 건드리지 않는다. 셸 설정 파일(`.zshrc` 등)과 AI 앱의 설정 파일은 바꾸지 않는다. 연결 방법은 설치가 끝나면 안내한다.
- macOS 14 이상, Apple Silicon · Intel 모두(범용 앱).

**공증받지 않은 앱이다.** ad-hoc 서명만 했기 때문에 릴리스 페이지에서 zip을 브라우저로 받아 열면 macOS(Gatekeeper)가 "확인되지 않은 개발자" 등으로 막는다. 그래서 위 설치 스크립트를 권한다(curl로 받은 파일은 격리 표시가 붙지 않는다). 브라우저로 받았다면 Finder에서 앱을 우클릭 › 열기로 한 번 허용하거나, 시스템 설정 › 개인정보 보호 및 보안에서 "그래도 열기"를 누른다.

스크립트를 먼저 읽어 보고 싶으면: [install.sh](install.sh)

### Windows (미리보기)

[v0.4.0-windows-preview.2](https://github.com/chonghg22/sweeply/releases/tag/v0.4.0-windows-preview.2) 릴리스(prerelease)에서 아래 세 파일을 같은 폴더에 받는다.

- [Sweeply-windows-x64-preview.zip](https://github.com/chonghg22/sweeply/releases/download/v0.4.0-windows-preview.2/Sweeply-windows-x64-preview.zip)
- [Sweeply-windows-x64-preview.zip.sha256](https://github.com/chonghg22/sweeply/releases/download/v0.4.0-windows-preview.2/Sweeply-windows-x64-preview.zip.sha256)
- [install.ps1](https://github.com/chonghg22/sweeply/releases/download/v0.4.0-windows-preview.2/install.ps1)

그 폴더에서 관리자가 아닌 일반 PowerShell을 열고 실행한다. `-Sha256` 값은 `.sha256` 파일의 값과 같다.

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\install.ps1 -Archive .\Sweeply-windows-x64-preview.zip -Sha256 6D47E04221ED7C9E3EA6B8E0CA9C5CD857E5A0237E0B3B9C3D478925AF4183B7
```

- `%LOCALAPPDATA%\Programs\Sweeply`에 설치한다. 관리자 권한은 필요 없다(관리자 PowerShell에서는 거부한다).
- **업데이트**는 새 릴리스의 세 파일을 받아 같은 명령을 새 파일(새 `install.ps1`·ZIP·`-Sha256` 값)로 다시 실행한다. 먼저 제거할 필요가 없다. Sweeply와 AI 앱(sweeply-mcp를 쓰는 Claude 등)을 닫은 뒤 실행한다. 실행 중이면 설치는 아무것도 바꾸지 않고 멈춘다. 설정(`%LOCALAPPDATA%\Sweeply`)과 AI 연결 설정은 그대로 둔다.
- **코드 서명이 없는 미리보기다.** 처음 실행할 때 SmartScreen 경고("Windows의 PC 보호")가 뜨면 **추가 정보 › 실행**을 누른다.
- 제거는 설정 › 앱 › 설치된 앱에서 Sweeply를 고르거나 아래 명령을 실행한다.

  ```powershell
  powershell -NoProfile -ExecutionPolicy Bypass -File "$env:LOCALAPPDATA\Programs\Sweeply\install.ps1" -Uninstall
  ```

- Windows 10 1809 이상 · Windows 11, x64.
- 미리보기 범위: 정리와 함께 시작 프로그램·예약 작업 관리, PC 상태·블루스크린·DNS/hosts·시스템 정보 화면이 있고, 라이트/다크 디자인을 따른다. 정리는 사용자 영역만 찾고 정리한다. 관리자 영역의 흔적과 OneDrive · 클라우드 동기화 폴더는 정리하지 않는다. 자세한 내용은 [sweeply-windows/README.md](sweeply-windows/README.md).

### 쓱싹(0.1.x)에서 올라오기

0.2.0에서 이름을 **쓱싹(Sseuksak)**에서 **Sweeply**로 바꿨다. 위 설치 명령을 그대로 돌리면 된다(예전 주소 `chonghg22/sseuksak`도 GitHub가 새 주소로 넘겨 준다).

- 새 앱을 설치한 뒤 옛 앱 `쓱싹.app`을 지운다. 번들 ID가 `io.github.sseuksak`인 것만 지우고, 옛 앱이 실행 중이면 아무것도 하기 전에 멈춘다.
- `~/.local/bin/sseuksak-mcp` 링크가 옛 앱을 가리키면 새 앱의 도우미로 돌려 둔다. 그래서 예전 이름(`sseuksak`)으로 연결해 둔 AI 앱이 그대로 동작한다.
- 앱의 **AI 연결** 화면은 예전 이름으로 연결된 앱에 "예전 이름으로 연결됨"을 보여 준다. **새 이름으로 바꾸기**를 누르면 그 앱의 설정에서 `sseuksak` 항목을 빼고 `sweeply` 항목을 넣는다(백업 하나를 남기고 우리 항목만 바꾼다. Claude Code는 `claude mcp add` 뒤 `claude mcp remove`). 어느 앱에도 예전 항목이 남지 않으면 `~/.local/bin/sseuksak-mcp` 링크도 지운다.
- 전체 디스크 접근 권한은 앱 이름과 번들 ID가 바뀌어 다시 줘야 한다.

## 제거

```sh
curl -fsSL https://raw.githubusercontent.com/chonghg22/sweeply/main/install.sh | bash -s -- --uninstall
```

`/Applications`와 `~/Applications`의 Sweeply(번들 ID `io.github.chonghg22.sweeply`인 것만)를 지운다. `~/.local/bin/sweeply-mcp` 링크는 그 Sweeply를 가리킬 때만 지운다. 예전 이름의 흔적도 치운다: 옛 앱 `쓱싹.app`(번들 ID `io.github.sseuksak`인 것만)과, 옛 앱이나 Sweeply를 가리키는 `~/.local/bin/sseuksak-mcp` 링크. AI 앱 설정의 항목은 건드리지 않으므로 먼저 앱의 AI 연결에서 연결 해제해 둔다. Finder에서 앱을 휴지통으로 옮겨도 된다. 설정 파일 `~/Library/Preferences/io.github.chonghg22.sweeply.plist`(예전 것은 `io.github.sseuksak.plist`)가 남을 수 있다.

## Code signing policy

**아직 코드 서명이 없다.** 지금까지 배포한 파일은 서명되지 않았다. Windows 파일 서명을 위해 SignPath Foundation의 오픈 소스 프로그램 신청을 준비 중이다. 서명 · 역할 · 개인정보 정책: [Code signing policy](docs/code-signing-policy.md).

## 기능

### 스마트 스캔(첫 화면)

버튼 하나로 아래 분류를 모두 스캔해 분류별 용량과 항목을 보여 준다. 체크한 것만 정리한다. 디스크 전체 · 사용 · 여유 용량도 보여 준다. 스캔은 백그라운드에서 돌고 진행 상황이 보이며 취소할 수 있다.

| 분류 | 위치 | 등급 |
| --- | --- | --- |
| 사용자 캐시 | `~/Library/Caches`의 앱별 폴더 | 안전 |
| 브라우저 캐시 | Chrome · Edge · Firefox · Safari의 캐시 폴더만 | 안전 |
| 개발 도구 캐시 | `~/.npm/_cacache`, Homebrew · pip · pnpm · ms-playwright 캐시, `~/.gradle/caches`, `~/.cache`의 도구별 폴더 | 주의 |
| | Xcode DerivedData, CoreSimulator 캐시 | 안전 |
| 시뮬레이터 런타임 | Xcode iOS · watchOS · tvOS · visionOS 시뮬레이터 런타임(`xcrun simctl runtime list`), 지원 끝난 시뮬레이터 기기(`xcrun simctl delete unavailable`) | 주의 |
| 앱 업데이트 잔여물 | Caches 안의 `*-updater`, `*.ShipIt` | 안전 |
| 로그 | `~/Library/Logs` | 안전 |
| 휴지통 | `~/.Trash` | 주의 |
| Docker 데이터 | `~/Library/Containers/com.docker.docker/Data` | 안내만 |

- **안전**: 지워도 저절로 다시 만들어진다. 기본으로 체크한다.
- **주의**: 지우면 다시 내려받아야 하거나 되돌릴 수 없다. 기본으로 해제하고, 무엇을 잃는지 한 줄로 보여 준다.
- **안내만**: 용량만 보여 준다. Docker 데이터는 Sweeply가 지우지 않는다 — Docker Desktop의 정리 기능이나 `docker system prune`을 쓴다.

시뮬레이터 런타임은 `xcrun simctl runtime list -j`가 알려 주는 플랫폼 · 버전 · 빌드 · 용량 · 마지막 사용일 · 삭제 가능 여부를 그대로 보여 준다. 버전마다 직접 고르며 분류 스위치를 켜도 한꺼번에 고르지 않는다. 현재 Xcode가 고른 기본 런타임과 플랫폼마다 가장 높은 버전은 "사용 중"으로 표시하고 고를 수 없다. Xcode의 기본 런타임을 확인할 수 없거나 simctl이 삭제 불가로 알린 런타임도 고를 수 없다. Xcode가 없거나 simctl · `xcodebuild -showsdks`가 실패하면 이 분류는 보이지 않는다. 지운 런타임은 Xcode 설정이나 `xcodebuild -downloadPlatform`으로 다시 받아야 하며 오래 걸린다. 용량은 simctl이 알린 이미지 크기라 "최대"로 표시한다. Apple 원본 자산이 `/System/Library/AssetsV2`에 남으면 실제로는 훨씬 덜 비워질 수 있다(예: iOS 18.6 8.84GB를 지웠을 때 약 1GB, 같은 런타임을 다시 받아 지웠을 때 거의 0). 그래서 정리 결과의 확보 용량은 simctl 정리 직전과, 지운 런타임이 `simctl runtime list`에서 사라진 뒤(최대 3분 기다림)의 디스크 여유 공간 차이로 잰다. 잴 수 없으면 "측정 못 함"으로 두고 확보 용량에 넣지 않는다. 잰 값이 simctl 최대치의 절반에 못 미치면(0 포함) 결과 화면에 "나머지는 대부분 Apple 원본 파일(`/System/Library/AssetsV2`)에 남아 있을 수 있고, macOS가 관리하는 시스템 폴더라 Sweeply는 손대지 않는다"는 안내를 붙인다. 이 파일을 macOS가 언제 정리하는지는 확인되지 않아 안내하지 않는다(런타임 자산의 MobileAsset 속성은 `NeverCollected`다).

브라우저는 캐시 폴더만 다룬다. 방문 기록 · 쿠키 · 로그인 정보 · 프로필 데이터는 건드리지 않는다. 캐시 폴더는 폴더 자체를 남기고 그 안의 내용만 지운다.

### 큰 파일 찾기

홈 폴더(또는 그 안에서 고른 폴더)에서 기준 크기(기본 100MB, 50MB~5GB) 이상인 파일을 찾는다. 크기 · 수정일 · 위치를 보여 주고 열마다 정렬할 수 있다. 더블클릭이나 "Finder에서 보기"로 위치를 열고, 고른 파일을 휴지통으로 옮긴다.

다음은 보지 않는다: `~/Library`, 숨김 폴더 · 파일, 음악 · TV 앱 보관함, 패키지(.app, 사진 보관함 등) 안. 이런 폴더를 직접 골라도 거부한다.

### 앱 제거

`/Applications`와 `~/Applications`의 앱 목록(아이콘 · 크기)을 보여 준다. `/System`의 기본 앱(과 그곳을 가리키는 링크)은 빠진다. 앱을 고르면 번들 ID로 `~/Library` 아래의 관련 파일을 찾아 보여 준다.

찾는 곳: Application Support, Caches, Preferences(ByHost 포함), Containers, Group Containers, Saved Application State, Logs, LaunchAgents, HTTPStorages, WebKit, Cookies, Application Scripts.

- 번들 ID가 **정확히** 맞는 이름만 잡는다. `com.example.app`을 찾을 때 `com.example.app.helper`나 `com.example.application`은 잡지 않는다.
- 폴더 이름이 앱 이름과 똑같은 Application Support · Logs 폴더는 "이름 일치"로 보여 주되 기본으로 고르지 않는다.
- 실행 중인 앱은 먼저 종료하라고 알리고, 종료할 때까지 제거 버튼을 막는다.
- 앱과 관련 파일은 모두 휴지통으로 옮긴다(되돌릴 수 있다).
- 앱을 옮긴 뒤 Launchpad · Dock에 그 앱의 칸(물음표 아이콘)이 남으면 그 칸만 지우고 Dock을 한 번 다시 띄운다(Dock이 잠깐 사라졌다 나타난다). 같은 앱이 휴지통 밖 다른 곳에 있으면 건드리지 않고, Launchpad 배치는 초기화하지 않는다. Launchpad가 없는 macOS에서는 건너뛴다.

### 새 버전 알림

**기본으로 꺼져 있다.** 켜기 전에는 아무 요청도 보내지 않는다.

- **켜는 법**: 메뉴 막대의 Sweeply › 설정…(⌘,) › **새 버전 확인**을 켠다. 같은 자리에서 끈다. 터미널에서는 `defaults write io.github.chonghg22.sweeply checkForUpdates -bool true`(끄기는 `false`).
- **하는 일**: 켜 두면 앱을 시작할 때 하루 최대 한 번(마지막 시도에서 24시간이 지났을 때) GitHub에 최신 릴리스를 묻는다. 켜는 순간에도 한 번 묻는다. 최신 버전이 지금 버전보다 높으면(x.y.z를 숫자로 비교) 본문 위에 "새 버전 X.Y.Z" 배너와 **릴리스 페이지 열기** 버튼을 보여 준다. 배너는 닫을 수 있다(다음 실행 때 다시 보인다).
- **하지 않는 일**: 내려받기 · 설치 · 자동 업데이트를 하지 않는다. 업데이트는 위의 설치 명령을 다시 돌려서 한다. 시험판(prerelease) · 초안 릴리스는 무시한다.
- **보내는 것**: `GET https://api.github.com/repos/chonghg22/sweeply/releases/latest` 하나. 헤더는 `Accept: application/vnd.github+json`와 `User-Agent: Sweeply`뿐이고, 앱 버전 · 기기 · 사용자 정보 · 식별자 · 쿠키를 보내지 않는다(쿠키 · 캐시 · 자격 증명을 쓰지 않는 임시 세션). 응답에서는 태그 이름과 시험판 · 초안 여부만 읽는다. 릴리스 페이지 주소는 응답의 주소를 쓰지 않고 이 저장소 주소와 확인한 버전으로 만든다. 여느 웹 요청처럼 GitHub는 요청한 IP 주소를 볼 수 있다([GitHub 개인정보 처리방침](https://docs.github.com/site-policy/privacy-policies/github-general-privacy-statement)).
- **실패**: 네트워크가 없거나 GitHub가 오류(요청 한도 초과 등)를 돌려주면 아무것도 보여 주지 않고 넘어간다. 그날은 다시 묻지 않는다.
- **남기는 것**: 설정 파일 `~/Library/Preferences/io.github.chonghg22.sweeply.plist`에 켬/끔(`checkForUpdates`), 마지막 시도 시각, 마지막으로 본 최신 버전만 둔다.
- MCP 도우미(`sweeply-mcp`)와 검사 명령(`sweeply-scan`)은 네트워크 요청을 하지 않는다.

## 안전 규칙

이 앱은 파일을 지운다. 그래서 아래 규칙을 코드로 강제하고 시험한다.

1. **지우는 코드는 한 곳뿐이다.** `sweeply-core/Sources/SweeplyCore/Cleaner.swift`의 `Cleaner`만 파일을 지우거나 옮긴다.
2. **임의 경로를 받지 않는다.** `Cleaner`의 입구는 "스캔 결과 + 항목 ID"만 받는다. 고른 ID에 해당하는 경로를 스캔 결과에서 꺼내 쓰고, 정리하는 순간 경로마다 다시 검사한다.
3. **경로마다 검사한다**(`PathGuard`). 부모 폴더의 심볼릭 링크를 모두 풀어 표준화한 경로가 허용 루트 **안**에 있어야 한다.
   - 허용 루트 자체, 홈 폴더, `/`, `/System`, `/Library`, `/Applications`, `/Users`와 홈의 주요 폴더(문서 · 데스크탑 · `~/Library` 등) 자체는 거부한다. 대소문자만 다른 이름도 거부한다.
   - `/System`, `/usr`, `/bin`, `/sbin` 아래는 무조건 거부한다.
   - `..` 성분이 든 경로, 없는 경로는 거부한다.
   - **허용 루트가 심볼릭 링크이거나 링크를 거치면 그 루트를 쓰지 않는다.** 예를 들어 `~/.cache`가 `~/Documents/Projects`를 가리키는 링크이면 그 안을 캐시로 보여 주지도, 지우지도 않는다. 허용 루트는 정리할 때마다 디스크에서 다시 확인한다.
   - 심볼릭 링크는 따라가지 않고 링크만 지운다. 휴지통 이동에서는 링크를 옮기지 않고 건너뛴다.
4. **다른 볼륨으로 넘어가지 않는다.** 지울 폴더 자체나 그 안 어딘가에 다른 볼륨(디스크 이미지 · 네트워크 드라이브)이 붙어 있으면 그 항목을 통째로 건너뛴다.
5. **지우는 방식이 나뉜다.**
   - 캐시 · 로그 · 휴지통 비우기: 바로 삭제(공간 확보가 목적). 허용 루트는 캐시 · 로그 · 휴지통 폴더들뿐이다.
   - 큰 파일 · 앱 · 앱 관련 파일: 반드시 휴지통으로 이동(`FileManager.trashItem`). 허용 루트는 홈 폴더와 앱 폴더다.
6. **정리 전에는 항상 확인 창을 띄운다**(무엇을, 얼마나). 휴지통 비우기도 마찬가지다. AI 연결로 정리할 때도 macOS 확인 창에서 사람이 눌러야 한다(아래 AI 연결 참고).
7. **실패한 항목은 건너뛰고** 결과에 "건너뜀 n개"로 보여 준다(사유 포함).
8. **권한이 없어 못 읽는 폴더는 조용히 건너뛰고**, 전체 디스크 접근 권한 설정을 여는 버튼을 보여 준다.
9. **예외: 시뮬레이터 런타임은 파일을 직접 지우지 않고 `xcrun simctl`에 맡긴다.** 런타임은 `/Library/Developer/CoreSimulator` 아래의 디스크 이미지라 위 규칙(`/Library` 금지, 다른 볼륨 금지)대로 Sweeply가 직접 지우지 않는다. 대신 Apple 명령만 부른다.
   - 부르는 명령은 정해 둔 여섯 가지뿐이다: `simctl runtime list -j` · `simctl runtime match list -j` · `simctl list devices -j` · `xcodebuild -showsdks -json`(읽기), `simctl runtime delete <ID>` · `simctl delete unavailable`(지우기). 셸을 거치지 않고, sudo · 관리자 권한을 쓰지 않는다.
   - 지울 ID는 스캔 결과에 있는 것만 쓴다(`Cleaner`의 "스캔 결과 + 항목 ID" 입구 그대로). ID는 UUID 모양이어야 하고, 아니면 부르지 않는다. 스캔 결과의 경로 · 대상 목록은 쓰지 않는다.
   - 지우기 직전에 simctl로 다시 읽어, 스캔 때와 정보가 다르거나 "사용 중"이 되었으면 건너뛴다. 지원 끝난 기기 목록이 확인 창에 보여 준 것과 달라져도 건너뛴다(그래서 기기 정리를 런타임보다 먼저 한다).
   - Xcode가 없는 맥에서 `xcrun`을 부르면 macOS가 설치 창을 띄울 수 있으므로, 개발자 폴더에 `simctl`이 실제로 있을 때만 부른다.
   - 실패하면 simctl이 알린 사유와 함께 "건너뜀"으로 보여 준다. 확인 창(무엇을, 얼마나)은 다른 정리와 같다.

시험(`swift test`)은 모두 임시 폴더의 가짜 홈에서 돈다. 실제와 비슷한 홈을 만들어 스캔 → 전부 선택 → 정리 · 휴지통 이동 · 앱 제거를 끝까지 돌리고, 바깥에 둔 표식 파일이 그대로인지 확인한다. 홈이 심볼릭 링크인 경우, 홈 이름에 공백과 조합형 한글이 든 경우, 외장 볼륨 · 대소문자 구분 볼륨(디스크 이미지를 붙여서)에 홈이 있는 경우, 캐시 폴더 안에 볼륨이 붙은 경우, 하드 링크, 스캔과 정리 사이에 폴더가 링크로 바뀐 경우를 시험한다.

### 알려진 한계

- 검사와 실제 삭제 사이의 아주 짧은 틈에 같은 사용자 권한의 다른 프로그램이 경로를 링크로 바꾸는 경우까지는 막지 못한다.
- 큰 파일 · 앱 관련 파일은 스캔 뒤 같은 경로에 다른 파일이 생기면 그 파일을 휴지통으로 옮긴다(휴지통에서 되돌릴 수 있다).
- 하드 링크가 걸린 파일은 지워도 다른 이름이 남아 있으면 공간이 생기지 않는다(확보 용량이 실제보다 크게 보일 수 있다).
- 시뮬레이터 런타임은 simctl이 지운다. 확보 용량은 정리 전후 디스크 여유 공간의 차이라, 그동안 다른 앱이 쓰거나 지운 양도 섞일 수 있다. 3분 안에 Xcode가 다 지우지 못하면 덜 잰 값이라고 알린다.

## AI 연결(MCP)

Claude Desktop · Claude Code · Cursor 같은 AI 앱에 Sweeply를 [MCP](https://modelcontextprotocol.io) 서버로 연결하면, AI가 "지금 뭘 비울 수 있어?", "큰 파일 찾아 줘", "이 앱 지우면 뭐가 같이 지워져?"에 Sweeply의 스캔으로 답한다. 정리는 AI가 보여 준 미리보기에 사용자가 동의하고, **이 맥 화면에 뜬 확인 창에서 직접 누른 것만** 한다.

서버는 앱 번들 안의 명령줄 도우미 `Sweeply.app/Contents/MacOS/sweeply-mcp`다(stdio 전송).

### 연결하기: 버튼 한 번

앱의 **AI 연결** 화면(사이드바)을 열면 앱마다 상태가 보인다: **연결됨** / **연결 안 됨** / **앱이 설치돼 있지 않음**(설정을 읽을 수 없거나 같은 이름의 다른 항목이 있으면 그것도 알린다). 화면을 열 때와 **새로 고침**을 누를 때 실제 설정을 읽기만 한다.

**연결**을 누르면 그 앱의 설정에 Sweeply를 등록하고 무엇을 했는지 한 줄로 알린다(백업 파일 이름 포함). `~/.local/bin/sweeply-mcp` 링크가 없으면 먼저 만든다. 설정에 들어가는 경로는 이 맥의 홈 폴더로 자동으로 채워진다. **연결 해제**는 Sweeply가 넣은 항목(명령이 Sweeply 도우미를 가리키는 것)만 뺀다.

| 앱 | 연결 방법 | 적용 |
| --- | --- | --- |
| Claude Desktop | `~/Library/Application Support/Claude/claude_desktop_config.json`의 `mcpServers`에 병합 | Claude를 완전히 종료하고 다시 켜야 한다. 화면의 **다시 켜기**를 누르면 정상 종료 후 다시 연다(누를 때만) |
| Claude Code | `claude mcp add --scope user sweeply -- <도우미>`를 실행(설정 파일을 직접 고치지 않는다). `claude`는 `~/.local/bin` · Homebrew · npm 등 흔한 설치 위치에서 찾는다 | 새로 여는 Claude Code부터 |
| Cursor | `~/.cursor/mcp.json`의 `mcpServers`에 `type: "stdio"` 항목으로 병합 | Cursor를 다시 켜면 |

남의 앱 설정을 고치므로 이렇게 한다.

- 버튼을 눌렀을 때만 쓴다. 쓰기 전에 같은 폴더에 `<파일>.sweeply-backup-<시각>` 백업을 남기고, 임시 파일에 쓴 뒤 바꿔치기한다(중간에 끊겨도 원본이 깨지지 않는다).
- 다른 키 · 다른 서버 항목 · 키 순서 · 파일 권한을 그대로 둔다. 설정 파일이 링크면 링크는 두고 가리키는 파일을 고친다.
- 파일이 없으면 새로 만들고 비어 있으면 채운다. **JSON으로 읽히지 않으면 손대지 않고** 이유를 알린다.
- 같은 이름(`sweeply`)의 항목이 다른 것을 가리키면 바꾸기 전에 무엇이 바뀌는지 묻는다.

### 직접 설정하기

카드마다 접혀 있는 **직접 설정하기**에 넣을 내용과 복사 버튼이 있다(경로는 이 맥에 맞게 채워져 있다). `claude` 명령을 찾지 못했거나 설정 파일이 깨져 있을 때, 그 밖의 MCP 앱에 넣을 때 쓴다. 설치 스크립트도 `~/.local/bin/sweeply-mcp` 링크를 만들어 두므로 설정에 한글 경로를 쓰지 않아도 된다. 손으로 넣을 때는 `<홈>`을 홈 폴더의 절대 경로(`echo $HOME`)로 바꾼다.

```json
{
  "mcpServers": {
    "sweeply": {
      "command": "<홈>/.local/bin/sweeply-mcp",
      "args": []
    }
  }
}
```

```sh
claude mcp add --scope user sweeply -- ~/.local/bin/sweeply-mcp
```

Cursor · 그 밖의 앱은 stdio 서버로 넣는다(Cursor는 항목에 `"type": "stdio"`). 인자 · 환경변수는 필요 없다.

### 도구

| 도구 | 하는 일 | 주요 인자 | 결과 |
| --- | --- | --- | --- |
| `get_disk_status` | 디스크 전체 · 사용 · 여유 | 없음 | 바이트와 읽기 쉬운 단위, 사용 비율 |
| `scan_junk` | 정크 스캔(읽기만) | `category`, `limit`(기본 50) | `scan_id`, 분류별 합계, 항목(ID · 이름 · `~/…` 경로 · 용량 · 등급 · 기본 선택 · 잃는 것), 기본 선택 ID, 권한이 없어 건너뛴 곳 |
| `find_large_files` | 큰 파일 찾기(읽기만) | `min_size_mb`(기본 100), `folder`(홈 안), `limit` | `scan_id`, 파일(ID · 이름 · 경로 · 용량 · 수정일), 전체 개수 · 합계 |
| `list_apps` | 앱 목록(읽기만) | `query`, `sort`(name · size), `include_sizes`, `limit` | 이름 · 번들 ID · 버전 · 경로 · 용량 · 실행 중 여부 |
| `get_app_removal_plan` | 앱 하나와 딸린 파일(읽기만) | `bundle_id` 또는 `name` | `plan_id`, 항목(종류 · 일치 방식 · 경로 · 용량 · 등급 · 기본 선택) |
| `clean_junk` | 정크를 **바로 삭제** | `scan_id`, `item_ids`, `allow_caution`, `confirm_token` | 미리보기(+토큰) 또는 실행 결과(확보 용량, 건너뜀과 사유, 시뮬레이터는 `simulator_measured_freed_bytes` · `simulator_reported_bytes` · `simulator_freed_much_less_than_reported`) |
| `move_files_to_trash` | 큰 파일을 휴지통으로 | `scan_id`, `file_ids`, `confirm_token` | 〃 |
| `uninstall_app` | 앱 · 딸린 파일을 휴지통으로 | `plan_id`, `item_ids`, `allow_caution`, `confirm_token` | 〃 · 실행 중인 앱은 거부 |

결과는 구조화 결과(`structuredContent`, 도구마다 `outputSchema`)와 같은 내용의 JSON 글로 준다. 용량은 바이트와 읽기 쉬운 단위(10진, Finder와 같다)를 함께, 경로는 `~/…`로 준다. 목록이 길면 `limit`만큼 자르고 전체 개수를 알려 준다. 읽기 전용 도구에는 `readOnlyHint`, 지우는 도구에는 `destructiveHint` 주석을 단다.

### 안전 모델

AI가 사람 대신 파일을 지우는 통로이므로, 프롬프트 주입에 당한 AI가 불러도 사고가 나지 않게 막는다.

1. **경로를 받지 않는다.** 지우는 도구는 이 서버 프로세스가 만든 스캔 결과(`scan_id` · `plan_id`)와 그 안의 항목 ID만 받는다. 항목 ID에는 스캔마다 다른 꼬리표가 붙어 다른 스캔의 ID는 거부한다. 결과는 메모리에만 두고 30분 뒤 버린다. 실제 삭제는 앱과 같은 `Cleaner` · `PathGuard`를 거친다(위 안전 규칙 그대로).
2. **미리보기 → 실행 두 단계.** `confirm_token` 없이 부르면 아무것도 지우지 않고 미리보기(무엇을, 얼마나, 경고)와 토큰을 준다. 토큰은 한 번만 쓰이고 5분 뒤 끝나며 그 선택(결과 · 항목 · `allow_caution`)에 묶인다.
3. **사람이 확인 창에서 눌러야 지운다.** 실행 직전에 서버가 직접 macOS 확인 창을 띄운다. 어떤 AI 앱(앱이 스스로 밝힌 이름)이 무엇을 얼마나 지우려는지 보여 주고, 기본 단추는 "취소", 40초 안에 누르지 않으면 취소다. 화면이 있는 로그인 세션이 아니면(SSH 등) 거부한다. 이 확인을 끄는 설정은 없다. 취소한 직후 10초 동안은 다시 묻지 않는다.
4. **등급.** 기본은 "안전" 항목만. "주의" 항목(다시 내려받는 캐시, 휴지통 비우기, 이름만 같은 앱 폴더, 시뮬레이터 런타임 · 지원 끝난 시뮬레이터 기기)은 `allow_caution: true`를 명시해야 하고 미리보기와 확인 창에 경고가 나온다. "안내만"(Docker)과 "사용 중" 시뮬레이터 런타임처럼 `removable: false`인 항목은 지울 수 없다.
5. 서버가 AI 앱에 주는 지침(`instructions`): 지우기 전에 미리보기를 사용자에게 보여 주고 동의를 받을 것, 사용자가 명시적으로 원할 때만 주의 항목을 고를 것, 사용자가 취소하면 스스로 다시 시도하지 말 것.
6. 릴리스 바이너리에는 시험용 장치(가짜 홈, 확인 창 건너뛰기)가 없다. 시험은 서버 코어에 가짜 홈 · 가짜 확인자를 넣어 돈다(`build-app.sh`가 릴리스 도우미에 시험 장치가 없는지 확인한다).

### 권한

- 도우미는 AI 앱이 자식 프로세스로 띄우므로 **그 AI 앱의 폴더 접근 권한을 따른다.** 휴지통 · Safari 캐시까지 보려면 그 AI 앱(예: Claude)에 전체 디스크 접근 권한을 준다. 없으면 그 폴더는 건너뛰고 결과의 `skipped_unreadable`에 적는다.
- `find_large_files`가 데스크탑 · 문서 · 다운로드를 처음 읽을 때 macOS가 그 AI 앱에 접근을 허용할지 물을 수 있다.
- 휴지통 이동은 시스템 휴지통 기능(`FileManager.trashItem`)을 쓴다. 공간은 휴지통을 비워야 확보된다.

### 프로토콜

외부 라이브러리 없이 JSON-RPC 2.0을 직접 구현했다(stdio, 한 줄에 메시지 하나, 표준 출력에는 프로토콜 메시지만, 기록은 표준 오류로). MCP 규격 2026-07-28(요청마다 `_meta`에 버전 · 클라이언트 정보를 싣는 방식, `server/discover`)과 그 이전 규격 2025-11-25 · 2025-06-18 · 2025-03-26 · 2024-11-05(`initialize`로 버전을 맞추는 방식, `ping`)을 함께 받는다. 도구 호출에 진행 토큰이 있으면 스캔 진행 알림을 보내고, `notifications/cancelled`를 받으면 스캔을 멈춘다.

### 알려진 한계(AI 연결)

- 확인 창에 보이는 AI 앱 이름은 그 앱이 스스로 밝힌 것이라 검증되지 않는다.
- 셸을 쓸 수 있는 AI(예: Claude Code)는 Sweeply를 거치지 않고도 파일을 지울 수 있다. Sweeply의 안전장치는 Sweeply를 통한 정리에만 적용된다.
- AI 앱이 응답을 기다리는 시간보다 확인 · 정리가 오래 걸리면, 정리는 끝나도 AI 앱이 결과를 받지 못할 수 있다.
- 스캔 결과는 서버 프로세스 안에만 있으므로 AI 앱이 서버를 다시 띄우면 다시 스캔해야 한다.
- 연결 버튼은 기본 설정 위치만 다룬다. Claude Code를 `CLAUDE_CONFIG_DIR`로 다른 설정 폴더에서 쓰거나 프로젝트 범위(`.mcp.json`) · Cursor 프로젝트 설정(`.cursor/mcp.json`)에 넣으려면 직접 설정하기를 쓴다.

## 권한

- **전체 디스크 접근 권한**(선택): 휴지통 · Safari 캐시처럼 보호된 폴더를 읽으려면 필요하다. 시스템 설정 › 개인정보 보호 및 보안 › 전체 디스크 접근 권한에서 Sweeply를 켠다. ad-hoc 서명이라 앱을 새 버전으로 바꾸면 권한을 다시 줘야 할 수 있다.
- **데스크탑 · 문서 · 다운로드**: 큰 파일 찾기를 처음 돌리면 macOS가 접근을 허용할지 묻는다. 답할 때까지 스캔이 그 폴더에서 기다린다.
- App Sandbox는 쓰지 않는다(`~/Library`를 읽어야 하기 때문).

## 직접 빌드

요구 사항: macOS 14 이상, Swift 5.10 이상(Xcode 또는 Command Line Tools: `xcode-select --install`). Xcode 없이 된다.

```sh
git clone https://github.com/chonghg22/sweeply.git
cd sweeply
scripts/build-app.sh               # 이 맥의 아키텍처로 → dist/Sweeply.app (아이콘 · Info.plist · ad-hoc 서명)
scripts/build-app.sh --universal   # arm64 + x86_64 범용
open dist/Sweeply.app
swift build                        # 전부 빌드(엔진 · 앱 · CLI)
swift test                         # 전부 시험(엔진 · 연결 · 새 버전 알림 · MCP 서버, 임시 폴더에서만, 네트워크 없이)
swift build --product sweeply-mcp  # MCP 서버만
```

앱 번들에는 MCP 도우미(`Contents/MacOS/sweeply-mcp`)가 함께 들어간다.

버전은 `VERSION` 파일 하나에서 정한다. 릴리스는 `scripts/release.sh <버전>`으로 범용 앱 → zip → sha256을 만들고, `--upload`를 붙이면 태그 `v<버전>`의 GitHub 릴리스를 만든다.

### 읽기 전용 스캔 명령

```sh
swift run sweeply-scan junk            # 정크 분류별 용량
swift run sweeply-scan large --min-mb 100
swift run sweeply-scan apps
swift run sweeply-scan related /Applications/어떤앱.app
swift run sweeply-scan junk --json     # 결과를 JSON으로
```

아무것도 지우거나 옮기지 않는다.

## 구성

저장소 하나를 폴더 다섯 개로 나눈다. Swift 패키지는 루트의 `Package.swift` 하나이고 각 폴더의 코드를 가리킨다. 그래서 루트에서 `swift build` · `swift test` 한 번으로 전부 빌드 · 시험된다. 폴더마다 README가 있다.

```
sweeply-core/      검사 · 삭제 엔진(SweeplyCore, Foundation만, UI 없음)과 그 시험. 안전 규칙이 여기 있다
sweeply-mac/       맥 앱(Sweeply, SwiftUI), AI 앱 설정 병합(SweeplyConnect), 새 버전 알림(SweeplyUpdate), 앱 아이콘 그리기(make-icon.swift)와 그 시험
sweeply-cli/       명령줄 도구: MCP 서버(SweeplyMCP · sweeply-mcp), 읽기 전용 검사 명령(sweeply-scan)과 그 시험
sweeply-windows/   예정(지금은 README만)
sweeply-website/   예정(지금은 README만)

Package.swift          모든 타깃(폴더별 경로)
VERSION                버전 하나(앱 · MCP 서버 · 릴리스 태그)
install.sh             한 줄 설치 · 제거 스크립트
scripts/product.sh     제품 이름(build-app.sh · release.sh가 읽는다)
scripts/build-app.sh   앱 번들 만들기(--universal: arm64 + x86_64)
scripts/release.sh     릴리스 zip · sha256 만들기(--upload: GitHub 릴리스)
docs/release-notes/    릴리스 노트
```

## 다음에 할 것

- Homebrew tap(`brew install --cask`)
- 공증(Developer ID 서명)
- 디스크 사용량 지도
- 메뉴 막대 상태 표시
- 로그인 항목 관리
- 악성코드 검사

## English

Sweeply is a small native macOS cleaner with a Korean UI: it finds and removes caches, logs and Trash contents, finds large files, and uninstalls apps together with their exactly-matching support files. No network requests by default, no telemetry, no sudo.

- Renamed from Sseuksak (쓱싹) in 0.2.0. Upgrading removes the old `쓱싹.app` (only if its bundle ID is `io.github.sseuksak`), keeps existing `sseuksak` MCP entries working through the old `~/.local/bin/sseuksak-mcp` link, and the app's AI 연결 screen moves each AI app to the new `sweeply` entry with one button.
- Install: `curl -fsSL https://raw.githubusercontent.com/chonghg22/sweeply/main/install.sh | bash` (installs to `/Applications`, or `~/Applications` if not writable; set `SWEEPLY_INSTALL_DIR` to override). Uninstall: append `-s -- --uninstall`.
- macOS 14+, universal binary (Apple Silicon and Intel). The app is ad-hoc signed and **not notarized**, so a zip downloaded through a browser will be blocked by Gatekeeper; the install script avoids that.
- **Early version. It deletes files — use at your own risk.** Junk is deleted only inside cache/log/Trash folders; user files and apps are only moved to the Trash. Every path is re-checked before removal (no symlinked roots, no crossing into other volumes, protected folders refused).
- AI apps (Claude Desktop, Claude Code, Cursor, …) can use Sweeply as an MCP server: `~/.local/bin/sweeply-mcp` (stdio; the install script creates this link), e.g. `claude mcp add --scope user sweeply -- ~/.local/bin/sweeply-mcp`. Read-only tools scan junk, large files and apps; removal tools accept only IDs from the server's own scan results (never paths), return a preview and a single-use confirm token first, and remove nothing unless the user clicks the button in a macOS confirmation dialog shown by the server. The app's AI 연결 screen connects Claude Desktop, Claude Code and Cursor with one button (backs up the config first, merges only its own entry, and `claude mcp add` for Claude Code). See "AI 연결(MCP)" above for details and the safety model.
- Optional update notice, **off by default**: turn on Sweeply › Settings… (⌘,) › 새 버전 확인 (or `defaults write io.github.chonghg22.sweeply checkForUpdates -bool true`). When on, the app sends one anonymous `GET https://api.github.com/repos/chonghg22/sweeply/releases/latest` at launch, at most once a day (headers `Accept` and `User-Agent: Sweeply` only; no app version, device or user data, no cookies), and shows a "새 버전 X.Y.Z" banner with a button that opens the release page if a newer version exists. It never downloads or installs anything; failures are ignored silently. As with any web request, GitHub sees your IP address.
- Build from source with just the Command Line Tools: `scripts/build-app.sh`, tests with `swift test`.
- License: MIT.
- [Code signing policy](docs/code-signing-policy.md): releases are not signed yet; an application to the SignPath Foundation open source program is being prepared.
