# sweeply-windows

Sweeply의 Windows 버전. **1단계: 엔진 + 읽기 전용 CLI + 안전 시험 + CI**, **2단계 C: 앱 제거(공식 제거 프로그램 + 남은 흔적 + UAC 도우미 + 화면 라이브러리)**. 앱 본체(WPF)와 MCP 도우미는 다른 작업에서 붙인다.

- 스택: C# / .NET 10(LTS). 화면은 나중에 WPF, MCP 도우미는 NativeAOT 콘솔로 붙인다.
- 설계 근거: 계획 보고서 "Sweeply Windows 버전 — 현황 진단과 계획"(2.2 정리 대상, 2.4 앱 목록, 3장 안전 규칙, 3.5 시험 계획).
- 맥 엔진(`sweeply-core`)과 코드를 나누지 않는다. 나누는 것은 약속(등급 · 분류 · 안전 규칙 · 시험 시나리오)이다.
- 약속 중 JSON으로 뽑아 둔 것(MCP 도구 스키마 · 등급 · 분류 문구 · 시간 한도)은 [`shared/contract/`](../shared/contract/README.md)에 있다. 맥 시험(`ContractTests`)이 Swift 정의와 비교한다. Windows 쪽 비교 시험은 아직 없다.

## 구조

```
sweeply-windows/
  Sweeply.slnx
  Directory.Build.props     경고=오류, src 아래에 BannedApiAnalyzers
  BannedSymbols.txt         File.Delete · Directory.Delete · Move · Process.Start … 금지
  src/Sweeply.Core/         UI 없는 라이브러리
    Safety/PathSyntax.cs    문자열 검사(UNC · 장치 경로 · ADS · .. · 예약 이름 거부)
    Safety/PathGuard.cs     핸들 기반 경로 검사
    Cleaning/Cleaner*.cs    지우기 · 휴지통 이동이 있는 유일한 곳
    Scanning/               JunkScanner · LargeFileScanner · AppInventory · FileWalker · UserLocations
    Uninstalling/           앱 제거: Uninstaller(공식 제거 실행) · ProcessLauncher(프로세스 실행은 여기만) · LeftoverScanner · RegistryRules(허용 목록)
    Elevation/              UAC 도우미와의 약속: 파이프(관리자 · SYSTEM만) · 요청(항목 ID만) · 도우미 쪽 검증(ElevatedService)
  src/Sweeply.Scan/         sweeply-scan.exe (읽기 전용 CLI)
  src/Sweeply.Elevate/      sweeply-elevate.exe — UAC 도우미(requireAdministrator, 관리자 영역 남은 흔적만)
  src/Sweeply.Ui.Uninstall/ 앱 제거 화면(WPF UserControl + 뷰모델). 앱 본체가 참조해 탐색 항목에 넣는다
  tests/Sweeply.FakeUninstaller/ 가짜 제거 프로그램(시험 키 · 임시 폴더만 다룸)
  tests/Sweeply.Ui.Preview/ 앱 제거 화면 미리보기 · PrintWindow 캡처(가짜 앱으로 실제 엔진을 돌림)
  tests/TestKit/FakeApp.cs  가짜 앱 Lumen Notes(임시 폴더 + HKCU\Software\SweeplyTests 시험 키)
  tests/Sweeply.Core.Tests/ xUnit v3
  tests/BannedApiCanary/    일부러 File.Delete를 부르는 프로젝트(CI가 RS0030으로 실패하는지 확인, 솔루션 밖)
  tests/Sweeply.AotSmoke/   NativeAOT 연기 시험(CI가 게시 · 실행: 스캐너 · WinRT 앱 목록 · IFileOperation, 솔루션 밖)
```

## 빌드 · 시험

```powershell
winget install Microsoft.DotNet.SDK.10
cd sweeply-windows
dotnet build Sweeply.slnx
dotnet test Sweeply.slnx
```

CI: `.github/workflows/windows.yml`(windows-latest) — 빌드, 시험(심볼릭 링크 · 실제 휴지통 · VHD 마운트 지점 · Cloud Files 가짜 동기화 루트 포함), 금지 API 카나리아, 러너에서 `sweeply-scan` 연기 시험, NativeAOT 게시 · 실행(`Sweeply.AotSmoke` · `sweeply-scan`).

