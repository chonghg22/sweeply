# sweeply-windows

Sweeply의 Windows 1차 미리보기. 스마트 스캔, 큰 파일 찾기, 앱 제거(모든 사용자 설치 앱은 관리자 도우미로, UAC 1번) 및 남은 흔적 정리(관리자 영역 포함), 정렬(이름 · 크기 · 설치 날짜 · 게시자), AI 연결을 제공한다.

- 스택: C# / .NET 10(LTS). 앱은 WPF, MCP 서버는 NativeAOT를 사용한다.
- 설계 근거: 계획 보고서 "Sweeply Windows 버전 — 현황 진단과 계획"(2.2 정리 대상, 2.4 앱 목록, 3장 안전 규칙, 3.5 시험 계획).
- 맥 엔진(`sweeply-core`)과 코드를 나누지 않는다. 나누는 것은 약속(등급 · 분류 · 안전 규칙 · 시험 시나리오)이다.
- 약속 중 JSON으로 뽑아 둔 것(MCP 도구 스키마 · 등급 · 분류 문구 · 시간 한도)은 [`shared/contract/`](../shared/contract/README.md)에 있다. 맥 시험(`ContractTests`)이 Swift 정의와, Windows 시험(`McpContractTests`)이 C# 정의와 비교한다.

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
    Storage/                저장 공간 분석(읽기 전용): StorageWalker(NtQueryDirectoryFile, 링크 · 다른 볼륨 안 따라감, 하드 링크 한 번만) · StorageClassifier(위치 기준 분류) · SystemFiles(페이지 · 최대 절전 파일 크기) · StorageCache
    Uninstalling/           앱 제거: Uninstaller(공식 제거 실행) · ProcessLauncher(프로세스 실행은 여기만) · LeftoverScanner · RegistryRules(허용 목록)
    PcCare/                 PC 관리: 시작 프로그램 · 예약 작업 켬/끔(StartupSwitch · put_Enabled만) · 디스크 건강 · 시스템 정보 · 블루스크린 · 사용 시간 · DNS 점검(읽기 전용)
    Elevation/              UAC 도우미와의 약속: 파이프(관리자 · SYSTEM만) · 요청(할 일 + 앱 정보 + 항목 ID · 본 판정만) · 도우미 쪽 검증(ElevatedService) · 명령 재구성(MachineUninstallCommand: MSI는 msiexec /x {GUID}, exe는 셸 없이 · 허용 위치 · 관리자만 쓸 수 있는 exe) · HelperLauncher(고정 경로 runas, 유일)
  src/Sweeply.Scan/         sweeply-scan.exe (읽기 전용 CLI)
  src/Sweeply.App/          Sweeply.exe (WPF, .NET 10 Fluent 테마, 자체 포함 단일 exe)
    Shell/Pages.cs          왼쪽 탐색 페이지 등록부(한 줄 = 한 페이지, 묶음 · 레일 이름 · 홈 타일 색)
    Shell/Theme.cs          테마: 시스템 따르기(기본, AppsUseLightTheme) · 라이트(초안 A) · 다크(초안 B), 바꾸면 사이드바 · 홈 · 스캔 레이아웃도 바뀜
    Themes/Light.xaml · Dark.xaml  초안 A · B 팔레트(Sw.* 토큰 + Fluent 키 덮어쓰기). 두 파일의 키는 같아야 한다
    Services/Engine.cs      화면 → Sweeply.Core 입구(CoreEngine). Cleaner를 아는 유일한 앱 파일
    Services/PcCare.cs      PC 관리 화면 → Sweeply.Core.PcCare 입구(CorePcCare). StartupManager · ScheduledTaskManager를 아는 유일한 앱 파일
    ViewModels/             WPF 없이 시험하는 뷰모델(스마트 스캔 · 저장 공간 분석 · 큰 파일 · 설정 · PC 관리 6화면)
    Views/                  코드로 짠 화면(홈 A · B, 스마트 스캔 A · B, 저장 공간 분석(개요 · 폴더로 들어가기), 큰 파일 · 설정 · 확인 창, PC 관리: 시작 프로그램 · 예약 작업 · PC 상태 · 블루스크린 · DNS · 시스템 정보)
  src/Sweeply.Elevate/      sweeply-elevate.exe 관리자 도우미(NativeAOT, Sweeply.exe 옆에 설치). UAC 1번에 요청 하나: 모든 사용자 앱 제거(앱 정보만 → HKLM 다시 읽어 명령 재구성) · 관리자 흔적 정리(항목 ID · 본 판정만)
  src/Sweeply.Ui.Uninstall/ 앱 제거 화면(WPF UserControl + 뷰모델). 앱 본체가 참조해 탐색 항목에 넣는다
  tests/Sweeply.FakeUninstaller/ 가짜 제거 프로그램(시험 키 · 임시 폴더만 다룸)
  tests/Sweeply.Ui.Preview/ 앱 제거 화면 미리보기 · PrintWindow 캡처(가짜 앱으로 실제 엔진을 돌림)
  tests/TestKit/FakeApp.cs  가짜 앱 Lumen Notes(임시 폴더 + HKCU\Software\SweeplyTests 시험 키)
  tests/Sweeply.Core.Tests/ xUnit v3
  tests/Sweeply.App.Tests/  뷰모델 단위 시험 + 가짜 프로필 종단 시험 + WPF 연기 시험
  tools/Sweeply.Screens/    화면 캡처 도구(솔루션 밖): real = 이 PC 읽기 전용 스캔(정리 거부 엔진), demo = 가짜 엔진, v3 = PC 관리 화면(켬/끔 거부 엔진)
  src/Sweeply.Mcp/          sweeply-mcp.exe (stdio MCP 서버, NativeAOT) + AI 요청 확인 창(TaskDialogIndirect)
  src/Sweeply.Connect/      AI 연결: Claude Desktop · Cursor 설정 파일 등록 · 해제, Claude Code 명령
  src/Sweeply.Connect.Wpf/  AI 연결 페이지(화면 5-ai-connect) — 앱 본체에 끼울 UserControl
  tests/Sweeply.Core.Tests/ xUnit v3
  tests/Sweeply.Mcp.Tests/  MCP · 계약 · 확인 창 · AI 연결 시험(xUnit v3)
  tests/Sweeply.UiShots/    AI 연결 페이지 · 확인 창을 PrintWindow로 찍는 도구(솔루션 밖)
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

앱 게시(자체 포함 단일 exe, 설치 위치는 `%LOCALAPPDATA%\Programs\Sweeply`, 관리자 불필요):

```powershell
dotnet publish src/Sweeply.Elevate -c Release -r win-x64 -o out/elevate   # 도우미 먼저(NativeAOT)
dotnet publish src/Sweeply.App -p:PublishProfile=win-x64 "-p:SweeplyHelperPath=$PWD\out\elevate\sweeply-elevate.exe"   # → src/Sweeply.App/bin/publish/win-x64/Sweeply.exe
dotnet run --project tools/Sweeply.Screens -- --mode real --theme dark --out shots   # 화면 캡처(정리하지 않음)
dotnet run --project tools/Sweeply.Screens -- --mode v2 --theme light --sizes 1280x860,900x600 --out shots   # 라이트 · 다크 전 화면(창을 연 채 테마 전환)
dotnet run --project tools/Sweeply.Screens -- --mode storage --out shots   # 저장 공간 분석(이 PC의 C: 읽기 전용 분석) 라이트 · 다크 + storage-summary.txt
dotnet run --project tools/Sweeply.Screens -- --mode v3 --theme light --out shots   # 홈 + PC 관리 6화면 + 큰 파일(동영상) 라이트 · 다크(켬/끔 · 되돌리기 거부)
```

NativeAOT를 로컬에서 게시하려면 Visual Studio의 "C++를 사용한 데스크톱 개발"(링커 + Windows SDK)이 필요하다. `Sweeply.Core`는 `IsAotCompatible`(트리밍 · AOT 분석기 경고 = 오류).

