# Windows 로컬 미리보기 시험

이 디렉터리는 Windows 11의 일반 사용자 흐름과 1차 미리보기 패키지를 검증한다. build-zip.ps1의 기본 빌드는 제품 ZIP과 설치 스크립트를 만든다. 아래 명령은 제품과 분리된 시험용 ZIP을 사용한다. ZIP의 앱은 `SweeplyPreviewFixture=true`로 빌드한 시험용 실행 파일이다. 일반 앱의 진입점과 탐색 페이지를 사용하고 서비스만 임시 프로필, 가짜 제거 프로그램, 격리된 설정과 HKCU 시험 키에 연결한다. 일반 앱 빌드에는 이 시험 진입점이 포함되지 않는다.

## ZIP과 설치

`sweeply-windows`에서 실행한다. 기본 MCP 빌드는 NativeAOT다. Windows SDK가 없는 환경에서는 `-Fixture -ManagedMcp`로 이 시험에 쓸 자체 포함 관리형 MCP를 명시한다.

```powershell
$out = Join-Path $env:TEMP ('sweeply-package-' + [guid]::NewGuid().ToString('N'))
.\tools\local-preview\build-zip.ps1 -OutputDirectory $out -Fixture
dotnet build tests/Sweeply.FakeUninstaller -c Release

$zip = Join-Path $out 'Sweeply-windows-x64-local-fixture.zip'
$sha = (Get-Content ($zip + '.sha256')).Split(' ')[0]
.\tools\local-preview\verify-install.ps1 -Archive $zip -Sha256 $sha -EvidenceDirectory (Join-Path $out 'evidence')
```

검증 스크립트는 잘못된 해시가 설치 전에 거부되는지 확인한다. 이어 `install.ps1`로 두 실행 파일을 임시 사용자 영역에 설치하고 사용자 시작 메뉴 모형 바로가기 및 격리된 등록 키를 확인한다. 그 전에 업그레이드를 시험한다. 자리표시 실행 파일과 이전 install.ps1로 만든 구버전을 먼저 설치하고, 같은 명령에 새 ZIP을 주어 덮어 설치한 뒤 세 파일 교체, 등록 키의 DisplayVersion(`VERSION`, 미리보기면 `-preview.N`이 붙음), 시험용 설정 파일 보존, 임시·백업 폴더가 남지 않았는지 확인한다. 이어 설치 위치의 install.ps1을 잠가 교체가 중간에 실패하면 이전 파일로 되돌리는지, 설치된 sweeply-mcp.exe가 실행 중이면 거부하고 그 프로세스를 끄지 않는지, 설치 폴더에 낯선 파일이 있으면 거부하고 그 파일을 지우지 않는지 본다. 설치된 앱으로 가짜 제거·정리와 AI 연결·해제를 확인하고 설치된 MCP의 `--check`를 실행한 뒤 패키지 파일·바로가기·등록 키를 제거한다. 설치는 브라우저로 받은 것처럼 Zone.Identifier(MOTW)를 붙인 install.ps1·ZIP 사본으로 하고, 설치 위치의 install.ps1·두 실행 파일에 그 표시가 남지 않았는지 본다. 제거는 등록된 UninstallString을 `PSExecutionPolicyPreference`를 지운 새 프로세스로 실행하되, 그동안 Windows PowerShell의 CurrentUser 실행 정책을 잠시 Restricted로 바꾸었다가(끝나면 원래 값으로 되돌림) `-ExecutionPolicy Bypass` 없는 예전 명령은 막히고 등록된 명령은 제거에 성공하는지 확인한다. 그룹 정책이 실행 정책을 정해 두었으면 이 검증은 시작하지 않는다. 설치 위치는 `%TEMP%\sweeply-preview-install-<id>\LocalAppData\Programs\Sweeply`이고, 등록 키는 `HKCU\Software\SweeplyTests\<id>\Install`이다. 실제 시작 메뉴와 Windows 설정의 설치된 앱 목록은 검증과 분리되어 있다.

## 실제 MCP 확인 창

```powershell
dotnet build tests/Sweeply.Mcp.ApprovalFixture -c Release
$exe = Resolve-Path 'tests/Sweeply.Mcp.ApprovalFixture/bin/Release/net10.0-windows10.0.19041.0/Sweeply.Mcp.ApprovalFixture.exe'
$evidence = Join-Path $env:TEMP 'sweeply-local-mcp-evidence'
python tools/local-preview/live-mcp.py $exe $evidence --dialog none
python tools/local-preview/live-mcp.py $exe $evidence --dialog manual
```

`none`은 임시 파일 1개의 미리보기만 실행한다. `manual`은 새 임시 프로필을 만들고 같은 종류의 파일 1개(2,325,000바이트)에 대해서만 실제 확인 창을 한 번 띄운다. 미리보기 동작은 `move_files_to_trash`다. 사용자가 40초 이내에 창에서 직접 **휴지통으로 옮기기**를 누르면 성공 여부와 파일의 원래 위치 보존 여부가 결과 JSON에 남는다. 취소나 시간 초과 시 원본이 남는다. `cancel`은 `--capture-exe`로 기존 `Sweeply.UiShots.exe`를 받아 취소 화면을 기록한다. 어떤 모드에서도 입력 출처 검사를 바꾸지 않는다.