NativeAOT를 로컬에서 게시하려면 Visual Studio의 "C++를 사용한 데스크톱 개발"(링커 + Windows SDK)이 필요하다. `Sweeply.Core`는 `IsAotCompatible`(트리밍 · AOT 분석기 경고 = 오류).

MSIX 앱 목록: 프레임워크 · 리소스 패키지는 목록에서 빼고, `Get-AppxPackage`의 `NonRemovable`과 같은 판정(시스템 서명 또는 `appxalluserstore.dll!IsPackageFamilyInUninstallBlocklist`)인 패키지는 제거 대상에서 뺀다(`UninstallKind.none`). 시험이 실제 패키지 전부에서 `Get-AppxPackage`와 하나도 다르지 않은지 확인한다.

## sweeply-scan (읽기 전용)

```powershell
sweeply-scan junk  [--json]
sweeply-scan large [--json] [--min-mb 100] [--root <프로필 안 폴더>] [--limit 50]
sweeply-scan apps  [--json] [--no-msix]
sweeply-scan leftovers --app <앱 이름 또는 ID> [--json]   # 남은 흔적 찾기만(설치된 앱이면 "아직 설치됨" 미리보기)
```

무엇도 지우거나 옮기지 않는다. CLI 소스 · 어셈블리가 `Cleaner`를 참조하지 않는지 시험이 확인한다. 파일 내용을 읽는 것은 브라우저 `Local State`(프로필 목록) 하나뿐이고, 나머지는 디렉터리 열거 정보(크기 · 속성 · 시각)만 쓴다.

## 안전 규칙(맥과 같은 약속, Windows 구현)