MSIX 앱 목록: 프레임워크 · 리소스 패키지는 목록에서 빼고, `Get-AppxPackage`의 `NonRemovable`과 같은 판정(시스템 서명 또는 `appxalluserstore.dll!IsPackageFamilyInUninstallBlocklist`)인 패키지는 제거 대상에서 뺀다(`UninstallKind.none`). 시험이 실제 패키지 전부에서 `Get-AppxPackage`와 하나도 다르지 않은지 확인한다.

## sweeply-scan (읽기 전용)

```powershell
sweeply-scan junk  [--json]
sweeply-scan large [--json] [--min-mb 100] [--root <프로필 안 폴더>] [--limit 50]
sweeply-scan apps  [--json] [--no-msix]
sweeply-scan leftovers --app <앱 이름 또는 ID> [--json]   # 남은 흔적 찾기만(설치된 앱이면 "아직 설치됨" 미리보기)
sweeply-scan storage [--json] [--drive C] [--no-junk] [--time-limit 초] [--save-cache] [--normal-priority]   # 저장 공간 분석
sweeply-scan large --video [--json]                    # 큰 파일 중 동영상 확장자만
sweeply-scan startup|tasks|health|sysinfo|bsod|uptime|dns [--json]   # PC 관리(읽기만). tasks --all, uptime --days 30
```

무엇도 지우거나 옮기지 않는다. CLI 소스 · 어셈블리가 `Cleaner`를 참조하지 않는지 시험이 확인한다. 파일 내용을 읽는 것은 브라우저 `Local State`(프로필 목록) 하나뿐이고, 나머지는 디렉터리 열거 정보(크기 · 속성 · 시각)만 쓴다.

## 안전 규칙(맥과 같은 약속, Windows 구현)