| 규칙 | 구현 |
| --- | --- |
| 지우는 코드는 한 곳 | `Cleaning/Cleaner*.cs`만. 지우기 P/Invoke(`SetFileInformationByHandle(FileDispositionInfoEx)`)와 `IFileOperation`은 그 파일 안의 private 선언. .NET 지우기 · 옮기기 API는 `BannedApiAnalyzers`가 빌드에서 금지(경고=오류), 억제(`RS0030`)는 시험이 금지 |
| 그 밖의 지우는 수단 | `CreateFile`은 private(`OpenNoFollow`만, 플래그 고정 — `FILE_FLAG_DELETE_ON_CLOSE` 불가). DELETE 접근은 PathGuard가 Cleaner용으로만 요청. WinRT `StorageFile` · `StorageFolder` · `IStorageItem`, `PackageManager.RemovePackageAsync` · `DeprovisionPackageForAllUsersAsync`, `File.Copy(덮어쓰기)`는 BannedSymbols로 금지(카나리아가 확인). `NtSetInformationFile` · `MoveFileWithProgress` · `ReplaceFile` · `ShellExecute` · `CreateProcess` · `DELETE_ON_CLOSE`는 저장소 grep 시험으로 Cleaner 밖에서 금지 |
| 임의 경로 금지 | 공개 입구는 `Clean(itemIds, JunkScanResult)` · `MoveToRecycleBin(fileIds, LargeFileScanResult)`뿐. 결과 객체는 위조될 수 있으므로 **허용 루트는 결과의 `Root`가 아니라 스캐너가 정한 고정 목록**(`JunkScanner.DeleteRootRules`)과 맞는 것만 쓰고, 목표는 그 루트의 바로 아래 항목이며 분류 규칙(썸네일 이름 · Temp 7일)을 정리 때 다시 만족해야 한다. 보호 폴더와 같거나 그 위인 루트는 거부(TEMP가 프로필 등을 가리키면 Temp를 쓰지 않음). `PathGuard.Open` · `ITrasher` · 바꿔 끼우는 Cleaner 생성자는 internal |
| 경로마다 검사 | `PathGuard`: 링크를 따라가지 않고 열어(`FILE_FLAG_OPEN_REPARSE_POINT`) `GetFinalPathNameByHandleW`로 최종 경로(8.3 · 대소문자 · subst · `\\?\` 풀림). 입력 · 최종 경로 양쪽 조상에 reparse point가 있으면 거부. 루트도 매번 같은 방식으로 확인(루트나 조상이 정션이면 그 루트를 안 씀). 루트 안인지는 대소문자 무시 비교 + 그 자리 폴더의 (볼륨 일련번호, 파일 ID)가 루트와 같은지 |
| 검사한 것을 지운다 | PathGuard가 연 그 핸들에 삭제 표시(POSIX 방식 · 읽기 전용 무시). 폴더 안 자식도 하나하나 열어 "부모의 지금 최종 경로 + 이름"과 같은지 확인 |
| 링크 | 정크 모드는 링크 자체만 지움(대상은 그대로), 휴지통 모드는 건너뜀 |
| 다른 볼륨 · 드라이브 | 고정 드라이브만, 루트와 같은 볼륨 일련번호만. 폴더 안 마운트 지점은 reparse point라 위 규칙으로 걸림 |
| 클라우드 동기화 폴더 | OneDrive(레지스트리 `Accounts\*\UserFolder` · 환경변수 · 알려진 폴더 · `OneDrive*`)와 그 밖의 동기화 루트(`HKLM\…\Explorer\SyncRootManager\*\UserSyncRoots` — Cloud Files API로 등록된 모든 공급자, Dropbox `info.json`, 프로필 바로 아래 Google Drive · My Drive · Box · iCloudDrive · Nextcloud 등 이름)를 모두 루트로 보고 그 아래는 열지도 지우지도 않음(`Scanning/CloudSyncRoots.cs`). 루트를 모르더라도 열거 정보의 속성(`RECALL_ON_DATA_ACCESS` · `RECALL_ON_OPEN` · `OFFLINE` · `PINNED` · `UNPINNED`)과 클라우드 reparse tag로 placeholder를 열기 전에 거름(내려받은 placeholder도 tag가 남아 걸림). 시험: Cloud Files API(`CfRegisterSyncRoot`)로 임시 폴더에 가짜 동기화 루트를 만들어 내려받기 콜백이 0회인지 확인 |
| 긴 경로 | 정리 대상(맨 위 항목)이 259자를 넘으면 "경로가 너무 김"으로 건너뜀. 지우는 폴더 안의 깊은 경로는 `\\?\`로 처리 |
| 보호 · 시스템 | 드라이브 루트, 프로필, AppData 셋, 알려진 폴더, Temp 자체, 허용 루트 자체는 거부. Windows 폴더 · `$Recycle.Bin` · `System Volume Information` 아래는 무조건 거부 |
| 휴지통(사용자 파일) | `IFileOperation`(STA, `[GeneratedComInterface]` 소스 생성 COM — NativeAOT 호환). **검사한 그 객체를 옮긴다**: 부모 폴더를 공유 삭제 없이 열어 고정(부모 · 조상 이름 바꾸기 · 정션 바꿔치기 불가) → 이동 직전 경로를 새로 열어 (볼륨 일련번호, 파일 ID)가 검사 때와 같은지, 검사한 핸들의 최종 경로가 그대로인지 확인(셸 항목을 만든 뒤 한 번 더) → 옮긴 뒤 검사한 핸들이 `$Recycle.Bin` 안을 가리키는지로 판정. 조용한 영구 삭제 3중 대응: ① 고정 드라이브 + `SHQueryRecycleBin` 성공 + 그룹 정책(`Policies\Explorer\NoRecycleFiles` · `RecycleBinSize`, HKCU · HKLM) · 예전 전역 설정 · 볼륨 설정(NukeOnDelete · MaxCapacity)상 휴지통이 받아 줄 때만(설정이 없으면 드라이브의 5%로 낮게 추정, 볼륨을 모르면 옮기지 않음) — 아니면 건너뛰고 이유를 보고 ② `FOFX_RECYCLEONDELETE` + `FOF_WANTNUKEWARNING` ③ 휴지통에 안 갔으면 결과에 "영구 삭제됨"으로 적음 |
| 실패는 건너뜀 | 공유 위반 → "사용 중", 접근 거부 → "권한 없음", 못 읽는 폴더 → 스캔 결과 `unreadable` |

## 앱 제거(2단계 C, Revo 방식)

흐름: 공식 제거 프로그램 실행 → 끝날 때까지 대기 → 앱이 정말 사라졌는지 확인 → 남은 흔적 찾기 → 고르기 → 정리 전 확인 창 → 정리 → .reg로 되돌리기 안내.

| 단계 | 구현 |
| --- | --- |
| 앱 목록 | `AppInventory`(HKLM 64 · 32 · HKCU Uninstall 키 + MSIX). 키 이름 · 제품 코드 · 제거 명령 · 패키지 이름을 함께 읽는다 |
| 공식 제거 | Win32: 실행 직전에 레지스트리의 `UninstallString`을 **다시 읽어** `CreateProcessW`로 셸 없이 실행(`lpApplicationName` = 검사한 `.exe` 절대 경로). msiexec는 문자열을 쓰지 않고 `System32\msiexec.exe /x {제품 코드}`를 직접 만든다. `cmd` · `rundll32` · 스크립트 · 따옴표 없는 공백 경로 · 없는 파일은 **안내만**. 관리자 권한이 필요한 제거 프로그램은 `ShellExecuteExW("runas")`(UAC). 작업 개체로 자식(NSIS · Inno 재실행)까지 기다린다. 스토어 앱은 `RemovePackageAsync`(현재 사용자만, `.editorconfig`로 이 파일 하나만 금지 예외) |
| 사라졌는지 | Uninstall 키가 없거나, 키만 남고 제거 프로그램 파일이 없거나 MSI 제품이 등록돼 있지 않으면 "제거됨". 아니면 남은 흔적을 **정리하지 않는다**(찾기 미리보기만) |
| 남은 흔적 | 앱 이름(버전 · 아키텍처 꼬리 뗌) · 게시자(회사 꼬리 뗌) · 설치 경로 · 제품 코드로 찾는다. 파일: `%APPDATA%` · `%LOCALAPPDATA%` · `LocalLow` · `%LOCALAPPDATA%\Programs`의 `<앱>` · `<게시자>\<앱>`, `%TEMP%`(제품 코드 · 앱 이름), 시작 메뉴 · 바탕 화면 바로가기(이름 또는 `.lnk` 대상이 원래 설치 폴더 — `.lnk`를 직접 파싱), 원래 설치 폴더(앱 이름과 맞는 정해진 꼴일 때만), 스토어 앱 데이터. 레지스트리: `Software\<게시자>\<앱>` · `Software\<앱>`, 남은 Uninstall 키, 실행 명령이 원래 설치 폴더인 `Classes\<프로토콜>` |
| 확신도 | 정확히 일치(기본 선택) · 이름만 비슷(기본 해제) · 함께 쓰는 곳(같은 게시자 폴더 · 키, 다른 앱 설치 폴더를 품은 곳 — 기본 해제 + 경고). 다른 설치된 앱 이름과 같은 곳은 아예 뺀다. 관리자 영역(Program Files · ProgramData · 모든 사용자 시작 메뉴 · 공용 바탕 화면 · HKLM)은 '관리자 필요', 기본 해제 |
| 레지스트리 허용 목록 | `RegistryRules`: Software 뿌리 기준 `<게시자 또는 앱>[\<앱>]`(두 단계까지), `Microsoft\Windows\CurrentVersion\Uninstall\<키>`, (HKLM) `WOW6432Node\…` 같은 꼴, (HKCU) `Classes\<ProgID>` 한 단계만. `Microsoft` · `Windows` · `Classes` · `Policies` · `WOW6432Node` 등 시스템 · 공용 키, 확장자 연결, `CLSID` 등은 거부. Software 뿌리 밖(`SYSTEM` 등)은 분류조차 안 된다 |
| 정리 | `Cleaner.CleanLeftovers`: 결과 객체를 믿지 않고 **같은 앱으로 다시 찾아** 같은 ID로 있는 항목만. 파일 · 폴더 · 바로가기는 PathGuard 검사 후 휴지통으로(폴더째 — 같은 볼륨 이름 바꾸기라 안의 정션은 링크째 옮겨짐, 클라우드 파일 · 못 읽는 곳이 있으면 건너뜀). 레지스트리는 링크(`REG_LINK`)를 따라가지 않고 읽어 `.reg`(UTF-16, `reg import`로 되돌림)로 백업 → 다시 읽어 확인 → 지우기 직전 내용이 백업과 같을 때만 검사한 핸들로(`NtDeleteKey`) 아래부터 지운다. 백업 실패 → 지우지 않음. 백업 위치 `%LOCALAPPDATA%\Sweeply\백업\레지스트리` |
| 관리자 항목 | 앱 본체는 끝까지 관리자 없이 돈다. 고른 관리자 항목이 있을 때만 `sweeply-elevate.exe`를 UAC로 띄운다(아래). 거절하면 그 항목만 "건너뜀" |

### UAC 도우미(sweeply-elevate.exe)와의 전달

- **명령 줄**: `--pipe sweeply-elevate-<128비트 난수> --parent <앱 PID>`뿐. 경로 · 항목을 명령 줄로 받지 않는다(다른 꼴이면 종료 코드 2).
- **파이프**: 앱(관리자 아님)이 **먼저** 만든다. `FILE_FLAG_FIRST_PIPE_INSTANCE`(이미 같은 이름이 있으면 실패 → 가로채기 방지), 인스턴스 1개, `PIPE_REJECT_REMOTE_CLIENTS`, DACL `D:P(A;;GA;;;BA)(A;;GA;;;SY)` — 관리자 그룹 · SYSTEM만. 올리지 않은 프로세스의 토큰에서 BA는 "거부 전용"이라 **같은 사용자의 다른 일반 프로세스는 붙을 수 없다**.
- **상대 확인**: 앱은 `GetNamedPipeClientProcessId` = 방금 띄운 도우미 PID인지, 도우미는 `GetNamedPipeServerProcessId` = 명령 줄의 부모 PID인지 본다. 도우미가 세션 난수(256비트)를 인사로 보내고, 요청은 그 값을 돌려줘야 한다(다른 연결 · 다시 보내기 거부). 요청 하나 → 답 하나 → 끝.
- **요청 내용**: 앱 정보(이름 · 게시자 · 버전 · 제품 코드 · 키 이름 — 길이 · 꼴 검사, 설치 위치는 "힌트"로 스캐너의 정해진 꼴 규칙을 다시 통과해야 함) + 항목 ID(`[frs]:[0-9a-f]{16}`, 최대 500개). 경로는 없다.
- **도우미 안 검증**: 이 PC의 실제 위치(`LeftoverEnvironment.Current`) · 실제 앱 목록으로 관리자 영역을 **다시 찾고**, 앱이 아직 설치돼 있으면 거부, 다시 찾은 관리자 항목에 같은 ID로 있는 것만 `Cleaner.CleanLeftovers`(같은 PathGuard · 휴지통 · .reg 백업 규칙)로 정리한다.
- **관리자 정리 출시 범위**는 오너 결정 대기다. 허용 목록은 경로 형식과 선택 항목 ID를 확인한다. 출시 결정에는 관리자 영역의 소유권, 백업 위치, 도우미 설치 위치 검토가 필요하다.
- **UAC 창의 다른 계정(OTS) 승격**: 도우미가 다른 관리자 계정으로 돌면 휴지통 · 백업 폴더가 그 계정 것이 된다(완료 화면에 실제 백업 경로를 보여 준다).

### 시험

`UninstallTests.cs` · `UninstallViewModelTests.cs`: 임시 폴더와 `HKCU\Software\SweeplyTests\<id>`로 가짜 앱을 설치하고 제거 프로그램의 실행·취소, 남은 흔적과 기본 선택, 확인 후 휴지통 이동, `reg import` 복원을 확인한다. 같은 이름의 다른 버전과 설치 형식, 넓은 설치 경로, 백업 실패, 레지스트리 링크도 검사한다. 실제 도우미 왕복과 격리된 HKLM 시험 키의 백업·삭제·복원 시험은 관리자 러너에서 `SWEEPLY_TEST_ELEVATED=1`을 명시적으로 켰을 때만 실행한다.

## 정리 대상(1단계에서 스캔하는 것)

보고서 2.2를 따른다. 사용자 임시 파일(마지막 수정 7일 넘은 것만, 안쪽 최근 수정까지 봄), 브라우저 캐시(Chrome · Edge · Whale · Brave · Vivaldi — 프로필은 `Local State`에서, Firefox `cache2`), 앱 캐시(알려진 Electron 앱 허용 목록), INetCache, 썸네일(`thumbcache_*.db`만), 셰이더, 사용자 크래시 덤프, 개발 캐시(npm · Yarn · pip · uv · Gradle · NuGet · Cargo · Go · Playwright · `~\.cache` 도구 허용 목록; 환경변수로 옮긴 위치와 pnpm 저장소는 안내만), 휴지통 용량(`SHQueryRecycleBin`, 1단계는 용량만), 관리자 항목(안내만), Docker · WSL 디스크(안내만).