| 규칙 | 구현 |
| --- | --- |
| 지우는 코드는 한 곳 | `Cleaning/Cleaner*.cs`만. 지우기 P/Invoke(`SetFileInformationByHandle(FileDispositionInfoEx)`)와 `IFileOperation`은 그 파일 안의 private 선언. .NET 지우기 · 옮기기 API는 `BannedApiAnalyzers`가 빌드에서 금지(경고=오류), 억제(`RS0030`)는 시험이 금지 |
| 그 밖의 지우는 수단 | `CreateFile`은 private(`OpenNoFollow`와, 보호할 곳의 실제 위치를 알아낼 때만 쓰는 속성 읽기 전용 `OpenFollowForAttributes`. 플래그 고정 — `FILE_FLAG_DELETE_ON_CLOSE` 불가). DELETE 접근은 PathGuard가 Cleaner용으로만 요청. WinRT `StorageFile` · `StorageFolder` · `IStorageItem`, `PackageManager.RemovePackageAsync` · `DeprovisionPackageForAllUsersAsync`, `File.Copy(덮어쓰기)`는 BannedSymbols로 금지(카나리아가 확인). `NtSetInformationFile` · `MoveFileWithProgress` · `ReplaceFile` · `ShellExecute` · `CreateProcess` · `DELETE_ON_CLOSE`는 저장소 grep 시험으로 Cleaner 밖에서 금지 |
| 임의 경로 금지 | 공개 입구는 `Clean(itemIds, JunkScanResult)` · `MoveToRecycleBin(fileIds, LargeFileScanResult)`뿐. 결과 객체는 위조될 수 있으므로 **허용 루트는 결과의 `Root`가 아니라 스캐너가 정한 고정 목록**(`JunkScanner.DeleteRootRules`)과 맞는 것만 쓰고, 목표는 그 루트의 바로 아래 항목이며 분류 규칙(썸네일 이름 · Temp 7일)을 정리 때 다시 만족해야 한다. 보호 폴더와 같거나 그 위인 루트는 거부(TEMP가 프로필 등을 가리키면 Temp를 쓰지 않음). `PathGuard.Open` · `ITrasher` · 바꿔 끼우는 Cleaner 생성자는 internal |
| 경로마다 검사 | `PathGuard`: 링크를 따라가지 않고 열어(`FILE_FLAG_OPEN_REPARSE_POINT`) `GetFinalPathNameByHandleW`로 최종 경로(8.3 · 대소문자 · subst · `\\?\` 풀림). 입력 · 최종 경로 양쪽 조상에 reparse point가 있으면 거부. 루트도 매번 같은 방식으로 확인(루트나 조상이 정션이면 그 루트를 안 씀). 루트 안인지는 대소문자 무시 비교 + 그 자리 폴더의 (볼륨 일련번호, 파일 ID)가 루트와 같은지. 보호 폴더 · 알려진 폴더 · 동기화 루트는 그 자체와 그것을 **품은 상위 폴더**도 거부 |
| 등록된 경로의 꼴 | 보호할 폴더와 다른 앱의 설치 위치는 `RegisteredPath`로 푼 뒤 비교한다: `/` → `\`, `..` 정리, 8.3 · 대소문자 · subst · 볼륨 GUID · 정션 · 심볼릭 링크를 실제 위치로(링크는 보호할 곳만 따라가고, 정리 대상은 따라가지 않음). 어디인지 확인하지 못하면 무시하지 않는다 — 보호 폴더면 정리를 모두 거부하고, 다른 앱의 설치 위치면 폴더를 기본으로 고르지 않는다. 원격 서버 · 없는 드라이브 · 들여다볼 수 없는 다른 사용자의 프로필은 겹칠 수 없는 곳으로 본다 |
| 검사한 것을 지운다 | PathGuard가 연 그 핸들에 삭제 표시(POSIX 방식 · 읽기 전용 무시). 폴더 안 자식도 하나하나 열어 "부모의 지금 최종 경로 + 이름"과 같은지 확인 |
| 링크 | 정크 모드는 링크 자체만 지움(대상은 그대로), 휴지통 모드는 건너뜀 |
| 다른 볼륨 · 드라이브 | 고정 드라이브만, 루트와 같은 볼륨 일련번호만. 폴더 안 마운트 지점은 reparse point라 위 규칙으로 걸림 |
| 클라우드 동기화 폴더 | OneDrive(레지스트리 `Accounts\*\UserFolder` · 환경변수 · 알려진 폴더 · `OneDrive*`)와 그 밖의 동기화 루트(`HKLM\…\Explorer\SyncRootManager\*\UserSyncRoots` — Cloud Files API로 등록된 모든 공급자, Dropbox `info.json`, 프로필 바로 아래 Google Drive · My Drive · Box · iCloudDrive · Nextcloud 등 이름)를 모두 루트로 보고 그 아래는 열지도 지우지도 않음(`Scanning/CloudSyncRoots.cs`). 루트를 모르더라도 열거 정보의 속성(`RECALL_ON_DATA_ACCESS` · `RECALL_ON_OPEN` · `OFFLINE` · `PINNED` · `UNPINNED`)과 클라우드 reparse tag로 placeholder를 열기 전에 거름(내려받은 placeholder도 tag가 남아 걸림). 시험: Cloud Files API(`CfRegisterSyncRoot`)로 임시 폴더에 가짜 동기화 루트를 만들어 내려받기 콜백이 0회인지 확인 |
| 긴 경로 | 정리 대상(맨 위 항목)이 259자를 넘으면 "경로가 너무 김"으로 건너뜀. 지우는 폴더 안의 깊은 경로는 `\\?\`로 처리 |
| 보호 · 시스템 | 드라이브 루트, 프로필, AppData 셋, 알려진 폴더, Temp 자체, 허용 루트 자체는 거부. Windows 폴더 · `$Recycle.Bin` · `System Volume Information` 아래는 무조건 거부 |
| 휴지통(사용자 파일) | `IFileOperation`(STA, `[GeneratedComInterface]` 소스 생성 COM — NativeAOT 호환). **검사한 그 객체를 옮긴다**: 부모 폴더를 공유 삭제 없이 열어 고정(부모 · 조상 이름 바꾸기 · 정션 바꿔치기 불가) → 이동 직전 경로를 새로 열어 (볼륨 일련번호, 파일 ID)가 검사 때와 같은지, 검사한 핸들의 최종 경로가 그대로인지 확인(셸 항목을 만든 뒤 한 번 더) → 옮긴 뒤 검사한 핸들이 `$Recycle.Bin` 안을 가리키는지로 판정. 조용한 영구 삭제 3중 대응: ① 고정 드라이브 + `SHQueryRecycleBin` 성공 + 그룹 정책(`Policies\Explorer\NoRecycleFiles` · `RecycleBinSize`, HKCU · HKLM) · 예전 전역 설정 · 볼륨 설정(NukeOnDelete · MaxCapacity)상 휴지통이 받아 줄 때만(설정이 없으면 드라이브의 5%로 낮게 추정, 볼륨을 모르면 옮기지 않음) — 아니면 건너뛰고 이유를 보고 ② `FOFX_RECYCLEONDELETE` + `FOF_WANTNUKEWARNING` ③ 휴지통에 안 갔으면 결과에 "영구 삭제됨"으로 적음 |
| 켬/끔 쓰기(PC 관리) | 지우기가 아니라 값 바꾸기. 레지스트리 쓰기는 `PcCare/StartupSwitch.cs`(HKCU StartupApproved 값만)와 Cleaner에만, 예약 작업은 `PutEnabled`만. 바꾸기 전 원래 값을 되돌리기 기록에 먼저 적는다(아래 [PC 관리](#pc-관리엔진--cli--화면)) |
| 실패는 건너뜀 | 공유 위반 → "사용 중", 접근 거부 → "권한 없음", 못 읽는 폴더 → 스캔 결과 `unreadable` |

## PC 관리(엔진 · CLI · 화면)

`Sweeply.Core/PcCare/`. 바꾸는 기능은 시작 프로그램 켬/끔과 사용자 예약 작업 사용/사용 안 함 두 가지뿐이고, 둘 다 **지우지 않고 켬/끔 값만 바꾼다**. 나머지는 모두 읽기 전용이다.

| 기능 | 읽는 것 | 바꾸는 것 |
| --- | --- | --- |
| 시작 프로그램 | HKCU · HKLM(64 · `WOW6432Node`) `Run` · `RunOnce`, 사용자 · 공용 시작 폴더, `Explorer\StartupApproved\{Run, Run32, StartupFolder}`(작업 관리자와 같은 켬/끔 값). 실행 파일 · 바로 가기 대상의 회사 이름 | **HKCU `StartupApproved\Run` · `StartupApproved\StartupFolder`의 REG_BINARY 12바이트 하나**(끔 `03 00 00 00` + 끈 시각 FILETIME, 켬 `02 00…`). Run 값 · 시작 폴더 파일은 건드리지 않음. HKLM · 공용 시작 폴더는 "관리자 필요" 표시만, RunOnce는 켬/끔 없음 |
| 예약 작업 | 작업 스케줄러 2.0 COM(숨은 작업 포함): 이름 · 경로 · 트리거 · 동작(실행 파일) · 작성자 · 실행 파일 회사 이름 · 마지막/다음 실행 · 실행 계정(Principal: UserId · GroupId · RunLevel · LogonType) | 현재 사용자 소유 작업의 `IRegisteredTask.Enabled`만. `\Microsoft\` 아래는 시스템 작업으로 구분하고 끄지 않음. 실행 계정이 현재 사용자 SID가 아니거나, 그룹 · 최고 권한(HighestAvailable) · 서비스 계정 작업은 '관리자 필요' · '다른 사용자'로 표시만(ACL에만 기대지 않음). 만들기 · 지우기 · 실행 · 멈추기 COM 메서드는 선언하지 않음(자리 표시) |
| 디스크 건강 | WMI `MSFT_PhysicalDisk`(건강 · 종류 · 버스), `MSFT_StorageReliabilityCounter`(전원 켜진 시간 · 마모 · 오류 — 보통 관리자 필요, 못 읽으면 "알 수 없음") | 없음 |
| 시스템 정보 | 레지스트리(`CurrentVersion`, `HARDWARE\DESCRIPTION\System\{CentralProcessor, BIOS}`, 디스플레이 장치 클래스 키), `GlobalMemoryStatusEx` — OS · CPU · RAM · GPU · 메인보드 · BIOS | 없음 |
| 블루스크린 | System 로그 WER-SystemErrorReporting 1001(원인 코드 · 인자 · 덤프 경로), Kernel-Power 41(원인 코드가 있으면 블루스크린, 없으면 "갑자기 꺼짐"), `%SystemRoot%\Minidump` 목록(관리자 전용이면 안내) | 없음 |
| 사용 시간 | System 로그 Kernel-General 12/13, EventLog 6008, Kernel-Power 41 · 42 · 506 · 507, Power-Troubleshooter 1 → 켜져 있던 구간 · 날짜별 합계(어림값) | 없음 |
| DNS · hosts | 켜진 어댑터의 DNS 서버(알려진 공용 DNS · 공유기 · 내부 · 통신사 추정), hosts 파일의 Windows 기본 외 항목 | 없음(고치지 않음) |
| 큰 파일 | 동영상 필터(`MediaTypes.VideoExtensions`, 확장자만) | — |

시작 영향(높음 · 중간 · 낮음)은 넣지 않았다. 작업 관리자는 부팅 성능 진단 기록(`System32\wdi\LogFiles\StartupInfo`)으로 재는데 그 폴더는 관리자 전용이라 일반 사용자 권한으로는 같은 근거를 읽을 수 없다(`StartupItem.Impact`는 항상 null).

화면(`Shell/Pages.cs`의 관리 · 점검 묶음): 시작 프로그램 · 예약 작업은 켬/끔 스위치, 나머지 넷은 읽기만 한다(DNS 화면에 hosts 고치기 단추 없음). 앱 쪽 규칙:

- 바꾸는 길은 `Services/PcCare.cs`(`CorePcCare`) 하나 — `StartupManager.SetEnabled` · `ScheduledTaskManager.SetEnabled` · 각 `Undo`를 그대로 부르므로 엔진 검사(StartupApproved 값만 · 정규 작업 경로 · 시스템 작업 · 실행 계정 소유권)를 모두 거친다. 시험(`PcCareSourceRulesTests`)이 다른 앱 파일 · MCP 소스가 이 입구를 쓰지 않는지 본다. **MCP(AI 도구)에는 PC 관리 쓰기를 열지 않았다.**
- 엔진이 `CanToggle = false`라고 한 항목(모든 사용자 · RunOnce · Windows 시스템 작업 · 다른 사용자 · 관리자 권한 작업)은 스위치를 막고 이유 꼬리표(관리자 필요 · 한 번만 실행 · Windows 시스템 · 다른 사용자)와 설명을 보인다. 뷰모델도 그런 항목은 엔진에 보내지 않는다.
- 켬/끔 뒤 안내줄에 "원래대로 되돌리기"(그 기록의 `Undo`), 머리의 "원래대로 되돌리기"는 가장 최근 바꾸기를 되돌린다.
- 디스크 전원 켜진 시간 · 마모는 관리자 권한이 없으면 "알 수 없음"과 이유를 보인다(건강 상태는 그대로).
- 시험: 뷰모델은 가짜 엔진(`FakePcCare`), 종단은 가짜 뿌리(`HKCU\Software\SweeplyTests\App-<id>` · 작업 폴더 `\SweeplyTests\App-<id>`)로만. 실제 시작 프로그램 · 예약 작업 스위치는 누르지 않는다.

안전 장치:

- **쓰는 곳은 두 곳뿐**: `PcCare/StartupSwitch.cs`(`RegCreateKeyEx` · `RegSetValueEx`, HKCU의 `…\Explorer\StartupApproved\(Run|StartupFolder)`만, REG_BINARY 12바이트, 첫 바이트 02/03만, internal)와 `ScheduledTasks.cs`의 `PutEnabled`. 저장소 시험(`SafetyRulesTests`)이 레지스트리 쓰기 API가 Cleaner와 `StartupSwitch.cs` 밖에 없는지, 그 파일에 지우기 API가 없는지, COM 선언에 만들기 · 지우기 · 실행 · 쓰기 메서드 이름이 없는지, `PutEnabled`가 `ScheduledTasks.cs`에만 있는지, CLI가 바꾸는 입구를 부르지 않는지 확인한다.
- **입구는 "스캔 결과 + 항목 ID"**: `StartupManager.SetEnabled(scan, id, on)` · `ScheduledTaskManager.SetEnabled(scan, taskPath, on)`. 바꾸기 직전에 같은 뿌리를 다시 읽어 명령 · 동작 · 켬/끔 값이 스캔 때와 같을 때만 바꾸고, 쓰기 직전에 지금 값이 기대한 값인지 한 번 더 본다.
- **기록 · 결과 객체를 믿지 않는다**: 예약 작업은 `\`로 시작하는 절대 경로만 받고(빈 성분 · `.` · `..` · `/` 거부), 바꾸기 직전에 연 작업의 **실제 경로**(대소문자 무시)와 실행 계정으로 시스템 작업 · 소유자를 다시 검사한다. 시작 프로그램 되돌리기는 기록의 값 이름이 아니라 방금 스캔한 항목 이름에 쓰고(기록은 대조용), 손상된 기록(16진이 아닌 값 등)은 예외 없이 거부한다. 결과 줄을 못 쓴 pending 기록은 `Reconcile`(되돌리기 때 자동)이 지금 값과 비교해 done · failed로 정리한다.
- **되돌리기 기록**: 바꾸기 전에 원래 값을 `%LOCALAPPDATA%\Sweeply\되돌리기\pc-care.jsonl`에 먼저 적고(못 적으면 바꾸지 않음), 끝나면 결과 줄을 덧붙인다. `Undo(changeId)`는 지금 값이 그 기록이 쓴 값과 같을 때만 원래 값으로 돌린다(원래 값이 "없음"이었으면 같은 뜻인 켜짐 값 `02…`를 쓴다 — 값을 지우지 않는다).
- 레지스트리는 링크(`REG_LINK`)를 따라가지 않고 읽고, 쓸 키 경로에 링크가 있으면 쓰지 않는다.
- 시험: `HKCU\Software\SweeplyTests\<id>` 아래 가짜 `User · Machine · Machine32\CurrentVersion` 뿌리와 임시 시작 폴더(`StartupRoots`를 주입), 작업 스케줄러 `\SweeplyTests\<id>` 폴더에 만든 작업으로만(시스템 구분은 `systemPrefix` 주입). 끝나면 키 · 작업 · 폴더를 지우고 CI가 남은 것이 없는지 확인한다. 실제 Run 키 · 실제 작업은 바꾸지 않는다.

## 1차 미리보기 설치

Windows x64에서 ZIP을 만들거나 설치할 때는 일반 사용자 PowerShell을 사용한다.

```powershell
.\tools\local-preview\build-zip.ps1 -OutputDirectory .\out\preview
$zip = '.\out\preview\Sweeply-windows-x64-preview.zip'
$sha = (Get-Content ($zip + '.sha256')).Split(' ')[0]
.\out\preview\install.ps1 -Archive $zip -Sha256 $sha
```

패키지는 Sweeply.exe와 NativeAOT sweeply-mcp.exe · sweeply-elevate.exe(관리자 도우미)를 `%LOCALAPPDATA%\Programs\Sweeply`에 나란히 둔다. 시작 메뉴 바로가기와 제거 정보는 현재 사용자에게 등록한다. Windows 설정 › 앱 › 설치된 앱에서 Sweeply를 제거하거나 설치 디렉터리의 install.ps1에 -Uninstall을 전달할 수 있다.

CI(windows 워크플로)도 같은 세 exe를 산출물 `Sweeply-windows-x64` · `sweeply-mcp-win-x64` · `sweeply-elevate-win-x64`로 올린다. 공개 ZIP은 CI가 짝을 확인하고 묶은 산출물 `Sweeply-windows-x64-preview`(ZIP · `.sha256` · install.ps1)를 그대로 쓴다(`install.ps1`은 이 셋만 든 ZIP만 받는다). 앱은 같은 실행에서 만든 도우미의 해시만 받아들이므로 직접 묶을 때는 세 파일을 **같은 워크플로 실행**에서 받고, 한 폴더에 둔 뒤 `Sweeply.exe --check-helper`의 종료 코드가 0인지 확인한다. 도우미에 서명한다면 앱을 게시하기 전에 서명한다(서명하면 해시가 바뀐다).

표시 버전(설정 › 앱, Sweeply 설정 화면)은 `VERSION` 뒤에 `Directory.Build.props`의 `SweeplyPreview`를 붙인 값이다(`0.4.0-preview.3`). 미리보기를 새로 낼 때 이 값을 올리고 정식 릴리스에서는 비운다. 업데이트 확인은 `-` 앞만 비교하므로 정식 `0.4.0`을 새 버전으로 알리지 않는다.

### GitHub Release에서 받아 설치하기

1. Release 페이지에서 `Sweeply-windows-x64-preview.zip`, `install.ps1`, `Sweeply-windows-x64-preview.zip.sha256` 세 파일을 같은 폴더에 받는다.
2. 그 폴더에서 관리자가 아닌 일반 PowerShell을 열고 `.sha256` 파일 맨 앞의 64자리 값을 `-Sha256`에 넣어 실행한다. 실행 정책이 Restricted(Windows 기본)여도 이 명령은 이번 실행에만 정책을 풀어 준다.

   ```powershell
   powershell -NoProfile -ExecutionPolicy Bypass -File .\install.ps1 -Archive .\Sweeply-windows-x64-preview.zip -Sha256 <.sha256 파일의 값>
   ```

3. 업데이트는 새 릴리스의 세 파일을 받아 2번의 같은 명령을 새 파일(새 install.ps1·ZIP·`-Sha256` 값)로 다시 실행한다. 미리 제거하지 않는다. 설치 스크립트는 설치 위치의 `user-install.txt` 표식, 등록 키의 InstallLocation, 폴더 안 파일(Sweeply.exe·sweeply-mcp.exe·sweeply-elevate.exe·install.ps1·user-install.txt)이 모두 자기가 만든 것과 맞을 때만 교체하고, 낯선 파일이 있으면 아무것도 지우지 않고 거부한다. 새 파일은 같은 볼륨의 임시 폴더에 먼저 풀어 확인한다. 설치 위치의 Sweeply.exe·sweeply-mcp.exe가 실행 중이면 강제로 끄지 않고 "닫고 다시 실행"하라며 멈춘다. 파일을 바꾸다 실패하면 이전 파일로 되돌린다. 바꾼 뒤 바로가기와 등록 키(DisplayVersion 포함)를 갱신한다. 설정(`%LOCALAPPDATA%\Sweeply`)과 AI 연결 설정은 건드리지 않는다.
4. 제거는 Windows 설정 › 앱 › 설치된 앱에서 Sweeply를 고르거나, 같은 명령에서 `-Archive`·`-Sha256` 대신 `-Uninstall`을 준다(`powershell -NoProfile -ExecutionPolicy Bypass -File .\install.ps1 -Uninstall`). 스크립트는 정해진 사용자 설치 위치만 제거한다.

설치 스크립트는 ZIP 해시를 먼저 확인하고, 관리자 토큰이면 거부한다. 설치 위치에 놓은 install.ps1·Sweeply.exe·sweeply-mcp.exe에서는 인터넷에서 받은 표시(Zone.Identifier)를 지운다. 등록되는 제거 명령도 `-ExecutionPolicy Bypass`로 고정 경로의 install.ps1을 실행하므로 Restricted·RemoteSigned PC에서도 설정 앱의 제거가 동작한다. 1차 미리보기는 코드 서명이 없어 처음 실행할 때 SmartScreen 경고("Windows의 PC 보호")가 뜰 수 있다.

대소문자를 구분하거나 해당 속성을 확인할 수 없는 폴더는 1차 미리보기의 정리 대상에서 제외한다. 경로 검증에서 핸들로 속성을 조회한다. 대소문자 구분이 꺼진 로컬 NTFS의 일반 파일과 폴더는 기존 허용 루트, 파일 ID, 클라우드 및 링크 규칙을 적용한다.

## 앱 제거(Revo 방식)

흐름: 공식 제거 프로그램 실행 → 끝날 때까지 대기 → 앱이 정말 사라졌는지 확인 → 남은 흔적 찾기 → 고르기 → 정리 전 확인 창 → 정리 → .reg로 되돌리기 안내.

| 단계 | 구현 |
| --- | --- |
| 앱 목록 | `AppInventory`(HKLM 64 · 32 · HKCU Uninstall 키 + MSIX). 키 이름 · 제품 코드 · 제거 명령 · 패키지 이름을 함께 읽는다 |
| 공식 제거 | 사용자 범위 Win32 제거 프로그램은 레지스트리의 명령을 다시 읽은 뒤 셸 없이 실행한다. 컴퓨터 전체 설치는 관리자 도우미가 실행한다(아래). 사용자 범위 Windows Installer와 규칙을 통과하지 못한 명령은 설정 › 앱 › 설치된 앱으로 안내한다. Store 앱은 현재 사용자 계정에서 Windows에 제거를 맡긴다. |
| 사라졌는지 | Uninstall 키가 없거나, 키만 남고 제거 프로그램 파일이 없거나 MSI 제품이 등록돼 있지 않으면 "제거됨". 아니면 남은 흔적을 **정리하지 않는다**(찾기 미리보기만) |
| 남은 흔적 | 앱 이름(버전 · 아키텍처 꼬리 뗌) · 게시자(회사 꼬리 뗌) · 설치 경로 · 제품 코드로 찾는다. 파일: `%APPDATA%` · `%LOCALAPPDATA%` · `LocalLow` · `%LOCALAPPDATA%\Programs`의 `<앱>` · `<게시자>\<앱>`, `%TEMP%`(제품 코드 · 앱 이름), 시작 메뉴 · 바탕 화면 바로가기(이름 또는 `.lnk` 대상이 원래 설치 폴더 — `.lnk`를 직접 파싱), 원래 설치 폴더(앱 이름과 맞는 정해진 꼴일 때만), 스토어 앱 데이터. 레지스트리: `Software\<게시자>\<앱>` · `Software\<앱>`, 남은 Uninstall 키, 실행 명령이 원래 설치 폴더인 `Classes\<프로토콜>` |
| 확신도 | 정확히 일치(기본 선택) · 이름만 비슷(기본 해제) · 함께 쓰는 곳(같은 게시자 폴더 · 키, 다른 앱 설치 폴더를 품은 곳 — 기본 해제 + 경고). 다른 설치된 앱 이름과 같은 곳은 아예 빼고, 그런 곳을 품은 상위 폴더 · 키는 고를 수 없게 막는다(게시자 폴더 · 키는 두 단계 아래까지, 시작 메뉴는 하위 폴더의 바로가기까지 본다). 이 앱의 폴더 · 키 바로 아래에 다른 앱 이름이 있으면 연동 데이터일 수도 있어 막지 않고 기본 해제 + 경고. 고장 난 앱 정리에서 실행 파일이 남아 있으면 모든 항목을 기본 해제 + 경고. 함께 쓰는 곳은 두 단계 아래까지의 이름을 해시로 적어 두고, 확인한 뒤 새 것이 들어왔으면 정리하지 않는다 |
| 레지스트리 허용 목록 | `RegistryRules`: Software 뿌리 기준 `<게시자 또는 앱>[\<앱>]`(두 단계까지), `Microsoft\Windows\CurrentVersion\Uninstall\<키>`, (HKLM) `WOW6432Node\…` 같은 꼴, (HKCU) `Classes\<ProgID>` 한 단계만. `Microsoft` · `Windows` · `Classes` · `Policies` · `WOW6432Node` 등 시스템 · 공용 키, 확장자 연결, `CLSID` 등은 거부. Software 뿌리 밖(`SYSTEM` 등)은 분류조차 안 된다 |
| 정리 | `Cleaner.CleanLeftovers`: 결과 객체를 믿지 않고 **같은 앱으로 다시 찾아** 같은 ID로 있는 항목만. 고르지 않은(또는 막힌) 항목을 품은 폴더 · 키는 통째로 정리하지 않고 그 안의 고른 항목만 따로 정리한다(화면에서도 안의 항목을 빼면 상위 체크가 함께 빠진다). 파일 · 폴더 · 바로가기는 PathGuard 검사 후 휴지통으로(폴더째 — 같은 볼륨 이름 바꾸기라 안의 정션은 링크째 옮겨짐, 클라우드 파일 · 못 읽는 곳이 있으면 건너뜀). 레지스트리는 링크(`REG_LINK`)를 따라가지 않고 읽어 `.reg`(UTF-16, `reg import`로 되돌림)로 백업 → 다시 읽어 확인 → 지우기 직전 내용이 백업과 같을 때만 검사한 핸들로(`NtDeleteKey`) 아래부터 지운다. 백업 실패 → 지우지 않음. 백업 위치 `%LOCALAPPDATA%\Sweeply\백업\레지스트리` |
| 관리자 항목 | Program Files · ProgramData · 모든 사용자 시작 메뉴 · 공용 바탕 화면 · HKLM. '관리자 필요' 배지, 처음엔 꺼 둔다. '모두 고르기'는 정확히 일치하고 경고가 없는 것만 켠다. 고르면 항목 ID와 화면에서 본 판정(종류 · 확신도 · 경고 · 함께 쓰는 곳의 내용 해시)만 관리자 도우미에 넘기고, 도우미가 그 자리에서 다시 찾은 결과에 있고 판정이 같은 것만 같은 규칙으로 정리한다. 관리자 영역 .reg 백업은 `%ProgramData%\Sweeply\RegistryBackup`(관리자 · SYSTEM만 쓰기). 서비스 · 드라이버(`ImagePath` · `ServiceDll`)가 앱 폴더를 쓰면 폴더 항목은 막는다. |
| 모든 사용자 앱 제거 | 관리자 도우미(`sweeply-elevate.exe`)에 앱 정보만 넘긴다. 도우미가 HKLM Uninstall 키를 다시 읽고 이름 · 게시자를 확인한 뒤 명령을 직접 만든다(MSI는 `msiexec /x {GUID}`, 키 이름이 GUID가 아니면 MSI에 제품 이름을 물어 확인). exe는 아래 안전 절의 고정 · 환경 규칙으로 셸 없이 실행한다. |
| 정렬 | 이름 · 크기 · 설치 날짜 · 게시자 × 오름 · 내림(ko-KR), 값 없는 앱은 맨 뒤. `settings.json`에 기억. 크기가 없으면 안전한 설치 폴더만 백그라운드로 잰다(링크 안 따라감). |

### 관리자 권한 경계 · 안전

앱과 MCP는 asInvoker로 실행한다. 관리자 권한은 앱 옆의 `sweeply-elevate.exe`(requireAdministrator, NativeAOT 단일 파일)를 UAC로 띄울 때만 쓰고, 도우미는 요청 하나를 처리하고 끝난다. MCP의 `uninstall_app`은 계속 거부하며, CI가 게시된 `sweeply-mcp.exe`에 도우미 코드가 없는지 확인한다.

- **입력**: 파이프(128비트 난수 이름 · 첫 인스턴스 · 관리자/SYSTEM DACL · 양쪽 PID 확인 · 세션 값, 클라이언트는 Identification 수준)로 할 일 · 앱 정보 · 항목 ID와 확인할 때 본 판정만 받는다(판정은 거부하는 데만 쓴다). 경로 · 명령은 받지 않는다. 정리 요청은 키 이름이 필수다. 도우미는 요청 값(고장 표시 · 게시자)이 아니라 레지스트리에서 다시 읽은 사실로 판단한다: 요청한 키를 뺀 기록 중 같은 이름의 앱이 아직 살아 있으면(제거 프로그램이 있으면) 거부하고, 살아 있는 다른 설치의 설치 폴더 · 제거 프로그램 폴더와 겹치거나 그 앱 이름의 레지스트리 키는 정리 항목에서 막는다(이름을 조금 바꾼 요청 포함).
- **실행할 exe 고정(TOCTOU 방지)**: exe와 드라이브 루트 아래 모든 상위 폴더를 링크를 따라가지 않고 핸들로 연다. 공유 모드에 DELETE가 없어 이름 바꾸기 · 지우기를 막고, exe는 쓰기도 막는다. 정션 · 링크가 있으면 거부한다. 그 핸들에서 보안 설명자를 읽어 소유자(SYSTEM · Administrators · TrustedInstaller)와 관리자 아닌 사용자의 권한을 본다. exe는 쓰기 · 삭제 · 권한 변경, 바로 위 폴더는 파일 추가(DLL 심기) · 자식 삭제, 더 위 폴더는 자식 삭제 · 삭제 · 권한 변경을 본다. 실행은 핸들의 최종 경로로 하고, 프로세스가 시작된 뒤에 핸들을 닫는다.
- **해석 · 인자**: 셸 없이 `CreateProcessW`. 해석기(cmd · PowerShell · 스크립트 호스트 · node · python · java · AutoHotkey 등)는 거부한다. 인자에 사용자 폴더 · 임시 폴더의 경로가 있으면 거부한다. 환경 변수는 허용 목록만 알려진 폴더 값으로 확장한다.
- **자식 환경**: 제거 프로그램에는 최소 · 고정 환경 블록을 준다. 시스템 PATH, `SystemRoot` 등, 관리자 · SYSTEM만 쓸 수 있는 TEMP(`%ProgramData%\Sweeply\UninstallTemp`, `%SystemRoot%\Temp`는 PC에 따라 Users가 자식을 지울 수 있어 쓰지 않음)만 넣고, 사용자 환경 변수는 넣지 않는다. 현재 디렉터리는 고정한 exe 폴더다. 도우미 자신의 환경도 시작할 때 같은 값으로 바꾼다.
- **도우미 자기 보호**: 링커 `/DEPENDENTLOADFLAG:0x800`, 시작하자마자 `SetDefaultDllDirectories(System32)`, P/Invoke는 `DefaultDllImportSearchPaths(System32)`를 쓰고 지연 로드는 없다. 그래서 자기 폴더의 DLL을 읽지 않는다. 시작할 때 자기 exe와 폴더가 링크가 아닌지 확인하고, 옆에 DLL · `.local` · 매니페스트 · 설정 파일이 있으면 5로 끝난다(CI가 `version.dll`을 심어 확인). 부모 PID가 같은 폴더의 실행 파일이 아니면 요청을 받지 않는다. 앱은 UAC 창이 뜨는 동안 도우미 파일과 폴더를 핸들로 고정한다.
- **도우미 바꿔치기 확인**: 게시한 `Sweeply.exe`에는 함께 빌드한 도우미의 SHA-256이 들어 있다(`SweeplyHelperPath`, 없으면 게시가 실패한다). 앱은 도우미를 핸들로 고정하고 **그 핸들에서** 해시를 읽어 같을 때만, 고정한 채로 UAC를 띄운다. 다르면 UAC 창이 뜨기 전에 멈추고, 새로 받아 설치하라고 안내하고, 두 해시를 `%LOCALAPPDATA%\Sweeply\error.log`에 남긴다. 실행할 때 `exefile` 등록은 HKLM 키를 직접 준다(`SEE_MASK_CLASSKEY`). 그래서 사용자가 `HKCU\Software\Classes`에서 exe 연결을 바꿔 둬도 확인한 도우미가 실행된다. `Sweeply.exe --check-helper`는 창 · UAC 없이 이 확인만 한다(종료 코드 0 맞음, 10 없음, 11 다름, 12 해시 없는 개발 빌드).
- **남는 위험**: 앱과 도우미는 사용자가 쓸 수 있는 폴더(`%LOCALAPPDATA%\Programs\Sweeply`)에 있다. 같은 사용자 권한의 악성 프로세스가 `Sweeply.exe`까지 바꾸거나, 실행 중인 앱의 메모리를 고치거나, Sweeply와 상관없이 비슷한 이름의 UAC 창을 직접 띄우고 사용자가 '예'를 누르면 막을 수 없다. 특히 표준 사용자가 관리자 암호를 입력하는 PC에서는 실제 권한 상승이 된다. 정식 배포 전에 앱과 도우미를 함께 Program Files(관리자만 쓰기)에 설치하면 파일 바꿔치기는 막을 수 있다(설치 · 업데이트마다 UAC 1번). 가짜 UAC 창을 구별하려면 코드 서명으로 게시자를 표시해야 한다. 그때까지는 UAC 창의 프로그램 이름(`sweeply-elevate`. 서명 없는 exe에 Windows가 파일 이름과 파일 설명 중 무엇을 보일지는 문서로 정해져 있지 않아 파일 설명도 `Sweeply 관리자 도우미`로 맞추고 앱은 둘 다 안내한다), 게시자(알 수 없음)와 위치(`…\Programs\Sweeply\sweeply-elevate.exe`)를 확인하라고 안내한다.

### 시험

`UninstallTests.cs` · `UninstallViewModelTests.cs`: 임시 폴더와 `HKCU\Software\SweeplyTests\<id>`로 가짜 앱을 설치하고 제거 프로그램의 실행·취소, 남은 흔적과 기본 선택, 확인 후 휴지통 이동, `reg import` 복원을 확인한다. 같은 이름의 다른 버전과 설치 형식, 넓은 설치 경로, 백업 실패, 레지스트리 링크도 검사한다.

## 정리 대상(1단계에서 스캔하는 것)

보고서 2.2를 따른다. 사용자 임시 파일(마지막 수정 7일 넘은 것만, 안쪽 최근 수정까지 봄), 브라우저 캐시(Chrome · Edge · Whale · Brave · Vivaldi — 프로필은 `Local State`에서, Firefox `cache2`), 앱 캐시(알려진 Electron 앱 허용 목록), INetCache, 썸네일(`thumbcache_*.db`만), 셰이더, 사용자 크래시 덤프, 개발 캐시(npm · Yarn · pip · uv · Gradle · NuGet · Cargo · Go · Playwright · `~\.cache` 도구 허용 목록; 환경변수로 옮긴 위치와 pnpm 저장소는 안내만), 휴지통 용량(`SHQueryRecycleBin`, 1단계는 용량만), 관리자 항목(안내만), Docker · WSL 디스크(안내만).

## 앱(2단계)

- 탐색: 스마트 스캔 · 큰 파일 찾기 · 앱 제거 · AI 연결 · 설정. 글꼴은 Segoe UI Variable Text → Segoe UI → Malgun Gothic, 테마는 Windows 설정을 따른다(`--theme light|dark`로 바꿀 수 있음).
- **페이지 끼우기**: `src/Sweeply.App/Shell/Pages.cs`의 목록에서 그 페이지 줄의 `Create`만 바꾼다. 예: `new("apps", "\uE71D", "앱 제거", s => new AppsPage(s))`. 페이지는 `UserControl` 하나이고, `AppServices`(엔진 · 확인 창 · 링크 열기 · 설정)를 받는다. 처음 열 때 한 번 만들고 앱이 끝날 때까지 다시 쓴다. 선택: `Badge`(탐색 오른쪽 글자, `INavBadge`), `OnShown`(보일 때마다). 확인 창은 `MainWindow.ShowDialogAsync(close => 내용)`으로 같은 ContentDialog 모양을 쓴다.
- 스마트 스캔: 분류 스위치는 '주의' 항목까지 켠다(확인 창에서 경고). '안내만'은 고를 수 없고, 시스템 항목에는 설정 › 저장소 열기 단추가 있다. 휴지통 항목은 셸의 휴지통 비우기(`SHEmptyRecycleBinW`, `Cleaner.RecycleBin.cs`, STA 스레드)로만 비우며 확인 창에 '휴지통 비우기 · 영구'로 따로 보인다. 항목 이름 · 설명에도 '영구 삭제 — 되돌릴 수 없음'이 들어 있다(AI 요청 확인 창이 그대로 보여 준다). **비우기 직전에 휴지통 크기 · 개수를 다시 재서 스캔(= 확인 창) 때와 다르면 비우지 않고** '휴지통 내용이 바뀌어 건너뜀'으로 보고한다. 휴지통은 정크를 다 지운 뒤 맨 끝에 드라이브 하나씩 비우고 그때마다 '멈추기'를 본다. 대상 드라이브는 고정 드라이브 중 `subst`가 아닌 것이다(USB로 붙인 외장 디스크가 '고정'으로 보이는 경우는 그대로 포함 — 그 드라이브의 현재 사용자 휴지통만 비운다). 앱에서 큰 파일을 휴지통으로 옮기면 스마트 스캔의 휴지통 항목은 다시 스캔할 때까지 고를 수 없다.
- 큰 파일: 프로필 안만(AppData · 숨김 · 정션 · OneDrive · 동기화 폴더 · 다른 드라이브 제외), 100 MB 이상을 한 번 스캔하고 기준 크기(기본 500 MB)는 화면에서 거른다. 폴더 바꾸기는 두지 않았다(임의 경로를 받지 않음). 고른 파일은 확인 창 → 휴지통.
- 정리 · 이동 · 앱 제거 전 확인 창은 항상 뜬다(기본 단추 · Enter · Esc는 모두 취소. 승인은 그 단추를 직접 눌러야 한다). 확인 창이 뜬 직후 0.4초와 Enter · Space 자동 반복은 먹고, 뒤 화면은 막는다. **정리 대상은 확인 창을 띄울 때의 목록으로 고정**하고 그것만 정리한다. 다시 찾거나 묻던 앱이 바뀌면 창을 닫는다. 뷰모델이 확인 창의 답을 받은 뒤에만 엔진을 부르고, 시험이 이를 확인한다.
- 설정: 새 버전 알림(기본 꺼짐, 켜면 GitHub Releases를 하루 한 번 익명 GET으로 확인만, 내려받기 · 설치 없음, `%LOCALAPPDATA%\Sweeply\settings.json`), 버전, MIT 라이선스.
- Windows 설정 · 웹 페이지는 WinRT `Launcher`로 연다(`Process.Start` · `ShellExecute` 금지 규칙 유지).
## sweeply-mcp (MCP 도우미)

```powershell
sweeply-mcp            # stdio MCP 서버(AI 앱이 띄운다)
sweeply-mcp --check    # 확인 창을 띄울 수 있는지(공용 컨트롤 v6 · 세션)만 알려 줌
sweeply-mcp --version
```

- 입력: 한 줄에 메시지 하나. 중복 키 · 잘못된 JSON은 그 줄만 -32700으로 답하고 서버는 계속 돈다(요청 처리 중 예외도 그 요청만 -32603).
- 도구 8개(`get_disk_status` · `scan_junk` · `find_large_files` · `list_apps` · `get_app_removal_plan` · `clean_junk` · `move_files_to_trash` · `uninstall_app`)는 맥과 같은 이름 · 인자 · 출력 모양 · 주석이다(`shared/contract/mcp.json`). 설명과 `instructions`는 `shared/contract/platforms/windows.json`. `scan_junk`의 `category`는 Windows 분류(`junk-categories.json`에서 `windows`가 붙은 것).
- 읽기 도구는 `Sweeply.Core` 스캐너(`JunkScanner` · `LargeFileScanner` · `AppInventory`)를 쓴다. `find_large_files`의 `folder`는 프로필 안만(`~\Downloads` · `%USERPROFILE%\Videos` · `Downloads`).
- 지우는 도구는 맥과 같다: 이 프로세스의 스캔 ID + 항목 ID만 받는다(경로 · 다른 스캔의 ID 거부) → 미리보기와 일회용 토큰(5분, 선택에 묶임) → **확인 창** → `Cleaner`(PathGuard). 취소 · 시간 초과 뒤 10초는 재요청 거부. 정크는 바로 삭제, 큰 파일은 휴지통.
- `uninstall_app`은 이 미리보기에서 앱을 실행하거나 제거하지 않고 거부를 반환한다. `get_app_removal_plan`은 읽기 전용으로 제거 방식만 알려 준다.
- NativeAOT: CI가 `dotnet publish src/Sweeply.Mcp -c Release -r win-x64`로 게시하고 `--check`와 stdio 연기 시험을 돌린 뒤 `sweeply-mcp-win-x64` 아티팩트로 올린다.

### AI 요청 확인 창

- Windows 기본 대화 상자(`TaskDialogIndirect`, 공용 컨트롤 v6 — 매니페스트로 씀)를 `sweeply-mcp.exe`가 직접 띄운다. 문구는 화면 5b-mcp-confirm과 같다.
- **기본 단추 · Enter · Esc · 닫기는 취소.** "지우기"는 창이 실제로 뜬 뒤 1초 동안 눌리지 않는다. 확인 창의 큰 파일 경로는 가운데 폴더만 줄이고 **파일 이름은 자르지 않는다**. 맨 위(`HWND_TOPMOST`)에 뜨고, 남은 시간을 매초 보여 주며 **40초**(약속 `confirmationTimeoutSeconds`) 뒤 스스로 취소한다. 창이 닫히지 않아도 55초 뒤에는 취소로 본다.
- 승인은 대화 상자가 성공을 돌려주고 누른 단추가 "지우기"이며 시간 초과가 아닐 때뿐이다(`TaskDialogConfirmer.Interpret`). 오류 · 예외 · 모르는 단추는 모두 승인이 아니다. `ConfirmationOutcome`의 기본값(0)은 `Unavailable`(거부)이다. 실행 파일에는 다른 확인자가 없다(시험이 리플렉션 · 소스로 확인).
- **비대화형 세션은 무조건 거부**(`Sweeply.Core/Safety/InteractiveSession.cs`): 세션 0(서비스), SSH(`SSH_CONNECTION` 등), 연결 안 된(끊긴 원격) 세션, 보이지 않는 창 스테이션, 입력 데스크톱을 못 엶(잠금 화면 · UAC 보안 데스크톱), 이 프로세스의 데스크톱이 입력 데스크톱이 아님. 판정에 실패해도 거부. 창을 띄우지 않고 `status: refused`를 돌려준다.

### 비대화형 세션의 휴지통 정책

- **비대화형 세션(서비스 · SSH · 끊긴 원격 · 잠금 화면, 판정 실패 포함)에서는 휴지통으로 옮기지 않고 그 항목을 건너뛴다**(`ShellTrasher.NonInteractiveSkipReason`). 영구 삭제 경고를 볼 사람이 없고, 경고를 끄면 셸의 `PreDeleteItem` 플래그(`TSF_DELETE_RECYCLE_IF_POSSIBLE`)라는 확인되지 않은 동작에 기대게 되기 때문이다. 사전 판정(`CanRecycle`), 셸 작업을 만들기 전, `PerformOperations` 바로 앞 — 세 번 확인한다(승인 뒤 화면이 잠겨도 옮기지 않음).
- 대화형 세션에서는 `FOF_WANTNUKEWARNING`을 켜고, ① 사전 판정, ② `PreDeleteItem` 취소, ③ 옮긴 뒤 객체 기준 판정이 그대로 겹으로 남는다.
- MCP에서는 비대화형 세션이면 확인 창 단계에서 먼저 거부되므로 `Cleaner`까지 가지 않는다.

### 다른 프로그램이 "지우기"를 대신 누르는 위험

- 완화: 확인 창과 그 자식 창(TaskDialog의 DirectUI 창)을 서브클래싱해 누름 입력(마우스 단추 · 키 · 펜/터치)이 올 때마다 `GetCurrentInputMessageSource`로 출처를 적는다. "지우기"는 **1초 안의 마지막 누름 입력이 하드웨어(`IMO_HARDWARE`)이고 확인 창이 앞(foreground)에 있을 때만** 받는다. `TDM_CLICK_BUTTON` · `BM_CLICK` · UI Automation `Invoke`(입력 없음)와 `SendInput`(주입 입력)은 무시하고 창 아래에 "다른 프로그램이 누른 것은 무시했어요"라고 보여 준다. (TaskDialog는 단추 알림을 입력 처리 밖에서 보내므로 알림 안에서 출처를 읽으면 늘 "출처 없음"이다 — CI에서 확인함.) 시험: 실제 창에 보낸 메시지 · UIA Invoke(화면이 있는 세션), 주입 마우스 클릭이 `IMO_INJECTED`로 기록되고 무시되는지(CI).
- 남는 위험: ⓪ 사람이 확인 창에서 키 · 마우스를 누른 직후 1초 안에 다른 프로그램이 `TDM_CLICK_BUTTON`을 보내면 받아들여진다. ① 같은 사용자 권한의 프로그램은 Sweeply를 거치지 않고 직접 파일을 지울 수 있다(확인 창은 셸이 없는 MCP 클라이언트를 막는 장치다). ② 드라이버 수준 입력 장치 흉내(가상 HID)나 원격 데스크톱 클라이언트의 입력은 하드웨어 입력으로 보인다. ③ 같은 무결성 수준끼리는 UIPI가 막아 주지 않는다(관리자 권한 없이 설치하므로 창을 더 높은 수준에 둘 수 없다). ④ 화상 키보드 · 일부 접근성 도구(주입 입력)로는 "지우기"를 누를 수 없다(취소는 된다).
- 마우스로 누르면 창이 앞으로 오므로 사람이 쓰는 데는 차이가 없다.

## AI 연결

`Sweeply.Connect.McpConnector`가 등록 · 해제한다. 실행 파일 기본 위치는 `%LOCALAPPDATA%\Programs\Sweeply\sweeply-mcp.exe`.

| 앱 | 설정 | 방법 |
| --- | --- | --- |
| Claude Desktop(일반 설치) | `%APPDATA%\Claude\claude_desktop_config.json` | 앱이 직접 등록 · 해제 |
| Claude Desktop(스토어 MSIX) | `%LOCALAPPDATA%\Packages\Claude_*\LocalCache\Roaming\Claude\claude_desktop_config.json`(가상화된 사본이 있을 때) | 있는 곳 모두에 같이. 가상 사본이 없으면 실제 `%APPDATA%\Claude`(이 PC의 스토어판 18.x가 그렇다) |
| Cursor | `%USERPROFILE%\.cursor\mcp.json` | 앱이 직접 |
| Claude Code | `%USERPROFILE%\.claude.json`(읽기만) | `claude mcp add --scope user sweeply -- "<exe>"` 명령을 보여 주고 복사. 앱은 프로세스를 실행하지 않는다(BannedSymbols의 `Process.Start` 금지) |

- 쓰기 전에 원본을 같은 폴더에 백업(`…json.sweeply-backup-날짜`, 덮어쓰지 않음). 다른 서버 항목 · 다른 설정 · 키 순서 · BOM · 줄바꿈은 그대로.
- JSON이 깨졌으면(주석 · 끝 쉼표 · 맨 위가 객체가 아님 · `mcpServers`가 객체가 아님) 손대지 않는다. 여러 파일 중 하나라도 깨졌으면 아무것도 고치지 않는다.
- **원자적으로 쓴다**(`AtomicConfigWrite`): 같은 폴더의 임시 파일(`*.sweeply-tmp-*`)에 다 쓰고 디스크까지 내린 뒤 `ReplaceFileW`로 한 번에 바꾼다(새 파일은 `MoveFileExW`, 덮어쓰지 않음). 바꾸기 직전 내용이 처음 읽은 것과 같은지 확인한다. 실패하면 원래 파일은 그대로이고 임시 파일은 치운다. 이 파일이 "지우기 · 옮기기는 Cleaner만" 규칙의 유일한 예외이고, 시험(`SafetyRulesTests`)이 쓰는 API(`ReplaceFile` · `MoveFileEx` · 자기 임시 파일만 `DeleteFile`)를 고정한다.
- 중복 키가 있는 JSON도 "깨진 파일"로 보고 손대지 않는다. 어느 한 앱의 설정에서 오류가 나도 그 앱만 "설정을 읽을 수 없음"으로 보이고 페이지는 계속 돈다.
- 다른 위치의 `sweeply` 항목을 바꿀 때는 `command` · `args`만 바꾸고 `env` 같은 다른 키는 둔다.

### AI 연결 페이지 붙이기(앱 본체)

`Sweeply.Connect.Wpf.AiConnectView`는 독립 UserControl이다. 앱 본체에서:

1. 앱 프로젝트에 `<ProjectReference Include="..\Sweeply.Connect.Wpf\Sweeply.Connect.Wpf.csproj" />`.
2. 탐색의 "AI 연결" 항목이 고를 때 `new AiConnectView(new McpConnector(ConnectPaths.Current, Path.Combine(AppContext.BaseDirectory, "sweeply-mcp.exe")))`를 페이지 자리에 넣는다.
3. 색은 Fluent 테마 리소스(`TextFillColorPrimaryBrush` · `CardBackgroundFillColorDefaultBrush` 등)만 쓰므로 `Application.ThemeMode`를 따른다. 글꼴은 Segoe UI Variable Text → Segoe UI → Malgun Gothic.
4. 설치 스크립트가 `sweeply-mcp.exe`를 `Sweeply.exe` 옆에 둔다.

화면 확인: `tests/Sweeply.UiShots`(솔루션 밖)를 빌드해 `Sweeply.UiShots.exe --screen ai|confirm --theme light|dark --out x.png`. AI 연결 화면은 임시 폴더의 가짜 사용자 폴더를 쓰고, 확인 창은 찍은 뒤 '취소'를 눌러 닫는다.

## 저장 공간 분석 (읽기 전용)

드라이브(Windows 드라이브) 사용량을 겹치지 않는 분류로 나눈다: 설치된 앱·게임 / 개발 도구 / 시스템·Windows / 앱 데이터 / 내 파일·기타 / 정리 가능(스마트 스캔이 고른 안전 항목) / 알 수 없음·시스템 예약. 분류 합계는 사용량(전체 − 여유)과 같다.

- 폴더 목록은 `NtQueryDirectoryFile`(파일 ID 포함)로 읽고 파일은 열지 않는다. 크기는 디렉터리 항목의 '디스크에서 차지하는 크기'(클라우드 전용 파일은 0).
- 정션 · 심볼릭 링크 · 마운트 지점(다른 볼륨)은 들어가지 않는다(`FILE_FLAG_OPEN_REPARSE_POINT`로 열어 바뀌어도 따라가지 않음). 하드 링크는 파일 ID로 한 번만 센다.
- 접근 거부 폴더는 건너뛰고 개수 · 표본만 남긴다(크기는 '알 수 없음'). `Program Files\WindowsApps`처럼 목록은 못 읽어도 스토어 패키지 폴더는 읽히면 따로 걸어 붙인다.
- 드라이브 바로 아래 폴더는 크기와 상관없이 모두 잰다. `pagefile.sys` · `hiberfil.sys` · `swapfile.sys`는 디렉터리 항목 크기(관리자 불필요), 없으면 WMI · 레지스트리 설정으로 추정해 따로 보여 준다. `$MFT`는 센 항목 수 × 1 KB로 추정, 복원 지점은 관리자 없이 못 읽어 '크기 모름'.
- 백그라운드 I/O 우선순위로 걷고(SSD 4스레드, HDD 1스레드), 멈추면 부분 결과. 결과는 `%LOCALAPPDATA%\Sweeply\storage\C.json`(폴더 이름과 크기만)에 캐시하고, 하루가 지났거나 여유 공간이 2 GB 넘게 바뀌면 다시 분석을 권하기만 한다.
- 화면에는 지우기 단추가 없다. 앱 · 게임은 앱 제거로, 정리 가능은 스마트 스캔으로, 내 파일은 큰 파일 찾기로 넘긴다.
